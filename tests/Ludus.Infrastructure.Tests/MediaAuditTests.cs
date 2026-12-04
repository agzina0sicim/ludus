using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Ludus.Application.Verification;
using Ludus.Domain.Common;
using Ludus.Domain.Configuration;
using Ludus.Infrastructure.Imports;
using Ludus.Infrastructure.Library;
using Ludus.Infrastructure.Persistence;
using Ludus.Infrastructure.Verification;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;

namespace Ludus.Infrastructure.Tests;

public sealed class MediaAuditTests
{
    [Fact]
    public async Task ScanVerifiesArchivePayloadInsteadOfArchiveBytesAndHoldsBrokenSets()
    {
        await using var fixture = new TestDatabase();
        await fixture.InitializeAsync();
        var root = fixture.Paths.RomDirectory;
        Directory.CreateDirectory(root);
        var good = Path.Combine(root, "Wrong title.zip");
        CreateZip(good, ("dump.nes", "payload"u8.ToArray()), ("notes.txt", "notes"u8.ToArray()));
        CreateZip(Path.Combine(root, "Missing Track.zip"), ("disc.cue", "FILE \"missing.bin\" BINARY\n TRACK 01 MODE2/2352\n"u8.ToArray()));
        await File.WriteAllTextAsync(Path.Combine(root, "Corrupt.zip"), "invalid container");
        await using var scope = fixture.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var nes = await database.Platforms.SingleAsync(x => x.Slug == "nes");
        await ImportDatAsync(scope.ServiceProvider, nes.Id, $"<game name='Canonical (USA)'><rom name='dump.nes' sha1='{Sha("payload"u8)}'/></game>");

        var result = await scope.ServiceProvider.GetRequiredService<LibraryScanner>().ScanAsync(null, nes.Id, default);

        var files = await database.GameFiles.Include(x => x.Game).ToArrayAsync();
        var file = Assert.Single(files, x => x.RelativePath == "Wrong title.zip");
        Assert.Equal("Canonical", file.Game.Title);
        Assert.Equal(GameStatus.Available, file.Game.Status);
        Assert.Equal(ContainerIntegrity.Valid, file.ContainerIntegrity);
        Assert.Equal(VerificationStatus.VerifiedGoodDump, file.VerificationStatus);
        Assert.Equal(VerificationStatus.Unverified, file.FileVerificationStatus);
        Assert.Equal(Sha(await File.ReadAllBytesAsync(good)), file.Sha1);
        Assert.All(files.Where(x => x.Id != file.Id), x =>
        {
            Assert.Equal(ContainerIntegrity.Invalid, x.ContainerIntegrity);
            Assert.Equal(GameStatus.Incomplete, x.Game.Status);
        });
        Assert.Contains(result.Issues, x => x is { Path: "Missing Track.zip", Code: "MissingDiscTrack" });
        Assert.Equal(3, Directory.GetFileSystemEntries(root).Length);
    }

    [Fact]
    public async Task SevenZipInspectionUsesRealFixtureWithoutExtractingFiles()
    {
        await using var fixture = new TestDatabase();
        var source = Path.Combine(AppContext.BaseDirectory, "Fixtures", "EmptyStream.7z");
        var settings = new AppSettings { RecyclingBinPath = fixture.Paths.RecyclingDirectory };
        var extractor = new ArchiveExtractor(new FileHasher());
        var destination = Path.Combine(fixture.Paths.ConfigDirectory, "comparison");

        var inspected = await extractor.InspectAsync(source, settings, default);

        Assert.NotEmpty(inspected);
        Assert.False(Directory.Exists(destination));
        await extractor.ExtractAsync(source, destination, settings, default);
        foreach (var member in inspected)
            Assert.Equal(member.Hashes.Sha1, Sha(await File.ReadAllBytesAsync(Path.Combine(destination, member.Name))));
    }

