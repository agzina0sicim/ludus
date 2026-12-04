using System.Security.Cryptography;
using System.Text;
using Ludus.Domain.Common;
using Ludus.Infrastructure.Imports;
using Ludus.Infrastructure.Persistence;
using Ludus.Infrastructure.Verification;
using Microsoft.EntityFrameworkCore;

namespace Ludus.Infrastructure.Library;

internal sealed class ScanSnapshot
{
    private readonly Dictionary<string, FileStamp> files = new(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
    private readonly List<(long Id, string Path, string[] Entries, ScanPathIssue[] Issues)> inventories = [];

    public void Observe(string path, FileObservation file) => files[path] =
        new(file.Hashes.Size, file.WriteTimeUtc, file.CreationTimeUtc);

    public void Observe(long id, string path, ScanInventory inventory) =>
        inventories.Add((id, path, inventory.Paths.Order(StringComparer.Ordinal).ToArray(),
            inventory.Issues.OrderBy(x => x.Path, StringComparer.Ordinal).ThenBy(x => x.Code, StringComparer.Ordinal).ToArray()));

    public void Verify(CancellationToken cancellationToken)
    {
        foreach (var inventory in inventories)
        {
            var actual = ScanInventory.Read(inventory.Id, inventory.Path, cancellationToken);
            if (!actual.Paths.Order(StringComparer.Ordinal).SequenceEqual(inventory.Entries)
                || !actual.Issues.OrderBy(x => x.Path, StringComparer.Ordinal).ThenBy(x => x.Code, StringComparer.Ordinal).SequenceEqual(inventory.Issues))
                throw new ImportException("LibraryPlanChanged", false);
        }
        foreach (var (path, expected) in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var file = new FileInfo(path);
                if (new FileStamp(file.Length, file.LastWriteTimeUtc, file.CreationTimeUtc) != expected)
                    throw new ImportException("LibraryPlanChanged", false);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                throw new ImportException("LibraryPlanChanged", false);
            }
        }
    }

    public static async Task<string> DatabaseFingerprintAsync(AppDbContext database, long? rootId, CancellationToken cancellationToken)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        await AddVersions(database.RootFolders.Where(x => rootId == null || x.Id == rootId).OrderBy(x => x.Id).Select(x => x.Version));
        await AddVersions(database.Games.Where(x => rootId == null || x.RootFolderId == rootId).OrderBy(x => x.Id).Select(x => x.Version));
        await AddVersions(database.GameFiles.Where(x => rootId == null || x.Game.RootFolderId == rootId).OrderBy(x => x.Id).Select(x => x.Version));
        await AddVersions(database.AppSettings.OrderBy(x => x.Id).Select(x => x.Version));
        await AddVersions(database.Platforms.OrderBy(x => x.Id).Select(x => x.Version));
        await AddVersions(database.QualityProfiles.OrderBy(x => x.Id).Select(x => x.Version));
        await AddVersions(database.CustomFormats.OrderBy(x => x.Id).Select(x => x.Version));
        await AddVersions(database.CustomFormatRules.OrderBy(x => x.Id).Select(x => x.Version));
        await AddVersions(database.DatFiles.OrderBy(x => x.Id).Select(x => x.Version));
        var scores = await database.QualityProfileFormats.OrderBy(x => x.QualityProfileId).ThenBy(x => x.CustomFormatId)
            .Select(x => new { x.QualityProfileId, x.CustomFormatId, x.Score }).ToArrayAsync(cancellationToken);
        hash.AppendData(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(scores));
        var downloading = await database.Downloads.Where(x => rootId == null || x.Game.RootFolderId == rootId)
            .Where(x => x.Status != DownloadStatus.Imported && x.Status != DownloadStatus.Failed)
            .Select(x => x.GameId).Distinct().OrderBy(x => x).ToArrayAsync(cancellationToken);
        foreach (var id in downloading) hash.AppendData(BitConverter.GetBytes(id));
        return Convert.ToHexStringLower(hash.GetHashAndReset());

        async Task AddVersions(IQueryable<Guid> query)
        {
            var versions = await query.ToArrayAsync(cancellationToken);
            hash.AppendData(Encoding.ASCII.GetBytes(versions.Length.ToString(System.Globalization.CultureInfo.InvariantCulture) + ":"));
            foreach (var version in versions) hash.AppendData(version.ToByteArray());
        }
    }

    private sealed record FileStamp(long Size, DateTime WriteUtc, DateTime CreationUtc);
}
