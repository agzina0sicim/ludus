using System.Text.Json;
using Ludus.Domain.Activity;
using Ludus.Domain.Common;
using Ludus.Domain.Integrations;
using Ludus.Domain.Library;
using Ludus.Domain.Profiles;
using Ludus.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;

namespace Ludus.Infrastructure.Tests;

public sealed class DatabaseTests
{
    [Fact]
    public async Task MigrationCreatesCompleteSchemaInWalMode()
    {
        await using var fixture = new TestDatabase();
        await fixture.InitializeAsync();
        await using var scope = fixture.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        Assert.Equal(database.Database.GetMigrations(), await database.Database.GetAppliedMigrationsAsync());
        Assert.Empty(await database.Database.GetPendingMigrationsAsync());
        Assert.False(database.Database.HasPendingModelChanges());
        Assert.Equal(22, await database.Platforms.CountAsync());
        Assert.Equal(6, await database.CustomFormats.CountAsync());
        Assert.Equal(Enum.GetValues<TaskKind>().Length, await database.ScheduledTasks.CountAsync());
        Assert.False((await database.ScheduledTasks.SingleAsync(x => x.Kind == TaskKind.ProwlarrSync)).Enabled);
        Assert.Equal(2, await database.MetadataProviders.CountAsync());
        Assert.Equal(fixture.Paths.RomDirectory, (await database.RootFolders.SingleAsync()).Path);
        Assert.False(Directory.Exists(fixture.Paths.RomDirectory));
        Assert.False(Directory.Exists(fixture.Paths.DownloadDirectory));

        await database.Database.OpenConnectionAsync();
        await using var command = database.Database.GetDbConnection().CreateCommand();
        command.CommandText = "PRAGMA journal_mode;";
        Assert.Equal("wal", await command.ExecuteScalarAsync());
        command.CommandText = "PRAGMA foreign_keys;";
        Assert.Equal(1L, await command.ExecuteScalarAsync());
        command.CommandText = "PRAGMA integrity_check;";
        Assert.Equal("ok", await command.ExecuteScalarAsync());
    }

    [Fact]
    public async Task RestartPreservesApiKeyUsernamePasswordHashAndUserConfiguration()
    {
        await using var fixture = new TestDatabase();
        await fixture.InitializeAsync();
        string apiKey;
        string passwordHash;
        await using (var scope = fixture.CreateScope())
        {
            var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var settings = await database.AppSettings.SingleAsync();
            settings.MetadataLanguage = "fr";
            var profile = await database.QualityProfiles.SingleAsync();
            profile.UpgradeUntilScore = 250;
            var security = await database.SecuritySettings.SingleAsync();
            apiKey = fixture.Secrets.Unprotect(security.ApiKey);
            security.Username = "existing-administrator";
            security.PasswordHash = new PasswordHasher<string>().HashPassword(security.Username, "existing password remains unchanged");
            security.AccountSetupMode = AccountSetupMode.Complete;
            passwordHash = security.PasswordHash;
            Assert.Equal(64, apiKey.Length);
            await database.SaveChangesAsync();
        }

        await fixture.InitializeAsync();
        await using var secondScope = fixture.CreateScope();
        var reopened = secondScope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.Equal("fr", (await reopened.AppSettings.SingleAsync()).MetadataLanguage);
        Assert.Equal(250, (await reopened.QualityProfiles.SingleAsync()).UpgradeUntilScore);
        var reopenedSecurity = await reopened.SecuritySettings.SingleAsync();
        Assert.Equal(apiKey, fixture.Secrets.Unprotect(reopenedSecurity.ApiKey));
        Assert.Equal("existing-administrator", reopenedSecurity.Username);
        Assert.Equal(passwordHash, reopenedSecurity.PasswordHash);
        Assert.Equal(22, await reopened.Platforms.CountAsync());
    }

