using System.Globalization;
using Ludus.Application.Verification;
using Ludus.Domain.Configuration;
using SharpCompress.Archives;
using SharpCompress.Common;

namespace Ludus.Infrastructure.Imports;

public sealed record ArchiveContent(string Name, FileHashes Hashes, bool ChecksumPresent, IReadOnlyList<string>? References = null);

public sealed class ArchiveExtractor(IFileHasher hasher)
{
    public async Task<IReadOnlyList<ArchiveContent>> InspectAsync(string archivePath, AppSettings settings, CancellationToken cancellationToken)
    {
        SafePaths.RejectLinks(archivePath);
        try
        {
            using var archive = ArchiveFactory.OpenArchive(archivePath);
            ValidateType(archive.Type, archivePath);
            var files = new List<ArchiveContent>();
            using var reader = archive.Type == ArchiveType.SevenZip ? archive.ExtractAllEntries() : null;
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            long total = 0;
            var count = 0;
            if (reader is not null)
            {
                while (reader.MoveToNextEntry()) await Inspect(reader.Entry, reader.OpenEntryStream);
            }
            else
            {
                foreach (var entry in archive.Entries) await Inspect(entry, entry.OpenEntryStream);
            }
            if (files.Count == 0) throw new ImportException("EmptyArchive", true);
            CheckArchiveReferences(files);
            return files;

            async Task Inspect(IEntry entry, Func<Stream> open)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (++count > settings.MaximumArchiveEntries) throw new ImportException("ArchiveEntryLimit", true);
                var name = EntryName(entry);
                if (!names.Add(name.Normalize())) throw new ImportException("ArchivePathCollision", true);
                if (entry.IsDirectory) return;
                if (entry.Size < 0 || entry.Size > settings.MaximumExtractedBytes - total) throw new ImportException("ArchiveSizeLimit", true);
                using var input = open();
                var extension = Path.GetExtension(name).ToLowerInvariant();
                IReadOnlyList<string>? references = null;
                FileHashes hashes;
                if (extension is ".cue" or ".gdi" or ".m3u")
                {
                    if (entry.Size > DescriptorFiles.MaximumBytes) throw new ImportException("DescriptorTooLarge", true);
                    var bytes = new byte[(int)entry.Size];
                    await input.ReadExactlyAsync(bytes, cancellationToken);
                    if (input.ReadByte() != -1) throw new ImportException("TruncatedArchive", true);
                    using var content = new MemoryStream(bytes, false);
                    hashes = await hasher.ComputeAsync(content, cancellationToken, entry.Size);
                    content.Position = 0;
                    using var descriptor = new StreamReader(content);
                    var lines = new List<string>();
                    while (await descriptor.ReadLineAsync(cancellationToken) is { } line) lines.Add(line);
                    var (targets, error) = DescriptorFiles.Parse(extension, lines.ToArray());
                    if (error is not null) throw new ImportException(error, true);
                    references = targets.Select(x => DescriptorFiles.ResolveReference(name, x)).ToArray();
                    if (extension == ".m3u" && references.Count != references.Distinct(StringComparer.Ordinal).Count())
                        throw new ImportException("DuplicatePlaylistEntry", true);
                }
                else hashes = await hasher.ComputeAsync(input, cancellationToken, entry.Size);
                total += hashes.Size;
                var checksum = ValidateEntry(entry, archive.Type, hashes);
                files.Add(new ArchiveContent(name, hashes, checksum, references));
            }
        }
        catch (EndOfStreamException) { throw new ImportException("TruncatedArchive", true); }
        catch (Exception exception) when (IsArchiveError(exception)) { throw new ImportException("InvalidArchive", true); }
    }

    public async Task ExtractAsync(string archivePath, string destination, AppSettings settings, CancellationToken cancellationToken, bool privateScratch = false)
    {
        SafePaths.RejectLinks(archivePath);
        SafePaths.RejectLinks(destination);
        void CreateDirectory(string path)
        {
            if (privateScratch && OperatingSystem.IsLinux())
                Directory.CreateDirectory(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            else if (privateScratch) Directory.CreateDirectory(path);
            else MediaPermissions.CreateDirectory(path, settings);
        }
        CreateDirectory(destination);
        try
        {
            using var archive = ArchiveFactory.OpenArchive(archivePath);
            ValidateType(archive.Type, archivePath);
            var existing = SafePaths.EnumerateFiles(destination, settings.MaximumArchiveEntries);
            long total = existing.Sum(path => new FileInfo(path).Length);
            var count = existing.Count;
            var buffer = new byte[131072];
            foreach (var entry in archive.Entries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (++count > settings.MaximumArchiveEntries) throw new ImportException("ArchiveEntryLimit", true);
                var key = EntryName(entry);
                var target = SafePaths.Within(destination, key);
                if (entry.IsDirectory) { CreateDirectory(target); continue; }
                if (entry.Size < 0 || entry.Size > settings.MaximumExtractedBytes - total) throw new ImportException("ArchiveSizeLimit", true);
                FreeSpace.EnsureAvailable(target, entry.Size, settings.MinimumFreeSpaceBytes, settings.SkipFreeSpaceCheck);
                CreateDirectory(Path.GetDirectoryName(target)!);
                using var input = entry.OpenEntryStream();
                await using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None, 131072, FileOptions.Asynchronous);
                long written = 0;
                int read;
                while ((read = await input.ReadAsync(buffer, cancellationToken)) != 0)
                {
                    total += read;
                    written += read;
                    if (total > settings.MaximumExtractedBytes) throw new ImportException("ArchiveSizeLimit", true);
                    await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                }
                if (written != entry.Size) throw new ImportException("TruncatedArchive", true);
                await output.DisposeAsync();
                if (archive.Type == ArchiveType.Zip || entry.Crc != 0)
                {
                    await using var verified = File.OpenRead(target);
                    var hashes = await hasher.ComputeAsync(verified, cancellationToken);
                    ValidateEntry(entry, archive.Type, hashes);
                }
            }
            if (count == 0) throw new ImportException("EmptyArchive", true);
        }
        catch (OperationCanceledException) { throw; }
        catch (ImportException) { throw; }
        catch (UnauthorizedAccessException) { throw; }
        catch (EndOfStreamException) { throw new ImportException("TruncatedArchive", true); }
        catch (IOException) { throw; }
        catch (Exception exception) when (IsArchiveError(exception))
        {
            throw new ImportException("InvalidArchive", true);
        }
    }

    private static void ValidateType(ArchiveType type, string path)
    {
        var expected = Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".zip" => ArchiveType.Zip,
            ".7z" => ArchiveType.SevenZip,
            _ => (ArchiveType?)null
        };
        if (type != expected) throw new ImportException("UnsupportedArchive", true);
    }

    private static string EntryName(IEntry entry)
    {
        if (entry.IsEncrypted || entry.LinkTarget is not null) throw new ImportException("EncryptedOrLinkedArchive", true);
        return string.Join('/', SafePaths.RelativeSegments(entry.Key?.TrimEnd('/', '\\') ?? ""));
    }

    private static bool ValidateEntry(IEntry entry, ArchiveType type, FileHashes hashes)
    {
        if (hashes.Size != entry.Size) throw new ImportException("TruncatedArchive", true);
        if (type != ArchiveType.Zip && entry.Crc == 0) return false;
        if (uint.Parse(hashes.Crc32, NumberStyles.HexNumber, CultureInfo.InvariantCulture) != unchecked((uint)entry.Crc))
            throw new ImportException("ArchiveChecksumMismatch", true);
        return true;
    }

    private static bool IsArchiveError(Exception exception) => exception is InvalidDataException or InvalidOperationException or ArgumentException
        || exception.GetType().Namespace?.StartsWith("SharpCompress", StringComparison.Ordinal) == true;

    private static void CheckArchiveReferences(IReadOnlyList<ArchiveContent> files)
    {
        var index = files.ToDictionary(x => x.Name, StringComparer.Ordinal);
        foreach (var file in files)
        {
            for (var separator = file.Name.IndexOf('/'); separator >= 0; separator = file.Name.IndexOf('/', separator + 1))
                if (index.ContainsKey(file.Name[..separator])) throw new ImportException("ArchivePathCollision", true);
            if (file.References is null) continue;
            foreach (var target in file.References)
            {
                if (!index.TryGetValue(target, out var track)) throw new ImportException("MissingDiscTrack", true);
                if (track.Hashes.Size == 0) throw new ImportException("EmptyDiscTrack", true);
            }
        }
    }
}
