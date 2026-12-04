using Ludus.Infrastructure.Imports;

namespace Ludus.Infrastructure.Library;

public sealed record ScanPathIssue(long RootId, string Path, string Code);

internal sealed record ScanInventory(IReadOnlyList<string> Paths, IReadOnlyList<ScanPathIssue> Issues)
{
    public static ScanInventory Read(long rootId, string root, CancellationToken cancellationToken)
    {
        var files = new List<string>();
        var issues = new List<ScanPathIssue>();
        if (!TryInspect(".", () => SafePaths.RejectLinks(root)))
            return new ScanInventory(files, issues);

        var pending = new Stack<string>();
        var portablePaths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var conflicts = new HashSet<string>(StringComparer.Ordinal);
        pending.Push(root);
        var entries = 0;
        while (pending.TryPop(out var folder))
        {
            var relativeFolder = Path.GetRelativePath(root, folder);
            TryInspect(relativeFolder, () =>
            {
                foreach (var entry in Directory.EnumerateFileSystemEntries(folder))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (++entries > 1000000) throw new ImportException("TooManyFiles", false);
                    if (Path.GetFileName(entry).StartsWith(".ludus-", StringComparison.Ordinal)) continue;
                    var relative = Path.GetRelativePath(root, entry);
                    TryInspect(relative, () =>
                    {
                        if (!OperatingSystem.IsWindows() && Path.GetFileName(entry).Contains('\\'))
                            throw new ImportException("UnsafePath", false);
                        SafePaths.Within(root, relative);
                        var portable = TargetPaths.Key(relative);
                        if (!portablePaths.TryAdd(portable, entry))
                        {
                            var previous = portablePaths[portable];
                            if (conflicts.Add(previous))
                                issues.Add(new(rootId, Path.GetRelativePath(root, previous).Replace('\\', '/'), "PathNameCollision"));
                            conflicts.Add(entry);
                            throw new ImportException("PathNameCollision", false);
                        }
                        if ((File.GetAttributes(entry) & FileAttributes.Directory) != 0) pending.Push(entry);
                        else files.Add(entry);
                    });
                }
            });
            if (entries > 1000000) break;
        }
        return new ScanInventory(conflicts.Count == 0 ? files : files.Where(x => !HasConflict(x)).ToArray(), issues);

        bool HasConflict(string path)
        {
            for (var current = path; current is not null && SafePaths.IsWithin(root, current); current = Path.GetDirectoryName(current))
                if (conflicts.Contains(current)) return true;
            return false;
        }

        bool TryInspect(string relative, Action inspect)
        {
            try { inspect(); return true; }
            catch (Exception exception) when (IsPathFailure(exception))
            {
                issues.Add(new ScanPathIssue(rootId, relative.Replace('\\', '/'), Code(exception)));
                return false;
            }
        }
    }

    public static bool IsPathFailure(Exception exception) => exception is IOException or UnauthorizedAccessException or ImportException or ArgumentException;

    public static string Code(Exception exception) => exception switch
    {
        ImportException failure => failure.Code,
        DirectoryNotFoundException or FileNotFoundException => "PathDisappeared",
        UnauthorizedAccessException => "AccessDenied",
        PathTooLongException => "PathTooLong",
        ArgumentException => "UnsafePath",
        _ => "StorageUnavailable"
    };
}
