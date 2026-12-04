using System.Text.Json;
using Ludus.Application.Verification;
using Ludus.Domain.Common;
using Ludus.Domain.Library;
using Ludus.Infrastructure.Persistence;
using Ludus.Infrastructure.Verification;
using Microsoft.EntityFrameworkCore;

namespace Ludus.Infrastructure.Library;

public sealed record AuditPage<T>(int Total, IReadOnlyList<T> Items);
public sealed record InventoryFile(long GameId, string GameTitle, long RootFolderId, string Path, string? Issue);
public sealed record DuplicateGroup(long PlatformId, string Sha1, int Files, InventoryFile Example);
public sealed record DatCoverage(string Catalog, string Release, int Matched, IReadOnlyList<string> Missing);
public sealed record DiscAudit(Guid GroupId, int? DiscNumber, GameStatus Availability, int Files, int VerifiedFiles,
    IReadOnlyList<InventoryFile> Problems);
public sealed record GameAuditReport(GameStatus Availability, int ExpectedDiscs, IReadOnlyList<int> MissingDiscs,
    IReadOnlyList<DiscAudit> Sets, IReadOnlyList<DatCoverage> Catalogs);

public sealed class LibraryAudit(AppDbContext database, IDatVerifier verifier)
{
    public async Task<AuditPage<DuplicateGroup>> DuplicatesAsync(int offset, int limit, CancellationToken cancellationToken)
    {
        var candidates = DuplicateFiles();
        var groups = candidates.GroupBy(x => new { x.Game.PlatformId, Sha1 = x.ContentSha1 ?? x.Sha1! })
            .Select(x => new { x.Key.PlatformId, x.Key.Sha1, Files = x.Count(), First = x.Min(f => f.Id) })
            .Where(x => x.Files > 1);
        var total = await groups.CountAsync(cancellationToken);
        var page = await groups.OrderByDescending(x => x.Files).ThenBy(x => x.PlatformId).ThenBy(x => x.Sha1)
            .Skip(offset).Take(limit).ToArrayAsync(cancellationToken);
        var examples = page.Select(x => x.First).ToArray();
        var rows = await database.GameFiles.AsNoTracking().Where(x => examples.Contains(x.Id))
            .Select(x => new { x.Id, Item = new InventoryFile(x.GameId, x.Game.Title, x.Game.RootFolderId, x.RelativePath, x.AvailabilityIssue) })
            .ToDictionaryAsync(x => x.Id, x => x.Item, cancellationToken);
        return new(total, page.Where(x => rows.ContainsKey(x.First))
            .Select(x => new DuplicateGroup(x.PlatformId, x.Sha1, x.Files, rows[x.First])).ToArray());
    }

