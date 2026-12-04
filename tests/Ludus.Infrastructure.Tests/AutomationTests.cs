using System.Net;
using System.Text.Json;
using Ludus.Application.Downloads;
using Ludus.Application.Indexers;
using Ludus.Application.Profiles;
using Ludus.Application.Releases;
using Ludus.Domain.Activity;
using Ludus.Domain.Common;
using Ludus.Domain.Integrations;
using Ludus.Infrastructure.Downloads;
using Ludus.Infrastructure.Imports;
using Ludus.Infrastructure.Notifications;
using Ludus.Infrastructure.Persistence;
using Ludus.Infrastructure.Workers;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;

namespace Ludus.Infrastructure.Tests;

public sealed class AutomationTests
{
    [Fact]
    public async Task ABlockedMaintenanceTaskDoesNotDelayDownloadRefreshOrWebhooks()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var refreshed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var delivered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var handler = new DownloadClientTests.Handler(async _ =>
        {
            await started.Task;
            delivered.TrySetResult();
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        });
        await using var fixture = new TestDatabase(services =>
        {
            services.AddSingleton<IHttpClientFactory>(new DownloadClientTests.Factory(handler));
            services.RemoveAll<IAutomationTask>();
            services.AddSingleton<IAutomationTask>(new FakeTask(TaskKind.LibraryScan, token =>
            {
                started.TrySetResult();
                return Task.Delay(Timeout.InfiniteTimeSpan, token);
            }));
            services.AddSingleton<IAutomationTask>(new FakeTask(TaskKind.DownloadRefresh, async token =>
            {
                await started.Task.WaitAsync(token);
                refreshed.TrySetResult();
            }));
        });
        await fixture.InitializeAsync();
        await using var scope = fixture.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var hook = new Webhook { Name = "Live", Url = fixture.Secrets.Protect("https://hooks.test/live") };
        database.WebhookDeliveries.Add(new WebhookDelivery { Webhook = hook, GameTitle = "Example", NextAttemptAtUtc = DateTime.UtcNow });
        await database.SaveChangesAsync();
        var queue = new ManualTaskQueue();
        queue.Enqueue(TaskKind.LibraryScan);
        queue.Enqueue(TaskKind.DownloadRefresh);
        using var worker = new AutomationWorker(scope.ServiceProvider.GetRequiredService<IServiceScopeFactory>(),
            queue, NullLogger<AutomationWorker>.Instance);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await worker.StartAsync(timeout.Token);
        try { await Task.WhenAll(started.Task, refreshed.Task, delivered.Task).WaitAsync(timeout.Token); }
        finally { await worker.StopAsync(CancellationToken.None); }
    }

    [Fact]
    public async Task FailedPreparationKeepsManualImportRetryable()
    {
        await using var fixture = new TestDatabase();
        await fixture.InitializeAsync();
        Directory.CreateDirectory(fixture.Paths.DownloadDirectory);
        Directory.CreateDirectory(fixture.Paths.RomDirectory);
        await using var scope = fixture.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var download = await ImportTests.SeedAsync(database, "nes");
        var source = Path.Combine(fixture.Paths.DownloadDirectory, "Example (USA).nes");
        download.RemoteContentPath = source;
        await database.SaveChangesAsync();
        var coordinator = scope.ServiceProvider.GetRequiredService<DownloadCoordinator>();

        await Assert.ThrowsAsync<ImportException>(() => coordinator.ImportCompletedAsync(download.Id, default));
        await database.Entry(download).ReloadAsync();
        Assert.Equal(DownloadStatus.Completed, download.Status);
        Assert.Equal("ContentPathUnavailable", download.FailureCode);
        Assert.False(scope.ServiceProvider.GetRequiredService<ImportService>().HasPendingJournal(download.Id));

        await File.WriteAllTextAsync(source, "");
        var empty = await Assert.ThrowsAsync<ImportException>(() => coordinator.ImportCompletedAsync(download.Id, default));
        Assert.True(empty.Permanent);
        await database.Entry(download).ReloadAsync();
        Assert.Equal(DownloadStatus.Completed, download.Status);

        await File.WriteAllTextAsync(source, "game data");
        await coordinator.ImportCompletedAsync(download.Id, default);
        await database.Entry(download).ReloadAsync();
        Assert.Equal(DownloadStatus.Imported, download.Status);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RejectedAndUnconfirmedSubmissionsCanBeResolved(bool uncertain)
    {
        var adapter = new FakeAdapter { SubmissionError = new DownloadClientException(uncertain ? "Timeout" : "Http400", uncertain) };
        await using var fixture = new TestDatabase(services =>
        {
            services.RemoveAll<IDownloadClientAdapter>();
            services.AddSingleton<IDownloadClientAdapter>(adapter);
        });
        await fixture.InitializeAsync();
        await using var scope = fixture.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var original = await ImportTests.SeedAsync(database, "nes");
        original.Status = DownloadStatus.Failed;
        var indexer = new Indexer { Name = "Indexer", BaseUrl = "http://indexer", Protocol = DownloadProtocol.Torrent };
        database.Indexers.Add(indexer);
        await database.SaveChangesAsync();
        var release = new IndexerRelease(indexer.Id, "test", "test", "Example (Europe).nes", 9, DownloadProtocol.Torrent, 10, 10,
            DateTime.UtcNow, [1000], fixture.Secrets.Protect("https://indexer/download"), []);
        var coordinator = scope.ServiceProvider.GetRequiredService<DownloadCoordinator>();
        if (uncertain)
        {
            var id = await coordinator.GrabAsync(original.GameId, release, false, default);
            Assert.NotNull(id);
            Assert.Null(await coordinator.GrabAsync(original.GameId, release, false, default));
            await database.Downloads.Where(x => x.Id == id).ExecuteUpdateAsync(setters =>
                setters.SetProperty(x => x.CreatedAtUtc, DateTime.UtcNow.AddMinutes(-20)));
            adapter.InventoryError = new DownloadClientException("ConnectionFailed");
            await coordinator.RefreshAsync(default);
            var expired = await database.Downloads.AsNoTracking().SingleAsync(x => x.Id == id);
            Assert.Equal(DownloadStatus.Failed, expired.Status);
            Assert.Equal("SubmissionExpired", expired.FailureCode);
            adapter.InventoryError = null;
            adapter.Jobs = [new ClientDownload("confirmed-late", "Example", DownloadStatus.Downloading, 9, 0, 0, null,
                null, [expired.SubmissionToken!])];
            Assert.Equal(id, await coordinator.GrabAsync(original.GameId, release, false, default));
            Assert.Equal(1, adapter.Added);
        }
        else
        {
            var error = await Assert.ThrowsAsync<DownloadClientException>(() => coordinator.GrabAsync(original.GameId, release, false, default));
            Assert.Equal("Http400", error.Code);
            adapter.SubmissionError = null;
            Assert.NotNull(await coordinator.GrabAsync(original.GameId, release, false, default));
            Assert.Equal(2, adapter.Added);
        }
    }

    [Fact]
    public async Task MalformedClientReplyDoesNotStopRefreshingTheNextClient()
    {
        var bad = new FakeAdapter { Kind = DownloadClientKind.Sabnzbd, InventoryError = new JsonException() };
        var good = new FakeAdapter { Jobs = [new ClientDownload("first", "Example", DownloadStatus.Downloading, 9, 3, 0, null, null, [])] };
        await using var fixture = new TestDatabase(services =>
        {
            services.RemoveAll<IDownloadClientAdapter>();
            services.AddSingleton<IDownloadClientAdapter>(bad);
            services.AddSingleton<IDownloadClientAdapter>(good);
        });
        await fixture.InitializeAsync();
        await using var scope = fixture.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        database.DownloadClients.Add(new DownloadClient { Name = "Broken", BaseUrl = "http://sab", Kind = bad.Kind });
        await database.SaveChangesAsync();
        var download = await ImportTests.SeedAsync(database, "nes");

        await scope.ServiceProvider.GetRequiredService<DownloadCoordinator>().RefreshAsync(default);

        await database.Entry(download).ReloadAsync();
        Assert.Equal(DownloadStatus.Downloading, download.Status);
        Assert.Equal(3, download.DownloadedBytes);
    }

    [Fact]
    public async Task DisabledWebhookBacklogPausesAndDoesNotStarveActiveHooks()
    {
        using var handler = new DownloadClientTests.Handler(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent)));
        await using var fixture = new TestDatabase(services => services.AddSingleton<IHttpClientFactory>(new DownloadClientTests.Factory(handler)));
        await fixture.InitializeAsync();
        await using var scope = fixture.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var disabled = new Webhook { Name = "Paused", Enabled = false, Url = fixture.Secrets.Protect("https://hooks.test/paused") };
        var active = new Webhook { Name = "Active", Url = fixture.Secrets.Protect("https://hooks.test/active") };
        database.WebhookDeliveries.AddRange(Enumerable.Range(0, 51).Select(_ => new WebhookDelivery
        {
            Webhook = disabled, GameTitle = "Example", NextAttemptAtUtc = DateTime.UtcNow.AddDays(-1)
        }));
        database.WebhookDeliveries.Add(new WebhookDelivery { Webhook = active, GameTitle = "Example", NextAttemptAtUtc = DateTime.UtcNow.AddMinutes(-1) });
        await database.SaveChangesAsync();
        var service = scope.ServiceProvider.GetRequiredService<WebhookService>();
        await service.DeliverPendingAsync(default);
        Assert.Equal(1, await database.WebhookDeliveries.CountAsync(x => x.CompletedAtUtc != null));
        Assert.Equal(0, await database.WebhookDeliveries.CountAsync(x => x.WebhookId == disabled.Id && x.Attempts != 0));
        disabled.Enabled = true;
        await database.SaveChangesAsync();
        await service.DeliverPendingAsync(default);
        await service.DeliverPendingAsync(default);
        Assert.Equal(52, await database.WebhookDeliveries.CountAsync(x => x.CompletedAtUtc != null));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CompletedDownloadsImportAndOnlyRemoveAfterSeedingGoal(bool seedingFinished)
    {
        var adapter = new FakeAdapter();
        await using var fixture = new TestDatabase(services =>
        {
            services.RemoveAll<IDownloadClientAdapter>();
            services.AddSingleton<IDownloadClientAdapter>(adapter);
        });
        await fixture.InitializeAsync();
        Directory.CreateDirectory(fixture.Paths.DownloadDirectory);
        Directory.CreateDirectory(fixture.Paths.RomDirectory);
        var source = Path.Combine(fixture.Paths.DownloadDirectory, "Example (USA).nes");
        await File.WriteAllTextAsync(source, "game data");
        adapter.Jobs = [new ClientDownload("first", "Example", DownloadStatus.Completed, 9, 9, 0, 0, source, [], CanRemove: seedingFinished)];
        await using var scope = fixture.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var download = await ImportTests.SeedAsync(database, "nes");
        download.DownloadClient.RemoveCompleted = true;
        await database.SaveChangesAsync();
        await scope.ServiceProvider.GetRequiredService<DownloadCoordinator>().RefreshAsync(default);
        database.ChangeTracker.Clear();
        var imported = await database.Downloads.SingleAsync();
        Assert.Equal(DownloadStatus.Imported, imported.Status);
        Assert.Equal(!seedingFinished, imported.CleanupPending);
        Assert.Equal(GameStatus.Available, (await database.Games.SingleAsync()).Status);
        Assert.Single(await database.GameFiles.ToArrayAsync());
        Assert.Single(adapter.Tagged);
        Assert.True(File.Exists(source));
        if (seedingFinished) Assert.Equal(("first", false), Assert.Single(adapter.Removed));
        else Assert.Empty(adapter.Removed);
    }

    [Fact]
    public async Task DisabledCompletedHandlingKeepsManualImportAvailable()
    {
        var adapter = new FakeAdapter();
        await using var fixture = new TestDatabase(services =>
        {
            services.RemoveAll<IDownloadClientAdapter>();
            services.AddSingleton<IDownloadClientAdapter>(adapter);
        });
        await fixture.InitializeAsync();
        Directory.CreateDirectory(fixture.Paths.DownloadDirectory);
        Directory.CreateDirectory(fixture.Paths.RomDirectory);
        var source = Path.Combine(fixture.Paths.DownloadDirectory, "Example (USA).nes");
        await File.WriteAllTextAsync(source, "game data");
        adapter.Jobs = [new ClientDownload("first", "Example", DownloadStatus.Completed, 9, 9, 0, 0, source, [])];
        await using var scope = fixture.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var download = await ImportTests.SeedAsync(database, "nes");
        (await database.AppSettings.SingleAsync()).EnableCompletedDownloadHandling = false;
        await database.SaveChangesAsync();
        var coordinator = scope.ServiceProvider.GetRequiredService<DownloadCoordinator>();

        await coordinator.RefreshAsync(default);
        database.ChangeTracker.Clear();
        Assert.Equal(DownloadStatus.Completed, (await database.Downloads.SingleAsync()).Status);
        Assert.Empty(await database.GameFiles.ToArrayAsync());

        await coordinator.ImportCompletedAsync(download.Id, default);
        database.ChangeTracker.Clear();
        Assert.Equal(DownloadStatus.Imported, (await database.Downloads.SingleAsync()).Status);
        Assert.Single(await database.GameFiles.ToArrayAsync());
    }

    [Theory]
    [InlineData(GrabOrigin.Automatic, false, true, false)]
    [InlineData(GrabOrigin.Interactive, true, false, false)]
    [InlineData(GrabOrigin.Automatic, true, false, true)]
    [InlineData(GrabOrigin.Interactive, false, true, true)]
    public async Task ReplacementSearchUsesTheSwitchForThePersistedGrabOrigin(
        GrabOrigin origin,
        bool automaticEnabled,
        bool interactiveEnabled,
        bool replacementExpected)
    {
        var adapter = new FakeAdapter
        {
            Jobs = [new ClientDownload("first", "Example", DownloadStatus.Failed, 9, 0, 0, null, null, [], ClientFailureKind.Temporary, "Failure")]
        };
        var search = new FakeSearch();
        await using var fixture = new TestDatabase(services =>
        {
            services.RemoveAll<IDownloadClientAdapter>();
            services.AddSingleton<IDownloadClientAdapter>(adapter);
            services.RemoveAll<IInteractiveSearch>();
            services.AddSingleton<IInteractiveSearch>(search);
        });
        await fixture.InitializeAsync();
        await using var scope = fixture.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var download = await ImportTests.SeedAsync(database, "nes");
        download.Origin = origin;
        var settings = await database.AppSettings.SingleAsync();
        settings.RedownloadFailed = automaticEnabled;
        settings.RedownloadFailedFromInteractiveSearch = interactiveEnabled;
        var indexer = new Indexer { Name = "Test", BaseUrl = "http://indexer", Protocol = DownloadProtocol.Torrent };
        database.Indexers.Add(indexer);
        await database.SaveChangesAsync();
        var release = new IndexerRelease(indexer.Id, "second", "second", "Example (Europe).nes", 9, DownloadProtocol.Torrent, 10, 10,
            DateTime.UtcNow, [1000], fixture.Secrets.Protect("https://indexer/download"), []);
        search.Result = new InteractiveSearchResult(
            [new EvaluatedRelease(release, new ReleaseParser().Parse(release.Title), new ReleaseDecision(100, [], []))],
            [],
            false);
        var coordinator = scope.ServiceProvider.GetRequiredService<DownloadCoordinator>();

        await coordinator.RefreshAsync(default);
        await coordinator.RefreshAsync(default);
        database.ChangeTracker.Clear();

        Assert.Equal(replacementExpected ? 1 : 0, adapter.Added);
        Assert.Equal(replacementExpected ? 2 : 1, await database.Downloads.CountAsync());
        Assert.Single(await database.ReleaseBlocks.ToArrayAsync());
        Assert.Single(await database.History.Where(x => x.Event == HistoryEvent.DownloadFailed).ToArrayAsync());
        Assert.NotNull((await database.Downloads.SingleAsync(x => x.Id == download.Id)).FailureHandledAtUtc);
    }

    [Theory]
    [InlineData(ClientFailureKind.Temporary, BlockKind.Cooldown, false)]
    [InlineData(ClientFailureKind.InvalidContent, BlockKind.Permanent, true)]
    public async Task FailedDownloadsAreBlockedCleanedAndReplaced(ClientFailureKind failure, BlockKind expected, bool deleteData)
    {
        var adapter = new FakeAdapter { Jobs = [new ClientDownload("first", "Example", DownloadStatus.Failed, 9, 0, 0, null, null, [], failure, "Failure")] };
        var search = new FakeSearch();
        await using var fixture = new TestDatabase(services =>
        {
            services.RemoveAll<IDownloadClientAdapter>();
            services.AddSingleton<IDownloadClientAdapter>(adapter);
            services.RemoveAll<IInteractiveSearch>();
            services.AddSingleton<IInteractiveSearch>(search);
        });
        await fixture.InitializeAsync();
        await using var scope = fixture.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var download = await ImportTests.SeedAsync(database, "nes");
        var indexer = new Indexer { Name = "Test", BaseUrl = "http://indexer", Protocol = DownloadProtocol.Torrent };
        database.Indexers.Add(indexer);
        await database.SaveChangesAsync();
        var release = new IndexerRelease(indexer.Id, "second", "second", "Example (Europe).nes", 9, DownloadProtocol.Torrent, 10, 10,
            DateTime.UtcNow, [1000], fixture.Secrets.Protect("https://indexer/download"), []);
        search.Result = new InteractiveSearchResult([new EvaluatedRelease(release, new ReleaseParser().Parse(release.Title), new ReleaseDecision(100, [], []))], [], false);
        var started = DateTime.UtcNow;
        await scope.ServiceProvider.GetRequiredService<DownloadCoordinator>().RefreshAsync(default);
        database.ChangeTracker.Clear();
        var block = await database.ReleaseBlocks.SingleAsync();
        Assert.Equal(expected, block.Kind);
        if (expected == BlockKind.Cooldown) Assert.InRange(block.ExpiresAtUtc!.Value, started.AddDays(7), DateTime.UtcNow.AddDays(7));
        else Assert.Null(block.ExpiresAtUtc);
        Assert.Equal(("first", deleteData), Assert.Single(adapter.Removed));
        Assert.Equal(1, adapter.Added);
        Assert.True(search.Automatic);
        Assert.Equal(2, await database.Downloads.CountAsync());
        Assert.Equal(DownloadStatus.Failed, (await database.Downloads.SingleAsync(x => x.Id == download.Id)).Status);
        Assert.Equal("replacement", (await database.Downloads.SingleAsync(x => x.Id != download.Id)).DownloadId);
        Assert.Contains(await database.History.ToArrayAsync(), x => x.Event == HistoryEvent.DownloadFailed);
        Assert.Contains(await database.History.ToArrayAsync(), x => x.Event == HistoryEvent.Grabbed);
    }

    [Fact]
    public async Task LocalStorageFailuresDoNotPoisonTheBlocklist()
    {
        var adapter = new FakeAdapter { Jobs = [new ClientDownload("first", "Example", DownloadStatus.Failed, 9, 0, 0, null, null, [], ClientFailureKind.LocalConfiguration, "DiskFull")] };
        await using var fixture = new TestDatabase(services => { services.RemoveAll<IDownloadClientAdapter>(); services.AddSingleton<IDownloadClientAdapter>(adapter); });
        await fixture.InitializeAsync();
        await using var scope = fixture.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await ImportTests.SeedAsync(database, "nes");
        await scope.ServiceProvider.GetRequiredService<DownloadCoordinator>().RefreshAsync(default);
        Assert.Empty(await database.ReleaseBlocks.ToArrayAsync());
        Assert.Empty(adapter.Removed);
        Assert.Equal(0, adapter.Added);
    }

    [Fact]
    public async Task WebhooksPersistRetryStateAndSuppressMentions()
    {
        var attempts = 0;
        using var handler = new DownloadClientTests.Handler(async request =>
        {
            Assert.Contains("private-token", request.RequestUri!.AbsoluteUri);
            using var document = JsonDocument.Parse(await request.Content!.ReadAsStringAsync());
            Assert.Equal(0, document.RootElement.GetProperty("allowed_mentions").GetProperty("parse").GetArrayLength());
            attempts++;
            return new HttpResponseMessage(attempts == 1 ? HttpStatusCode.TooManyRequests : HttpStatusCode.NoContent);
        });
        await using var fixture = new TestDatabase(services => services.AddSingleton<IHttpClientFactory>(new DownloadClientTests.Factory(handler)));
        await fixture.InitializeAsync();
        await using var scope = fixture.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        database.Webhooks.Add(new Webhook { Name = "Discord", Url = fixture.Secrets.Protect("https://webhook.test/private-token") });
        await database.SaveChangesAsync();
        await WebhookService.EnqueueAsync(database, NotificationEvent.Imported, "@everyone", "Example", default);
        await database.SaveChangesAsync();
        var service = scope.ServiceProvider.GetRequiredService<WebhookService>();
        await service.DeliverPendingAsync(default);
        database.ChangeTracker.Clear();
        var failed = await database.WebhookDeliveries.SingleAsync();
        Assert.Equal(1, failed.Attempts);
        Assert.Null(failed.CompletedAtUtc);
        Assert.Equal("Http429", failed.ErrorCode);
        failed.NextAttemptAtUtc = DateTime.UtcNow.AddSeconds(-1);
        await database.SaveChangesAsync();
        await service.DeliverPendingAsync(default);
        database.ChangeTracker.Clear();
        Assert.NotNull((await database.WebhookDeliveries.SingleAsync()).CompletedAtUtc);
        Assert.Equal(2, attempts);
    }

    [Fact]
    public async Task GotifyTelegramAndGenericWebhooksUseTheirNativePayloads()
    {
        var received = new List<(Uri Uri, JsonElement Body)>();
        using var handler = new DownloadClientTests.Handler(async request =>
        {
            using var document = JsonDocument.Parse(await request.Content!.ReadAsStringAsync());
            received.Add((request.RequestUri!, document.RootElement.Clone()));
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        });
        await using var fixture = new TestDatabase(services =>
            services.AddSingleton<IHttpClientFactory>(new DownloadClientTests.Factory(handler)));
        await fixture.InitializeAsync();
        await using var scope = fixture.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        database.Webhooks.AddRange(
            new Webhook
            {
                Name = "Gotify", Kind = WebhookKind.Gotify,
                Url = fixture.Secrets.Protect("https://gotify.test/base"),
                Token = fixture.Secrets.Protect("gotify-secret"), Events = [NotificationEvent.Imported]
            },
            new Webhook
            {
                Name = "Telegram", Kind = WebhookKind.Telegram,
                Url = fixture.Secrets.Protect("https://telegram.test"),
                Token = fixture.Secrets.Protect("telegram-secret"), Target = "12345", Events = [NotificationEvent.Imported]
            },
            new Webhook
            {
                Name = "Generic", Kind = WebhookKind.Generic,
                Url = fixture.Secrets.Protect("https://generic.test/hook"), Events = [NotificationEvent.Imported]
            });
        await database.SaveChangesAsync();
        await WebhookService.EnqueueAsync(database, NotificationEvent.Imported, "Example", "Example (Europe)", default);
        await database.SaveChangesAsync();

        await scope.ServiceProvider.GetRequiredService<WebhookService>().DeliverPendingAsync(default);

        var gotify = received.Single(x => x.Uri.Host == "gotify.test");
        Assert.Equal("/base/message", gotify.Uri.AbsolutePath);
        Assert.Equal("gotify-secret", QueryHelpers.ParseQuery(gotify.Uri.Query)["token"]);
        Assert.Equal(5, gotify.Body.GetProperty("priority").GetInt32());
        var telegram = received.Single(x => x.Uri.Host == "telegram.test");
        Assert.Equal("/bottelegram-secret/sendMessage", telegram.Uri.AbsolutePath);
        Assert.Equal("12345", telegram.Body.GetProperty("chat_id").GetString());
        var generic = received.Single(x => x.Uri.Host == "generic.test").Body;
        Assert.Equal("Imported", generic.GetProperty("eventType").GetString());
        Assert.Equal("Example", generic.GetProperty("game").GetProperty("title").GetString());
        Assert.Equal("Example (Europe)", generic.GetProperty("release").GetProperty("title").GetString());
        database.ChangeTracker.Clear();
        Assert.All(await database.WebhookDeliveries.ToArrayAsync(), item => Assert.NotNull(item.CompletedAtUtc));
    }

    private sealed class FakeTask(TaskKind kind, Func<CancellationToken, Task> run) : IAutomationTask
    {
        public TaskKind Kind => kind;
        public Task RunAsync(CancellationToken cancellationToken) => run(cancellationToken);
    }

    private sealed class FakeAdapter : IDownloadClientAdapter
    {
        public DownloadClientKind Kind { get; init; } = DownloadClientKind.QBittorrent;
        public DownloadClientException? SubmissionError { get; set; }
        public Exception? InventoryError { get; set; }
        public IReadOnlyList<ClientDownload> Jobs { get; set; } = [];
        public List<(string Id, bool DeleteData)> Removed { get; } = [];
        public List<string> Tagged { get; } = [];
        public int Added { get; private set; }
        public Task<IReadOnlyList<ClientDownload>> GetDownloadsAsync(DownloadClient client, CancellationToken cancellationToken) =>
            InventoryError is { } error ? Task.FromException<IReadOnlyList<ClientDownload>>(error) : Task.FromResult(Jobs);
        public Task<string?> AddAsync(DownloadClient client, string sourceUrl, string title, string submissionToken, CancellationToken cancellationToken)
        {
            Added++;
            Assert.StartsWith("ludus-", submissionToken);
            if (SubmissionError is { } error) return Task.FromException<string?>(error);
            return Task.FromResult<string?>("replacement");
        }
        public Task RemoveAsync(DownloadClient client, string id, bool deleteData, CancellationToken cancellationToken) { Removed.Add((id, deleteData)); return Task.CompletedTask; }
        public Task MarkImportedAsync(DownloadClient client, string id, CancellationToken cancellationToken) { Tagged.Add(id); return Task.CompletedTask; }
    }

    private sealed class FakeSearch : IInteractiveSearch
    {
        public bool Automatic { get; private set; }
        public InteractiveSearchResult Result { get; set; } = new([], [], false);
        public Task<InteractiveSearchResult> SearchAsync(long gameId, CancellationToken cancellationToken = default, bool automatic = false)
        {
            Automatic = automatic;
            return Task.FromResult(Result);
        }
    }
}
