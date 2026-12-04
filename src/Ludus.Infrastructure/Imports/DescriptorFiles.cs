using System.Text.RegularExpressions;

namespace Ludus.Infrastructure.Imports;

public sealed record DescriptorInspection(IReadOnlyList<string> References, IReadOnlyList<string> Errors, bool StorageIncomplete = false);

public sealed partial class DescriptorFiles
{
    internal const int MaximumBytes = 1024 * 1024;
    public async Task<IReadOnlyList<string>> ReferencesAsync(string path, string contentRoot, CancellationToken cancellationToken)
    {
        var result = await InspectAsync(path, contentRoot, cancellationToken);
        if (result.Errors.Count > 0) throw new ImportException(result.Errors[0], !result.StorageIncomplete);
        return result.References;
    }

    public async Task<DescriptorInspection> InspectAsync(string path, string contentRoot, CancellationToken cancellationToken)
    {
        var size = new FileInfo(path).Length;
        if (size == 0) return new DescriptorInspection([], ["EmptyDescriptor"]);
        if (size > MaximumBytes) return new DescriptorInspection([], ["DescriptorTooLarge"]);
        var lines = await File.ReadAllLinesAsync(path, cancellationToken);
        var extension = Path.GetExtension(path).ToLowerInvariant();
        var (references, syntaxError) = Parse(extension, lines);
        var errors = new List<string>();
        var storageIncomplete = false;
        var resolvedReferences = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach (var reference in references)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var relative = ResolveReference(Path.GetRelativePath(contentRoot, path), reference);
                var resolved = SafePaths.Within(contentRoot, relative);
                if (!resolvedReferences.Add(resolved) && extension == ".m3u") errors.Add("DuplicatePlaylistEntry");
                if (new FileInfo(resolved).Length == 0) errors.Add("EmptyDiscTrack");
                else using (new FileStream(resolved, FileMode.Open, FileAccess.Read, FileShare.Read)) { }
            }
            catch (ImportException exception) { errors.Add(exception.Code); }
            catch (FileNotFoundException) { errors.Add("MissingDiscTrack"); }
            catch (DirectoryNotFoundException) { errors.Add("MissingDiscTrack"); }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                storageIncomplete = true;
                errors.Add("DiscTrackUnavailable");
            }
        }
        if (syntaxError is not null) errors.Add(syntaxError);
        return new DescriptorInspection(resolvedReferences.ToArray(), errors.Distinct().ToArray(), storageIncomplete);
    }

    internal static (IReadOnlyList<string> References, string? Error) Parse(string extension, string[] lines)
    {
        var references = new List<string>();
        string? syntaxError = null;
        if (extension == ".cue")
        {
            var needsTrack = false;
            foreach (var line in lines)
            {
                var match = CueFilePattern().Match(line);
                if (match.Success)
                {
                    if (needsTrack) syntaxError = "InvalidCue";
                    references.Add(match.Groups[1].Success ? match.Groups[1].Value : match.Groups[2].Value);
                    needsTrack = true;
                }
                else if (StartsWithToken(line, "FILE")) syntaxError = "InvalidCue";
                else if (StartsWithToken(line, "TRACK"))
                {
                    if (references.Count == 0 || !CueTrackPattern().IsMatch(line)) syntaxError = "InvalidCue";
                    needsTrack = false;
                }
            }
            if (needsTrack) syntaxError = "InvalidCue";
        }
        else if (extension == ".gdi")
        {
            if (lines.Length == 0 || !int.TryParse(lines[0], out var count) || count < 1 || count != lines.Skip(1).Count(x => !string.IsNullOrWhiteSpace(x)))
                syntaxError = "InvalidGdi";
            var track = 0;
            foreach (var line in lines.Skip(1).Where(x => !string.IsNullOrWhiteSpace(x)))
            {
                var match = GdiFilePattern().Match(line);
                track++;
                if (!match.Success || !int.TryParse(match.Groups[1].Value, out var number) || number != track)
                    syntaxError = "InvalidGdi";
                if (match.Success) references.Add(match.Groups[2].Success ? match.Groups[2].Value : match.Groups[3].Value);
            }
        }
        else if (extension == ".m3u")
        {
            references.AddRange(lines.Select(x => x.Trim()).Where(x => x.Length != 0 && !x.StartsWith('#')));
        }
        else throw new ArgumentException("Unsupported descriptor extension.", nameof(extension));

        return (references, syntaxError ?? (references.Count == 0 ? "EmptyDescriptor" : null));
    }

    internal static string ResolveReference(string descriptor, string reference)
    {
        var name = reference.Replace('\\', '/');
        if (name.StartsWith('/') || name.Contains(':') || name.Any(char.IsControl))
            throw new ImportException("UnsafePath", true);
        var stem = descriptor.Replace('\\', '/').Split('/').SkipLast(1).ToList();
        foreach (var segment in name.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (segment == ".") continue;
            if (segment != "..") stem.Add(segment);
            else if (stem.Count > 0) stem.RemoveAt(stem.Count - 1);
            else throw new ImportException("UnsafePath", true);
        }
        var relative = string.Join('/', stem);
        SafePaths.RelativeSegments(relative);
        var target = Path.GetExtension(relative).ToLowerInvariant();
        if (target == ".m3u" || Path.GetExtension(descriptor).ToLowerInvariant() != ".m3u" && target is ".cue" or ".gdi")
            throw new ImportException("InvalidDescriptorReference", true);
        return relative;
    }

    private static bool StartsWithToken(string line, string token)
    {
        var text = line.AsSpan().TrimStart();
        return text.StartsWith(token, StringComparison.OrdinalIgnoreCase)
            && (text.Length == token.Length || char.IsWhiteSpace(text[token.Length]));
    }

    [GeneratedRegex("^\\s*FILE\\s+(?:\"([^\"]+)\"|([^\\s]+))\\s+\\S+\\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 100)]
    private static partial Regex CueFilePattern();
    [GeneratedRegex("^\\s*TRACK\\s+\\d+\\s+\\S+\\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 100)]
    private static partial Regex CueTrackPattern();
    [GeneratedRegex("^\\s*(\\d+)\\s+\\d+\\s+\\d+\\s+\\d+\\s+(?:\"([^\"]+)\"|(\\S+))\\s+\\d+\\s*$", RegexOptions.CultureInvariant, 100)]
    private static partial Regex GdiFilePattern();
}
