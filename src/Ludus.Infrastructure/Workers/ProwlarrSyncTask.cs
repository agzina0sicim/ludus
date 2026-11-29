using System.Globalization;
using Ludus.Application.Indexers;
using Ludus.Domain.Common;
using Ludus.Domain.Integrations;
using Ludus.Infrastructure.Indexers;
using Ludus.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Ludus.Infrastructure.Workers;

public sealed class ProwlarrSyncTask(IDbContextFactory<AppDbContext> databaseFactory, ProwlarrClient client) : IAutomationTask
{
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(15);
    public TaskKind Kind => TaskKind.ProwlarrSync;

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        await using var database = await databaseFactory.CreateDbContextAsync(cancellationToken);
        var settings = await database.ProwlarrSettings.AsNoTracking().SingleOrDefaultAsync(cancellationToken);
        if (settings?.ApiKey is null) throw new IndexerException("ProwlarrNotConfigured");
        var (remoteIndexers, profiles) = await client.ReadAsync(settings, cancellationToken);

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        var currentVersion = await database.ProwlarrSettings.Select(x => x.Version).SingleAsync(cancellationToken);
        if (settings.Version != currentVersion) throw new IndexerException("ProwlarrConfigurationChanged");

        var platforms = await database.Platforms.AsNoTracking().Select(x => x.TorznabCategories).ToArrayAsync(cancellationToken);
        var platformCategories = platforms.SelectMany(x => x).Distinct().ToArray();
        var indexers = await database.Indexers.ToArrayAsync(cancellationToken);
        var managed = indexers.Where(x => x.ProwlarrIndexerId.HasValue).ToDictionary(x => x.ProwlarrIndexerId!.Value);
        var manualUrls = indexers.Where(x => !x.ProwlarrIndexerId.HasValue)
            .Select(x => TorznabClient.Endpoint(x).AbsoluteUri).ToHashSet(StringComparer.Ordinal);
        var names = indexers.Select(x => x.Name).ToHashSet(StringComparer.Ordinal);
        foreach (var remote in remoteIndexers.OrderBy(x => x.Id))
        {
            if (!remote.Enable || !Enum.TryParse<DownloadProtocol>(remote.Protocol, true, out var protocol)
                || protocol is not (DownloadProtocol.Torrent or DownloadProtocol.Usenet)) continue;

            var categories = MatchCategories(remote.Capabilities?.Categories, platformCategories);
            if (categories.Count == 0 || !remote.SupportsSearch && !remote.SupportsRss) continue;
            var baseUrl = $"{settings.BaseUrl}/{remote.Id.ToString(CultureInfo.InvariantCulture)}/api";
            if (manualUrls.Contains(new Uri(baseUrl).AbsoluteUri)) continue;
            if (!profiles.TryGetValue(remote.AppProfileId, out var profile)) throw new IndexerException("ProwlarrSyncProfileMissing");

            if (!managed.Remove(remote.Id, out var indexer))
            {
                indexer = new Indexer { Name = string.Empty, BaseUrl = baseUrl, ProwlarrIndexerId = remote.Id };
                database.Indexers.Add(indexer);
            }
            var name = ManagedName(remote, indexer.Name, names);
            names.Add(name);
            Apply(indexer, remote, profile, protocol, name, baseUrl, categories, settings.ApiKey);
        }

        foreach (var unavailable in managed.Values) Disable(unavailable);
        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    private static void Apply(Indexer indexer, ProwlarrIndexer remote, ProwlarrProfile profile, DownloadProtocol protocol,
        string name, string baseUrl, List<int> categories, ProtectedSecret apiKey)
    {
        if (indexer.BaseUrl != baseUrl || indexer.ApiKey != apiKey || !indexer.Categories.SequenceEqual(categories))
        {
            indexer.CapabilitiesXml = null;
            indexer.CapabilitiesUpdatedAtUtc = null;
        }
        indexer.Name = name;
        indexer.BaseUrl = baseUrl;
        indexer.ApiKey = apiKey;
        indexer.Protocol = protocol;
        indexer.Kind = protocol == DownloadProtocol.Torrent ? IndexerKind.Torznab : IndexerKind.Newznab;
        indexer.EnableRss = remote.SupportsSearch && remote.SupportsRss && profile.EnableRss;
        indexer.EnableAutomaticSearch = remote.SupportsSearch && profile.EnableAutomaticSearch;
        indexer.EnableInteractiveSearch = remote.SupportsSearch && profile.EnableInteractiveSearch;
        indexer.Priority = Math.Clamp(remote.Priority, 1, 100);
        indexer.MinimumSeeders = protocol == DownloadProtocol.Torrent ? Math.Clamp(profile.MinimumSeeders, 0, 1000000) : 0;
        indexer.Categories = categories;
    }

    public static void Disable(Indexer indexer)
    {
        indexer.EnableRss = false;
        indexer.EnableAutomaticSearch = false;
        indexer.EnableInteractiveSearch = false;
    }

    private static string ManagedName(ProwlarrIndexer remote, string previous, HashSet<string> names)
    {
        var sequence = 0;
        string candidate;
        do
        {
            var suffix = sequence switch
            {
                0 => " (Prowlarr)",
                1 => FormattableString.Invariant($" (Prowlarr #{remote.Id})"),
                _ => FormattableString.Invariant($" (Prowlarr #{remote.Id}-{sequence})")
            };
            var name = remote.Name.Trim();
            candidate = name[..Math.Min(name.Length, 128 - suffix.Length)] + suffix;
            sequence++;
        } while (candidate != previous && names.Contains(candidate));
        return candidate;
    }

    private static List<int> MatchCategories(ProwlarrCategory[]? categories, int[] configured) =>
        (from available in LeafIds(categories).Distinct()
         from wanted in configured
         where InteractiveSearchService.Covers(wanted, available) || InteractiveSearchService.Covers(available, wanted)
         select InteractiveSearchService.Covers(wanted, available) ? available : wanted).Distinct().Order().ToList();

    private static IEnumerable<int> LeafIds(ProwlarrCategory[]? categories) =>
        categories?.Where(category => category is { Id: > 0 }).SelectMany(category =>
            category.SubCategories is { Length: > 0 } ? LeafIds(category.SubCategories) : [category.Id]) ?? [];
}
