using System.Buffers.Binary;
using System.Text.Json;
using Ludus.Application.Verification;
using Ludus.Domain.Common;
using Ludus.Domain.Configuration;
using Ludus.Domain.Library;
using Ludus.Infrastructure.Imports;

namespace Ludus.Infrastructure.Verification;

public sealed record MediaPayload(string Name, DatDigest Digest, DatEntryKind Kind, string? PlatformSlug = null, bool AlsoMatchRom = false);

public sealed record MediaEvidence(string? PlatformSlug, ContainerIntegrity? Container, string? Issue,
    string? ContentSha1, IReadOnlyList<MediaPayload> Payloads);

public sealed record FileObservation(FileHashes Hashes, DateTime WriteTimeUtc, DateTime CreationTimeUtc, MediaEvidence Evidence, string CachePolicy);

public sealed class MediaInspector(IFileHasher hasher, ArchiveExtractor archives, DiscInspector discs)
{
    public async Task<FileObservation> InspectAsync(string path, GameFile? previous, AppSettings settings,
        bool fullVerification, CancellationToken cancellationToken)
    {
        SafePaths.RejectLinks(path);
        var metadata = new FileInfo(path);
        var size = metadata.Length;
        var writeTime = metadata.LastWriteTimeUtc;
        var creationTime = metadata.CreationTimeUtc;
        var extension = Path.GetExtension(path).ToLowerInvariant();
        var policy = extension is ".zip" or ".7z" or ".chd" or ".rvz"
            ? $"1/{settings.MaximumArchiveEntries}/{settings.MaximumExtractedBytes}/{discs.CachePolicy}" : "1";
        if (size == 0)
        {
            var empty = await hasher.ComputeAsync(Stream.Null, cancellationToken, 0);
            return new(empty, writeTime, creationTime, new(null, ContainerIntegrity.Invalid, "EmptyRom", null, []), policy);
        }
        await using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 131072,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        if (!fullVerification && previous is { Crc32: not null, Md5: not null, Sha1: not null, MediaEvidence: not null }
            && previous.Size == size && previous.ObservedWriteTimeUtc == writeTime && previous.ObservedCreationTimeUtc == creationTime
            && previous.MediaCachePolicy == policy && JsonSerializer.Deserialize<MediaEvidence>(previous.MediaEvidence) is { } cached
            && cached.Issue is not ("DiscToolUnavailable" or "DiscToolTimedOut" or "InsufficientFreeSpace"))
            return new(new(size, previous.Crc32, previous.Md5, previous.Sha1), writeTime, creationTime, cached, policy);

        FileHashes hashes;
        try { hashes = await hasher.ComputeAsync(input, cancellationToken, size); }
        catch (InvalidDataException) { throw new ImportException("FileChangedDuringInspection", false); }
        var evidence = extension is ".zip" or ".7z"
            ? await InspectArchiveAsync(path, settings, cancellationToken)
            : await InspectFileAsync(input, path, extension, size, hashes, settings, cancellationToken);
        metadata.Refresh();
        if (hashes.Size != size || metadata.Length != size || metadata.LastWriteTimeUtc != writeTime || metadata.CreationTimeUtc != creationTime)
            throw new ImportException("FileChangedDuringInspection", false);
        return new(hashes, writeTime, creationTime, evidence, policy);
    }

    public static void Store(GameFile file, FileObservation observation)
    {
        file.ObservedWriteTimeUtc = observation.WriteTimeUtc;
        file.ObservedCreationTimeUtc = observation.CreationTimeUtc;
        file.ContainerIntegrity = observation.Evidence.Container;
        file.ContentSha1 = observation.Evidence.ContentSha1;
        file.MediaEvidence = JsonSerializer.Serialize(observation.Evidence);
        file.MediaCachePolicy = observation.CachePolicy;
    }

