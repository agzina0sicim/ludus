using Ludus.Application.Downloads;
using Ludus.Application.Indexers;
using Ludus.Application.Metadata;
using Ludus.Application.Profiles;
using Ludus.Application.Releases;
using Ludus.Application.Security;
using Ludus.Application.Verification;
using Ludus.Infrastructure.Configuration;
using Ludus.Infrastructure.DownloadClients;
using Ludus.Infrastructure.Downloads;
using Ludus.Infrastructure.Imports;
using Ludus.Infrastructure.Indexers;
using Ludus.Infrastructure.Library;
using Ludus.Infrastructure.Metadata;
using Ludus.Infrastructure.Notifications;
using Ludus.Infrastructure.Operations;
using Ludus.Infrastructure.Persistence;
using Ludus.Infrastructure.Security;
using Ludus.Infrastructure.Verification;
using Ludus.Infrastructure.Workers;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.DependencyInjection;

namespace Ludus.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, LudusPaths paths)
    {
        services.AddSingleton(paths);
        services.AddDataProtection().SetApplicationName("Ludus")
            .PersistKeysToFileSystem(new DirectoryInfo(paths.KeysDirectory));
        services.AddSingleton<ISecretProtector, DataProtectionSecretProtector>();
        services.AddDbContextFactory<AppDbContext>(options => DatabaseOptions.Configure(options, paths.DatabasePath), ServiceLifetime.Scoped);
        services.AddSingleton<ReleaseParser>();
        services.AddSingleton<CustomFormatEvaluator>();
        services.AddSingleton<ReleaseScoringEngine>();
        services.AddSingleton<LogiqxDatReader>();
        services.AddSingleton<IFileHasher, FileHasher>();
        services.AddSingleton(new DiscTools(Environment.GetEnvironmentVariable("LUDUS_CHDMAN_PATH"), Environment.GetEnvironmentVariable("LUDUS_DOLPHIN_TOOL_PATH")));
        services.AddSingleton<IDiscCommandRunner, DiscCommandRunner>();
        services.AddSingleton<DiscInspector>();
        services.AddSingleton<MediaInspector>();
        services.AddScoped<IDatImporter, DatImporter>();
        services.AddScoped<IDatVerifier, DatVerifier>();
        services.AddSingleton<IndexerXmlParser>();
        services.AddHttpClient<IIndexerClient, TorznabClient>(client => client.Timeout = Timeout.InfiniteTimeSpan)
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                AutomaticDecompression = System.Net.DecompressionMethods.GZip | System.Net.DecompressionMethods.Deflate,
                ConnectTimeout = TimeSpan.FromSeconds(10),
                PooledConnectionLifetime = TimeSpan.FromMinutes(5)
            }).RemoveAllLoggers();
        services.AddScoped<IInteractiveSearch, InteractiveSearchService>();
        services.AddHttpClient<ProwlarrClient>(client =>
            {
                client.Timeout = TimeSpan.FromSeconds(30);
                client.MaxResponseContentBufferSize = 16 * 1024 * 1024;
            })
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                UseCookies = false,
                AutomaticDecompression = System.Net.DecompressionMethods.GZip | System.Net.DecompressionMethods.Deflate,
                ConnectTimeout = TimeSpan.FromSeconds(10),
                PooledConnectionLifetime = TimeSpan.FromMinutes(5)
            }).RemoveAllLoggers();
        services.AddSingleton<MetadataGate>();
        services.AddScoped<MetadataHttp>();
        services.AddScoped<IMetadataProvider, IgdbProvider>();
        services.AddScoped<IMetadataProvider, ScreenScraperProvider>();
        services.AddScoped<MetadataService>();
        services.AddSingleton<MediaTokens>();
        services.AddScoped<LibraryScanner>();
        services.AddScoped<LibraryAudit>();
        services.AddSingleton<LibraryRuns>();
        services.AddHostedService(services => services.GetRequiredService<LibraryRuns>());
        services.AddSingleton<BackupGate>();
        services.AddSingleton<ManualTaskQueue>();
        services.AddScoped<BackupService>();
        services.AddScoped<DiagnosticsService>();
        services.AddScoped<HealthService>();
        services.AddHttpClient("DownloadClients", client => client.Timeout = Timeout.InfiniteTimeSpan)
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
            {
                AllowAutoRedirect = false, UseCookies = false,
                AutomaticDecompression = System.Net.DecompressionMethods.GZip | System.Net.DecompressionMethods.Deflate,
                ConnectTimeout = TimeSpan.FromSeconds(10), PooledConnectionLifetime = TimeSpan.FromMinutes(5)
            }).RemoveAllLoggers();
        services.AddScoped<ClientHttp>();
        services.AddScoped<IDownloadClientAdapter, QBittorrentAdapter>();
        services.AddScoped<IDownloadClientAdapter, TransmissionAdapter>();
        services.AddScoped<IDownloadClientAdapter, SabnzbdAdapter>();
        services.AddSingleton<AtomicFiles>();
        services.AddSingleton<ArchiveExtractor>();
        services.AddSingleton<DescriptorFiles>();
        services.AddSingleton<RemotePathResolver>();
        services.AddSingleton<ImportPlanner>();
        services.AddSingleton<ImportGate>();
        services.AddSingleton<RecyclingRegistry>();
        services.AddSingleton<DownloadGate>();
        services.AddScoped<ImportService>();
        services.AddScoped<DownloadCoordinator>();
        services.AddScoped<WebhookService>();
        services.AddScoped<IAutomationTask, DownloadRefreshTask>();
        services.AddScoped<IAutomationTask, ProwlarrSyncTask>();
        services.AddScoped<IAutomationTask, RssSyncTask>();
        services.AddScoped<IAutomationTask, RecyclingCleanupTask>();
        services.AddScoped<IAutomationTask, LibraryScanTask>();
        services.AddScoped<IAutomationTask, HealthCheckTask>();
        services.AddScoped<IAutomationTask, BackupTask>();
        services.AddScoped<DatabaseSeeder>();
        services.AddScoped<DatabaseInitializer>();
        services.AddScoped<AccountManager>();
        return services;
    }
}
