using System.Text;

namespace Ludus.Infrastructure.Imports;

public static class SafePaths
{
    public static StringComparison Comparison => OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    public static string Within(string root, string relative)
    {
        if (!Path.IsPathFullyQualified(root)) throw new ImportException("RootMustBeAbsolute", false);
        var segments = RelativeSegments(relative);
        var path = Path.GetFullPath(Path.Combine(root, Path.Combine(segments)));
        if (!IsWithin(root, path)) throw new ImportException("UnsafePath", true);
        RejectLinks(path);
        return path;
    }

    internal static string[] RelativeSegments(string relative)
    {
        var segments = relative.Replace('\\', '/').Split('/');
        if (string.IsNullOrWhiteSpace(relative) || segments.Any(x => x is "" or "." or ".."
            || x.Contains(':') || x.Any(char.IsControl) || x.Any(c => "<>\"|?*".Contains(c)) || x.TrimEnd(' ', '.') != x))
            throw new ImportException("UnsafePath", true);
        return segments;
    }

    public static bool IsWithin(string root, string path)
    {
        var absoluteRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        var absolutePath = Path.GetFullPath(path);
        var prefix = Path.EndsInDirectorySeparator(absoluteRoot) ? absoluteRoot : absoluteRoot + Path.DirectorySeparatorChar;
        return !EqualsPath(absoluteRoot, absolutePath) && absolutePath.StartsWith(prefix, Comparison);
    }

    public static bool EqualsPath(string left, string right) =>
        string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(left)),
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(right)), Comparison);

    public static bool Overlaps(string left, string right) =>
        EqualsPath(left, right) || IsWithin(left, right) || IsWithin(right, left);

    public static void RejectLinks(string path)
    {
        var current = Path.GetFullPath(path);
        while (!string.IsNullOrEmpty(current))
        {
            if (Path.Exists(current) && (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                throw new ImportException("SymbolicLinksNotAllowed", true);
            current = Path.GetDirectoryName(current);
        }
    }

    public static IReadOnlyList<string> EnumerateFiles(string directory, int maximumEntries)
    {
        var files = new List<string>();
        var pending = new Stack<string>();
        pending.Push(directory);
        var entries = 0;
        while (pending.TryPop(out var folder))
        {
            RejectLinks(folder);
            foreach (var entry in Directory.EnumerateFileSystemEntries(folder))
            {
                if (++entries > maximumEntries) throw new ImportException("TooManyFiles", true);
                RejectLinks(entry);
                if (Directory.Exists(entry)) pending.Push(entry);
                else files.Add(entry);
            }
        }
        return files;
    }

    public static string Component(string value)
    {
        var result = new string(value.Select(c => char.IsControl(c) || "<>:\"/\\|?*".Contains(c) ? '_' : c).ToArray()).Trim(' ', '.');
        if (result.Length == 0) result = "Unknown";
        if (IsReservedWindowsName(result)) result = "_" + result;
        var component = new StringBuilder();
        var bytes = 0;
        foreach (var rune in result.EnumerateRunes())
        {
            bytes += rune.Utf8SequenceLength;
            if (bytes > 240 || component.Length + rune.Utf16SequenceLength > 160) break;
            component.Append(rune.ToString());
        }
        return component.ToString().TrimEnd(' ', '.');
    }

    internal static bool IsReservedWindowsName(string name)
    {
        var stem = name.Split('.')[0].TrimEnd().ToUpperInvariant();
        return stem is "CON" or "PRN" or "AUX" or "NUL" || stem.Length == 4
            && (stem.StartsWith("COM", StringComparison.Ordinal) || stem.StartsWith("LPT", StringComparison.Ordinal))
            && (char.IsAsciiDigit(stem[3]) || stem[3] is '¹' or '²' or '³');
    }

    public static void DeleteOwnedTree(string root, string path)
    {
        if (!IsWithin(root, path)) throw new ImportException("UnsafeCleanup", false);
        if (!Directory.Exists(path)) return;
        EnumerateFiles(path, 1000000);
        Directory.Delete(Path.GetFullPath(path), true);
    }
}
