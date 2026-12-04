using System.IO.Compression;
using System.Text.Json;
using Ludus.Application.Verification;
using Ludus.Domain.Activity;
using Ludus.Domain.Common;
using Ludus.Domain.Configuration;
using Ludus.Domain.Integrations;
using Ludus.Domain.Library;
using Ludus.Infrastructure.Imports;
using Ludus.Infrastructure.Persistence;
using Ludus.Infrastructure.Verification;
using Ludus.Infrastructure.Workers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Ludus.Infrastructure.Tests;

public sealed class ImportTests
{
    [Fact]
    public void PathContainmentHandlesTheNativeRootAndSeparatesEqualityFromContainment()
    {
        var root = Path.GetPathRoot(Path.GetTempPath())!;
        var roms = Path.Combine(root, "roms");
        Assert.True(SafePaths.IsWithin(root, roms));
        Assert.True(SafePaths.IsWithin(roms, Path.Combine(roms, "game.nes")));
        Assert.False(SafePaths.IsWithin(roms, Path.Combine(root, "roms2", "game.nes")));
        Assert.False(SafePaths.IsWithin(root, root));
        Assert.False(SafePaths.IsWithin(roms, roms + Path.DirectorySeparatorChar));
        Assert.True(SafePaths.Overlaps(roms, roms + Path.DirectorySeparatorChar));
    }

    [Fact]
    public void FreeSpaceCheckAcceptsNewPathsOnTheRootFileSystem()
    {
        var root = new DirectoryInfo(Path.GetTempPath()).Root.FullName;
        var target = Path.Combine(root, $"ludus-{Guid.NewGuid():N}", "game.rom");

        FreeSpace.EnsureAvailable(target, bytesToWrite: 0, minimumFreeSpaceBytes: 0, skip: false);
    }

    [Fact]
    public async Task FreeSpaceCheckUsesCopySizeButDoesNotRejectSuccessfulHardlinks()
    {
        if (!OperatingSystem.IsWindows() && !OperatingSystem.IsLinux()) return;
        await using var fixture = new TestDatabase();
        Directory.CreateDirectory(fixture.Paths.RomDirectory);
        Directory.CreateDirectory(fixture.Paths.DownloadDirectory);
        var source = Path.Combine(fixture.Paths.DownloadDirectory, "source.rom");
        await File.WriteAllTextAsync(source, "content");
        var files = new AtomicFiles();
        var hardlinkTarget = Path.Combine(fixture.Paths.RomDirectory, "hardlink.rom");
        Assert.True(await files.StageAsync(source, hardlinkTarget, true, default, false, long.MaxValue));
        var copyTarget = Path.Combine(fixture.Paths.RomDirectory, "copy.rom");
        var error = await Assert.ThrowsAsync<ImportException>(() =>
            files.StageAsync(source, copyTarget, false, default, false, long.MaxValue));
        Assert.Equal("InsufficientFreeSpace", error.Code);
        Assert.False(File.Exists(copyTarget));
    }

