namespace Ludus.Infrastructure.Imports;

public static class FreeSpace
{
    public static void EnsureAvailable(string targetPath, long bytesToWrite, long minimumFreeSpaceBytes, bool skip)
    {
        if (skip) return;
        if (bytesToWrite < 0 || minimumFreeSpaceBytes < 0) throw new ArgumentOutOfRangeException(nameof(bytesToWrite));
        var full = Path.GetFullPath(targetPath);
        var drive = OperatingSystem.IsWindows()
            ? new DriveInfo(Path.GetPathRoot(full) ?? throw new ImportException("TargetDriveUnavailable", false))
            : FindUnixDrive(full);
        long required;
        try { required = checked(bytesToWrite + minimumFreeSpaceBytes); }
        catch (OverflowException) { throw new ImportException("InsufficientFreeSpace", false); }
        if (drive.AvailableFreeSpace < required) throw new ImportException("InsufficientFreeSpace", false);
    }

    private static DriveInfo FindUnixDrive(string fullPath)
    {
        return DriveInfo.GetDrives()
            .OrderByDescending(drive => drive.RootDirectory.FullName.Length)
            .FirstOrDefault(drive =>
            {
                var mountPoint = Path.TrimEndingDirectorySeparator(drive.RootDirectory.FullName);
                var mountPrefix = Path.EndsInDirectorySeparator(mountPoint)
                    ? mountPoint
                    : mountPoint + Path.DirectorySeparatorChar;
                return (fullPath.Equals(mountPoint, StringComparison.Ordinal)
                    || fullPath.StartsWith(mountPrefix, StringComparison.Ordinal)) && drive.IsReady;
            }) ?? throw new ImportException("TargetDriveUnavailable", false);
    }
}
