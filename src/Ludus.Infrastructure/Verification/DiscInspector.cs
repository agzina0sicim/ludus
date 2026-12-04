using System.Buffers.Binary;
using System.ComponentModel;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Ludus.Application.Verification;
using Ludus.Domain.Common;
using Ludus.Domain.Configuration;
using Ludus.Infrastructure.Configuration;
using Ludus.Infrastructure.Imports;

namespace Ludus.Infrastructure.Verification;

public sealed record DiscTools(string? Chdman, string? DolphinTool);
public sealed record DiscCommandResult(int ExitCode, string Output, string Error);

public interface IDiscCommandRunner
{
    Task<DiscCommandResult> RunAsync(string executable, IReadOnlyList<string> arguments, string workingDirectory,
        string? outputFile, long outputLimit, CancellationToken cancellationToken);
}

public sealed class DiscInspector(LudusPaths paths, DiscTools tools, IDiscCommandRunner commands, IFileHasher hasher)
{
    public string CachePolicy => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(
        Stamp(tools.Chdman) + "\n" + Stamp(tools.DolphinTool))));

    public Task<MediaEvidence> InspectAsync(string path, byte[] header, long size, AppSettings settings, CancellationToken cancellationToken) =>
        Path.GetExtension(path).Equals(".chd", StringComparison.OrdinalIgnoreCase)
            ? InspectChdAsync(path, header, size, settings, cancellationToken)
            : InspectRvzAsync(path, header, size, settings, cancellationToken);

    private async Task<MediaEvidence> InspectChdAsync(string path, byte[] header, long size, AppSettings settings, CancellationToken cancellationToken)
    {
        if (header.Length < 16 || !header.AsSpan(0, 8).SequenceEqual("MComprHD"u8)) return Invalid(null, "InvalidChdHeader");
        var version = BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(12));
        var offsets = version switch
        {
            3 => (Length: 120, Size: 28, Overall: 80, Raw: 80, Parent: 100),
            4 => (Length: 108, Size: 28, Overall: 48, Raw: 88, Parent: 68),
            5 => (Length: 124, Size: 32, Overall: 84, Raw: 64, Parent: 104),
            _ => default
        };
        if (offsets.Length == 0) return new(null, ContainerIntegrity.Unsupported, "UnsupportedChdVersion", null, []);
        if (header.Length < offsets.Length || size <= offsets.Length
            || BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(8)) != offsets.Length)
            return Invalid(null, "TruncatedChdHeader");
        if (version == 5 && (BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(56)) == 0
            || BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(60)) == 0))
            return Invalid(null, "InvalidChdHeader");
        var logicalBytes = BinaryPrimitives.ReadUInt64BigEndian(header.AsSpan(offsets.Size));
        if (logicalBytes == 0) return Invalid(null, "InvalidChdSize");
        if (logicalBytes > (ulong)settings.MaximumExtractedBytes) return Unchecked(null, "DiscSizeLimit");
        if (header.AsSpan(offsets.Parent, 20).ContainsAnyExcept((byte)0)) return Unchecked(null, "ChdParentRequired");
        if (!IsUsable(tools.Chdman)) return Unchecked(null, "ChdmanUnavailable");

        var workingDirectory = CreateScratch();
        try
        {
            var result = await commands.RunAsync(tools.Chdman!, ["verify", "--input", path], workingDirectory, null, 0, cancellationToken);
            if (result.ExitCode == 0 && result.Output.Contains("Raw SHA1 verification successful!", StringComparison.Ordinal)
                && (version == 3 || result.Output.Contains("Overall SHA1 verification successful!", StringComparison.Ordinal))
                && !result.Error.Contains("Error:", StringComparison.OrdinalIgnoreCase))
            {
                var canonical = Convert.ToHexStringLower(header.AsSpan(offsets.Overall, 20));
                var raw = Convert.ToHexStringLower(header.AsSpan(offsets.Raw, 20));
                return new(null, ContainerIntegrity.Valid, null, raw,
                    [new(Path.GetFileName(path), new((long)logicalBytes, null, null, canonical), DatEntryKind.Disk)]);
            }
            return result.ExitCode == 0 && (result.Error.Contains("No verification to be done", StringComparison.Ordinal)
                || result.Output.Contains("No verification to be done", StringComparison.Ordinal))
                ? Unchecked(null, "ChdHasNoVerifiableChecksum") : Invalid(null, "ChdVerificationFailed");
        }
        catch (ImportException exception) when (!exception.Permanent) { return Unchecked(null, exception.Code); }
        finally { SafePaths.DeleteOwnedTree(ScratchRoot, workingDirectory); }
    }

    private async Task<MediaEvidence> InspectRvzAsync(string path, byte[] header, long size, AppSettings settings, CancellationToken cancellationToken)
    {
        if (header.Length < 72 || !header.AsSpan(0, 4).SequenceEqual("RVZ\x01"u8)
            || !SHA1.HashData(header.AsSpan(0, 52)).AsSpan().SequenceEqual(header.AsSpan(52, 20)))
            return Invalid(null, "InvalidRvzHeader");
        var isoSize = BinaryPrimitives.ReadUInt64BigEndian(header.AsSpan(36));
        var fileSize = BinaryPrimitives.ReadUInt64BigEndian(header.AsSpan(44));
        var discInfoSize = BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(12));
        if (isoSize == 0 || fileSize != (ulong)size || discInfoSize is < 4 or > 1048576 || discInfoSize > size - 72)
            return Invalid(null, "InvalidRvzSize");
        var discInfo = new byte[discInfoSize];
        await using (var file = File.OpenRead(path))
        {
            file.Position = 72;
            await file.ReadExactlyAsync(discInfo, cancellationToken);
        }
        if (!SHA1.HashData(discInfo).AsSpan().SequenceEqual(header.AsSpan(16, 20))) return Invalid(null, "InvalidRvzDiscHeader");
        var platform = BinaryPrimitives.ReadUInt32BigEndian(discInfo) switch { 1 => "gamecube", 2 => "wii", _ => null };
        if (platform is null) return new(null, ContainerIntegrity.Unsupported, "UnsupportedRvzDiscType", null, []);
        if (isoSize > (ulong)settings.MaximumExtractedBytes) return Unchecked(platform, "DiscSizeLimit");
        if (!IsUsable(tools.DolphinTool)) return Unchecked(platform, "DolphinToolUnavailable");

        var scratch = CreateScratch();
        try
        {
            var iso = SafePaths.Within(scratch, "decoded.iso");
            FreeSpace.EnsureAvailable(iso, (long)isoSize, settings.MinimumFreeSpaceBytes, settings.SkipFreeSpaceCheck);
            var result = await commands.RunAsync(tools.DolphinTool!, ["convert", "--user", SafePaths.Within(scratch, "user"),
                "--input", path, "--output", iso, "--format", "iso"], scratch, iso, (long)isoSize, cancellationToken);
            if (result.ExitCode != 0 || !File.Exists(iso) || new FileInfo(iso).Length != (long)isoSize)
                return Invalid(platform, "RvzDecodingFailed");
            SafePaths.RejectLinks(iso);
            await using var input = File.OpenRead(iso);
            var hashes = await hasher.ComputeAsync(input, cancellationToken, (long)isoSize);
            if (hashes.Size != (long)isoSize) return Invalid(platform, "RvzDecodingFailed");
            return new(platform, ContainerIntegrity.Readable, null, hashes.Sha1,
                [new(Path.GetFileNameWithoutExtension(path) + ".iso", DatDigest.From(hashes), DatEntryKind.Disk, platform, true)]);
        }
        catch (ImportException exception) when (!exception.Permanent) { return Unchecked(platform, exception.Code); }
        finally { SafePaths.DeleteOwnedTree(ScratchRoot, scratch); }
    }

    private string ScratchRoot => Path.Combine(paths.ConfigDirectory, "DiscVerification");

    private string CreateScratch()
    {
        var directory = SafePaths.Within(ScratchRoot, Guid.NewGuid().ToString("N"));
        if (OperatingSystem.IsLinux())
            Directory.CreateDirectory(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        else Directory.CreateDirectory(directory);
        return directory;
    }

    private static bool IsUsable(string? executable) => executable is not null && Path.IsPathFullyQualified(executable) && File.Exists(executable);
    private static string Stamp(string? executable) => IsUsable(executable) ? executable + "/" + File.GetLastWriteTimeUtc(executable!).Ticks : "";
    private static MediaEvidence Invalid(string? platform, string code) => new(platform, ContainerIntegrity.Invalid, code, null, []);
    private static MediaEvidence Unchecked(string? platform, string code) => new(platform, ContainerIntegrity.Unchecked, code, null, []);
}

