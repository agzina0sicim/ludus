using System.Text;
using System.Text.Json;
using Ludus.Application.Downloads;
using Ludus.Application.Profiles;
using Ludus.Application.Verification;
using Ludus.Domain.Activity;
using Ludus.Domain.Common;
using Ludus.Domain.Configuration;
using Ludus.Domain.Library;
using Ludus.Infrastructure.Configuration;
using Ludus.Infrastructure.Notifications;
using Ludus.Infrastructure.Operations;
using Ludus.Infrastructure.Persistence;
using Ludus.Infrastructure.Verification;
using Microsoft.EntityFrameworkCore;

namespace Ludus.Infrastructure.Imports;

public sealed record ImportFile(GameFile File, string StageRelative, bool Hardlinked = false);
public sealed record RecycledFile(long Id, string RelativePath, string RecycleRelative, string Sha1);
public sealed record ImportJournal(long DownloadId, long GameId, string Root, string Stage, string RecyclingRoot,
    IReadOnlyList<ImportFile> Files, IReadOnlyList<RecycledFile> OldFiles, bool Upgrade, bool ManagedRecycling = false);

public sealed class ImportService(IDbContextFactory<AppDbContext> databaseFactory, LudusPaths paths, RemotePathResolver resolver,
    ImportPlanner planner, ArchiveExtractor extractor, AtomicFiles files, IFileHasher hasher, IDatVerifier verifier, MediaInspector inspector,
    ImportGate gate, IRealtimePublisher events, ReleaseScoringEngine scorer, LibraryRuns runs, RecyclingRegistry recycling)
{
    public async Task RecoverPendingAsync(CancellationToken cancellationToken)
    {
        await using var database = await databaseFactory.CreateDbContextAsync(cancellationToken);
        var downloads = await database.Downloads.AsNoTracking().Where(x => x.Status == DownloadStatus.Completed || x.Status == DownloadStatus.Importing
            || x.Status == DownloadStatus.Imported && x.CleanupPending).Select(x => x.Id).ToArrayAsync(cancellationToken);
        foreach (var downloadId in downloads)
        {
            if (!HasPendingJournal(downloadId)) continue;
            try { await ImportAsync(downloadId, "", cancellationToken); }
            catch (Exception exception) when (exception is ImportException or IOException or UnauthorizedAccessException or JsonException)
            {
                await events.PublishAsync("healthWarning", new { resource = $"download:{downloadId}", code = "ImportRecoveryBlocked" }, cancellationToken);
            }
        }
    }

    public bool HasPendingJournal(long downloadId) => File.Exists(JournalPath(downloadId));

    private string JournalPath(long downloadId) =>
        SafePaths.Within(paths.ConfigDirectory, FormattableString.Invariant($"Imports/{downloadId}.json"));

    public async Task ImportAsync(long downloadId, string remoteContentPath, CancellationToken cancellationToken)
    {
        var report = await RunAsync(downloadId, remoteContentPath, false, null, null, cancellationToken);
        if (report is not null) await runs.RecordAppliedAsync(new(DownloadId: downloadId), report);
    }

    public async Task<LibraryOperationReport?> RunAsync(long downloadId, string remoteContentPath, bool preview,
        string? expectedFingerprint, Func<LibraryOperationItem, CancellationToken, Task>? progress, CancellationToken cancellationToken)
    {
        await using var database = await databaseFactory.CreateDbContextAsync(cancellationToken);
        var root = await database.Downloads.Where(x => x.Id == downloadId)
            .Select(x => (long?)x.Game.RootFolderId).SingleOrDefaultAsync(cancellationToken) ?? throw new KeyNotFoundException();
        using var lease = await gate.ForRootAsync(root, cancellationToken);
        return await ImportCoreAsync(downloadId, root, remoteContentPath, preview, expectedFingerprint, progress, cancellationToken);
    }

    private async Task<LibraryOperationReport?> ImportCoreAsync(long downloadId, long rootId, string remoteContentPath, bool preview,
        string? expectedFingerprint, Func<LibraryOperationItem, CancellationToken, Task>? progress, CancellationToken cancellationToken)
    {
        await using var database = await databaseFactory.CreateDbContextAsync(cancellationToken);
        var download = await database.Downloads.Include(x => x.DownloadClient).Include(x => x.Game).ThenInclude(x => x.Platform)
            .Include(x => x.Game).ThenInclude(x => x.RootFolder).Include(x => x.Game).ThenInclude(x => x.Files)
            .Include(x => x.Game).ThenInclude(x => x.QualityProfile).ThenInclude(x => x.Formats).ThenInclude(x => x.CustomFormat).ThenInclude(x => x.Rules).AsSplitQuery()
            .SingleOrDefaultAsync(x => x.Id == downloadId, cancellationToken) ?? throw new KeyNotFoundException();
        if (download.Game.RootFolderId != rootId) throw new ImportException("ImportConfigurationChanged", false);
        var journalPath = JournalPath(downloadId);
        var log = new LibraryOperationLog("Import", progress);
        log.Observe(new { downloadId, download.GameId, download.ReleaseFingerprint, remoteContentPath, download.Game.Version,
            Root = download.Game.RootFolder.Version, Platform = download.Game.Platform.Version, Profile = download.Game.QualityProfile.Version,
            Files = download.Game.Files.OrderBy(f => f.Id).Select(f => new { f.Id, f.Version, f.RelativePath, f.Sha1, f.Missing }) });
        LibraryOperationReport? report = null;
        ImportJournal journal;
        if (File.Exists(journalPath))
        {
            if (preview || expectedFingerprint is not null) throw new ImportException("ImportAlreadyInProgress", false);
            SafePaths.RejectLinks(journalPath);
            if (new FileInfo(journalPath).Length > 128 * 1024 * 1024) throw new ImportException("InvalidImportJournal", false);
            await using var stream = File.OpenRead(journalPath);
            journal = await JsonSerializer.DeserializeAsync<ImportJournal>(stream, cancellationToken: cancellationToken)
                ?? throw new ImportException("InvalidImportJournal", false);
            if (journal.DownloadId != downloadId || journal.GameId != download.GameId || journal.Root != download.Game.RootFolder.Path
                || !SafePaths.IsWithin(Path.Combine(journal.Root, ".ludus-staging"), journal.Stage)) throw new ImportException("ImportConfigurationChanged", false);
        }
        else
        {
            if (download.Status == DownloadStatus.Imported) return null;
            journal = await PrepareAsync(database, download, remoteContentPath, log, preview, cancellationToken);
            try
            {
                report = log.Finish(journal.Files.Count, journal.Files.Count, expectedFingerprint: expectedFingerprint);
                if (preview) return report;
                await AtomicFiles.WriteJsonAsync(journalPath, journal, cancellationToken);
            }
            finally
            {
                if (preview || !File.Exists(journalPath))
                    SafePaths.DeleteOwnedTree(StagingRoot(journal.Root, preview), journal.Stage);
            }
        }
        if (download.Status != DownloadStatus.Imported)
        {
            if (download.Status != DownloadStatus.Importing)
            {
                download.Status = DownloadStatus.Importing;
                download.ImportAttempts++;
                await database.SaveChangesAsync(cancellationToken);
            }
            var settings = await database.AppSettings.AsNoTracking().SingleAsync(cancellationToken);
            await events.PublishAsync("importStatus", new { downloadId, gameId = download.GameId, status = "Importing" }, cancellationToken);
            await ApplyFilesAsync(journal, settings, cancellationToken);
            if (journal.ManagedRecycling)
                await recycling.RegisterAsync(download, journal, cancellationToken);
            await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
            var oldIds = journal.OldFiles.Select(x => x.Id).ToArray();
            database.GameFiles.RemoveRange(download.Game.Files.Where(x => oldIds.Contains(x.Id)));
            await database.SaveChangesAsync(cancellationToken);
            database.GameFiles.AddRange(journal.Files.Select(x => x.File));
            download.Status = DownloadStatus.Imported;
            download.ImportedAtUtc = DateTime.UtcNow;
            download.FailureCode = null;
            download.CleanupPending = true;
            download.Game.Status = LibraryAvailability.Evaluate(download.Game.Files.Where(x => !oldIds.Contains(x.Id)).Concat(journal.Files.Select(x => x.File)));
            database.History.Add(new HistoryEntry
            {
                GameId = download.GameId, DownloadId = download.Id, GameTitle = download.Game.Title, ReleaseTitle = download.ReleaseTitle,
                Event = journal.Upgrade ? HistoryEvent.Upgraded : HistoryEvent.Imported, ContentKind = download.ContentKind,
                Score = download.Score, Message = journal.Upgrade ? "Upgraded; previous files moved to recycling bin." : "Imported completed download."
            });
            await WebhookService.EnqueueAsync(database, journal.Upgrade ? NotificationEvent.Upgraded : NotificationEvent.Imported,
                download.Game.Title, download.ReleaseTitle, cancellationToken);
            await database.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            await events.PublishAsync("importStatus", new { downloadId, gameId = download.GameId, status = "Imported" }, cancellationToken);
        }
        SafePaths.DeleteOwnedTree(Path.Combine(journal.Root, ".ludus-staging"), journal.Stage);
        File.Delete(journalPath);
        return report;
    }

    private string StagingRoot(string root, bool preview) => preview
        ? Path.Combine(paths.ConfigDirectory, "ImportPreviews") : Path.Combine(root, ".ludus-staging");

    private async Task<ImportJournal> PrepareAsync(AppDbContext database, TrackedDownload download, string remotePath,
        LibraryOperationLog log, bool preview, CancellationToken cancellationToken)
    {
        var settings = await database.AppSettings.SingleAsync(cancellationToken);
        log.Observe(new { Settings = settings.Version, Formats = download.Game.QualityProfile.Formats.OrderBy(f => f.CustomFormatId)
            .Select(f => new { f.CustomFormatId, f.Score, f.CustomFormat.Version }) });
        log.Observe(await database.DatFiles.Where(x => x.PlatformId == download.Game.PlatformId).OrderBy(x => x.Id)
            .Select(x => new { x.Id, x.Sha256, x.Enabled }).ToArrayAsync(cancellationToken));
        var game = download.Game;
        if (!Directory.Exists(game.RootFolder.Path)) throw new ImportException("RootFolderMissing", false);
        SafePaths.RejectLinks(game.RootFolder.Path);
        if (!Path.IsPathFullyQualified(settings.RecyclingBinPath)) throw new ImportException("InvalidRecyclingPath", false);
        var mappings = await database.RemotePathMappings.AsNoTracking().ToListAsync(cancellationToken);
        var resolved = resolver.Resolve(new Uri(download.DownloadClient.BaseUrl).Host, remotePath, mappings);
        if (!File.Exists(resolved.Path) && !Directory.Exists(resolved.Path)) throw new ImportException("ContentPathUnavailable", false);
        if (SafePaths.Overlaps(game.RootFolder.Path, resolved.Path))
            throw new ImportException("OverlappingDownloadAndLibrary", false);
        if (SafePaths.Overlaps(game.RootFolder.Path, settings.RecyclingBinPath))
            throw new ImportException("RecyclingOverlapsLibrary", false);
        var stagingRoot = StagingRoot(game.RootFolder.Path, preview);
        var stage = SafePaths.Within(stagingRoot, Guid.NewGuid().ToString("N"));
        if (!preview) MediaPermissions.CreateDirectory(stage, settings);
        string? activeSource = null;
        try
        {
            var content = resolved.Path;
            if (game.Platform.ExtractArchives)
            {
                var sourceFiles = File.Exists(content) ? new[] { content } : SafePaths.EnumerateFiles(content, settings.MaximumArchiveEntries);
                var archives = sourceFiles.Where(x => Path.GetExtension(x).ToLowerInvariant() is ".zip" or ".7z").ToArray();
                if (archives.Length > 0)
                {
                    var extracted = SafePaths.Within(stage, "extracted");
                    foreach (var archive in archives)
                    {
                        activeSource = Path.GetFileName(archive);
                        await extractor.ExtractAsync(archive, extracted, settings, cancellationToken, privateScratch: preview);
                    }
                    foreach (var source in sourceFiles.Except(archives))
                        await files.StageAsync(source, SafePaths.Within(extracted, Path.GetRelativePath(content, source)), !preview && settings.PreferHardlinks, cancellationToken,
                            settings.SkipFreeSpaceCheck, settings.MinimumFreeSpaceBytes);
                    content = extracted;
                }
            }
            var sources = await planner.PlanAsync(download, content, settings, cancellationToken);
            var sourceRoot = Directory.Exists(content) ? content : Path.GetDirectoryName(content)!;
            var prepared = new List<ImportFile>();
            foreach (var source in sources)
            {
                activeSource = Path.GetRelativePath(sourceRoot, source.Source).Replace('\\', '/');
                var stagedRelative = "files/" + prepared.Count.ToString(System.Globalization.CultureInfo.InvariantCulture)
                    + Path.GetExtension(source.Source).ToLowerInvariant();
                var staged = SafePaths.Within(stage, stagedRelative);
                if (new FileInfo(source.Source).Length == 0 && source.Role is FileRole.Rom or FileRole.Descriptor or FileRole.Track)
                    throw new ImportException("EmptyRom", true);
                var hardlinked = !preview && await files.StageAsync(source.Source, staged, settings.PreferHardlinks, cancellationToken,
                    settings.SkipFreeSpaceCheck, settings.MinimumFreeSpaceBytes);
                var observed = await inspector.InspectAsync(preview ? source.Source : staged, null, settings, true, cancellationToken);
                var hashes = observed.Hashes;
                if (hashes.Size == 0 && source.Role is FileRole.Rom or FileRole.Descriptor or FileRole.Track)
                    throw new ImportException("EmptyRom", true);
                if (observed.Evidence.Container == ContainerIntegrity.Invalid || observed.Evidence.Issue == "NoSupportedArchivePayload")
                    throw new ImportException(observed.Evidence.Issue ?? "InvalidMedia", true);
                if (source.Role == FileRole.Rom && observed.Evidence.PlatformSlug is { } detected && detected != game.Platform.Slug)
                    throw new ImportException("HeaderPlatformConflict", true);
                var probes = MediaProbeSet.For(source.Source, game.Platform, observed, source.Role == FileRole.Track);
                if (source.Role == FileRole.Rom && Path.GetExtension(source.Source).ToLowerInvariant() is ".zip" or ".7z"
                    && probes.Parts.Count == 0) throw new ImportException("NoPlatformArchivePayload", true);
                var match = probes.Evaluate(await verifier.VerifyBatchAsync(probes.Probes, cancellationToken));
                var verification = match.Content;
                if (verification.Status == VerificationStatus.Modified && source.Role is FileRole.Rom or FileRole.Track)
                    throw new ImportException(verification.ReasonCode, true);
                var relative = source.RelativeTarget;
                if (settings.UseCanonicalDatNames && settings.RenameFiles && sources.Count == 1 && verification.Matches.Select(x => x.CanonicalName).Distinct().Count() == 1)
                    relative = (Path.GetDirectoryName(relative)?.Replace('\\', '/') is { Length: > 0 } folder ? folder + "/" : "")
                        + SafePaths.Component(verification.Matches[0].CanonicalName) + Path.GetExtension(source.Source).ToLowerInvariant();
                var parsed = source.Parsed;
                var score = download.Score;
                if (source.Role is FileRole.Rom or FileRole.Descriptor)
                {
                    var decision = scorer.Evaluate(parsed, new ReleaseEvaluationContext(game.QualityProfile, game.Platform));
                    if (!decision.Accepted) throw new ImportException("ImportedReleaseRejected", true);
                    score = decision.Score;
                }
                var gameFile = new GameFile
                {
                    GameId = game.Id, RelativePath = relative, OriginalFileName = Path.GetFileName(source.Source), ReleaseName = download.ReleaseTitle,
                    FileGroupId = source.GroupId, ContentKind = parsed.ContentKind, Role = source.Role, DiscNumber = parsed.DiscNumber, DiscCount = parsed.DiscCount,
                    Score = score, Size = hashes.Size, Crc32 = hashes.Crc32, Md5 = hashes.Md5, Sha1 = hashes.Sha1,
                    TitleId = parsed.SwitchIdentity?.TitleId, Revision = parsed.Revision, Regions = parsed.Regions.ToList(), Languages = parsed.Languages.ToList(),
                    VerificationStatus = verification.Status, DatRomId = verification.Matches.Count == 1 ? verification.Matches[0].DatRomId : null,
                    FileVerificationStatus = match.File.Status,
                    ImportedAtUtc = DateTime.UtcNow, LastVerifiedAtUtc = DateTime.UtcNow, LastSeenAtUtc = DateTime.UtcNow
                };
                MediaInspector.Store(gameFile, observed);
                prepared.Add(new ImportFile(gameFile, stagedRelative, hardlinked));
                await log.AddAsync(new(game.RootFolderId, activeSource, "Import",
                    verification.ReasonCode, relative, hashes.Sha1, game.Id, verification.Status.ToString()), cancellationToken);
            }
            activeSource = null;
            var old = ValidateReplacement(game, prepared, sources);
            var beforePlaylist = prepared.Count;
            await AddPlaylistAsync(game, stage, prepared, old, preview, cancellationToken);
            if (prepared.Count > beforePlaylist)
            {
                var playlist = prepared[^1].File;
                await log.AddAsync(new(game.RootFolderId, playlist.RelativePath, "CreatePlaylist", "MultiDiscRelease",
                    Sha1: playlist.Sha1, GameId: game.Id), cancellationToken);
            }
            var recycle = new List<RecycledFile>();
            foreach (var existing in old.DistinctBy(x => x.Id))
            {
                var absolute = SafePaths.Within(game.RootFolder.Path, existing.RelativePath);
                var sha1 = File.Exists(absolute) ? (await HashAsync(absolute, cancellationToken)).Sha1 : "";
                recycle.Add(new RecycledFile(existing.Id, existing.RelativePath, $"{download.Id}/{existing.Id}-{SafePaths.Component(Path.GetFileName(existing.RelativePath))}", sha1));
                await log.AddAsync(new(game.RootFolderId, existing.RelativePath, sha1.Length == 0 ? "Untrack" : "Recycle", "ReplacedByImport",
                    recycle[^1].RecycleRelative, sha1, game.Id), cancellationToken);
            }
            var recyclingRoot = RecyclingRegistry.ManagedRoot(settings.RecyclingBinPath);
            if (recycle.Any(file => file.Sha1.Length != 0)
                && Path.Exists(SafePaths.Within(recyclingRoot, FormattableString.Invariant($"{download.Id}"))))
                throw new ImportException("UnmanagedRecyclingDestination", false);
            if (prepared.Select(x => TargetPaths.Key(x.File.RelativePath)).Distinct(StringComparer.OrdinalIgnoreCase).Count() != prepared.Count)
                throw new ImportException("NamingCollision", false);
            var targets = new TargetPaths(game.RootFolder.Path);
            foreach (var item in prepared)
            {
                activeSource = item.File.RelativePath;
                var destination = targets.Validate(item.File.RelativePath);
                if (Directory.Exists(destination)) throw new ImportException("UnmanagedDestinationExists", false);
                if (File.Exists(destination) && !old.Any(x => string.Equals(x.RelativePath, item.File.RelativePath, SafePaths.Comparison)))
                    throw new ImportException("UnmanagedDestinationExists", false);
                if (await database.GameFiles.AnyAsync(x => x.GameId != game.Id && x.Game.RootFolderId == game.RootFolderId && x.RelativePath == item.File.RelativePath, cancellationToken))
                    throw new ImportException("OtherGameOwnsDestination", false);
            }
            return new ImportJournal(download.Id, game.Id, game.RootFolder.Path, stage, recyclingRoot, prepared, recycle,
                old.Any(x => x.Role is FileRole.Rom or FileRole.Descriptor), ManagedRecycling: true);
        }
        catch (Exception exception)
        {
            SafePaths.DeleteOwnedTree(stagingRoot, stage);
            if (exception is ImportException failure)
                await log.AddAsync(new(game.RootFolderId, activeSource ?? ".", "Rejected", failure.Code, GameId: game.Id), cancellationToken);
            throw;
        }
    }

    private static bool Replaces(GameFile incoming, GameFile existing) => incoming.ContentKind == existing.ContentKind
        && (incoming.ContentKind == ContentKind.Base || string.Equals(incoming.TitleId, existing.TitleId, StringComparison.OrdinalIgnoreCase))
        && (incoming.DiscNumber is null || existing.DiscNumber == incoming.DiscNumber);

    private static List<GameFile> ValidateReplacement(Game game, IReadOnlyList<ImportFile> prepared, IReadOnlyList<PlannedSource> sources)
    {
        var incoming = prepared.Select(x => x.File).ToArray();
        var previousDiscs = game.Files.Where(x => x.ContentKind == ContentKind.Base && x.Role is FileRole.Rom or FileRole.Descriptor).ToArray();
        var incomingDiscs = incoming.Where(x => x.ContentKind == ContentKind.Base && x.Role is FileRole.Rom or FileRole.Descriptor).ToArray();
        var multiDisc = previousDiscs.Select(x => x.DiscNumber).OfType<int>().Distinct().Count() > 1
            || previousDiscs.Any(x => x.DiscCount > 1)
            || game.Files.Any(x => x.Role == FileRole.Playlist);
        if (multiDisc && incomingDiscs.Any(x => x.DiscNumber is null))
            throw new ImportException("AmbiguousDiscReplacement", false);

        var old = game.Files.Where(existing => existing.Role != FileRole.Playlist && incoming.Any(file => Replaces(file, existing))).ToList();
        var declaredCounts = sources.Where(x => x.Parsed.ContentKind == ContentKind.Base && x.Role is FileRole.Rom or FileRole.Descriptor)
            .Select(x => x.Parsed.DiscCount).OfType<int>().Distinct().ToArray();
        if (declaredCounts.Length > 0)
        {
            var discs = previousDiscs.Where(x => !x.Missing && x.AvailabilityIssue is null && !old.Contains(x)).Concat(incomingDiscs)
                .Select(x => x.DiscNumber).OfType<int>().ToHashSet();
            if (declaredCounts.Length != 1 || !Enumerable.Range(1, declaredCounts[0]).All(discs.Contains))
                throw new ImportException("IncompleteDiscRelease", true);
        }

        foreach (var existing in old.Where(x => !x.Missing && x.AvailabilityIssue is null && x.Role is FileRole.Rom or FileRole.Descriptor))
        {
            var replacements = incoming.Where(x => x.Role is FileRole.Rom or FileRole.Descriptor && Replaces(x, existing)).ToArray();
            if (replacements.Length == 0) throw new ImportException("IncompleteReplacement", true);
            if (!game.QualityProfile.AllowUpgrades || existing.Score >= game.QualityProfile.UpgradeUntilScore
                || replacements.Any(x => x.Score <= existing.Score))
                throw new ImportException("ReplacementNotAnUpgrade", false);
        }
        foreach (var existing in old.Where(x => !x.Missing && x.AvailabilityIssue is null
            && x.Role is FileRole.Rom or FileRole.Track && x.VerificationStatus == VerificationStatus.VerifiedGoodDump))
        {
            if (!incoming.Any(x => x.Role == existing.Role && Replaces(x, existing)
                && x.VerificationStatus == VerificationStatus.VerifiedGoodDump))
                throw new ImportException("UnverifiedReplacement", false);
        }
        return old;
    }

    private async Task AddPlaylistAsync(Game game, string stage, List<ImportFile> prepared, List<GameFile> old, bool preview,
        CancellationToken cancellationToken)
    {
        var candidates = game.Files.Where(x => !x.Missing && !old.Contains(x)).Concat(prepared.Select(x => x.File))
            .Where(x => x.ContentKind == ContentKind.Base && x.DiscNumber is not null && x.Role is FileRole.Rom or FileRole.Descriptor)
            .GroupBy(x => x.DiscNumber).OrderBy(x => x.Key).Select(x => x.OrderByDescending(f => f.Role == FileRole.Descriptor).First()).ToArray();
        if (candidates.Length < 2) return;
        var parent = Path.GetDirectoryName(candidates[0].RelativePath)?.Replace('\\', '/') ?? "";
        var relative = (parent.Length > 0 ? parent + "/" : "") + SafePaths.Component(game.Title) + ".m3u";
        var playlistPath = SafePaths.Within(game.RootFolder.Path, relative);
        var lines = candidates.Select(x => Path.GetRelativePath(Path.GetDirectoryName(playlistPath)!, SafePaths.Within(game.RootFolder.Path, x.RelativePath)).Replace('\\', '/'));
        var stageRelative = "files/playlist";
        var bytes = Encoding.UTF8.GetBytes(string.Join('\n', lines) + "\n");
        if (!preview) await File.WriteAllBytesAsync(SafePaths.Within(stage, stageRelative), bytes, cancellationToken);
        using var content = new MemoryStream(bytes, false);
        var hashes = await hasher.ComputeAsync(content, cancellationToken);
        prepared.Add(new ImportFile(new GameFile
        {
            GameId = game.Id, RelativePath = relative, OriginalFileName = Path.GetFileName(relative), ReleaseName = game.Title,
            FileGroupId = Guid.NewGuid(), Role = FileRole.Playlist, Size = hashes.Size, Crc32 = hashes.Crc32, Md5 = hashes.Md5, Sha1 = hashes.Sha1,
            ImportedAtUtc = DateTime.UtcNow, LastSeenAtUtc = DateTime.UtcNow
        }, stageRelative));
        old.AddRange(game.Files.Where(x => x.Role == FileRole.Playlist && x.RelativePath == relative));
    }

    private async Task ApplyFilesAsync(ImportJournal journal, AppSettings settings, CancellationToken cancellationToken)
    {
        var targets = new TargetPaths(journal.Root);
        foreach (var item in journal.Files)
        {
            var staged = SafePaths.Within(journal.Stage, item.StageRelative);
            if (!File.Exists(staged)) continue;
            var target = targets.Validate(item.File.RelativePath);
            if (Directory.Exists(target) || File.Exists(target) && !journal.OldFiles.Any(old =>
                old.Sha1.Length != 0 && string.Equals(old.RelativePath, item.File.RelativePath, SafePaths.Comparison)))
                throw new ImportException("DestinationChanged", false);
            if ((await HashAsync(staged, cancellationToken)).Sha1 != item.File.Sha1)
                throw new ImportException("StagedFileChanged", false);
        }
        foreach (var old in journal.OldFiles)
        {
            var source = SafePaths.Within(journal.Root, old.RelativePath);
            var recycled = SafePaths.Within(journal.RecyclingRoot, old.RecycleRelative);
            if (old.Sha1.Length == 0) continue;
            if (!File.Exists(recycled))
            {
                if (!File.Exists(source) || (await HashAsync(source, cancellationToken)).Sha1 != old.Sha1) throw new ImportException("ExistingFileChanged", false);
                await files.CopyAsync(source, recycled, cancellationToken);
            }
            if ((await HashAsync(recycled, cancellationToken)).Sha1 != old.Sha1) throw new ImportException("RecyclingVerificationFailed", false);
            var replacement = journal.Files.FirstOrDefault(x => string.Equals(x.File.RelativePath, old.RelativePath, SafePaths.Comparison));
            if (replacement is not null && !File.Exists(SafePaths.Within(journal.Stage, replacement.StageRelative))) continue;
            if (File.Exists(source) && (await HashAsync(source, cancellationToken)).Sha1 == old.Sha1) File.Delete(source);
        }
        foreach (var item in journal.Files)
        {
            var staged = SafePaths.Within(journal.Stage, item.StageRelative);
            var target = SafePaths.Within(journal.Root, item.File.RelativePath);
            if (File.Exists(staged))
            {
                if (File.Exists(target)) throw new ImportException("DestinationChanged", false);
                if ((await HashAsync(staged, cancellationToken)).Sha1 != item.File.Sha1) throw new ImportException("StagedFileChanged", false);
                var directory = Path.GetDirectoryName(target)!;
                var createDirectory = !Directory.Exists(directory);
                if (createDirectory) MediaPermissions.CreateDirectory(directory, settings);
                File.Move(staged, target, false);
                MediaPermissions.ApplyFile(target, settings, item.Hardlinked);
            }
            if (!File.Exists(target) || (await HashAsync(target, cancellationToken)).Sha1 != item.File.Sha1) throw new ImportException("PublishedFileChanged", false);
        }
    }

    private async Task<FileHashes> HashAsync(string path, CancellationToken cancellationToken)
    {
        await using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 131072, FileOptions.Asynchronous | FileOptions.SequentialScan);
        return await hasher.ComputeAsync(input, cancellationToken);
    }
}