    public Task<AuditPage<InventoryFile>> DuplicateMembersAsync(long platform, string sha1, int offset, int limit, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sha1);
        if (sha1.Length != 40 || !sha1.All(Uri.IsHexDigit)) throw new ArgumentException("Expected a SHA1 digest.", nameof(sha1));
        var hash = sha1.ToLowerInvariant();
        return PageAsync(DuplicateFiles().Where(x => x.Game.PlatformId == platform && (x.ContentSha1 ?? x.Sha1) == hash),
            offset, limit, cancellationToken);
    }

    public Task<AuditPage<InventoryFile>> ConflictsAsync(int offset, int limit, CancellationToken cancellationToken) =>
        PageAsync(database.GameFiles.AsNoTracking().Where(x => !x.Missing && (x.AvailabilityIssue != null
            || x.VerificationStatus == VerificationStatus.Modified || x.ContentChangedAtUtc != null)), offset, limit, cancellationToken);

    public async Task<GameAuditReport> GameAsync(long gameId, CancellationToken cancellationToken)
    {
        var game = await database.Games.AsNoTracking().Include(x => x.Platform).Include(x => x.Files).AsSplitQuery()
            .SingleOrDefaultAsync(x => x.Id == gameId, cancellationToken) ?? throw new KeyNotFoundException();
        var files = game.Files.OrderBy(x => x.RelativePath, StringComparer.Ordinal).ToArray();
        var sets = files.Where(x => x.ContentKind == ContentKind.Base && x.Role != FileRole.Playlist)
            .GroupBy(x => (x.DiscNumber, GroupId: x.DiscNumber is int ? Guid.Empty : x.FileGroupId))
            .Select(x =>
            {
                var required = x.ToArray();
                return new DiscAudit(required[0].FileGroupId, x.Key.DiscNumber, LibraryAvailability.Evaluate(required, checkDiscCount: false),
                    required.Length, required.Count(f => !f.Missing && f.VerificationStatus == VerificationStatus.VerifiedGoodDump),
                    required.Where(f => f.Missing || f.AvailabilityIssue is not null).Select(f => new InventoryFile(gameId, game.Title,
                        game.RootFolderId, f.RelativePath, f.Missing ? "Missing" : f.AvailabilityIssue)).ToArray());
            }).OrderBy(x => x.DiscNumber).ThenBy(x => x.GroupId).ToArray();
        var expected = files.Where(x => x.ContentKind == ContentKind.Base).Select(x => x.DiscCount ?? 0).DefaultIfEmpty().Max();
        var present = sets.Where(x => x.Availability == GameStatus.Available).Select(x => x.DiscNumber).OfType<int>().ToHashSet();
        var missing = Enumerable.Range(1, expected).Where(x => !present.Contains(x)).ToArray();
        var payloads = new List<MediaProbeSet>();
        var legacyMatches = new HashSet<long>();
        foreach (var file in files.Where(x => !x.Missing && x.ContentKind == ContentKind.Base && x.AvailabilityIssue is null))
        {
            if (file.MediaEvidence is null || file.Crc32 is null || file.Md5 is null || file.Sha1 is null)
            {
                if (file.DatRomId is long legacyId && file.VerificationStatus == VerificationStatus.VerifiedGoodDump)
                    legacyMatches.Add(legacyId);
                continue;
            }
            if (JsonSerializer.Deserialize<MediaEvidence>(file.MediaEvidence) is { } evidence)
                payloads.Add(MediaProbeSet.For(file.RelativePath, game.Platform, new(new(file.Size, file.Crc32, file.Md5, file.Sha1),
                    file.ObservedWriteTimeUtc ?? default, file.ObservedCreationTimeUtc ?? default, evidence, file.MediaCachePolicy ?? ""),
                    file.Role == FileRole.Track, expectedName: false));
        }
        var verified = await verifier.VerifyBatchAsync(payloads.SelectMany(x => x.Probes), cancellationToken);
        var matched = payloads.SelectMany(x => x.Evaluate(verified).Content.Matches).Select(x => x.DatRomId).Concat(legacyMatches).ToHashSet();
        var matchedIds = matched.ToArray();
        var catalogIds = await database.DatRoms.Where(x => matchedIds.Contains(x.Id) && x.DatGame.DatFile.Enabled)
            .Select(x => x.DatGameId).Distinct().ToArrayAsync(cancellationToken);
        var records = await database.DatRoms.AsNoTracking().Where(x => catalogIds.Contains(x.DatGameId) && x.Status != "nodump")
            .OrderBy(x => x.DatGameId).ThenBy(x => x.Name).Select(x => new
            {
                x.DatGameId,
                x.Id,
                x.Kind,
                x.Name,
                Catalog = x.DatGame.DatFile.Name,
                Release = x.DatGame.Name
            }).ToArrayAsync(cancellationToken);
        var coverage = records.GroupBy(x => new { x.DatGameId, x.Catalog, x.Release })
            .Select(x => new DatCoverage(x.Key.Catalog, x.Key.Release, x.Count(f => matched.Contains(f.Id)),
                x.Where(f => !matched.Contains(f.Id)).Select(f => f.Kind == DatEntryKind.Disk ? f.Name + " (disk)" : f.Name).ToArray())).ToArray();
        return new(LibraryAvailability.Evaluate(files), expected, missing, sets, coverage);
    }

    private IQueryable<GameFile> DuplicateFiles() => database.GameFiles.AsNoTracking()
        .Where(x => !x.Missing && x.AvailabilityIssue == null && x.Role == FileRole.Rom && (x.ContentSha1 != null || x.Sha1 != null));

    private static async Task<AuditPage<InventoryFile>> PageAsync(IQueryable<GameFile> files, int offset, int limit, CancellationToken cancellationToken)
    {
        var total = await files.CountAsync(cancellationToken);
        var items = await files.OrderBy(x => x.Game.Title).ThenBy(x => x.Id).Skip(offset).Take(limit)
            .Select(x => new InventoryFile(x.GameId, x.Game.Title, x.Game.RootFolderId, x.RelativePath,
                x.AvailabilityIssue ?? (x.VerificationStatus == VerificationStatus.Modified ? "DatChecksumMismatch" :
                    x.ContentChangedAtUtc != null ? "ContentChanged" : null))).ToArrayAsync(cancellationToken);
        return new(total, items);
    }
}