    [Fact]
    public async Task INesPayloadMatchesDatAndGameBoyHeaderResolvesTheSharedExtension()
    {
        await using var fixture = new TestDatabase();
        await fixture.InitializeAsync();
        var root = fixture.Paths.RomDirectory;
        Directory.CreateDirectory(root);
        var nesRom = new byte[16 + 16384];
        "NES\x1a"u8.CopyTo(nesRom);
        nesRom[4] = 1;
        nesRom[100] = 2;
        await File.WriteAllBytesAsync(Path.Combine(root, "Unsorted.nes"), nesRom);
        var gbc = new byte[32768];
        new byte[] { 0xCE, 0xED, 0x66, 0x66 }.CopyTo(gbc, 0x104);
        gbc[0x143] = 0x80;
        byte check = 0;
        foreach (var value in gbc[0x134..0x14D]) check = unchecked((byte)(check - value - 1));
        gbc[0x14D] = check;
        await File.WriteAllBytesAsync(Path.Combine(root, "Color Game.gb"), gbc);
        await using var scope = fixture.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var nes = await database.Platforms.SingleAsync(x => x.Slug == "nes");
        var gb = await database.Platforms.SingleAsync(x => x.Slug == "gb");
        var gbcPlatform = await database.Platforms.SingleAsync(x => x.Slug == "gbc");
        var logical = Sha(nesRom.AsSpan(16));
        await ImportDatAsync(scope.ServiceProvider, nes.Id, $"<game name='Correct Title'><rom name='game.nes' size='16384' sha1='{logical}'/></game>");

        await scope.ServiceProvider.GetRequiredService<LibraryScanner>().RunAsync(new(UnknownPlatformId: gb.Id), false, null, null, default);

        var all = await database.GameFiles.Include(x => x.Game).ToArrayAsync();
        var canonical = Assert.Single(all, file => file.Game.Title == "Correct Title");
        Assert.Equal(logical, canonical.ContentSha1);
        Assert.NotEqual(logical, canonical.Sha1);
        Assert.Equal(VerificationStatus.VerifiedGoodDump, canonical.VerificationStatus);
        Assert.Equal(gbcPlatform.Id, Assert.Single(all, file => file.RelativePath == "Color Game.gb").Game.PlatformId);
    }

    [Fact]
    public async Task CatalogDiskDigestsNeverMatchRawContainerBytes()
    {
        await using var fixture = new TestDatabase();
        await fixture.InitializeAsync();
        await using var scope = fixture.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var arcade = await database.Platforms.SingleAsync(x => x.Slug == "arcade");
        await using var data = new MemoryStream("same bytes"u8.ToArray());
        var hashes = await new FileHasher().ComputeAsync(data);
        await ImportDatAsync(scope.ServiceProvider, arcade.Id, $"<machine name='Disk title'><disk name='disc' sha1='{hashes.Sha1}'/></machine>");
        var verifier = scope.ServiceProvider.GetRequiredService<IDatVerifier>();
        var decoded = new DatProbe(arcade.Id, DatEntryKind.Disk, DatDigest.From(hashes));

        Assert.Equal(VerificationStatus.Unverified, (await verifier.VerifyAsync(arcade.Id, hashes)).Status);
        Assert.Equal(VerificationStatus.VerifiedGoodDump, (await verifier.VerifyBatchAsync([decoded]))[decoded].Status);
    }