    [Fact]
    public async Task ImportIsIdempotentRetainsSeedSourceAndRecyclesOnUpgrade()
    {
        await using var fixture = new TestDatabase();
        await fixture.InitializeAsync();
        Directory.CreateDirectory(fixture.Paths.RomDirectory);
        Directory.CreateDirectory(fixture.Paths.DownloadDirectory);
        await using var scope = fixture.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var download = await SeedAsync(database, "nes");
        var first = Path.Combine(fixture.Paths.DownloadDirectory, "Example (USA).nes");
        await File.WriteAllTextAsync(first, "first rom");
        var importer = scope.ServiceProvider.GetRequiredService<ImportService>();
        await importer.ImportAsync(download.Id, first, default);
        await importer.ImportAsync(download.Id, first, default);
        Assert.True(File.Exists(first));
        database.ChangeTracker.Clear();
        var original = await database.GameFiles.SingleAsync();
        Assert.Equal(80, original.Score);
        Assert.Equal("first rom", await File.ReadAllTextAsync(Path.Combine(fixture.Paths.RomDirectory, original.RelativePath)));
        var upgrade = new TrackedDownload
        {
            GameId = download.GameId, DownloadClientId = download.DownloadClientId, DownloadId = "upgrade", ReleaseGuid = "upgrade", ReleaseFingerprint = "upgrade",
            ReleaseTitle = "Example (Europe).nes", Score = 100, Status = DownloadStatus.Completed
        };
        database.Downloads.Add(upgrade);
        await database.SaveChangesAsync();
        var second = Path.Combine(fixture.Paths.DownloadDirectory, "Example (Europe).nes");
        await File.WriteAllTextAsync(second, "better rom");
        await importer.ImportAsync(upgrade.Id, second, default);
        database.ChangeTracker.Clear();
        Assert.Equal(100, (await database.GameFiles.SingleAsync()).Score);
        var recycled = Assert.Single(Directory.GetFiles(fixture.Paths.RecyclingDirectory, "*", SearchOption.AllDirectories));
        Assert.Equal("first rom", await File.ReadAllTextAsync(recycled));
        Assert.True(File.Exists(first));
        Assert.True(File.Exists(second));
        Assert.Equal(2, await database.History.CountAsync());
        Assert.Equal(HistoryEvent.Upgraded, (await database.History.OrderBy(x => x.Id).LastAsync()).Event);
        Assert.Empty(Directory.GetFiles(Path.Combine(fixture.Paths.ConfigDirectory, "Imports")));

        var unregisteredFolder = Path.Combine(fixture.Paths.RecyclingDirectory, upgrade.Id.ToString());
        Directory.CreateDirectory(unregisteredFolder);
        var foreignFile = Path.Combine(unregisteredFolder, "keep.txt");
        await File.WriteAllTextAsync(foreignFile, "belongs to someone else");
        var unregisteredManagedFolder = Path.Combine(RecyclingRegistry.ManagedRoot(fixture.Paths.RecyclingDirectory), download.Id.ToString());
        Directory.CreateDirectory(unregisteredManagedFolder);
        var foreignManagedFile = Path.Combine(unregisteredManagedFolder, "keep.txt");
        await File.WriteAllTextAsync(foreignManagedFile, "has no registration");
        var imported = await database.Downloads.SingleAsync(x => x.Id == upgrade.Id);
        imported.ImportedAtUtc = DateTime.UtcNow.AddDays(-30);
        (await database.Downloads.SingleAsync(x => x.Id == download.Id)).ImportedAtUtc = imported.ImportedAtUtc;
        await database.SaveChangesAsync();
        var cleanup = scope.ServiceProvider.GetServices<IAutomationTask>().Single(x => x.Kind == TaskKind.RecyclingCleanup);
        await cleanup.RunAsync(default);
        Assert.False(File.Exists(recycled));
        Assert.Equal("belongs to someone else", await File.ReadAllTextAsync(foreignFile));
        Assert.Equal("has no registration", await File.ReadAllTextAsync(foreignManagedFile));
    }

    [Fact]
    public async Task CueSetsAreCompleteAndMultiDiscPlaylistReferencesExistingDescriptors()
    {
        await using var fixture = new TestDatabase();
        await fixture.InitializeAsync();
        Directory.CreateDirectory(fixture.Paths.RomDirectory);
        var source = Path.Combine(fixture.Paths.DownloadDirectory, "job");
        Directory.CreateDirectory(source);
        for (var disc = 1; disc <= 2; disc++)
        {
            await File.WriteAllTextAsync(Path.Combine(source, $"Example (Disc {disc}).cue"), $"FILE \"track{disc}.bin\" BINARY\n TRACK 01 MODE2/2352\n");
            await File.WriteAllTextAsync(Path.Combine(source, $"track{disc}.bin"), $"disc {disc}");
        }
        await using var scope = fixture.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var download = await SeedAsync(database, "ps1");
        await scope.ServiceProvider.GetRequiredService<ImportService>().ImportAsync(download.Id, source, default);
        database.ChangeTracker.Clear();
        var files = await database.GameFiles.ToArrayAsync();
        Assert.Equal(5, files.Length);
        Assert.Equal(2, files.Count(x => x.Role == FileRole.Track));
        var playlist = Path.Combine(fixture.Paths.RomDirectory, Assert.Single(files, x => x.Role == FileRole.Playlist).RelativePath);
        foreach (var line in await File.ReadAllLinesAsync(playlist)) Assert.True(File.Exists(Path.Combine(Path.GetDirectoryName(playlist)!, line)));
    }

