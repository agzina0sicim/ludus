using Ludus.Domain.Common;
using Ludus.Infrastructure.Library;
using Ludus.Infrastructure.Imports;
using Ludus.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Ludus.Infrastructure.Tests;

public sealed class LibrarySafetyTests
{
    [Theory]
    [InlineData("ps1", "cue", "FILE \"missing.bin\" BINARY\n TRACK 01 MODE2/2352\n", "MissingDiscTrack")]
    [InlineData("dreamcast", "gdi", "2\n1 0 4 2352 missing.bin 0\n", "MissingDiscTrack")]
    [InlineData("ps1", "m3u", "#EXTM3U\nmissing.chd\n", "MissingDiscTrack")]
    [InlineData("ps1", "cue", "FILE broken\n", "InvalidCue")]
    [InlineData("dreamcast", "gdi", "1\n2 malformed\n", "InvalidGdi")]
    [InlineData("ps1", "m3u", "https://example.invalid/track.chd\n", "UnsafePath")]
    public async Task BrokenSetsAreReportedAndNeverAvailable(string slug, string extension, string descriptor, string code)
    {
        await using var fixture = new TestDatabase();
        await fixture.InitializeAsync();
        Directory.CreateDirectory(fixture.Paths.RomDirectory);
        var relative = $"Incomplete Disc.{extension}";
        await File.WriteAllTextAsync(Path.Combine(fixture.Paths.RomDirectory, relative), descriptor);
        await using var scope = fixture.CreateScope();
        var services = scope.ServiceProvider;
        var database = services.GetRequiredService<AppDbContext>();
        var platform = await database.Platforms.SingleAsync(x => x.Slug == slug);

        var result = await services.GetRequiredService<LibraryScanner>().ScanAsync(null, platform.Id, default);

        Assert.Contains(result.Issues, issue => issue.Path == relative && issue.Code == code);
        Assert.Equal(GameStatus.Incomplete, (await database.Games.SingleAsync()).Status);
        var file = await database.GameFiles.SingleAsync();
        Assert.NotEqual(FileRole.Rom, file.Role);
        Assert.Equal(code, file.AvailabilityIssue);
    }

    [Fact]
    public async Task InvalidDiscRetainsReadableTrackAndRecoversWhenMissingTrackReturns()
    {
        await using var fixture = new TestDatabase();
        await fixture.InitializeAsync();
        var root = fixture.Paths.RomDirectory;
        Directory.CreateDirectory(root);
        await File.WriteAllTextAsync(Path.Combine(root, "Example.cue"),
            "FILE \"track.bin\" BINARY\n TRACK 01 MODE2/2352\nFILE \"audio.bin\" BINARY\n TRACK 02 AUDIO\n");
        await File.WriteAllTextAsync(Path.Combine(root, "track.bin"), "track data");
        await using var scope = fixture.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var scanner = scope.ServiceProvider.GetRequiredService<LibraryScanner>();
        var ps1 = await database.Platforms.SingleAsync(x => x.Slug == "ps1");

        await scanner.ScanAsync(null, ps1.Id, default);
        Assert.Equal(GameStatus.Incomplete, (await database.Games.AsNoTracking().SingleAsync()).Status);
        Assert.Equal(FileRole.Track, (await database.GameFiles.AsNoTracking().SingleAsync(x => x.RelativePath == "track.bin")).Role);

        await File.WriteAllTextAsync(Path.Combine(root, "audio.bin"), "audio");
        await scanner.ScanAsync(null, ps1.Id, default);
        Assert.Equal(GameStatus.Available, (await database.Games.AsNoTracking().SingleAsync()).Status);
        Assert.Empty(await database.GameFiles.Where(x => x.AvailabilityIssue != null).ToArrayAsync());
    }