    private async Task<MediaEvidence> InspectArchiveAsync(string path, AppSettings settings, CancellationToken cancellationToken)
    {
        try
        {
            var entries = await archives.InspectAsync(path, settings, cancellationToken);
            var payloads = entries.Where(x => x.Hashes.Size > 0 && Path.GetExtension(x.Name).ToLowerInvariant() is not (".cue" or ".gdi" or ".m3u" or ".chd" or ".rvz" or ".zip" or ".7z"))
                .Select(x => new MediaPayload(x.Name, DatDigest.From(x.Hashes), DatEntryKind.Rom)).ToArray();
            return new(null, entries.All(x => x.ChecksumPresent) ? ContainerIntegrity.Valid : ContainerIntegrity.Readable,
                payloads.Length == 0 ? "NoSupportedArchivePayload" : null, null, payloads);
        }
        catch (ImportException exception) when (exception.Permanent)
        {
            return new(null, ContainerIntegrity.Invalid, exception.Code, null, []);
        }
    }

    private async Task<MediaEvidence> InspectFileAsync(FileStream input, string path, string extension, long size,
        FileHashes hashes, AppSettings settings, CancellationToken cancellationToken)
    {
        if (extension is ".cue" or ".gdi" or ".m3u") return new(null, null, null, null, []);
        var header = new byte[(int)Math.Min(size, 512)];
        input.Position = 0;
        await input.ReadExactlyAsync(header, cancellationToken);
        if (extension is ".chd" or ".rvz") return await discs.InspectAsync(path, header, size, settings, cancellationToken);

        var (platform, offset, issue) = RomHeader.Read(header, size);
        if (issue is not null) return new(platform, ContainerIntegrity.Invalid, issue, null, []);
        var payload = hashes;
        if (offset > 0)
        {
            input.Position = offset;
            payload = await hasher.ComputeAsync(input, cancellationToken, size - offset);
        }
        var rawDisc = extension is ".iso" or ".gcm" && platform is "wii" or "gamecube";
        return new(platform, offset > 0 ? ContainerIntegrity.Readable : null, null, payload.Sha1,
            [new(Path.GetFileName(path), DatDigest.From(payload), rawDisc ? DatEntryKind.Disk : DatEntryKind.Rom, platform, rawDisc)]);
    }
}

internal static class RomHeader
{
    public static (string? Platform, int PayloadOffset, string? Issue) Read(ReadOnlySpan<byte> header, long size)
    {
        if (header.StartsWith("NES\x1a"u8))
        {
            if (header.Length < 16) return ("nes", 0, "TruncatedRomHeader");
            if ((header[7] & 0x0C) == 0x08) return ("nes", 0, null);
            var offset = (header[6] & 4) == 0 ? 16 : 528;
            var expected = offset + header[4] * 16384L + header[5] * 8192L;
            return size < expected ? ("nes", 0, "TruncatedRomPayload")
                : ("nes", size == expected && expected > offset ? offset : 0, null);
        }
        if (header.Length >= 0x150 && header[0x104..0x108].SequenceEqual(new byte[] { 0xCE, 0xED, 0x66, 0x66 }))
        {
            byte checksum = 0;
            foreach (var value in header[0x134..0x14D]) checksum = unchecked((byte)(checksum - value - 1));
            if (checksum == header[0x14D]) return (header[0x143] is 0x80 or 0xC0 ? "gbc" : "gb", 0, null);
        }
        if (header.Length >= 0xC0 && BinaryPrimitives.ReadUInt32BigEndian(header[4..]) == 0x24FFAE51 && header[0xB2] == 0x96)
        {
            byte checksum = 0xE7;
            foreach (var value in header[0xA0..0xBD]) checksum = unchecked((byte)(checksum - value));
            if (checksum == header[0xBD]) return ("gba", 0, null);
        }
        if (header.Length >= 0x20)
        {
            if (BinaryPrimitives.ReadUInt32BigEndian(header[0x18..]) == 0x5D1C9EA3) return ("wii", 0, null);
            if (BinaryPrimitives.ReadUInt32BigEndian(header[0x1C..]) == 0xC2339F3D) return ("gamecube", 0, null);
        }
        if (header.Length >= 64 && BinaryPrimitives.ReadUInt32BigEndian(header) is 0x80371240 or 0x37804012 or 0x40123780)
            return ("n64", 0, null);
        return (null, 0, null);
    }
}