    [Fact]
    public async Task StoredCredentialsAreEncryptedAndNotSerialized()
    {
        await using var fixture = new TestDatabase();
        await fixture.InitializeAsync();
        await using var scope = fixture.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        const string password = "secret-only-for-persistence-test";
        database.DownloadClients.Add(new DownloadClient
        {
            Name = "Test client", BaseUrl = "http://127.0.0.1:9091", Kind = DownloadClientKind.Transmission,
            Password = fixture.Secrets.Protect(password)
        });
        await database.SaveChangesAsync();
        database.ChangeTracker.Clear();
        var stored = (await database.DownloadClients.SingleAsync()).Password!;
        Assert.Equal(password, fixture.Secrets.Unprotect(stored));
        Assert.DoesNotContain(password, JsonSerializer.Serialize(stored));
        Assert.DoesNotContain(stored.Ciphertext, JsonSerializer.Serialize(stored));
        Assert.Equal("[REDACTED]", stored.ToString());

        await database.Database.OpenConnectionAsync();
        await using var command = database.Database.GetDbConnection().CreateCommand();
        command.CommandText = "SELECT Password FROM DownloadClients;";
        var persisted = Assert.IsType<string>(await command.ExecuteScalarAsync());
        Assert.NotEqual(password, persisted);
        Assert.Equal(stored.Ciphertext, persisted);
        Assert.NotEmpty(Directory.GetFiles(fixture.Paths.KeysDirectory, "*.xml"));
    }

    [Fact]
    public async Task PersistedKeyRingDecryptsSecretsFromAnEarlierProcess()
    {
        await using var fixture = new TestDatabase();
        await fixture.InitializeAsync();
        var secret = fixture.Secrets.Protect("cross-process-credential");
        await using var independentServices = new ServiceCollection().AddLogging().AddInfrastructure(fixture.Paths).BuildServiceProvider();
        var protector = independentServices.GetRequiredService<Ludus.Application.Security.ISecretProtector>();
        Assert.Equal("cross-process-credential", protector.Unprotect(secret));
    }

