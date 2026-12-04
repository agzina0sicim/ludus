using Ludus.Application.Verification;
using Ludus.Domain.Common;
using Ludus.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Ludus.Infrastructure.Verification;

public sealed class DatVerifier(IDbContextFactory<AppDbContext> databaseFactory) : IDatVerifier
{
    public async Task<VerificationResult> VerifyAsync(long platformId, FileHashes hashes, string? expectedCanonicalName = null,
        CancellationToken cancellationToken = default)
    {
        if (!ValidHash(hashes.Crc32, 8) || !ValidHash(hashes.Md5, 32) || !ValidHash(hashes.Sha1, 40))
            throw new ArgumentException("Invalid calculated file hashes.", nameof(hashes));
        var probe = new DatProbe(platformId, DatEntryKind.Rom, DatDigest.From(hashes), expectedCanonicalName);
        return (await VerifyBatchAsync([probe], cancellationToken))[probe];
    }

    public async Task<IReadOnlyDictionary<DatProbe, VerificationResult>> VerifyBatchAsync(IEnumerable<DatProbe> probes,
        CancellationToken cancellationToken = default)
    {
        var results = new Dictionary<DatProbe, VerificationResult>();
        await using var database = await databaseFactory.CreateDbContextAsync(cancellationToken);
        foreach (var batch in probes.Distinct().Chunk(128))
        {
            foreach (var probe in batch) Validate(probe.Digest);
            var ids = batch.Select(x => x.PlatformId).Distinct().ToArray();
            var sha1 = batch.Select(x => x.Digest.Sha1?.ToLowerInvariant()).OfType<string>().Distinct().ToArray();
            var md5 = batch.Select(x => x.Digest.Md5?.ToLowerInvariant()).OfType<string>().Distinct().ToArray();
            var crc32 = batch.Select(x => x.Digest.Crc32?.ToLowerInvariant()).OfType<string>().Distinct().ToArray();
            var names = batch.Select(x => x.ExpectedCanonicalName).OfType<string>().Distinct().ToArray();
            var catalog = database.DatRoms.AsNoTracking().Where(x => x.DatGame.DatFile.Enabled && ids.Contains(x.DatGame.DatFile.PlatformId));
            var candidates = await catalog.Where(x => x.Sha1 != null && sha1.Contains(x.Sha1)
                    || x.Md5 != null && md5.Contains(x.Md5) || x.Crc32 != null && crc32.Contains(x.Crc32))
                .Select(x => new Candidate(x.Id, x.DatGameId, x.DatGame.DatFile.PlatformId, x.Kind, x.DatGame.Name,
                    x.Name, new DatDigest(x.Size, x.Crc32, x.Md5, x.Sha1), x.Status)).ToArrayAsync(cancellationToken);
            var knownNames = names.Length == 0 ? [] : await catalog.Where(x => names.Contains(x.DatGame.Name))
                .Select(x => new { x.DatGame.DatFile.PlatformId, x.Kind, x.DatGame.Name }).Distinct().ToArrayAsync(cancellationToken);
            var bySha1 = candidates.ToLookup(x => (x.PlatformId, x.Kind, x.Digest.Sha1?.ToLowerInvariant()));
            var byMd5 = candidates.ToLookup(x => (x.PlatformId, x.Kind, x.Digest.Md5?.ToLowerInvariant()));
            var byCrc = candidates.ToLookup(x => (x.PlatformId, x.Kind, x.Digest.Crc32?.ToLowerInvariant()));
            foreach (var probe in batch)
            {
                var (platformId, kind, digest, expectedName) = probe;
                var matching = new List<Candidate>();
                if (digest.Sha1 is { } s) matching.AddRange(bySha1[(platformId, kind, s.ToLowerInvariant())]);
                if (digest.Md5 is { } m) matching.AddRange(byMd5[(platformId, kind, m.ToLowerInvariant())]);
                if (digest.Crc32 is { } c) matching.AddRange(byCrc[(platformId, kind, c.ToLowerInvariant())]);
                var knownName = expectedName is not null && knownNames.Any(x => x.PlatformId == platformId && x.Kind == kind && x.Name == expectedName);
                results.Add(probe, Evaluate(matching, digest, knownName));
            }
        }
        return results;
    }

    private static VerificationResult Evaluate(IReadOnlyCollection<Candidate> candidates, DatDigest digest, bool knownName)
    {
        var exact = candidates.DistinctBy(x => x.Id).Where(x => (x.Digest.Size is null || x.Digest.Size == digest.Size)
            && Matches(x.Digest.Sha1, digest.Sha1) && Matches(x.Digest.Md5, digest.Md5) && Matches(x.Digest.Crc32, digest.Crc32)).ToArray();
        var good = exact.Where(x => x.Status is null or "good" or "verified" && (x.Digest.Sha1 is not null || x.Digest.Md5 is not null))
            .OrderBy(x => x.Id).Select(x => new DatMatch(x.Id, x.Name, x.RomName, x.GameId)).ToArray();
        if (good.Length != 0) return new VerificationResult(VerificationStatus.VerifiedGoodDump, "VerifiedGoodDump", good);
        if (exact.Any(x => x.Status == "baddump")) return new VerificationResult(VerificationStatus.Modified, "KnownBadDump", []);
        if (exact.Length != 0) return new VerificationResult(VerificationStatus.Unverified, "InsufficientTrustedChecksums", []);
        return candidates.Count > 0 || knownName
            ? new VerificationResult(VerificationStatus.Modified, "ChecksumMismatch", [])
            : new VerificationResult(VerificationStatus.Unverified, "NoDatMatch", []);
    }

    private static void Validate(DatDigest digest)
    {
        if (digest.Size is < 0 || digest is { Crc32: null, Md5: null, Sha1: null }
            || digest.Crc32 is { } c && !ValidHash(c, 8)
            || digest.Md5 is { } m && !ValidHash(m, 32)
            || digest.Sha1 is { } s && !ValidHash(s, 40))
            throw new ArgumentException("Invalid calculated content digest.", nameof(digest));
    }

    private static bool Matches(string? expected, string? actual) =>
        expected is null || string.Equals(expected, actual, StringComparison.OrdinalIgnoreCase);
    private static bool ValidHash(string value, int length) => value.Length == length && value.All(Uri.IsHexDigit);

    private sealed record Candidate(long Id, long GameId, long PlatformId, DatEntryKind Kind, string Name, string RomName,
        DatDigest Digest, string? Status);
}
