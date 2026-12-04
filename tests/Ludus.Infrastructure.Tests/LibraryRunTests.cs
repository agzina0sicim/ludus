using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using Ludus.Domain.Common;
using Ludus.Infrastructure.Imports;
using Ludus.Infrastructure.Library;
using Ludus.Infrastructure.Operations;
using Ludus.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Ludus.Infrastructure.Tests;

public sealed class LibraryRunTests
{
    [Fact]
    public async Task RunItemsUseIndexedOffsetsAndRetentionRemovesCompanionFiles()
    {
        await using var fixture = new TestDatabase();
        await using var scope = fixture.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<LibraryRuns>();
        var items = Enumerable.Range(0, 170).Select(i => new LibraryOperationItem(null, $"ゲーム-{i}.nes", "Added", "Test")).ToArray();
        await service.RecordAppliedAsync(new(Scan: new()), new(items.Length, items.Length, 0, 0, 0, "plan", items));
        var run = Assert.Single(await service.RecentAsync(10, default));
        Assert.Equal(items[127..132], await service.ItemsAsync(run.Id, 127, 5, default));
        Assert.Equal(items[169..170], await service.ItemsAsync(run.Id, 169, 5, default));
        Assert.Empty(await service.ItemsAsync(run.Id, 170, 5, default));

        var path = Path.Combine(fixture.Paths.ConfigDirectory, "LibraryRuns", run.Id.ToString("N"));
        File.Delete(path + ".idx");
        Assert.Equal(items[127..132], await service.ItemsAsync(run.Id, 127, 5, default));
        Assert.True(File.Exists(path + ".idx"));
        await service.PruneAsync(run.CreatedAtUtc.AddDays(-30), default);
        Assert.NotEmpty(await service.RecentAsync(10, default));
        await service.PruneAsync(run.CreatedAtUtc.AddDays(1), default);
        Assert.Empty(await service.RecentAsync(10, default));
        Assert.False(File.Exists(path + ".ndjson"));
        Assert.False(File.Exists(path + ".idx"));
    }

    [Fact]
    public async Task ScanPreviewSeparatesScopeAndAssignmentAndRejectsChangedContent()
    {
        await using var fixture = new TestDatabase();
        await fixture.InitializeAsync();
        var root = fixture.Paths.RomDirectory;
        Directory.CreateDirectory(root);
        var rom = Path.Combine(root, "Example.nes");
        await File.WriteAllTextAsync(rom, "first");
        await File.WriteAllTextAsync(Path.Combine(root, "Duplicate.nes"), "first");
        await File.WriteAllTextAsync(Path.Combine(root, "Other.gba"), "other platform");
        await using var scope = fixture.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var scanner = scope.ServiceProvider.GetRequiredService<LibraryScanner>();
        var nesId = await database.Platforms.Where(x => x.Slug == "nes").Select(x => x.Id).SingleAsync();
        var gbId = await database.Platforms.Where(x => x.Slug == "gb").Select(x => x.Id).SingleAsync();
        var settings = await database.AppSettings.SingleAsync();
        settings.CreateEmptyFolders = true;
        settings.NamingSchema = "{Game Title}/{Game Title}.{ext}";
        await database.SaveChangesAsync();
        var options = new ScanOptions(PlatformScopeId: nesId, UnknownPlatformId: gbId);

        var preview = await scanner.RunAsync(options, true, null, null, default);
        Assert.Equal(2, preview.Added);
        Assert.Contains(preview.Report.Items, item => item.Outcome == "Duplicate");
        Assert.Contains(preview.Report.Items, item => item.Code == "OutsidePlatformScope" && item.Path == "Other.gba");
        Assert.Contains(preview.Report.Items, item => item.Outcome == "CreateDirectory");
        Assert.Empty(await database.Games.ToArrayAsync());
        Assert.Empty(Directory.GetDirectories(root));
        await File.WriteAllTextAsync(rom, "different");

        var stale = await Assert.ThrowsAsync<ImportException>(() => scanner.RunAsync(options, false, preview.Report.Fingerprint, null, default));
        Assert.Equal("LibraryPlanChanged", stale.Code);
        Assert.Empty(await database.Games.ToArrayAsync());
        Assert.Empty(Directory.GetDirectories(root));

        var refreshed = await scanner.RunAsync(options, true, null, null, default);
        await scanner.RunAsync(options, false, refreshed.Report.Fingerprint, null, default);
        Assert.Equal(2, await database.Games.CountAsync());
        Assert.Equal(2, Directory.GetDirectories(root).Length);
    }

