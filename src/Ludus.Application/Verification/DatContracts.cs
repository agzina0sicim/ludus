using Ludus.Domain.Common;

namespace Ludus.Application.Verification;

public sealed record FileHashes(long Size, string Crc32, string Md5, string Sha1);
public sealed record DatImportResult(long DatFileId, int Games, int Roms, bool AlreadyImported);
public sealed record DatMatch(long DatRomId, string CanonicalName, string RomName, long DatGameId = 0);
public sealed record VerificationResult(VerificationStatus Status, string ReasonCode, IReadOnlyList<DatMatch> Matches);
public sealed record DatDigest(long? Size, string? Crc32, string? Md5, string? Sha1)
{
    public static DatDigest From(FileHashes hashes) => new(hashes.Size, hashes.Crc32, hashes.Md5, hashes.Sha1);
}
public sealed record DatProbe(long PlatformId, DatEntryKind Kind, DatDigest Digest, string? ExpectedCanonicalName = null);

public interface IFileHasher
{
    Task<FileHashes> ComputeAsync(Stream stream, CancellationToken cancellationToken = default, long maximumBytes = long.MaxValue);
}

public interface IDatImporter
{
    Task<DatImportResult> ImportAsync(long platformId, string fileName, Stream content, CancellationToken cancellationToken = default);
}

public interface IDatVerifier
{
    Task<VerificationResult> VerifyAsync(long platformId, FileHashes hashes, string? expectedCanonicalName = null,
        CancellationToken cancellationToken = default);
    Task<IReadOnlyDictionary<DatProbe, VerificationResult>> VerifyBatchAsync(IEnumerable<DatProbe> probes,
        CancellationToken cancellationToken = default);
}
