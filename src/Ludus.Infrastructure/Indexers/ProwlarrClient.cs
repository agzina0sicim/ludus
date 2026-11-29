using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Ludus.Application.Indexers;
using Ludus.Application.Security;
using Ludus.Domain.Integrations;

namespace Ludus.Infrastructure.Indexers;

public sealed class ProwlarrClient(HttpClient http, ISecretProtector secrets)
{
    internal async Task<(ProwlarrIndexer[] Indexers, Dictionary<int, ProwlarrProfile> Profiles)> ReadAsync(
        ProwlarrSettings settings, CancellationToken cancellationToken)
    {
        if (settings.ApiKey is null) throw new IndexerException("ProwlarrNotConfigured");
        string apiKey;
        try { apiKey = secrets.Unprotect(settings.ApiKey); }
        catch (CryptographicException) { throw new IndexerException("ProwlarrInvalidCredentials"); }

        var indexers = await GetAsync<ProwlarrIndexer>(settings.BaseUrl, "indexer", apiKey, cancellationToken);
        var profiles = await GetAsync<ProwlarrProfile>(settings.BaseUrl, "appprofile", apiKey, cancellationToken);
        if (indexers.Any(x => x is null || x.Id <= 0 || string.IsNullOrWhiteSpace(x.Name) || string.IsNullOrWhiteSpace(x.Protocol))
            || indexers.DistinctBy(x => x.Id).Count() != indexers.Length
            || profiles.Any(x => x is null || x.Id <= 0)
            || profiles.DistinctBy(x => x.Id).Count() != profiles.Length)
            throw new IndexerException("ProwlarrInvalidResponse");
        return (indexers, profiles.ToDictionary(x => x.Id));
    }

    private async Task<T[]> GetAsync<T>(string baseUrl, string resource, string apiKey, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"{baseUrl}/api/v1/{resource}");
        request.Headers.Add("X-Api-Key", apiKey);
        request.Headers.Accept.ParseAdd("application/json");
        try
        {
            using var response = await http.SendAsync(request, cancellationToken);
            if (!response.IsSuccessStatusCode) throw new IndexerException($"ProwlarrHttp{(int)response.StatusCode}");
            return await response.Content.ReadFromJsonAsync<T[]>(cancellationToken) ?? throw new IndexerException("ProwlarrInvalidResponse");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { throw new IndexerException("ProwlarrTimeout"); }
        catch (HttpRequestException) { throw new IndexerException("ProwlarrConnectionFailed"); }
        catch (JsonException) { throw new IndexerException("ProwlarrInvalidResponse"); }
    }
}

internal sealed record ProwlarrIndexer(
    [property: JsonRequired] int Id, [property: JsonRequired] string Name,
    [property: JsonRequired] bool Enable, [property: JsonRequired] string Protocol,
    [property: JsonRequired] int AppProfileId, bool SupportsRss, bool SupportsSearch, int Priority,
    ProwlarrCapabilities? Capabilities);

internal sealed record ProwlarrCapabilities(ProwlarrCategory[]? Categories);
internal sealed record ProwlarrCategory(int Id, ProwlarrCategory[]? SubCategories);
internal sealed record ProwlarrProfile(
    [property: JsonRequired] int Id,
    [property: JsonRequired] bool EnableRss,
    [property: JsonRequired] bool EnableAutomaticSearch,
    [property: JsonRequired] bool EnableInteractiveSearch,
    int MinimumSeeders);
