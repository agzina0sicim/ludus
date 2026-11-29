using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Ludus.Application.Indexers;
using Ludus.Domain.Common;
using Ludus.Domain.Integrations;
using Ludus.Infrastructure.Indexers;
using Ludus.Infrastructure.Persistence;
using Ludus.Infrastructure.Workers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Ludus.Infrastructure.Tests;

public sealed class ProwlarrSyncTests
{
    private const string BaseUrl = "http://prowlarr:9696/proxy";
    private const string Profiles = """
        [{"id":1,"enableRss":true,"enableAutomaticSearch":false,"enableInteractiveSearch":true,"minimumSeeders":7}]
        """;

    [Fact]
    public async Task ReconcilesByRemoteIdAndPreservesManualIndexersAcrossErrorsAndRemovals()
    {
        await using var fixture = new TestDatabase();
        await fixture.InitializeAsync();
        await using var scope = fixture.CreateScope();
        var factory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<AppDbContext>>();
        await using (var db = await factory.CreateDbContextAsync())
        {
            db.ProwlarrSettings.Add(new ProwlarrSettings { Id = 1, BaseUrl = BaseUrl, ApiKey = fixture.Secrets.Protect("test-key") });
            db.Indexers.Add(new Indexer { Name = "Games (Prowlarr)", BaseUrl = "http://manual.test/api" });
            db.Indexers.Add(new Indexer { Name = "Existing endpoint", BaseUrl = BaseUrl + "/4/" });
            await db.SaveChangesAsync();
        }

        var indexers = """
            [
              {"id":1,"name":"Games","enable":true,"protocol":"torrent","appProfileId":1,"priority":17,"supportsRss":true,"supportsSearch":true,"capabilities":{"categories":[{"id":1000,"subCategories":[{"id":1010}]},{"id":2000}]}},
              {"id":2,"name":"Movies","enable":true,"protocol":"torrent","appProfileId":1,"supportsSearch":true,"capabilities":{"categories":[{"id":2000}]}},
              {"id":3,"name":"Usenet Games","enable":true,"protocol":"usenet","appProfileId":1,"priority":25,"supportsRss":false,"supportsSearch":true,"capabilities":{"categories":[{"id":1000}]}},
              {"id":4,"name":"Existing","enable":true,"protocol":"torrent","appProfileId":1,"supportsSearch":true,"capabilities":{"categories":[{"id":1000}]}}
            ]
            """;
        var profilesStatus = HttpStatusCode.OK;
        using var http = new HttpClient(new DownloadClientTests.Handler(request =>
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal("test-key", Assert.Single(request.Headers.GetValues("X-Api-Key")));
            return Task.FromResult(request.RequestUri!.AbsoluteUri switch
            {
                BaseUrl + "/api/v1/indexer" => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(indexers) },
                BaseUrl + "/api/v1/appprofile" => new HttpResponseMessage(profilesStatus) { Content = new StringContent(Profiles) },
                _ => throw new InvalidOperationException("Unexpected Prowlarr API URL.")
            });
        }));
        var task = new ProwlarrSyncTask(factory, new ProwlarrClient(http, fixture.Secrets));
        await task.RunAsync(default);
        var first = await ReadIndexersAsync(factory);
        var torrent = first.Single(x => x.ProwlarrIndexerId == 1);
        var usenet = first.Single(x => x.ProwlarrIndexerId == 3);
        Assert.Equal("Games (Prowlarr #1)", torrent.Name);
        Assert.Equal(BaseUrl + "/1/api", torrent.BaseUrl);
        Assert.Equal(IndexerKind.Torznab, torrent.Kind);
        Assert.Equal([1010], torrent.Categories);
        Assert.Equal(17, torrent.Priority);
        Assert.Equal(7, torrent.MinimumSeeders);
        Assert.True(torrent.EnableRss);
        Assert.False(torrent.EnableAutomaticSearch);
        Assert.True(torrent.EnableInteractiveSearch);
        Assert.Equal(IndexerKind.Newznab, usenet.Kind);
        Assert.False(usenet.EnableRss);
        Assert.Equal(0, usenet.MinimumSeeders);
        Assert.Equal(4, first.Length);

        indexers = "[]";
        profilesStatus = HttpStatusCode.ServiceUnavailable;
        Assert.Equal("ProwlarrHttp503", (await Assert.ThrowsAsync<IndexerException>(() => task.RunAsync(default))).Code);
        Assert.True((await ReadIndexersAsync(factory)).Single(x => x.Id == torrent.Id).EnableRss);

        profilesStatus = HttpStatusCode.OK;
        await task.RunAsync(default);
        var removed = await ReadIndexersAsync(factory);
        Assert.All(removed.Where(x => x.ProwlarrIndexerId.HasValue), x =>
            Assert.False(x.EnableRss || x.EnableAutomaticSearch || x.EnableInteractiveSearch));
        Assert.All(removed.Where(x => !x.ProwlarrIndexerId.HasValue), x => Assert.True(x.EnableRss));

        indexers = """[{"id":1,"name":"Renamed","enable":true,"protocol":"torrent","appProfileId":1,"priority":15,"supportsSearch":true,"capabilities":{"categories":[{"id":1000}]}}]""";
        await task.RunAsync(default);
        await task.RunAsync(default);
        var restored = await ReadIndexersAsync(factory);
        Assert.Equal(4, restored.Length);
        var renamed = restored.Single(x => x.Id == torrent.Id);
        Assert.Equal("Renamed (Prowlarr)", renamed.Name);
        Assert.True(renamed.EnableInteractiveSearch);
    }

    [Fact]
    public async Task ConfigurationProtectsTheKeyAndQueuesScheduledAndManualSync()
    {
        await using var fixture = new ApiFixture();
        using var api = await fixture.AuthorizedClientAsync();
        var request = new { baseUrl = BaseUrl + "/", apiKey = (string?)"test-key", enabled = true };
        var initial = await api.GetFromJsonAsync<JsonElement>("/api/v1/settings/prowlarr");
        Assert.False(initial.GetProperty("enabled").GetBoolean());
        Assert.Equal(HttpStatusCode.NoContent, (await api.PutAsJsonAsync("/api/v1/settings/prowlarr", request)).StatusCode);
        var response = await api.GetStringAsync("/api/v1/settings/prowlarr");
        Assert.DoesNotContain("test-key", response);
        using var status = JsonDocument.Parse(response);
        Assert.Equal(BaseUrl, status.RootElement.GetProperty("baseUrl").GetString());
        Assert.True(status.RootElement.GetProperty("apiKeyConfigured").GetBoolean());
        Assert.True(status.RootElement.GetProperty("pending").GetBoolean());

        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.DoesNotContain("test-key", (await db.ProwlarrSettings.SingleAsync()).ApiKey!.Ciphertext);
        var queue = scope.ServiceProvider.GetRequiredService<ManualTaskQueue>();
        Assert.DoesNotContain(TaskKind.ProwlarrSync, queue.Pending);
        Assert.Equal(HttpStatusCode.Accepted, (await api.PostAsync("/api/v1/settings/prowlarr/sync", null)).StatusCode);
        Assert.Contains(TaskKind.ProwlarrSync, queue.Pending);
        var changed = request with { baseUrl = "http://another.test", apiKey = null };
        Assert.Equal(HttpStatusCode.BadRequest, (await api.PutAsJsonAsync("/api/v1/settings/prowlarr", changed)).StatusCode);
    }

    private static async Task<Indexer[]> ReadIndexersAsync(IDbContextFactory<AppDbContext> factory)
    {
        await using var db = await factory.CreateDbContextAsync();
        return await db.Indexers.AsNoTracking().ToArrayAsync();
    }
}
