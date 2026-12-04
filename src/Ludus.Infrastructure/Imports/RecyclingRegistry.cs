using System.Security.Cryptography;
using System.Text.Json;
using Ludus.Domain.Activity;
using Ludus.Infrastructure.Configuration;

namespace Ludus.Infrastructure.Imports;

public sealed class RecyclingRegistry(LudusPaths paths)
{
    public static string ManagedRoot(string path) => SafePaths.Within(path, ".ludus-recycling");

    public Task RegisterAsync(TrackedDownload download, ImportJournal journal, CancellationToken cancellationToken)
    {
        var files = journal.OldFiles.Where(file => file.Sha1.Length != 0).ToArray();
        return files.Length == 0 ? Task.CompletedTask : AtomicFiles.WriteJsonAsync(
            RegistrationPath(download.Id), new Registration(download.CreatedAtUtc, journal.RecyclingRoot, files), cancellationToken);
    }

    public async Task RemoveAsync(string recyclingPath, TrackedDownload download, CancellationToken cancellationToken)
    {
        var registrationPath = RegistrationPath(download.Id);
        if (!File.Exists(registrationPath)) return;
        var root = ManagedRoot(recyclingPath);
        Registration? registration;
        await using (var stream = File.OpenRead(registrationPath))
            registration = await JsonSerializer.DeserializeAsync<Registration>(stream, cancellationToken: cancellationToken);
        if (registration is null || registration.CreatedAtUtc != download.CreatedAtUtc
            || !SafePaths.EqualsPath(registration.Root, root)) return;
        var folder = SafePaths.Within(root, FormattableString.Invariant($"{download.Id}"));
        if (Directory.Exists(folder))
        {
            var registered = new Dictionary<string, string>(OperatingSystem.IsWindows()
                ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
            foreach (var file in registration.Files)
            {
                var target = SafePaths.Within(root, file.RecycleRelative);
                if (!SafePaths.EqualsPath(Path.GetDirectoryName(target)!, folder)) return;
                registered.Add(target, file.Sha1);
            }
            var entries = Directory.EnumerateFileSystemEntries(folder).ToArray();
            foreach (var entry in entries)
            {
                if (!registered.TryGetValue(entry, out var sha1) || !File.Exists(entry)) return;
                SafePaths.RejectLinks(entry);
                await using var stream = File.OpenRead(entry);
                var hash = Convert.ToHexStringLower(await SHA1.HashDataAsync(stream, cancellationToken));
                if (!string.Equals(sha1, hash, StringComparison.OrdinalIgnoreCase)) return;
            }
            foreach (var entry in entries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                SafePaths.RejectLinks(entry);
                File.Delete(entry);
            }
            Directory.Delete(folder);
        }
        File.Delete(registrationPath);
    }

    private string RegistrationPath(long id) =>
        SafePaths.Within(paths.ConfigDirectory, FormattableString.Invariant($"RecyclingRegistry/{id}.json"));

    private sealed record Registration(DateTime CreatedAtUtc, string Root, RecycledFile[] Files);
}