    [Fact]
    public async Task OptimisticConcurrencyRejectsLostUpdates()
    {
        await using var fixture = new TestDatabase();
        await fixture.InitializeAsync();
        await using var firstScope = fixture.CreateScope();
        await using var secondScope = fixture.CreateScope();
        var first = firstScope.ServiceProvider.GetRequiredService<AppDbContext>();
        var second = secondScope.ServiceProvider.GetRequiredService<AppDbContext>();
        var firstSettings = await first.AppSettings.SingleAsync();
        var secondSettings = await second.AppSettings.SingleAsync();
        firstSettings.InstanceName = "First change";
        await first.SaveChangesAsync();
        secondSettings.InstanceName = "Lost update";
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => second.SaveChangesAsync());
    }

    [Fact]
    public async Task RootFolderAndProfileCannotBeDeletedWhileReferenced()
    {
        await using var fixture = new TestDatabase();
        await fixture.InitializeAsync();
        await using var scope = fixture.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var game = await AddGameAsync(database);
        await Assert.ThrowsAsync<Microsoft.Data.Sqlite.SqliteException>(() =>
            database.RootFolders.Where(x => x.Id == game.RootFolderId).ExecuteDeleteAsync());
        await Assert.ThrowsAsync<Microsoft.Data.Sqlite.SqliteException>(() =>
            database.QualityProfiles.Where(x => x.Id == game.QualityProfileId).ExecuteDeleteAsync());
    }

    [Theory]
    [InlineData("../escape.nes")]
    [InlineData("/absolute.nes")]
    [InlineData("C:/absolute.nes")]
    [InlineData("game/../../escape.nes")]
    [InlineData("game\\escape.nes")]
    public async Task FilePathsMustStayRelativeToRootFolder(string path)
    {
        await using var fixture = new TestDatabase();
        await fixture.InitializeAsync();
        await using var scope = fixture.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var game = await AddGameAsync(database);
        database.GameFiles.Add(new GameFile
        {
            GameId = game.Id, RelativePath = path, OriginalFileName = "game.nes", ReleaseName = "Example (Europe)",
            FileGroupId = Guid.NewGuid(), ImportedAtUtc = DateTime.UtcNow
        });
        await Assert.ThrowsAsync<DbUpdateException>(() => database.SaveChangesAsync());
    }

    [Fact]
    public async Task DownloadCategoryCannotEscapeLudus()
    {
        await using var fixture = new TestDatabase();
        await fixture.InitializeAsync();
        await using var scope = fixture.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        database.DownloadClients.Add(new DownloadClient { Name = "Wrong category", BaseUrl = "http://localhost:8081", Category = "radarr" });
        await Assert.ThrowsAsync<DbUpdateException>(() => database.SaveChangesAsync());
    }

    [Fact]
    public async Task InvalidCutoffAndCredentialFreeFormsLoginAreRejected()
    {
        await using var fixture = new TestDatabase();
        await fixture.InitializeAsync();
        await using var scope = fixture.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var profile = await database.QualityProfiles.SingleAsync();
        profile.MinimumScore = profile.UpgradeUntilScore + 1;
        await Assert.ThrowsAsync<DbUpdateException>(() => database.SaveChangesAsync());
        database.ChangeTracker.Clear();
        (await database.SecuritySettings.SingleAsync()).AccountSetupMode = AccountSetupMode.Complete;
        await Assert.ThrowsAsync<DbUpdateException>(() => database.SaveChangesAsync());
    }

    [Fact]
    public async Task CooldownRequiresExpiryAndPermanentBlockForbidsExpiry()
    {
        await using var fixture = new TestDatabase();
        await fixture.InitializeAsync();
        await using var scope = fixture.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var game = await AddGameAsync(database);
        var block = new ReleaseBlock
        {
            GameId = game.Id, ReleaseFingerprint = "example-release", ReleaseTitle = "Example", ReasonCode = "network",
            Kind = BlockKind.Cooldown
        };
        database.ReleaseBlocks.Add(block);
        await Assert.ThrowsAsync<DbUpdateException>(() => database.SaveChangesAsync());
        block.ExpiresAtUtc = DateTime.UtcNow.AddDays(7);
        await database.SaveChangesAsync();
        block.Kind = BlockKind.Permanent;
        await Assert.ThrowsAsync<DbUpdateException>(() => database.SaveChangesAsync());
        block.ExpiresAtUtc = null;
        await database.SaveChangesAsync();
    }

    [Fact]
    public async Task JsonCollectionsTrackInPlaceChangesAndDatesRoundTripAsUtc()
    {
        await using var fixture = new TestDatabase();
        await fixture.InitializeAsync();
        await using var scope = fixture.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var platform = await database.Platforms.SingleAsync(x => x.Slug == "nes");
        platform.AllowedExtensions.Add(".fds");
        await database.SaveChangesAsync();
        database.ChangeTracker.Clear();
        platform = await database.Platforms.SingleAsync(x => x.Slug == "nes");
        Assert.Contains(".fds", platform.AllowedExtensions);
        Assert.Equal(DateTimeKind.Utc, platform.CreatedAtUtc.Kind);
        Assert.Equal(DateTimeKind.Utc, platform.UpdatedAtUtc.Kind);
    }

    [Fact]
    public async Task MigrationCanBeRolledBackAndReapplied()
    {
        await using var fixture = new TestDatabase();
        await fixture.InitializeAsync();
        await using (var scope = fixture.CreateScope())
        {
            var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await database.GetService<IMigrator>().MigrateAsync("0");
            Assert.Empty(await database.Database.GetAppliedMigrationsAsync());
        }

        await fixture.InitializeAsync();
        await using var newScope = fixture.CreateScope();
        Assert.Equal(22, await newScope.ServiceProvider.GetRequiredService<AppDbContext>().Platforms.CountAsync());
    }

    [Fact]
    public async Task AccountTokenRemovalMigrationPreservesExistingAccountCredentials()
    {
        await using var fixture = new TestDatabase();
        await fixture.InitializeAsync();
        await using var scope = fixture.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var security = await database.SecuritySettings.SingleAsync();
        security.Username = "preserved-administrator";
        security.PasswordHash = new PasswordHasher<string>().HashPassword(security.Username, "preserved password hash 2026");
        security.AccountSetupMode = AccountSetupMode.Complete;
        await database.SaveChangesAsync();
        var originalHash = security.PasswordHash;
        var originalApiKey = security.ApiKey.Ciphertext;

        var migrator = database.GetService<IMigrator>();
        await migrator.MigrateAsync("20261127142041_LudusSettingsExpansion");
        await database.Database.ExecuteSqlRawAsync("UPDATE SecuritySettings SET SetupTokenHash = 'obsolete-token-hash'");
        await migrator.MigrateAsync();
        database.ChangeTracker.Clear();

        security = await database.SecuritySettings.AsNoTracking().SingleAsync();
        Assert.Equal("preserved-administrator", security.Username);
        Assert.Equal(originalHash, security.PasswordHash);
        Assert.Equal(originalApiKey, security.ApiKey.Ciphertext);
        Assert.DoesNotContain("SetupTokenHash", await SecuritySettingsColumnNamesAsync(database));
    }

    [Fact]
    public async Task AccountTokenRemovalMigrationKeepsApiKeyOnlyInstallationLocked()
    {
        await using var fixture = new TestDatabase();
        await fixture.InitializeAsync();
        await using var scope = fixture.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var security = await database.SecuritySettings.SingleAsync();
        security.AccountSetupMode = AccountSetupMode.LegacyProtected;
        var originalApiKey = security.ApiKey.Ciphertext;
        await database.SaveChangesAsync();

        var migrator = database.GetService<IMigrator>();
        await migrator.MigrateAsync("20261127142041_LudusSettingsExpansion");
        await database.Database.ExecuteSqlRawAsync("UPDATE SecuritySettings SET SetupTokenHash = 'obsolete-token-hash'");
        await migrator.MigrateAsync();
        database.ChangeTracker.Clear();

        security = await database.SecuritySettings.AsNoTracking().SingleAsync();
        Assert.Equal(AccountSetupMode.LegacyProtected, security.AccountSetupMode);
        Assert.Null(security.Username);
        Assert.Null(security.PasswordHash);
        Assert.Equal(originalApiKey, security.ApiKey.Ciphertext);
        Assert.DoesNotContain("SetupTokenHash", await SecuritySettingsColumnNamesAsync(database));
    }

    [Theory]
    [InlineData("Light")]
    [InlineData("Auto")]
    public async Task SettingsMigrationDropsObsoleteColumnsAndPreservesDateAndTimeFormats(string legacyTheme)
    {
        await using var fixture = new TestDatabase();
        await fixture.InitializeAsync();
        await using var scope = fixture.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var migrator = database.GetService<IMigrator>();
        await migrator.MigrateAsync("20261127182239_RemoveAccountSetupToken");
        var settings = await database.AppSettings.SingleAsync();
        settings.InstanceName = "Existing library";
        settings.ShortDateFormat = "yyyy-MM-dd";
        settings.Use12HourTime = true;
        await database.SaveChangesAsync();
        await database.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE "AppSettings" SET "FirstDayOfWeek" = 0, "CalendarHeaderFormat" = 'LongWeekday', "Theme" = {legacyTheme};
            """);

        await migrator.MigrateAsync();
        settings = await database.AppSettings.AsNoTracking().SingleAsync();

        Assert.Equal("Existing library", settings.InstanceName);
        Assert.Equal("yyyy-MM-dd", settings.ShortDateFormat);
        Assert.True(settings.Use12HourTime);
        var columns = await database.Database
            .SqlQueryRaw<string>("SELECT name AS Value FROM pragma_table_info('AppSettings')")
            .ToListAsync();
        Assert.DoesNotContain("FirstDayOfWeek", columns);
        Assert.DoesNotContain("CalendarHeaderFormat", columns);
        Assert.DoesNotContain("Theme", columns);
    }

    [Fact]
    public async Task LegacyGlobalProfilesAreClonedPerUsedPlatformWithoutLosingScores()
    {
        await using var fixture = new TestDatabase();
        await using var scope = fixture.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var migrator = database.GetService<IMigrator>();
        await migrator.MigrateAsync("20261122094634_DownloadAutomation");
        var now = DateTime.UtcNow.ToString("O");
        var version = Guid.NewGuid();
        await database.Database.ExecuteSqlInterpolatedAsync($$"""
            INSERT INTO "Platforms" ("Id", "Name", "Slug", "AccentColor", "Monitored", "SupportsFolderGames", "ExtractArchives",
                "PrimaryMetadataProvider", "MetadataFallbackEnabled", "IgdbPlatformId", "ScreenScraperSystemId", "AllowedExtensions",
                "TorznabCategories", "CreatedAtUtc", "UpdatedAtUtc", "Version") VALUES
                (1, 'SNES', 'snes', '#111111', 1, 0, 1, 'Igdb', 1, NULL, NULL, '[".sfc"]', '[1000]', {{now}}, {{now}}, {{version}}),
                (2, 'Mega Drive', 'mega-drive', '#222222', 1, 0, 1, 'Igdb', 1, NULL, NULL, '[".md"]', '[1000]', {{now}}, {{now}}, {{version}});
            INSERT INTO "RootFolders" ("Id", "Name", "Path", "LastScanAtUtc", "CreatedAtUtc", "UpdatedAtUtc", "Version")
                VALUES (1, 'ROMs', 'C:\\roms', NULL, {{now}}, {{now}}, {{version}});
            INSERT INTO "QualityProfiles" ("Id", "Name", "MinimumScore", "AllowUpgrades", "UpgradeUntilScore", "AllowedRegions",
                "ExcludedRegions", "RejectBeta", "RejectDemo", "RejectPrototype", "AllowUpdates", "AllowDlc", "CreatedAtUtc", "UpdatedAtUtc", "Version") VALUES
                (10, 'Deutsch', 0, 1, 100, '[]', '[]', 1, 1, 1, 1, 1, {{now}}, {{now}}, {{version}}),
                (11, 'Unbenutzt', 0, 1, 100, '[]', '[]', 1, 1, 1, 1, 1, {{now}}, {{now}}, {{version}});
            INSERT INTO "CustomFormats" ("Id", "Name", "MatchMode", "CreatedAtUtc", "UpdatedAtUtc", "Version")
                VALUES (20, 'Deutsch', 'Any', {{now}}, {{now}}, {{version}});
            INSERT INTO "QualityProfileFormats" ("QualityProfileId", "CustomFormatId", "Score") VALUES (10, 20, 100);
            INSERT INTO "Games" ("Id", "Title", "SortTitle", "Description", "ReleaseYear", "Developer", "Publisher", "Genres", "Serials",
                "BaseTitleId", "CoverRelativePath", "Monitored", "Status", "PlatformId", "RootFolderId", "QualityProfileId",
                "MetadataUpdatedAtUtc", "CreatedAtUtc", "UpdatedAtUtc", "Version") VALUES
                (100, 'SNES Game', 'SNES Game', NULL, 1994, NULL, NULL, '[]', '[]', NULL, NULL, 1, 'Missing', 1, 1, 10, NULL, {{now}}, {{now}}, {{version}}),
                (101, 'Mega Drive Game', 'Mega Drive Game', NULL, 1993, NULL, NULL, '[]', '[]', NULL, NULL, 1, 'Missing', 2, 1, 10, NULL, {{now}}, {{now}}, {{version}});
            """);

        await migrator.MigrateAsync();
        database.ChangeTracker.Clear();
        var migrated = await database.QualityProfiles.Include(x => x.Formats).OrderBy(x => x.Id).ToListAsync();
        var used = migrated.Where(x => x.Name == "Deutsch").OrderBy(x => x.PlatformId).ToArray();
        Assert.Equal(2, used.Length);
        Assert.Equal([1L, 2L], used.Select(x => x.PlatformId));
        Assert.All(used, profile => Assert.Equal(100, Assert.Single(profile.Formats).Score));
        Assert.Equal(1, migrated.Single(x => x.Name == "Unbenutzt").PlatformId);
        Assert.Equal(1, (await database.Games.SingleAsync(x => x.Id == 100)).QualityProfile.PlatformId);
        Assert.Equal(2, (await database.Games.SingleAsync(x => x.Id == 101)).QualityProfile.PlatformId);
        Assert.Empty(await database.Database.GetPendingMigrationsAsync());
    }

    [Fact]
    public async Task SharedCustomFormatScoresRemainIndependentPerPlatformProfile()
    {
        await using var fixture = new TestDatabase();
        await fixture.InitializeAsync();
        await using var scope = fixture.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var format = await database.CustomFormats.SingleAsync(x => x.Name == "Europe");
        var platforms = await database.Platforms.Where(x => x.Slug == "nes" || x.Slug == "mega-drive").OrderBy(x => x.Slug).ToArrayAsync();
        Assert.Equal(2, platforms.Length);
        var megaDrive = new QualityProfile
        {
            Name = "Deutsch", PlatformId = platforms[0].Id, UpgradeUntilScore = 100,
            Formats = [new QualityProfileFormat { CustomFormatId = format.Id, Score = 20 }]
        };
        var snes = new QualityProfile
        {
            Name = "Deutsch", PlatformId = platforms[1].Id, UpgradeUntilScore = 100,
            Formats = [new QualityProfileFormat { CustomFormatId = format.Id, Score = 100 }]
        };
        database.QualityProfiles.AddRange(megaDrive, snes);
        await database.SaveChangesAsync();
        snes.Formats.Single().Score = 125;
        await database.SaveChangesAsync();
        database.ChangeTracker.Clear();

        var profiles = await database.QualityProfiles.Where(x => x.Name == "Deutsch").Include(x => x.Formats).ToDictionaryAsync(x => x.PlatformId);
        Assert.Equal(20, profiles[megaDrive.PlatformId].Formats.Single().Score);
        Assert.Equal(125, profiles[snes.PlatformId].Formats.Single().Score);
        Assert.Equal(format.Id, profiles[megaDrive.PlatformId].Formats.Single().CustomFormatId);
        Assert.Equal(format.Id, profiles[snes.PlatformId].Formats.Single().CustomFormatId);
    }

    private static async Task<Game> AddGameAsync(AppDbContext database)
    {
        var game = new Game
        {
            Title = "Example", SortTitle = "Example",
            PlatformId = (await database.Platforms.FirstAsync()).Id,
            RootFolderId = (await database.RootFolders.SingleAsync()).Id,
            QualityProfileId = (await database.QualityProfiles.SingleAsync()).Id
        };
        database.Games.Add(game);
        await database.SaveChangesAsync();
        return game;
    }

    private static async Task<IReadOnlyList<string>> SecuritySettingsColumnNamesAsync(AppDbContext database)
    {
        await database.Database.OpenConnectionAsync();
        await using var command = database.Database.GetDbConnection().CreateCommand();
        command.CommandText = "PRAGMA table_info(\"SecuritySettings\");";
        var names = new List<string>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync()) names.Add(reader.GetString(1));
        return names;
    }
}