public sealed class DiscCommandRunner : IDiscCommandRunner
{
    public async Task<DiscCommandResult> RunAsync(string executable, IReadOnlyList<string> arguments, string workingDirectory,
        string? outputFile, long outputLimit, CancellationToken cancellationToken)
    {
        var info = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = workingDirectory
        };
        foreach (var argument in arguments) info.ArgumentList.Add(argument);
        Process? child;
        try { child = Process.Start(info); }
        catch (Win32Exception) { throw new ImportException("DiscToolUnavailable", false); }
        using var process = child ?? throw new ImportException("DiscToolUnavailable", false);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(30));
        var stdout = ReadBoundedAsync(process.StandardOutput, timeout.Token);
        var stderr = ReadBoundedAsync(process.StandardError, timeout.Token);
        try
        {
            var exited = process.WaitForExitAsync(timeout.Token);
            while (!exited.IsCompleted)
            {
                await Task.WhenAny(exited, Task.Delay(250, timeout.Token));
                if (outputFile is not null && File.Exists(outputFile) && new FileInfo(outputFile).Length > outputLimit)
                    throw new ImportException("DiscSizeLimit", true);
            }
            await exited;
            return new(process.ExitCode, await stdout, await stderr);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new ImportException("DiscToolTimedOut", false);
        }
        finally
        {
            if (!process.HasExited)
            {
                try { process.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) when (process.HasExited) { }
                await process.WaitForExitAsync();
            }
            try { await Task.WhenAll(stdout, stderr); }
            catch (OperationCanceledException) when (timeout.IsCancellationRequested) { }
        }
    }

    private static async Task<string> ReadBoundedAsync(StreamReader stream, CancellationToken cancellationToken)
    {
        const int retainedCharacters = 32768;
        var result = new StringBuilder();
        var buffer = new char[2048];
        int read;
        while ((read = await stream.ReadAsync(buffer, cancellationToken)) != 0)
        {
            result.Append(buffer, 0, read);
            if (result.Length > retainedCharacters) result.Remove(0, result.Length - retainedCharacters);
        }
        return result.ToString();
    }
}