    [Fact]
    public async Task ChdAndRvzRequireDecoderEvidenceAndReportCorruption()
    {
        var runner = new ScriptedDecoder();
        await using var fixture = new TestDatabase(services => services.AddSingleton<IDiscCommandRunner>(runner));
        await fixture.InitializeAsync();
        var root = fixture.Paths.RomDirectory;
        Directory.CreateDirectory(root);
        var registeredTool = Path.Combine(fixture.Paths.ConfigDirectory, "test-decoder");
        await File.WriteAllTextAsync(registeredTool, "test marker");
        var chd = new byte[128];
        "MComprHD"u8.CopyTo(chd);
        BinaryPrimitives.WriteUInt32BigEndian(chd.AsSpan(8), 124);
        BinaryPrimitives.WriteUInt32BigEndian(chd.AsSpan(12), 5);
        BinaryPrimitives.WriteUInt64BigEndian(chd.AsSpan(32), 2048);
        BinaryPrimitives.WriteUInt32BigEndian(chd.AsSpan(56), 2048);
        BinaryPrimitives.WriteUInt32BigEndian(chd.AsSpan(60), 2048);
        SHA1.HashData("decoded"u8).CopyTo(chd, 64);
        SHA1.HashData("decoded with metadata"u8).CopyTo(chd, 84);
        var chdPath = Path.Combine(root, "Sample.chd");
        await File.WriteAllBytesAsync(chdPath, chd);
        var iso = new byte[64];
        BinaryPrimitives.WriteUInt32BigEndian(iso.AsSpan(0x1C), 0xC2339F3D);
        runner.Iso = iso;
        var rvz = new byte[128];
        "RVZ\x01"u8.CopyTo(rvz);
        BinaryPrimitives.WriteUInt32BigEndian(rvz.AsSpan(12), 4);
        BinaryPrimitives.WriteUInt32BigEndian(rvz.AsSpan(72), 1);
        SHA1.HashData(rvz.AsSpan(72, 4)).CopyTo(rvz, 16);
        BinaryPrimitives.WriteUInt64BigEndian(rvz.AsSpan(36), (ulong)iso.Length);
        BinaryPrimitives.WriteUInt64BigEndian(rvz.AsSpan(44), (ulong)rvz.Length);
        SHA1.HashData(rvz.AsSpan(0, 52)).CopyTo(rvz, 52);
        var rvzPath = Path.Combine(root, "Sample.rvz");
        await File.WriteAllBytesAsync(rvzPath, rvz);
        var settings = new AppSettings { RecyclingBinPath = fixture.Paths.RecyclingDirectory, SkipFreeSpaceCheck = true };
        var defaults = new DiscInspector(fixture.Paths, new(null, null), runner, new FileHasher());
        var capable = new DiscInspector(fixture.Paths, new(registeredTool, registeredTool), runner, new FileHasher());

        Assert.Equal(ContainerIntegrity.Unchecked, (await defaults.InspectAsync(chdPath, chd, chd.Length, settings, default)).Container);
        Assert.Equal(ContainerIntegrity.Unchecked, (await defaults.InspectAsync(rvzPath, rvz, rvz.Length, settings, default)).Container);
        var chdEvidence = await capable.InspectAsync(chdPath, chd, chd.Length, settings, default);
        Assert.Equal(ContainerIntegrity.Valid, chdEvidence.Container);
        Assert.Equal(Sha("decoded with metadata"u8), Assert.Single(chdEvidence.Payloads).Digest.Sha1);
        var rvzEvidence = await capable.InspectAsync(rvzPath, rvz, rvz.Length, settings, default);
        Assert.Equal(ContainerIntegrity.Readable, rvzEvidence.Container);
        Assert.Equal("gamecube", rvzEvidence.PlatformSlug);
        Assert.Equal(Sha(iso), rvzEvidence.ContentSha1);
        Assert.Empty(Directory.GetFileSystemEntries(Path.Combine(fixture.Paths.ConfigDirectory, "DiscVerification")));
        rvz[44]++;
        Assert.Equal(ContainerIntegrity.Invalid, (await capable.InspectAsync(rvzPath, rvz, rvz.Length, settings, default)).Container);
        Assert.Equal("ChdVerificationFailed", (await new DiscInspector(fixture.Paths, new(registeredTool, null),
            new ScriptedDecoder { ChdOutput = "Raw SHA1 verification successful!\n" }, new FileHasher())
            .InspectAsync(chdPath, chd, chd.Length, settings, default)).Issue);
    }