    [Fact]
    public async Task MissingCueTrackFailsBeforePublishingFiles()
    {
        await using var fixture = new TestDatabase();
        await fixture.InitializeAsync();
        Directory.CreateDirectory(fixture.Paths.RomDirectory);
        Directory.CreateDirectory(fixture.Paths.DownloadDirectory);
        var source = Path.Combine(fixture.Paths.DownloadDirectory, "Example.cue");
        await File.WriteAllTextAsync(source, "FILE \"missing.bin\" BINARY\n");
        await using var scope = fixture.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var download = await SeedAsync(database, "ps1");
        var exception = await Assert.ThrowsAsync<ImportException>(() => scope.ServiceProvider.GetRequiredService<ImportService>().ImportAsync(download.Id, source, default));
        Assert.True(exception.Permanent);
        Assert.Equal("MissingDiscTrack", exception.Code);
        Assert.Empty(await database.GameFiles.ToArrayAsync());
    }

    [Theory]
    [InlineData("Example (Europe).iso", "AmbiguousDiscReplacement")]
    [InlineData("Example (Europe) (Disc 1 of 3).iso", "IncompleteDiscRelease")]
    public async Task DiscUpgradePreservesExistingSetWhenReplacementIsAmbiguousOrIncomplete(string name, string expected)
    {
        await using var fixture = new TestDatabase();
        await fixture.InitializeAsync();
        Directory.CreateDirectory(fixture.Paths.RomDirectory);
        var source = Path.Combine(fixture.Paths.DownloadDirectory, "first");
        Directory.CreateDirectory(source);
        await File.WriteAllTextAsync(Path.Combine(source, "Example (USA) (Disc 1).iso"), "first disc");
        await File.WriteAllTextAsync(Path.Combine(source, "Example (USA) (Disc 2).iso"), "second disc");
        await using var scope = fixture.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var download = await SeedAsync(database, "ps1");
        var importer = scope.ServiceProvider.GetRequiredService<ImportService>();
        await importer.ImportAsync(download.Id, source, default);
        var replacement = Path.Combine(fixture.Paths.DownloadDirectory, name);
        await File.WriteAllTextAsync(replacement, "new disc");
        var upgrade = await AddUpgradeAsync(database, download, name);

        var error = await Assert.ThrowsAsync<ImportException>(() => importer.ImportAsync(upgrade.Id, replacement, default));

        Assert.Equal(expected, error.Code);
        Assert.Equal(3, await database.GameFiles.CountAsync());
        Assert.Empty(Directory.GetFiles(fixture.Paths.RecyclingDirectory, "*", SearchOption.AllDirectories));
        Assert.Equal(3, Directory.GetFiles(fixture.Paths.RomDirectory, "*", SearchOption.AllDirectories).Length);
    }

    [Fact]
    public async Task KnownBadDumpCannotReplaceAnExistingRom()
    {
        await using var fixture = new TestDatabase();
        await fixture.InitializeAsync();
        Directory.CreateDirectory(fixture.Paths.RomDirectory);
        Directory.CreateDirectory(fixture.Paths.DownloadDirectory);
        await using var scope = fixture.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var download = await SeedAsync(database, "nes");
        var importer = scope.ServiceProvider.GetRequiredService<ImportService>();
        var original = Path.Combine(fixture.Paths.DownloadDirectory, "Example (USA).nes");
        await File.WriteAllTextAsync(original, "original");
        await importer.ImportAsync(download.Id, original, default);
        var replacement = Path.Combine(fixture.Paths.DownloadDirectory, "Example (Europe).nes");
        await File.WriteAllTextAsync(replacement, "bad");
        await using var input = File.OpenRead(replacement);
        var hash = await new FileHasher().ComputeAsync(input);
        var xml = $"""<datafile><header><name>Test</name></header><game name="Example"><rom name="Example.nes" status="baddump" sha1="{hash.Sha1}"/></game></datafile>""";
        using var dat = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(xml));
        await scope.ServiceProvider.GetRequiredService<IDatImporter>().ImportAsync(download.Game.PlatformId, "test.dat", dat);
        var upgrade = await AddUpgradeAsync(database, download, "Example (Europe).nes");