    [Fact]
    public async Task LockedFilePreservesMissingStateAndScanContinues()
    {
        await using var fixture = new TestDatabase();
        await fixture.InitializeAsync();
        var root = fixture.Paths.RomDirectory;
        Directory.CreateDirectory(root);
        var old = Path.Combine(root, "Original.nes");
        await File.WriteAllTextAsync(old, "old");
        await using var scope = fixture.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var scanner = scope.ServiceProvider.GetRequiredService<LibraryScanner>();
        await scanner.ScanAsync(null, null, default);

        File.Delete(old);
        var locked = Path.Combine(root, "Locked.nes");
        await File.WriteAllTextAsync(locked, "locked");
        await File.WriteAllTextAsync(Path.Combine(root, "Readable.nes"), "readable");
        await using var handle = new FileStream(locked, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        var result = await scanner.ScanAsync(null, null, default);

        Assert.Contains(result.Issues, issue => issue.Path == "Locked.nes" && issue.Code == "StorageUnavailable");
        Assert.Equal(1, result.Added);
        Assert.Equal(0, result.Missing);
        Assert.Equal(2, await database.GameFiles.CountAsync());
    }

    [Fact]
    public async Task EmptyOrUnavailableRootDoesNotMarkPreviousFilesMissing()
    {
        await using var fixture = new TestDatabase();
        await fixture.InitializeAsync();
        var root = fixture.Paths.RomDirectory;
        Directory.CreateDirectory(root);
        var path = Path.Combine(root, "Original.nes");
        await File.WriteAllTextAsync(path, "old");
        await using var scope = fixture.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var scanner = scope.ServiceProvider.GetRequiredService<LibraryScanner>();
        await scanner.ScanAsync(null, null, default);

        File.Delete(path);
        Assert.Contains((await scanner.ScanAsync(null, null, default)).Issues, x => x.Code == "EmptyInventoryMissingPreserved");
        Directory.Delete(root);
        Assert.Contains((await scanner.ScanAsync(null, null, default)).Issues, x => x.Code == "PartialInventoryMissingPreserved");
        Assert.False((await database.GameFiles.SingleAsync()).Missing);
    }

    [Fact]
    public async Task InventorySkipsSymbolicLinksAndReadsOtherPaths()
    {
        await using var fixture = new TestDatabase();
        await fixture.InitializeAsync();
        var root = fixture.Paths.RomDirectory;
        Directory.CreateDirectory(root);
        var target = Path.Combine(fixture.Paths.ConfigDirectory, "private.nes");
        await File.WriteAllTextAsync(target, "outside the root");
        try { File.CreateSymbolicLink(Path.Combine(root, "Link.nes"), target); }
        catch (Exception exception) when (OperatingSystem.IsWindows() && exception is IOException or UnauthorizedAccessException)
        {
            return;
        }
        await File.WriteAllTextAsync(Path.Combine(root, "Readable.nes"), "inside the root");
        await using var scope = fixture.CreateScope();
        var scanner = scope.ServiceProvider.GetRequiredService<LibraryScanner>();

        var result = await scanner.ScanAsync(null, null, default);

        Assert.Contains(result.Issues, issue => issue.Path == "Link.nes" && issue.Code == "SymbolicLinksNotAllowed");
        Assert.Equal(1, result.Added);
    }

    [Fact]
    public async Task RootLocksAllowUnrelatedImportsAndMaintenanceWaitsForActiveWrites()
    {
        using var gates = new ImportGate();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var a = await gates.ForRootAsync(1, timeout.Token);
        using var b = await gates.ForRootAsync(2, timeout.Token);
        var exclusive = gates.ForAllRootsAsync(timeout.Token);
        Assert.False(exclusive.IsCompleted);
        a.Dispose();
        Assert.False(exclusive.IsCompleted);
        b.Dispose();
        using var all = await exclusive;
        var waiting = gates.ForRootAsync(3, timeout.Token);
        Assert.False(waiting.IsCompleted);
        all.Dispose();
        using var next = await waiting;
    }

    [Fact]
    public async Task FullScanDoesNotHoldWriteGateAndRejectsFilesChangedDuringPlanning()
    {
        await using var fixture = new TestDatabase();
        await fixture.InitializeAsync();
        var root = fixture.Paths.RomDirectory;
        Directory.CreateDirectory(root);
        var path = Path.Combine(root, "Concurrent.nes");
        await File.WriteAllTextAsync(path, "old");
        await using var scope = fixture.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var folderId = await database.RootFolders.Select(x => x.Id).SingleAsync();
        var scanner = scope.ServiceProvider.GetRequiredService<LibraryScanner>();
        var gate = scope.ServiceProvider.GetRequiredService<ImportGate>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var error = await Assert.ThrowsAsync<ImportException>(() => scanner.RunAsync(new(), false, null, async (item, token) =>
        {
            if (item.Outcome != "Added") return;
            using var write = await gate.ForRootAsync(folderId, token);
            await File.WriteAllTextAsync(path, "different on disk", token);
        }, timeout.Token));
        Assert.Equal("LibraryPlanChanged", error.Code);
        Assert.Empty(await database.GameFiles.ToArrayAsync());
    }

    [Fact]
    public async Task InventoryHoldsUnicodeAliasesAndKeepsOtherFiles()
    {
        await using var fixture = new TestDatabase();
        await fixture.InitializeAsync();
        var root = fixture.Paths.RomDirectory;
        Directory.CreateDirectory(root);
        await File.WriteAllTextAsync(Path.Combine(root, "Caf\u00e9.nes"), "one");
        await File.WriteAllTextAsync(Path.Combine(root, "Cafe\u0301.nes"), "two");
        await File.WriteAllTextAsync(Path.Combine(root, "Readable.nes"), "three");
        if (Directory.GetFiles(root).Length != 3) return;
        await using var scope = fixture.CreateScope();
        var scanner = scope.ServiceProvider.GetRequiredService<LibraryScanner>();
        var result = await scanner.ScanAsync(null, null, default);
        Assert.Equal(2, result.Issues.Count(x => x.Code == "PathNameCollision"));
        Assert.Equal(1, result.Added);
    }
}