    [Fact]
    public async Task ImportArchivePreviewKeepsLibraryAndJobUntouchedAndBindsTheExactContents()
    {
        await using var fixture = new TestDatabase();
        await fixture.InitializeAsync();
        var root = fixture.Paths.RomDirectory;
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(fixture.Paths.DownloadDirectory);
        var archive = Path.Combine(fixture.Paths.DownloadDirectory, "example.zip");
        WriteArchive("original bytes");
        await using var scope = fixture.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var download = await ImportTests.SeedAsync(database, "nes");
        download.Game.Platform.ExtractArchives = true;
        await database.SaveChangesAsync();
        var importer = scope.ServiceProvider.GetRequiredService<ImportService>();

        var preview = Assert.IsType<LibraryOperationReport>(await importer.RunAsync(download.Id, archive, true, null, null, default));
        var file = Assert.Single(preview.Items);
        Assert.Equal("Example (USA).nes", file.Path);
        Assert.Equal("Import", file.Outcome);
        Assert.Empty(await database.GameFiles.ToArrayAsync());
        Assert.Empty(Directory.GetFileSystemEntries(root));
        Assert.False(File.Exists(Path.Combine(fixture.Paths.ConfigDirectory, "Imports", $"{download.Id}.json")));

        File.Delete(archive);
        WriteArchive("changed bytes");
        var stale = await Assert.ThrowsAsync<ImportException>(() => importer.RunAsync(download.Id, archive, false, preview.Fingerprint, null, default));
        Assert.Equal("LibraryPlanChanged", stale.Code);
        Assert.Empty(await database.GameFiles.ToArrayAsync());
        Assert.Empty(Directory.GetFiles(root, "*", SearchOption.AllDirectories));
        Assert.Equal(DownloadStatus.Completed, (await database.Downloads.AsNoTracking().SingleAsync()).Status);

        var refreshed = Assert.IsType<LibraryOperationReport>(await importer.RunAsync(download.Id, archive, true, null, null, default));
        await importer.RunAsync(download.Id, archive, false, refreshed.Fingerprint, null, default);
        Assert.Equal(DownloadStatus.Imported, (await database.Downloads.AsNoTracking().SingleAsync()).Status);
        Assert.Equal("changed bytes", await File.ReadAllTextAsync(Path.Combine(root, (await database.GameFiles.SingleAsync()).RelativePath)));

        void WriteArchive(string bytes)
        {
            using var zip = ZipFile.Open(archive, ZipArchiveMode.Create);
            using var writer = new StreamWriter(zip.CreateEntry("Example (USA).nes").Open());
            writer.Write(bytes);
        }
    }

    [Fact]
    public async Task ApiPersistsReportsAndAppliesAnExplicitPreview()
    {
        await using var api = new ApiFixture();
        using var client = await api.AuthorizedClientAsync();
        var root = Path.Combine(api.DirectoryPath, "roms");
        Directory.CreateDirectory(root);
        await File.WriteAllTextAsync(Path.Combine(root, "Library Game.nes"), "test data");
        using var anonymous = api.Client();
        using var unauthorized = await anonymous.PostAsJsonAsync("api/v1/system/library/runs", new LibraryRunRequest(new()));
        Assert.Equal(HttpStatusCode.Unauthorized, unauthorized.StatusCode);

        var preview = await RunAsync(new LibraryRunRequest(new()));
        Assert.Equal("PreviewReady", preview.Status);
        var items = await client.GetFromJsonAsync<LibraryOperationItem[]>($"api/v1/system/library/runs/{preview.Id}/items");
        Assert.Contains(items!, x => x is { Path: "Library Game.nes", Outcome: "Added" });
        await using var scope = api.Factory.Services.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.Equal(0, await database.GameFiles.CountAsync());

        var applied = await RunAsync(new LibraryRunRequest(PreviewId: preview.Id));
        Assert.Equal("Applied", applied.Status);
        Assert.Equal(1, await database.GameFiles.CountAsync());
        Assert.True(File.Exists(Path.Combine(api.DirectoryPath, "config", "LibraryRuns", $"{applied.Id:N}.ndjson")));
        var recent = await client.GetFromJsonAsync<LibraryRun[]>("api/v1/system/library/runs?limit=5");
        Assert.Contains(recent!, x => x.Id == applied.Id && x.Status == "Applied");
        Assert.Contains(recent!, x => x.Id == preview.Id && x.Status == "PreviewReady");

        async Task<LibraryRun> RunAsync(LibraryRunRequest request)
        {
            using var response = await client.PostAsJsonAsync("api/v1/system/library/runs", request);
            Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
            var run = Assert.IsType<LibraryRun>(await response.Content.ReadFromJsonAsync<LibraryRun>());
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            while (run.Status is "Queued" or "Running")
            {
                await Task.Delay(25, timeout.Token);
                run = Assert.IsType<LibraryRun>(await client.GetFromJsonAsync<LibraryRun>($"api/v1/system/library/runs/{run.Id}", timeout.Token));
            }
            return run;
        }
    }
}