        var error = await Assert.ThrowsAsync<ImportException>(() => importer.ImportAsync(upgrade.Id, replacement, default));

        Assert.Equal("KnownBadDump", error.Code);
        var old = await database.GameFiles.SingleAsync();
        Assert.Equal("original", await File.ReadAllTextAsync(Path.Combine(fixture.Paths.RomDirectory, old.RelativePath)));
        Assert.Empty(Directory.GetFiles(fixture.Paths.RecyclingDirectory, "*", SearchOption.AllDirectories));
    }

    [Theory]
    [InlineData(false, "TargetNameCollision")]
    [InlineData(true, "TargetPathTooLong")]
    public async Task ImportPreviewChecksTargetNamesWithoutTouchingMedia(bool longPath, string errorCode)
    {
        await using var fixture = new TestDatabase();
        await fixture.InitializeAsync();
        Directory.CreateDirectory(fixture.Paths.RomDirectory);
        Directory.CreateDirectory(fixture.Paths.DownloadDirectory);
        await using var scope = fixture.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var download = await SeedAsync(database, "nes");
        var settings = await database.AppSettings.SingleAsync();
        settings.RenameFiles = true;
        settings.NamingSchema = longPath ? new string('x', 260) + "/{Game Title}.{ext}" : "cafe\u0301/{Game Title}.{ext}";
        if (!longPath) Directory.CreateDirectory(Path.Combine(fixture.Paths.RomDirectory, "caf\u00e9"));
        await database.SaveChangesAsync();
        var path = Path.Combine(fixture.Paths.DownloadDirectory, "Example (USA).nes");
        await File.WriteAllTextAsync(path, "original");

        var error = await Assert.ThrowsAsync<ImportException>(() => scope.ServiceProvider.GetRequiredService<ImportService>()
            .RunAsync(download.Id, path, true, null, null, default));
        Assert.Equal(errorCode, error.Code);
        Assert.Empty(await database.GameFiles.ToArrayAsync());
        Assert.Empty(Directory.GetFiles(fixture.Paths.RomDirectory, "*", SearchOption.AllDirectories));
    }

    private static async Task<TrackedDownload> AddUpgradeAsync(AppDbContext database, TrackedDownload first, string name)
    {
        var upgrade = new TrackedDownload
        {
            GameId = first.GameId, DownloadClientId = first.DownloadClientId, DownloadId = "upgrade",
            ReleaseGuid = "upgrade", ReleaseFingerprint = "upgrade", ReleaseTitle = name, Score = 100, Status = DownloadStatus.Completed
        };
        database.Downloads.Add(upgrade);
        await database.SaveChangesAsync();
        return upgrade;
    }

    [Fact]
    public async Task ArchiveTraversalAndExpansionLimitsAreRejected()
    {
        await using var fixture = new TestDatabase();
        var archivePath = Path.Combine(fixture.Paths.ConfigDirectory, "bad.zip");
        using (var archive = ZipFile.Open(archivePath, ZipArchiveMode.Create))
        using (var writer = new StreamWriter(archive.CreateEntry("../escape.nes").Open())) await writer.WriteAsync("bad");
        var destination = Path.Combine(fixture.Paths.ConfigDirectory, "extract");
        var settings = new AppSettings { RecyclingBinPath = fixture.Paths.RecyclingDirectory, MaximumExtractedBytes = 4 };
        Assert.Equal("UnsafePath", (await Assert.ThrowsAsync<ImportException>(() => new ArchiveExtractor(new FileHasher()).ExtractAsync(archivePath, destination, settings, default))).Code);
        File.Delete(archivePath);
        using (var archive = ZipFile.Open(archivePath, ZipArchiveMode.Create))
        using (var writer = new StreamWriter(archive.CreateEntry("large.nes").Open())) await writer.WriteAsync(new string('a', 100));
        Assert.Equal("ArchiveSizeLimit", (await Assert.ThrowsAsync<ImportException>(() => new ArchiveExtractor(new FileHasher()).ExtractAsync(archivePath, destination, settings, default))).Code);
        Assert.False(File.Exists(Path.Combine(fixture.Paths.ConfigDirectory, "escape.nes")));
    }

    [Fact]
    public async Task ZipExtractionAndSwitchDlcStayOnTheExistingGame()
    {
        await using var fixture = new TestDatabase();
        await fixture.InitializeAsync();
        Directory.CreateDirectory(fixture.Paths.RomDirectory);
        Directory.CreateDirectory(fixture.Paths.DownloadDirectory);
        var archivePath = Path.Combine(fixture.Paths.DownloadDirectory, "dlc.zip");
        using (var archive = ZipFile.Open(archivePath, ZipArchiveMode.Create))
        using (var writer = new StreamWriter(archive.CreateEntry("Example [01007EF00011F001].nsp").Open())) await writer.WriteAsync("dlc data");
        await using var scope = fixture.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var download = await SeedAsync(database, "switch");
        download.Game.Platform.ExtractArchives = true;
        download.Game.BaseTitleId = "01007EF00011E000";
        await database.SaveChangesAsync();
        await scope.ServiceProvider.GetRequiredService<ImportService>().ImportAsync(download.Id, archivePath, default);
        database.ChangeTracker.Clear();
        Assert.Equal(1, await database.Games.CountAsync());
        var file = await database.GameFiles.SingleAsync();
        Assert.Equal(ContentKind.Dlc, file.ContentKind);
        Assert.Contains("DLC/01007EF00011F001", file.RelativePath);
        Assert.Equal(download.GameId, file.GameId);
        Assert.Equal(GameStatus.Missing, (await database.Games.SingleAsync()).Status);
    }

    [Fact]
    public async Task RemoteMappingsRequireBoundaryAndUseLongestHostMatch()
    {
        await using var fixture = new TestDatabase();
        var resolver = new RemotePathResolver(fixture.Paths);
        RemotePathMapping[] mappings =
        [
            new() { Host = "CLIENT", RemotePath = "/remote", LocalPath = fixture.Paths.DownloadDirectory },
            new() { Host = "client", RemotePath = "/remote/special", LocalPath = Path.Combine(fixture.Paths.DownloadDirectory, "mapped") }
        ];
        Assert.Equal(Path.Combine(fixture.Paths.DownloadDirectory, "mapped", "a.nes"), resolver.Resolve("client", "/remote/special/a.nes", mappings).Path);
        Assert.Throws<ImportException>(() => resolver.Resolve("client", "/remote-other/a.nes", mappings));
        Assert.Throws<ImportException>(() => resolver.Resolve("other", "/remote/a.nes", mappings));
        Assert.Throws<ImportException>(() => resolver.Resolve("client", "/remote/../secret", mappings));
    }

    [Fact]
    public async Task RealSevenZipFixtureExtractsWithManagedDecoder()
    {
        await using var fixture = new TestDatabase();
        var destination = Path.Combine(fixture.Paths.ConfigDirectory, "sevenzip");
        await new ArchiveExtractor(new FileHasher()).ExtractAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures", "EmptyStream.7z"), destination,
            new AppSettings { RecyclingBinPath = fixture.Paths.RecyclingDirectory }, default);
        Assert.NotEmpty(Directory.GetFiles(destination, "*", SearchOption.AllDirectories));
    }

    [Theory]
    [InlineData(DownloadStatus.Completed)]
    [InlineData(DownloadStatus.Importing)]
    public async Task RecoveryDoesNotDeletePublishedReplacementWithIdenticalHash(DownloadStatus status)
    {
        await using var fixture = new TestDatabase();
        await fixture.InitializeAsync();
        Directory.CreateDirectory(fixture.Paths.RomDirectory);
        Directory.CreateDirectory(fixture.Paths.DownloadDirectory);
        await using var scope = fixture.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var download = await SeedAsync(database, "nes");
        var source = Path.Combine(fixture.Paths.DownloadDirectory, "Example (USA).nes");
        await File.WriteAllTextAsync(source, "unchanged bytes");
        var importer = scope.ServiceProvider.GetRequiredService<ImportService>();
        await importer.ImportAsync(download.Id, source, default);
        database.ChangeTracker.Clear();
        var old = await database.GameFiles.SingleAsync();
        var upgrade = new TrackedDownload { GameId = download.GameId, DownloadClientId = download.DownloadClientId, DownloadId = "recovery",
            ReleaseGuid = "recovery", ReleaseFingerprint = "recovery", ReleaseTitle = "Example (Europe)", Status = status };
        database.Downloads.Add(upgrade);
        await database.SaveChangesAsync();
        var stage = Path.Combine(fixture.Paths.RomDirectory, ".ludus-staging", "recovery");
        Directory.CreateDirectory(stage);
        var recycledRelative = $"{upgrade.Id}/old.nes";
        var recycled = SafePaths.Within(fixture.Paths.RecyclingDirectory, recycledRelative);
        Directory.CreateDirectory(Path.GetDirectoryName(recycled)!);
        File.Copy(source, recycled);
        var replacement = new GameFile { GameId = download.GameId, RelativePath = old.RelativePath, OriginalFileName = old.OriginalFileName,
            ReleaseName = "Example (Europe)", FileGroupId = Guid.NewGuid(), Size = old.Size, Sha1 = old.Sha1, Md5 = old.Md5, Crc32 = old.Crc32, Score = 100,
            ImportedAtUtc = DateTime.UtcNow };
        var journal = new ImportJournal(upgrade.Id, download.GameId, fixture.Paths.RomDirectory, stage, fixture.Paths.RecyclingDirectory,
            [new ImportFile(replacement, "files/already-published")], [new RecycledFile(old.Id, old.RelativePath, recycledRelative, old.Sha1!)], true);
        await AtomicFiles.WriteJsonAsync(Path.Combine(fixture.Paths.ConfigDirectory, "Imports", $"{upgrade.Id}.json"), journal, default);
        await importer.RecoverPendingAsync(default);
        database.ChangeTracker.Clear();
        Assert.Equal(100, (await database.GameFiles.SingleAsync()).Score);
        Assert.Equal("unchanged bytes", await File.ReadAllTextAsync(Path.Combine(fixture.Paths.RomDirectory, old.RelativePath)));
        Assert.Equal(DownloadStatus.Imported, (await database.Downloads.SingleAsync(x => x.Id == upgrade.Id)).Status);
    }

    [Fact]
    public async Task HardlinksAndCopyFallbackHaveDifferentFileIdentity()
    {
        await using var fixture = new TestDatabase();
        var source = Path.Combine(fixture.Paths.ConfigDirectory, "source");
        var link = Path.Combine(fixture.Paths.ConfigDirectory, "link");
        var copy = Path.Combine(fixture.Paths.ConfigDirectory, "copy");
        await File.WriteAllTextAsync(source, "first");
        var operations = new AtomicFiles();
        Assert.True(await operations.StageAsync(source, link, true, default));
        Assert.False(await operations.StageAsync(source, copy, false, default));
        await File.WriteAllTextAsync(link, "second");
        Assert.Equal("second", await File.ReadAllTextAsync(source));
        Assert.Equal("first", await File.ReadAllTextAsync(copy));
    }

    [Theory]
    [InlineData("ps3", "PS3_GAME/PARAM.SFO", "PS3_GAME/USRDIR/EBOOT.BIN")]
    [InlineData("wii-u", "code/main.rpx", "content/assets/data.bin")]
    public async Task FolderGamesPreserveHierarchyAndUseReleaseQuality(string platform, string first, string second)
    {
        await using var fixture = new TestDatabase();
        await fixture.InitializeAsync();
        Directory.CreateDirectory(fixture.Paths.RomDirectory);
        var source = Path.Combine(fixture.Paths.DownloadDirectory, "folder-game");
        foreach (var relative in new[] { first, second })
        {
            var path = Path.Combine(source, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllTextAsync(path, relative);
        }
        await using var scope = fixture.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var download = await SeedAsync(database, platform);
        await scope.ServiceProvider.GetRequiredService<ImportService>().ImportAsync(download.Id, source, default);
        database.ChangeTracker.Clear();
        var imported = await database.GameFiles.ToArrayAsync();
        Assert.Equal(2, imported.Length);
        Assert.Single(imported, x => x.Role == FileRole.Rom);
        Assert.Equal(80, imported.Single(x => x.Role == FileRole.Rom).Score);
        Assert.Single(imported.Select(x => x.FileGroupId).Distinct());
        foreach (var relative in new[] { first, second })
        {
            var file = Assert.Single(imported, x => x.RelativePath.EndsWith(relative, StringComparison.Ordinal));
            Assert.Equal(relative, await File.ReadAllTextAsync(Path.Combine(fixture.Paths.RomDirectory, file.RelativePath)));
        }
    }

    [Fact]
    public async Task GdiImportsEveryReferencedTrackIncludingRawAudio()
    {
        await using var fixture = new TestDatabase();
        await fixture.InitializeAsync();
        Directory.CreateDirectory(fixture.Paths.RomDirectory);
        var source = Path.Combine(fixture.Paths.DownloadDirectory, "gdi-game");
        Directory.CreateDirectory(source);
        await File.WriteAllTextAsync(Path.Combine(source, "Example.gdi"), "2\n1 0 4 2352 track01.bin 0\n2 45000 0 2352 \"audio track.raw\" 0\n");
        using (var archive = ZipFile.Open(Path.Combine(source, "tracks.zip"), ZipArchiveMode.Create))
        using (var writer = new StreamWriter(archive.CreateEntry("track01.bin").Open())) await writer.WriteAsync("game bytes");
        await File.WriteAllTextAsync(Path.Combine(source, "audio track.raw"), "audio bytes");
        await using var scope = fixture.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var download = await SeedAsync(database, "dreamcast");
        download.Game.Platform.ExtractArchives = true;
        await database.SaveChangesAsync();
        await scope.ServiceProvider.GetRequiredService<ImportService>().ImportAsync(download.Id, source, default);
        database.ChangeTracker.Clear();
        var files = await database.GameFiles.ToArrayAsync();
        Assert.Equal(3, files.Length);
        Assert.Equal(2, files.Count(x => x.Role == FileRole.Track));
        Assert.Single(files.Select(x => x.FileGroupId).Distinct());
        var descriptor = Path.Combine(fixture.Paths.RomDirectory, files.Single(x => x.Role == FileRole.Descriptor).RelativePath);
        Assert.Equal(2, (await new DescriptorFiles().ReferencesAsync(descriptor, fixture.Paths.RomDirectory, default)).Count);
    }

    [Fact]
    public async Task CorruptedStoredZipIsRejectedByChecksum()
    {
        await using var fixture = new TestDatabase();
        var path = Path.Combine(fixture.Paths.ConfigDirectory, "corrupt.zip");
        using (var archive = ZipFile.Open(path, ZipArchiveMode.Create))
        using (var output = archive.CreateEntry("test.nes", CompressionLevel.NoCompression).Open())
            output.Write("unique-payload-for-crc"u8);
        var bytes = await File.ReadAllBytesAsync(path);
        var position = bytes.AsSpan().IndexOf("unique-payload-for-crc"u8);
        Assert.True(position >= 0);
        bytes[position] ^= 0x01;
        await File.WriteAllBytesAsync(path, bytes);
        var error = await Assert.ThrowsAsync<ImportException>(() => new ArchiveExtractor(new FileHasher()).ExtractAsync(path,
            Path.Combine(fixture.Paths.ConfigDirectory, "corrupt-extracted"), new AppSettings { RecyclingBinPath = fixture.Paths.RecyclingDirectory }, default));
        Assert.True(error.Permanent);
        Assert.Equal("ArchiveChecksumMismatch", error.Code);
    }

    internal static async Task<TrackedDownload> SeedAsync(AppDbContext database, string platformSlug)
    {
        var game = new Game { Title = "Example", SortTitle = "Example", ReleaseYear = 1995, Platform = await database.Platforms.SingleAsync(x => x.Slug == platformSlug),
            RootFolder = await database.RootFolders.SingleAsync(), QualityProfile = await database.QualityProfiles.SingleAsync() };
        var client = new DownloadClient { Name = "Test", BaseUrl = "http://client:8080", Kind = DownloadClientKind.QBittorrent };
        var download = new TrackedDownload
        {
            Game = game, DownloadClient = client, DownloadId = "first", ReleaseGuid = "first", ReleaseFingerprint = "first",
            ReleaseTitle = "Example (USA)", Score = 80, Status = DownloadStatus.Completed
        };
        database.Downloads.Add(download);
        await database.SaveChangesAsync();
        return download;
    }
}
