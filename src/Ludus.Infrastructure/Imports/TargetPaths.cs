using System.Runtime.InteropServices;
using System.Text;

namespace Ludus.Infrastructure.Imports;

internal sealed class TargetPaths
{
    private readonly string root;
    private readonly int maxName;
    private readonly int maxPath;
    private readonly Dictionary<string, ILookup<string, string>> directories = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> nameLimits = new(StringComparer.Ordinal);

    public TargetPaths(string root)
    {
        this.root = root;
        if (OperatingSystem.IsWindows())
        {
            maxName = GetVolumeInformation(Path.GetPathRoot(root), null, 0, out _, out var length, out _, null, 0) && length > 0
                ? (int)length : 255;
            maxPath = 32766;
        }
        else
        {
            maxName = OperatingSystem.IsLinux() ? LinuxLimit(root, 3, 255) : 255;
            maxPath = OperatingSystem.IsLinux() ? Math.Min(LinuxLimit(root, 4, 4096) - 1, 4095) : 4095;
        }
    }

    public string Validate(string relative)
    {
        var target = SafePaths.Within(root, relative);
        var segments = SafePaths.RelativeSegments(relative);
        if (Length(target) > maxPath)
            throw new ImportException("TargetPathTooLong", false);

        var current = root;
        var nameLimit = maxName;
        foreach (var segment in segments)
        {
            if (OperatingSystem.IsWindows() && SafePaths.IsReservedWindowsName(segment))
                throw new ImportException("ReservedTargetName", false);
            if (Directory.Exists(current))
            {
                if (OperatingSystem.IsLinux())
                {
                    if (!nameLimits.TryGetValue(current, out nameLimit))
                        nameLimits.Add(current, nameLimit = LinuxLimit(current, 3, maxName));
                }
                if (!directories.TryGetValue(current, out var names))
                {
                    names = Directory.EnumerateFileSystemEntries(current).Select(Path.GetFileName)
                        .OfType<string>().ToLookup(Key, StringComparer.OrdinalIgnoreCase);
                    directories.Add(current, names);
                }
                if (names[Key(segment)].Any(x => !string.Equals(x, segment, StringComparison.Ordinal)))
                    throw new ImportException("TargetNameCollision", false);
            }
            if (Length(segment) > nameLimit) throw new ImportException("TargetPathTooLong", false);
            current = Path.Combine(current, segment);
            if (current != target && File.Exists(current)) throw new ImportException("TargetParentIsFile", false);
        }
        return target;
    }

    public static string Key(string value) => value.Normalize(NormalizationForm.FormC);

    private static int Length(string path) => OperatingSystem.IsWindows() ? path.Length : Encoding.UTF8.GetByteCount(path);

    private static int LinuxLimit(string path, int name, int fallback)
    {
        var value = PathConf(path, name);
        return value is > 0 and <= int.MaxValue ? (int)value : fallback;
    }

    [DllImport("libc", EntryPoint = "pathconf")]
    private static extern nint PathConf([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int name);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetVolumeInformation(string? rootPathName, StringBuilder? volumeName, uint volumeNameSize,
        out uint serial, out uint maximumComponentLength, out uint fileSystemFlags, StringBuilder? fileSystemName, uint fileSystemNameSize);
}
