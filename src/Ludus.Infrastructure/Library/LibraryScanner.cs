using Ludus.Application.Downloads;
using Ludus.Application.Profiles;
using Ludus.Application.Releases;
using Ludus.Application.Verification;
using Ludus.Domain.Activity;
using Ludus.Domain.Common;
using Ludus.Domain.Library;
using Ludus.Infrastructure.Imports;
using Ludus.Infrastructure.Operations;
using Ludus.Infrastructure.Persistence;
using Ludus.Infrastructure.Verification;
using Microsoft.EntityFrameworkCore;

namespace Ludus.Infrastructure.Library;

public sealed record ScanOptions(long? RootFolderId = null, long? PlatformScopeId = null, long? UnknownPlatformId = null,
    bool FullVerification = false, bool LegacyAssignment = false);

public sealed record ScanResult(int Files, int Added, int Relocated, int Missing, int Skipped,
    IReadOnlyList<ScanPathIssue> Issues, LibraryOperationReport Report);

public sealed class LibraryScanner(IDbContextFactory<AppDbContext> factory, ImportGate gate, MediaInspector inspector,
    IDatVerifier verifier, ReleaseParser parser, ReleaseScoringEngine scoring, DescriptorFiles descriptors,
    IRealtimePublisher events, LibraryRuns runs)
{
    public async Task<ScanResult> ScanAsync(long? rootId, long? platformId, CancellationToken cancellationToken)
    {
        var options = new ScanOptions(rootId, UnknownPlatformId: platformId, LegacyAssignment: true);
        var result = await RunAsync(options, false, null, null, cancellationToken);
        await runs.RecordAppliedAsync(new(Scan: options), result.Report);
        return result;
    }

    public Task<ScanResult> RunAsync(ScanOptions options, bool preview, string? expectedFingerprint,
        Func<LibraryOperationItem, CancellationToken, Task>? progress, CancellationToken cancellationToken)
        => ScanCoreAsync(options, preview, expectedFingerprint, progress, cancellationToken);

    private async Task<ScanResult> ScanCoreAsync(ScanOptions options, bool preview, string? expectedFingerprint,
        Func<LibraryOperationItem, CancellationToken, Task>? progress, CancellationToken cancellationToken)
    {
        var (rootId, scopePlatformId, unknownPlatformId, fullVerification, legacyAssignment) = options;
        var log = new LibraryOperationLog("Scan", progress);
        log.Observe(new { rootId, scopePlatformId, unknownPlatformId, legacyAssignment });
        await using var database = await factory.CreateDbContextAsync(cancellationToken);
        var snapshot = new ScanSnapshot();
        var databaseFingerprint = await ScanSnapshot.DatabaseFingerprintAsync(database, rootId, cancellationToken);
        log.Observe(databaseFingerprint);
        var roots = await database.RootFolders.Where(x => rootId == null || x.Id == rootId).OrderBy(x => x.Id).ToArrayAsync(cancellationToken);
        if (rootId is not null && roots.Length == 0) throw new KeyNotFoundException();
        var platforms = await database.Platforms.ToArrayAsync(cancellationToken);
        var settings = await database.AppSettings.AsNoTracking().SingleAsync(cancellationToken);
        if (new[] { scopePlatformId, unknownPlatformId }.OfType<long>().Any(id => platforms.All(x => x.Id != id)))
            throw new KeyNotFoundException();
        var profiles = await database.QualityProfiles.Include(x => x.Formats).ThenInclude(x => x.CustomFormat).ThenInclude(x => x.Rules).AsSplitQuery().OrderBy(x => x.Id).ToArrayAsync(cancellationToken);
        if (profiles.Length == 0) throw new InvalidOperationException("A quality profile is required for scans.");
        var downloading = (await database.Downloads.Where(x => (rootId == null || x.Game.RootFolderId == rootId)
            && x.Status != DownloadStatus.Imported && x.Status != DownloadStatus.Failed)
            .Select(x => x.GameId).Distinct().ToArrayAsync(cancellationToken)).ToHashSet();
        var filesCount = 0; var added = 0; var relocated = 0; var skipped = 0; var missing = 0;
        var issues = new List<ScanPathIssue>();
        var directories = new List<(RootFolder Root, Game Game, string Path, bool Create)>();
        var knownContent = new Dictionary<(long Platform, string Sha1), (long Root, string Path, string RawSha1)>();
        foreach (var root in roots)
        {
            if (!preview) await events.PublishAsync("scanUpdated", new { rootId = root.Id, status = "Scanning" }, cancellationToken);
            var inventory = ScanInventory.Read(root.Id, root.Path, cancellationToken);
            snapshot.Observe(root.Id, root.Path, inventory);
            var paths = inventory.Paths.Order(StringComparer.Ordinal).ToArray();
            var partial = inventory.Issues.Count != 0;
            string Relative(string path) => Path.GetRelativePath(root.Path, path).Replace('\\', '/');
            async Task Report(string relative, string code)
            {
                var issue = new ScanPathIssue(root.Id, relative, code);
                issues.Add(issue);
                await log.AddAsync(new(root.Id, relative, "Warning", code), cancellationToken);
                if (!preview) await events.PublishAsync("healthWarning", new { resource = $"root:{root.Id}", issue.Path, issue.Code }, cancellationToken);
            }
            async Task Skip(string relative, string code)
            {
                skipped++;
                await log.AddAsync(new(root.Id, relative, "Skipped", code), cancellationToken);
            }
            foreach (var issue in inventory.Issues) await Report(issue.Path, issue.Code);
            var games = await database.Games.Include(x => x.Files).Include(x => x.Platform).Include(x => x.QualityProfile)
                .ThenInclude(x => x.Formats).ThenInclude(x => x.CustomFormat).ThenInclude(x => x.Rules).AsSplitQuery().Where(x => x.RootFolderId == root.Id).ToListAsync(cancellationToken);
            games.RemoveAll(x => x.RootFolderId != root.Id);
            var knownFiles = games.SelectMany(x => x.Files).ToArray();
            var relativePaths = paths.Select(Relative).ToHashSet(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
            var byPath = knownFiles.GroupBy(x => x.RelativePath, relativePaths.Comparer).ToDictionary(x => x.Key, x => x.ToArray(), relativePaths.Comparer);
            var gameIndex = new GameIndex(games);
            var observations = new Dictionary<string, FileObservation>(relativePaths.Comparer);
            async Task<FileObservation> Observe(string path)
            {
                if (observations.TryGetValue(path, out var cached)) return cached;
                var owners = byPath.GetValueOrDefault(Relative(path));
                var observation = await inspector.InspectAsync(path, owners is { Length: 1 } ? owners[0] : null, settings,
                    fullVerification || expectedFingerprint is not null, cancellationToken);
                snapshot.Observe(path, observation);
                return observations[path] = observation;
            }
            ILookup<long, string>? pathsBySize = null;
            async Task<ILookup<long, string>> IndexSizesAsync()
            {
                var entries = new List<(long Size, string Path)>();
                foreach (var path in paths)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    try { entries.Add((new FileInfo(path).Length, path)); }
                    catch (Exception exception) when (ScanInventory.IsPathFailure(exception))
                    {
                        partial = true;
                        await Report(Relative(path), ScanInventory.Code(exception));
                    }
                }
                return entries.ToLookup(x => x.Size, x => x.Path);
            }
            var moved = knownFiles.Where(x => (scopePlatformId is null || x.Game.PlatformId == scopePlatformId)
                && !relativePaths.Contains(x.RelativePath)).ToList();
            var sets = new Dictionary<string, (ParsedRelease Parsed, Guid Group, FileRole Role)>(relativePaths.Comparer);
            var invalid = new Dictionary<string, string>(relativePaths.Comparer);
            var descriptorPaths = paths.Where(x => Path.GetExtension(x).ToLowerInvariant() is ".cue" or ".gdi").ToArray();
            foreach (var path in descriptorPaths.Concat(paths.Where(x => Path.GetExtension(x).Equals(".m3u", StringComparison.OrdinalIgnoreCase))))
            {
                var parsed = parser.Parse(Path.GetFileName(path));
                var group = byPath.GetValueOrDefault(Relative(path))?.FirstOrDefault()?.FileGroupId ?? Guid.NewGuid();
                var playlist = Path.GetExtension(path).Equals(".m3u", StringComparison.OrdinalIgnoreCase);
                if (!playlist) sets[path] = (parsed, group, FileRole.Descriptor);
                try
                {
                    var inspection = await descriptors.InspectAsync(path, root.Path, cancellationToken);
                    partial |= inspection.StorageIncomplete;
                    var errors = inspection.Errors.ToList();
                    foreach (var reference in inspection.References)
                    {
                        if (playlist)
                        {
                            if (invalid.ContainsKey(reference)) errors.Add("IncompletePlaylistEntry");
                            if (!platforms.Any(x => x.AllowedExtensions.Contains(".m3u", StringComparer.OrdinalIgnoreCase)
                                && x.AllowedExtensions.Contains(Path.GetExtension(reference), StringComparer.OrdinalIgnoreCase)))
                                errors.Add("UnsupportedPlaylistEntry");
                        }
                        else if (!sets.TryAdd(reference, (parsed, group, FileRole.Track)))
                        {
                            errors.Add("SharedDiscTrack");
                        }
                    }
                    if (errors.Count != 0)
                    {
                        invalid[path] = errors[0];
                        foreach (var error in errors.Distinct()) await Report(Relative(path), error);
                    }
                }
                catch (Exception exception) when (ScanInventory.IsPathFailure(exception))
                {
                    partial = true;
                    invalid[path] = ScanInventory.Code(exception);
                    await Report(Relative(path), invalid[path]);
                }
            }
            var movedByIdentity = moved.Where(x => x.Sha1 is not null).ToLookup(x => (x.Game.PlatformId, x.Size, x.Sha1));
            var folders = new Dictionary<string, DiscFolder>(relativePaths.Comparer);
            foreach (var path in paths)
            {
                var normalized = path.Replace('\\', '/');
                var marker = normalized.EndsWith("/PS3_GAME/PARAM.SFO", StringComparison.OrdinalIgnoreCase)
                    ? normalized.Length - "/PS3_GAME/PARAM.SFO".Length : -1;
                var parent = marker >= 0 ? normalized[..marker] : Path.GetExtension(path).Equals(".rpx", StringComparison.OrdinalIgnoreCase)
                    && string.Equals(Path.GetFileName(Path.GetDirectoryName(path)), "code", StringComparison.OrdinalIgnoreCase) ? Path.GetDirectoryName(Path.GetDirectoryName(path)) : null;
                if (parent is not null) folders.TryAdd(Path.GetFullPath(parent), new(parent, path, Guid.NewGuid()));
            }
            DiscFolder? FolderFor(string path)
            {
                for (var directory = Path.GetDirectoryName(path); directory is not null && SafePaths.IsWithin(root.Path, directory);
                     directory = Path.GetDirectoryName(directory))
                    if (folders.TryGetValue(directory, out var folder)) return folder;
                return folders.GetValueOrDefault(root.Path);
            }
            async Task<ScanCandidate> ReadCandidateAsync(string path)
            {
                var relative = Relative(path);
                var folder = folders.Count == 0 ? null : FolderFor(path);
                var member = sets.TryGetValue(path, out var group);
                var parsed = folder is not null ? parser.Parse(Path.GetFileName(folder.Path)) with { Extension = null }
                    : member ? group.Parsed : parser.Parse(Path.GetFileName(path));
                var extension = member ? parsed.Extension ?? Path.GetExtension(path) : Path.GetExtension(path);
                var candidates = platforms.Where(x => folder is not null
                    ? x.SupportsFolderGames && x.Slug == (folder.Main.EndsWith("PARAM.SFO", StringComparison.OrdinalIgnoreCase) ? "ps3" : "wii-u")
                    : x.AllowedExtensions.Contains(extension, StringComparer.OrdinalIgnoreCase)).ToArray();
                var owners = byPath.GetValueOrDefault(relative);
                var result = new ScanCandidate(path, relative, folder, parsed, candidates, null, null, new Dictionary<long, MediaProbeSet>());
                if (owners is { Length: > 1 }) return result with { SkipCode = "ConflictingPathOwners" };
                var owner = owners?.SingleOrDefault();
                if (owner is not null && scopePlatformId is not null && owner.Game.PlatformId != scopePlatformId)
                    return result with { SkipCode = "OutsidePlatformScope" };
                if (candidates.Length == 0 && owner is null) return result with { SkipCode = "UnsupportedExtension" };
                if (owner is null && scopePlatformId is not null && candidates.All(x => x.Id != scopePlatformId))
                    return result with { SkipCode = "OutsidePlatformScope" };
                try
                {
                    if (progress is not null) await progress(new(root.Id, relative, "Inspecting", "ReadingFile"), cancellationToken);
                    var observed = await Observe(path);
                    var track = member && group.Role == FileRole.Track;
                    if (owner is null && observed.Evidence.PlatformSlug is { } detected && !track)
                        candidates = candidates.Where(x => x.Slug == detected).ToArray();
                    if (owner is not null && candidates.All(x => x.Id != owner.Game.PlatformId))
                        candidates = [.. candidates, owner.Game.Platform];
                    var probes = candidates.ToDictionary(x => x.Id, x => MediaProbeSet.For(path, x, observed, track));
                    return result with { Observation = observed, Candidates = candidates, Probes = probes };
                }
                catch (Exception exception) when (ScanInventory.IsPathFailure(exception))
                {
                    partial = true;
                    if (owner is not null && invalid.TryGetValue(path, out var descriptorIssue))
                        owner.AvailabilityIssue = descriptorIssue;
                    var code = ScanInventory.Code(exception);
                    issues.Add(new(root.Id, relative, code));
                    return result with { SkipCode = code };
                }
            }
            foreach (var window in paths.Chunk(64))
            {
                var candidatesInWindow = new List<ScanCandidate>(window.Length);
                foreach (var path in window) candidatesInWindow.Add(await ReadCandidateAsync(path));
                var verified = await verifier.VerifyBatchAsync(candidatesInWindow.SelectMany(x => x.Probes.Values).SelectMany(x => x.Probes), cancellationToken);
                var newHashes = candidatesInWindow.Where(x => x.Observation is not null && !byPath.ContainsKey(x.Relative))
                    .Select(x => x.Observation!.Hashes.Sha1).Distinct().ToArray();
                var elsewhereFiles = rootId is null && newHashes.Length != 0
                    ? await database.GameFiles.Include(x => x.Game).ThenInclude(x => x.RootFolder).Include(x => x.Game).ThenInclude(x => x.Files)
                        .AsSplitQuery().Where(x => x.Sha1 != null && newHashes.Contains(x.Sha1) && x.Game.RootFolderId != root.Id).ToArrayAsync(cancellationToken)
                    : [];
                var elsewhereLookup = elsewhereFiles.ToLookup(x => (x.Game.PlatformId, x.Size, x.Sha1));
                foreach (var candidatePath in candidatesInWindow)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var (path, relative, folder, parsed, candidates, observed, skipCode, probes) = candidatePath;
                    if (skipCode is not null) { await Skip(relative, skipCode); continue; }
                    var evidence = observed!.Evidence;
                    var hashes = observed.Hashes;
                    var existing = byPath.GetValueOrDefault(relative)?.SingleOrDefault();
                    Platform? platform = existing?.Game.Platform;
                    var mediaMatches = probes.ToDictionary(x => x.Key, x => x.Value.Evaluate(verified));
                    var provenPlatforms = candidates.Where(x => mediaMatches[x.Id].Content.Matches.Count > 0).ToArray();
                    if (platform is null)
                    {
                        if (provenPlatforms.Length > 1) { await Skip(relative, "AmbiguousDatPlatform"); continue; }
                        var assigned = candidates.Where(x => gameIndex.HasPlatform(x.Id)).ToArray();
                        var archivePlatforms = evidence.Container is ContainerIntegrity.Valid or ContainerIntegrity.Readable
                            ? candidates.Where(x => probes[x.Id].Parts.Count > 0 && evidence.Payloads.Any(p =>
                                x.AllowedExtensions.Contains(Path.GetExtension(p.Name), StringComparer.OrdinalIgnoreCase))).ToArray() : [];
                        platform = provenPlatforms.SingleOrDefault() ?? (evidence.PlatformSlug is not null && candidates.Length == 1 ? candidates[0]
                            : legacyAssignment && unknownPlatformId is not null ? candidates.SingleOrDefault(x => x.Id == unknownPlatformId)
                            : candidates.Length == 1 ? candidates[0]
                            : unknownPlatformId is not null ? candidates.SingleOrDefault(x => x.Id == unknownPlatformId)
                            : archivePlatforms.Length == 1 ? archivePlatforms[0]
                            : legacyAssignment && assigned.Length == 1 ? assigned[0] : null);
                    }
                    if (platform is null || existing is null && !candidates.Contains(platform))
                    {
                        if (evidence.Issue is { } formatIssue) await Report(relative, formatIssue);
                        await Skip(relative, evidence.PlatformSlug is not null && candidates.Length == 0 ? "HeaderPlatformConflict" : "AmbiguousPlatform");
                        continue;
                    }
                    if (scopePlatformId is not null && platform.Id != scopePlatformId)
                    { await Skip(relative, "OutsidePlatformScope"); continue; }
                    if (!mediaMatches.TryGetValue(platform.Id, out var match))
                    { await Skip(relative, "ConflictingRelocationPlatform"); continue; }
                    var verification = match.Content;
                    var availabilityIssue = invalid.GetValueOrDefault(path);
                    if (evidence.Issue is { } mediaIssue) await Report(relative, mediaIssue);
                    if (evidence.Container == ContainerIntegrity.Invalid || evidence.Issue == "NoSupportedArchivePayload")
                        availabilityIssue ??= evidence.Issue;
                    if (evidence.PlatformSlug is not null && evidence.PlatformSlug != platform.Slug
                        && (!sets.TryGetValue(path, out var fileSet) || fileSet.Role != FileRole.Track))
                        availabilityIssue ??= "HeaderPlatformConflict";
                    if (availabilityIssue is null && evidence.Container is ContainerIntegrity.Valid or ContainerIntegrity.Readable
                        && Path.GetExtension(path).ToLowerInvariant() is ".zip" or ".7z" && probes[platform.Id].Parts.Count == 0)
                    {
                        availabilityIssue = "NoPlatformArchivePayload";
                        await Report(relative, availabilityIssue);
                    }
                    if (hashes.Size == 0 && existing?.Role != FileRole.Support)
                    {
                        availabilityIssue ??= "EmptyRom";
                        await Report(relative, availabilityIssue);
                    }
                    var identical = movedByIdentity[(platform.Id, hashes.Size, hashes.Sha1)].Where(x => !relativePaths.Contains(x.RelativePath)).ToArray();
                    if (existing is null && identical.Length > 1)
                    { await Skip(relative, "AmbiguousRelocation"); continue; }
                    var outcome = existing is null ? "Added" : "Checked";
                    if (existing is null && availabilityIssue is null && identical.Length == 1)
                    {
                        existing = identical[0];
                        var previousPath = existing.RelativePath;
                        existing.RelativePath = relative;
                        moved.Remove(existing);
                        relocated++;
                        outcome = "Relocated";
                        await log.AddAsync(new(root.Id, previousPath, "Relocated", "FileMoved", relative, hashes.Sha1, existing.GameId), cancellationToken);
                        database.History.Add(new HistoryEntry { GameId = existing.GameId, GameTitle = existing.Game.Title, Event = HistoryEvent.ScanMatched, Message = "Relocated file matched by SHA1 and size." });
                    }
                    if (existing is null && availabilityIssue is null && rootId is null)
                    {
                        var absent = elsewhereLookup[(platform.Id, hashes.Size, hashes.Sha1)].Where(x => x.Game.RootFolderId != root.Id
                            && Directory.Exists(x.Game.RootFolder.Path)
                            && x.Game.Files.All(f => DefinitelyAbsent(x.Game.RootFolder.Path, f.RelativePath))).ToArray();
                        if (absent.Length > 0)
                        {
                            if (absent.Length != 1) { await Skip(relative, "AmbiguousRelocation"); continue; }
                            var candidate = absent[0];
                            var destinations = new Dictionary<long, string>();
                            foreach (var member in candidate.Game.Files)
                            {
                                var matches = new List<string>();
                                pathsBySize ??= await IndexSizesAsync();
                                foreach (var possible in pathsBySize[member.Size])
                                {
                                    try
                                    {
                                        if (!invalid.ContainsKey(possible) && (await Observe(possible)).Hashes.Sha1 == member.Sha1) matches.Add(possible);
                                    }
                                    catch (Exception exception) when (ScanInventory.IsPathFailure(exception))
                                    {
                                        partial = true;
                                        await Report(Relative(possible), ScanInventory.Code(exception));
                                    }
                                }
                                if (matches.Count != 1) break;
                                destinations[member.Id] = matches[0];
                            }
                            if (destinations.Count != candidate.Game.Files.Count || destinations.Values.Distinct(relativePaths.Comparer).Count() != destinations.Count)
                            { await Skip(relative, "AmbiguousOrIncompleteRelocation"); continue; }
                            log.Observe(new { candidate.Game.Id, candidate.Game.Version, candidate.Game.RootFolderId, RootVersion = candidate.Game.RootFolder.Version });
                            foreach (var member in candidate.Game.Files)
                            {
                                var previousPath = member.RelativePath;
                                member.RelativePath = Relative(destinations[member.Id]);
                                member.Missing = false;
                                byPath[member.RelativePath] = [member];
                                await log.AddAsync(new(candidate.Game.RootFolderId, previousPath, "Relocated", "FileSetMoved",
                                    member.RelativePath, member.Sha1, member.GameId), cancellationToken);
                            }
                            candidate.Game.RootFolder = root; candidate.Game.RootFolderId = root.Id;
                            if (!games.Contains(candidate.Game))
                            {
                                games.Add(candidate.Game);
                                gameIndex.Add(candidate.Game);
                            }
                            relocated += destinations.Count;
                            existing = candidate;
                            outcome = "Relocated";
                            database.History.Add(new HistoryEntry { GameId = candidate.GameId, GameTitle = candidate.Game.Title, Event = HistoryEvent.ScanMatched, Message = "Complete file set relocated to another root by SHA1 and size." });
                        }
                    }
                    if (existing is null)
                    {
                        var canonicalNames = verification.Matches.Select(x => x.CanonicalName).Distinct(StringComparer.Ordinal).ToArray();
                        if (canonicalNames.Length > 1) { await Skip(relative, "AmbiguousDatMatch"); continue; }
                        if (canonicalNames.Length == 1 && folder is null && !sets.ContainsKey(path))
                        {
                            var canonical = parser.Parse(canonicalNames[0]);
                            if (canonical.Warnings.Count == 0 && !string.IsNullOrWhiteSpace(canonical.Title))
                                parsed = parsed with
                                {
                                    Title = canonical.Title,
                                    DiscNumber = canonical.DiscNumber ?? parsed.DiscNumber,
                                    DiscCount = canonical.DiscCount ?? parsed.DiscCount,
                                    Regions = canonical.Regions.Count == 0 ? parsed.Regions : canonical.Regions,
                                    Revision = canonical.Revision ?? parsed.Revision
                                };
                        }
                        var candidatesByTitle = gameIndex.ByTitle(platform.Id, parsed.Title);
                        var matches = gameIndex.Match(platform.Id, parsed, candidatesByTitle);
                        if (matches.Length > 1 || parsed.Warnings.Count > 0)
                        { await Skip(relative, matches.Length > 1 ? "AmbiguousGameIdentity" : "InvalidReleaseName"); continue; }
                        if (matches.Length == 0 && candidatesByTitle.Count > 0)
                        { await Skip(relative, "ConflictingGameIdentity"); continue; }
                        var game = matches.SingleOrDefault();
                        if (game is null)
                        {
                            if (parsed.ContentKind != ContentKind.Base || string.IsNullOrWhiteSpace(parsed.Title)
                                || availabilityIssue == "EmptyRom" && !sets.ContainsKey(path))
                            { await Skip(relative, availabilityIssue ?? "NoMatchingBaseGame"); continue; }
                            var profile = profiles.FirstOrDefault(x => x.PlatformId == platform.Id);
                            if (profile is null)
                            {
                                var template = profiles[0];
                                profile = new Ludus.Domain.Profiles.QualityProfile
                                {
                                    Name = template.Name,
                                    Platform = platform,
                                    MinimumScore = template.MinimumScore,
                                    AllowUpgrades = template.AllowUpgrades,
                                    UpgradeUntilScore = template.UpgradeUntilScore,
                                    AllowedRegions = template.AllowedRegions.ToList(),
                                    ExcludedRegions = template.ExcludedRegions.ToList(),
                                    RejectBeta = template.RejectBeta,
                                    RejectDemo = template.RejectDemo,
                                    RejectPrototype = template.RejectPrototype,
                                    AllowUpdates = template.AllowUpdates,
                                    AllowDlc = template.AllowDlc,
                                    Formats = template.Formats.Select(x => new Ludus.Domain.Profiles.QualityProfileFormat
                                    { CustomFormatId = x.CustomFormatId, Score = x.Score }).ToList()
                                };
                                database.QualityProfiles.Add(profile);
                                profiles = [.. profiles, profile];
                            }
                            game = new Game
                            {
                                Title = parsed.Title,
                                SortTitle = parsed.Title,
                                Platform = platform,
                                RootFolder = root,
                                QualityProfile = profile,
                                Serials = parsed.Serials.ToList(),
                                BaseTitleId = parsed.SwitchIdentity?.BaseTitleId
                            };
                            database.Games.Add(game);
                            games.Add(game);
                            gameIndex.Add(game);
                        }
                        var role = folder is not null ? path == folder.Main ? FileRole.Rom : FileRole.Support
                            : sets.TryGetValue(path, out var info) ? info.Role : Path.GetExtension(path).Equals(".m3u", StringComparison.OrdinalIgnoreCase) ? FileRole.Playlist : FileRole.Rom;
                        existing = new GameFile
                        {
                            Game = game,
                            RelativePath = relative,
                            OriginalFileName = Path.GetFileName(path),
                            ReleaseName = parsed.OriginalTitle,
                            ContentKind = parsed.ContentKind,
                            Role = role,
                            FileGroupId = folder is not null ? folder.Group : sets.TryGetValue(path, out var group) ? group.Group : Guid.NewGuid(),
                            DiscNumber = parsed.DiscNumber,
                            DiscCount = parsed.DiscCount,
                            TitleId = parsed.SwitchIdentity?.TitleId,
                            Revision = parsed.Revision,
                            Regions = parsed.Regions.ToList(),
                            Languages = parsed.Languages.ToList(),
                            Score = scoring.Evaluate(parsed, new ReleaseEvaluationContext(game.QualityProfile, platform)).Score,
                            ImportedAtUtc = DateTime.UtcNow
                        };
                        game.Files.Add(existing);
                        database.GameFiles.Add(existing);
                        added++;
                    }
                    if (sets.TryGetValue(path, out var memberInfo)) existing.Role = memberInfo.Role;
                    existing.DiscCount = parsed.DiscCount ?? existing.DiscCount;
                    var changed = existing.Sha1 is not null && existing.Sha1 != hashes.Sha1;
                    if (changed)
                    {
                        existing.PreviousSha1 = existing.Sha1;
                        existing.ContentChangedAtUtc = DateTime.UtcNow;
                    }
                    existing.Size = hashes.Size; existing.Crc32 = hashes.Crc32; existing.Md5 = hashes.Md5; existing.Sha1 = hashes.Sha1;
                    existing.VerificationStatus = verification.Status;
                    existing.FileVerificationStatus = match.File.Status;
                    MediaInspector.Store(existing, observed);
                    existing.DatRomId = verification.Matches.Count == 1 ? verification.Matches[0].DatRomId : null;
                    existing.LastSeenAtUtc = existing.LastVerifiedAtUtc = DateTime.UtcNow; existing.Missing = false;
                    existing.AvailabilityIssue = availabilityIssue;
                    filesCount++;
                    await log.AddAsync(new(root.Id, relative, outcome, availabilityIssue ?? (changed ? "ContentChanged" : verification.ReasonCode),
                        $"Platform:{platform.Id}", hashes.Sha1, existing.GameId == 0 ? null : existing.GameId, verification.Status.ToString()), cancellationToken);
                    if (availabilityIssue is null && existing.Role == FileRole.Rom)
                    {
                        var identity = (platform.Id, evidence.ContentSha1 ?? hashes.Sha1);
                        if (knownContent.TryGetValue(identity, out var duplicate))
                            await log.AddAsync(new(root.Id, relative, "Duplicate", duplicate.RawSha1 == hashes.Sha1 ? "IdenticalFileContent" : "IdenticalDecodedContent", $"{duplicate.Root}/{duplicate.Path}",
                                hashes.Sha1, existing.GameId == 0 ? null : existing.GameId), cancellationToken);
                        else knownContent.Add(identity, (root.Id, relative, hashes.Sha1));
                    }
                    if (!preview && filesCount % 25 == 0)
                        await events.PublishAsync("scanUpdated", new { rootId = root.Id, status = "Scanning", files = filesCount }, cancellationToken);
                }
                observations.Clear();
            }
            if (!partial && paths.Length > 0)
                foreach (var file in moved)
                {
                    if (!file.Missing) await log.AddAsync(new(root.Id, file.RelativePath, "Missing", "AbsentFromInventory",
                        Sha1: file.Sha1, GameId: file.GameId), cancellationToken);
                    file.Missing = true;
                }
            else if (moved.Count > 0)
                await Report(".", partial ? "PartialInventoryMissingPreserved" : "EmptyInventoryMissingPreserved");
            var scopedGames = games.Where(x => scopePlatformId is null || x.Platform.Id == scopePlatformId).ToArray();
            foreach (var game in scopedGames)
            {
                var status = LibraryAvailability.Evaluate(game.Files);
                game.Status = status == GameStatus.Missing && downloading.Contains(game.Id)
                    ? GameStatus.Downloading : status;
            }
            var targets = new TargetPaths(root.Path);
            foreach (var game in scopedGames.Where(_ => !partial && (paths.Length > 0 || knownFiles.Length == 0)
                && (settings.CreateEmptyFolders || settings.DeleteEmptyFolders)))
            {
                var extension = game.Platform.AllowedExtensions.FirstOrDefault(x => x is not ".zip" and not ".7z") ?? ".rom";
                var rendered = ImportPlanner.Render(settings.NamingSchema, game, parser.Parse(game.Title + extension), extension.TrimStart('.'));
                var relative = Path.GetDirectoryName(rendered)?.Replace('\\', '/');
                if (string.IsNullOrWhiteSpace(relative)) continue;
                try
                {
                    var target = targets.Validate(relative);
                    if (settings.CreateEmptyFolders && game.Monitored)
                    {
                        if ((game.ManagedFolderRelativePath is null || string.Equals(game.ManagedFolderRelativePath, relative, SafePaths.Comparison))
                            && !Directory.Exists(target))
                        {
                            directories.Add((root, game, relative, true));
                            await log.AddAsync(new(root.Id, relative, "CreateDirectory", "ManagedFolderMissing"), cancellationToken);
                        }
                    }
                    if (settings.DeleteEmptyFolders && game.ManagedFolderRelativePath is { } managed
                        && (!game.Monitored || !settings.CreateEmptyFolders))
                    {
                        var managedPath = targets.Validate(managed);
                        if (Directory.Exists(managedPath) && !Directory.EnumerateFileSystemEntries(managedPath).Any())
                        {
                            directories.Add((root, game, managed, false));
                            await log.AddAsync(new(root.Id, managed, "DeleteDirectory", "EmptyManagedFolder"), cancellationToken);
                        }
                    }
                }
                catch (Exception exception) when (ScanInventory.IsPathFailure(exception))
                {
                    await Report(relative, ScanInventory.Code(exception));
                }
            }
            root.LastScanAtUtc = DateTime.UtcNow;
        }
        var rootIds = roots.Select(x => x.Id).ToArray();
        missing = database.ChangeTracker.Entries<GameFile>().Count(x => x.Entity.Missing && rootIds.Contains(x.Entity.Game.RootFolderId)
            && (scopePlatformId is null || x.Entity.Game.PlatformId == scopePlatformId));
        var report = log.Finish(filesCount, added, relocated, missing, skipped, expectedFingerprint);
        if (!preview)
        {
            using var lease = rootId is { } id ? await gate.ForRootAsync(id, cancellationToken)
                : await gate.ForAllRootsAsync(cancellationToken);
            snapshot.Verify(cancellationToken);
            await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
            if (await ScanSnapshot.DatabaseFingerprintAsync(database, rootId, cancellationToken) != databaseFingerprint)
                throw new ImportException("LibraryPlanChanged", false);
            var targets = roots.ToDictionary(root => root.Id, root => new TargetPaths(root.Path));
            foreach (var (root, game, relative, create) in directories)
            {
                try
                {
                    var path = targets[root.Id].Validate(relative);
                    if (create)
                    {
                        if (Directory.Exists(path)) continue;
                        MediaPermissions.CreateDirectory(path, settings);
                    }
                    else
                    {
                        if (!Directory.Exists(path) || Directory.EnumerateFileSystemEntries(path).Any()) continue;
                        Directory.Delete(path);
                    }
                    game.ManagedFolderRelativePath = create ? relative : null;
                }
                catch (Exception exception) when (ScanInventory.IsPathFailure(exception))
                {
                    var code = ScanInventory.Code(exception);
                    issues.Add(new(root.Id, relative, code));
                    await log.AddAsync(new(root.Id, relative, "Warning", code), cancellationToken);
                }
            }
            await database.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            report = log.Finish(filesCount, added, relocated, missing, skipped);
            await events.PublishAsync("scanUpdated", new { rootId, status = "Completed", files = filesCount, added, relocated, missing, skipped }, cancellationToken);
        }
        return new ScanResult(filesCount, added, relocated, missing, skipped, issues, report);
    }

    private static bool DefinitelyAbsent(string root, string relative)
    {
        try { File.GetAttributes(SafePaths.Within(root, relative)); return false; }
        catch (Exception exception) when (ScanInventory.IsPathFailure(exception))
        {
            return exception is FileNotFoundException or DirectoryNotFoundException;
        }
    }

    private sealed record DiscFolder(string Path, string Main, Guid Group);

    private sealed record ScanCandidate(string Path, string Relative, DiscFolder? Folder, ParsedRelease Parsed, Platform[] Candidates,
        FileObservation? Observation, string? SkipCode, IReadOnlyDictionary<long, MediaProbeSet> Probes);

    private sealed class GameIndex
    {
        private readonly Dictionary<(long Platform, string Key), List<Game>> titles = [];
        private readonly Dictionary<(long Platform, string Key), List<Game>> serials = [];
        private readonly Dictionary<(long Platform, string Key), List<Game>> titleIds = [];
        private readonly HashSet<long> assignedPlatforms = [];

        public GameIndex(IEnumerable<Game> games)
        {
            foreach (var game in games) Add(game);
        }

        public bool HasPlatform(long id) => assignedPlatforms.Contains(id);

        public IReadOnlyList<Game> ByTitle(long platform, string title) =>
            titles.TryGetValue((platform, ReleaseParser.NormalizeTitle(title)), out var matches) ? matches : [];

        public Game[] Match(long platform, ParsedRelease release, IReadOnlyList<Game> byTitle)
        {
            var matches = new HashSet<Game>();
            if (release.SwitchIdentity is { } identity && titleIds.TryGetValue((platform, identity.BaseTitleId.ToUpperInvariant()), out var ids))
                matches.UnionWith(ids);
            foreach (var serial in release.Serials)
                if (serials.TryGetValue((platform, serial.ToUpperInvariant()), out var aliases))
                    matches.UnionWith(aliases.Where(x => release.SwitchIdentity is null || x.BaseTitleId is null));
            matches.UnionWith(byTitle.Where(x => (release.SwitchIdentity is null || x.BaseTitleId is null)
                && (release.Serials.Count == 0 || x.Serials.Count == 0)));
            return matches.ToArray();
        }

        public void Add(Game game)
        {
            var platform = game.Platform.Id;
            assignedPlatforms.Add(platform);
            Index(titles, ReleaseParser.NormalizeTitle(game.Title));
            if (game.BaseTitleId is { } id) Index(titleIds, id.ToUpperInvariant());
            foreach (var serial in game.Serials) Index(serials, serial.ToUpperInvariant());

            void Index(Dictionary<(long, string), List<Game>> index, string value)
            {
                if (!index.TryGetValue((platform, value), out var list)) index.Add((platform, value), list = []);
                list.Add(game);
            }
        }
    }
}