    [Fact]
    public async Task PersistentHashCacheSkipsUnchangedBytesAndBatchesDatLookups()
    {
        var hasher = new CountingHasher();
        var batches = new List<int>();
        await using var fixture = new TestDatabase(services =>
        {
            services.AddSingleton<IFileHasher>(hasher);
            services.AddScoped<DatVerifier>();
            services.AddScoped<IDatVerifier>(sp => new CountingVerifier(sp.GetRequiredService<DatVerifier>(), batches));
        });
        await fixture.InitializeAsync();
        var root = fixture.Paths.RomDirectory;
        Directory.CreateDirectory(root);
        for (var index = 0; index < 129; index++)
            await File.WriteAllTextAsync(Path.Combine(root, $"Title {index}.nes"), index.ToString("D3", System.Globalization.CultureInfo.InvariantCulture));
        await using (var initial = fixture.CreateScope())
            await initial.ServiceProvider.GetRequiredService<LibraryScanner>().ScanAsync(null, null, default);
        Assert.Equal(129, hasher.Reads);
        Assert.Equal(new[] { 64, 64, 1 }, batches);
        await using var later = fixture.CreateScope();
        var scanner = later.ServiceProvider.GetRequiredService<LibraryScanner>();
        await scanner.ScanAsync(null, null, default);
        Assert.Equal(129, hasher.Reads);

        var changed = Path.Combine(root, "Title 0.nes");
        await File.WriteAllTextAsync(changed, "new");
        File.SetLastWriteTimeUtc(changed, DateTime.UtcNow.AddMinutes(-1));
        await scanner.ScanAsync(null, null, default);
        Assert.Equal(130, hasher.Reads);

        await scanner.RunAsync(new(FullVerification: true), false, null, null, default);
        Assert.Equal(259, hasher.Reads);
    }

    [Fact]
    public async Task AuditFindsDuplicatePayloadAndMissingDiscAndCatalogEntry()
    {
        await using var fixture = new TestDatabase();
        await fixture.InitializeAsync();
        var root = fixture.Paths.RomDirectory;
        Directory.CreateDirectory(root);
        var first = Path.Combine(root, "Game (Disc 1 of 2).iso");
        await File.WriteAllTextAsync(first, "one");
        await File.WriteAllTextAsync(Path.Combine(root, "Copy (Disc 1 of 2).iso"), "one");
        await using var scope = fixture.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var platform = await database.Platforms.SingleAsync(x => x.Slug == "ps1");
        await ImportDatAsync(scope.ServiceProvider, platform.Id, $"<game name='Game (Disc 1 of 2)'><rom name='part1.iso' sha1='{Sha("one"u8)}'/><rom name='part2.iso' sha1='{Sha("two"u8)}'/></game>");
        await scope.ServiceProvider.GetRequiredService<LibraryScanner>().ScanAsync(null, platform.Id, default);
        var audit = scope.ServiceProvider.GetRequiredService<LibraryAudit>();
        var gameId = await database.Games.Select(x => x.Id).SingleAsync();
        var report = await audit.GameAsync(gameId, default);

        Assert.Equal(GameStatus.Incomplete, report.Availability);
        Assert.Equal(2, Assert.Single(report.MissingDiscs));
        Assert.Equal("part2.iso", Assert.Single(Assert.Single(report.Catalogs).Missing));
        var duplicates = Assert.Single((await audit.DuplicatesAsync(0, 25, default)).Items);
        Assert.Equal(2, duplicates.Files);
        Assert.Equal(2, (await audit.DuplicateMembersAsync(platform.Id, duplicates.Sha1, 0, 25, default)).Total);
    }

    [Fact]
    public async Task MigrationPreservesExistingDatRowsAsRomEntries()
    {
        await using var fixture = new TestDatabase();
        await fixture.InitializeAsync();
        await using var scope = fixture.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var migrator = database.GetService<IMigrator>();
        var previous = database.Database.GetMigrations().Reverse().Skip(1).First();
        await migrator.MigrateAsync(previous);
        var platform = await database.Platforms.FirstAsync(x => x.Slug == "nes");
        await database.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "DatFiles" ("Id","Version","CreatedAtUtc","UpdatedAtUtc","PlatformId","Name","FileName","Sha256","Enabled","ImportedAtUtc")
            VALUES (100,'00000000-0000-0000-0000-000000000000','2020-01-01','2020-01-01',{platform.Id},'Existing','existing.dat',{'a'.ToString().PadLeft(64,'a')},1,'2020-01-01');
            INSERT INTO "DatGames" ("Id","Version","CreatedAtUtc","UpdatedAtUtc","DatFileId","Name")
            VALUES (100,'00000000-0000-0000-0000-000000000000','2020-01-01','2020-01-01',100,'Original game');
            INSERT INTO "DatRoms" ("Id","Version","CreatedAtUtc","UpdatedAtUtc","DatGameId","Name")
            VALUES (100,'00000000-0000-0000-0000-000000000000','2020-01-01','2020-01-01',100,'original.nes');
            """);

        await migrator.MigrateAsync();

        var existing = await database.DatRoms.SingleAsync(x => x.Id == 100);
        Assert.Equal(DatEntryKind.Rom, existing.Kind);
        Assert.Equal("original.nes", existing.Name);
    }

    private static async Task ImportDatAsync(IServiceProvider services, long platform, string game)
    {
        using var content = new MemoryStream(Encoding.UTF8.GetBytes("<datafile>" + game + "</datafile>"));
        await services.GetRequiredService<IDatImporter>().ImportAsync(platform, "catalog.dat", content);
    }

    private static void CreateZip(string path, params (string Name, byte[] Contents)[] files)
    {
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var file in files)
        {
            using var stream = zip.CreateEntry(file.Name).Open();
            stream.Write(file.Contents);
        }
    }

    private static string Sha(ReadOnlySpan<byte> bytes) => Convert.ToHexStringLower(SHA1.HashData(bytes));

    private sealed class ScriptedDecoder : IDiscCommandRunner
    {
        public byte[] Iso { get; set; } = [];
        public string ChdOutput { get; init; } = "Raw SHA1 verification successful!\nOverall SHA1 verification successful!\n";

        public async Task<DiscCommandResult> RunAsync(string executable, IReadOnlyList<string> arguments, string workingDirectory,
            string? outputFile, long outputLimit, CancellationToken cancellationToken)
        {
            Assert.True(Path.IsPathFullyQualified(executable));
            if (outputFile is null)
            {
                Assert.Equal("verify", arguments[0]);
                Assert.DoesNotContain("--fix", arguments);
                return new(0, ChdOutput, "");
            }
            Assert.Equal("convert", arguments[0]);
            Assert.Contains("--user", arguments);
            Assert.Equal(Iso.Length, outputLimit);
            await File.WriteAllBytesAsync(outputFile, Iso, cancellationToken);
            return new(0, "", "");
        }
    }

    private sealed class CountingHasher : IFileHasher
    {
        private readonly FileHasher actual = new();
        public int Reads { get; private set; }
        public Task<FileHashes> ComputeAsync(Stream stream, CancellationToken cancellationToken = default, long maximumBytes = long.MaxValue)
        {
            Reads++;
            return actual.ComputeAsync(stream, cancellationToken, maximumBytes);
        }
    }

    private sealed class CountingVerifier(IDatVerifier actual, List<int> sizes) : IDatVerifier
    {
        public Task<VerificationResult> VerifyAsync(long platformId, FileHashes hashes, string? expectedCanonicalName = null,
            CancellationToken cancellationToken = default) => actual.VerifyAsync(platformId, hashes, expectedCanonicalName, cancellationToken);

        public Task<IReadOnlyDictionary<DatProbe, VerificationResult>> VerifyBatchAsync(IEnumerable<DatProbe> probes,
            CancellationToken cancellationToken = default)
        {
            var group = probes.Distinct().ToArray();
            sizes.Add(group.Length);
            return actual.VerifyBatchAsync(group, cancellationToken);
        }
    }
}
