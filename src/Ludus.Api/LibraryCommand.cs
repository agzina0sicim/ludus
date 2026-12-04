using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;
using Ludus.Infrastructure.Library;
using Ludus.Infrastructure.Operations;

namespace Ludus.Api;

public static class LibraryCommand
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private const string Route = "api/v1/system/library/runs";

    public static bool IsCommand(string[] args) => args.Length > 0 && args[0].Equals("library", StringComparison.OrdinalIgnoreCase);

    public static async Task<int> RunAsync(string[] args, CancellationToken cancellationToken)
    {
        try
        {
            var (request, uri, json, verbose) = Parse(args);
            var key = Environment.GetEnvironmentVariable("LUDUS_API_KEY");
            if (string.IsNullOrWhiteSpace(key) || key.Length != 64) throw new ArgumentException("Set LUDUS_API_KEY to the instance API key.");
            using var handler = new HttpClientHandler { AllowAutoRedirect = false };
            using var client = new HttpClient(handler) { BaseAddress = uri, Timeout = TimeSpan.FromSeconds(30) };
            client.DefaultRequestHeaders.Add("X-Api-Key", key);
            using var started = await client.PostAsJsonAsync(Route, request, cancellationToken);
            var run = await ReadAsync<LibraryRun>(started, cancellationToken);
            if (!json) Console.WriteLine($"Run {run.Id}");
            var lastCount = 0;
            while (run.Status is "Queued" or "Running")
            {
                if (verbose && run.ItemCount != lastCount && run.LatestItem is { } item)
                {
                    Console.Error.WriteLine($"{run.ItemCount}: {JsonSerializer.Serialize(item.Path)} ({item.Code})");
                    lastCount = run.ItemCount;
                }
                await Task.Delay(TimeSpan.FromMilliseconds(500), cancellationToken);
                using var response = await client.GetAsync($"{Route}/{run.Id}", cancellationToken);
                run = await ReadAsync<LibraryRun>(response, cancellationToken);
            }
            if (json || verbose)
            {
                var items = new List<LibraryOperationItem>();
                while (items.Count < run.ItemCount)
                {
                    using var response = await client.GetAsync($"{Route}/{run.Id}/items?offset={items.Count}&limit=200", cancellationToken);
                    var page = await ReadAsync<LibraryOperationItem[]>(response, cancellationToken);
                    if (page.Length == 0) throw new InvalidDataException("The run report is incomplete.");
                    items.AddRange(page);
                }
                if (json) Console.WriteLine(JsonSerializer.Serialize(new { run, items }, Json));
                else foreach (var item in items) Console.WriteLine($"{item.Outcome}\t{item.Code}\t{JsonSerializer.Serialize(item.Path)}\t{JsonSerializer.Serialize(item.Target)}");
            }
            if (!json)
                Console.WriteLine($"{run.Status} — {run.Files} files, {run.Added} added, {run.Relocated} relocated, {run.Missing} missing, {run.Skipped} skipped");
            if (run.ErrorCode is not null) Console.Error.WriteLine(run.ErrorCode);
            return run.Status is "PreviewReady" or "Applied" ? 0 : 1;
        }
        catch (ArgumentException exception)
        {
            Console.Error.WriteLine(exception.Message);
            Console.Error.WriteLine("Usage: library scan [--root ID] [--platform-scope ID] [--assign-platform ID] [--full] [--dry-run] | library import --download ID [--dry-run] | library apply --preview GUID");
            Console.Error.WriteLine("Options: --url URL --json --verbose");
            return 2;
        }
        catch (Exception exception) when (exception is HttpRequestException or InvalidDataException or JsonException or OperationCanceledException)
        {
            Console.Error.WriteLine(exception.Message);
            return 1;
        }
    }

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (!response.IsSuccessStatusCode)
        {
            var body = response.Content.Headers.ContentType?.MediaType == "application/json"
                ? await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: cancellationToken) : default;
            var code = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("code", out var value) ? value.GetString() : null;
            throw new HttpRequestException(code ?? $"Ludus returned HTTP {(int)response.StatusCode}.");
        }
        return await response.Content.ReadFromJsonAsync<T>(cancellationToken)
            ?? throw new InvalidDataException("Ludus returned no run data.");
    }

    private static (LibraryRunRequest Request, Uri Uri, bool Json, bool Verbose) Parse(string[] args)
    {
        if (args.Length < 2) throw new ArgumentException("Choose scan, import or apply.");
        var options = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var index = 2; index < args.Length; index++)
        {
            var option = args[index];
            var value = option is "--json" or "--verbose" or "--dry-run" or "--full" ? "" :
                ++index < args.Length ? args[index] : throw new ArgumentException($"Missing value for {option}.");
            if (!options.TryAdd(option, value)) throw new ArgumentException($"Repeated option {option}.");
        }
        var url = options.Remove("--url", out var configured) ? configured : "http://127.0.0.1:8080/";
        if (!Uri.TryCreate(url.TrimEnd('/') + "/", UriKind.Absolute, out var uri) || uri.UserInfo.Length != 0
            || uri.Query.Length != 0 || uri.Fragment.Length != 0
            || uri.Scheme != "https" && !(uri.Scheme == "http" && uri.IsLoopback))
            throw new ArgumentException("Use HTTPS for remote Ludus servers or HTTP on loopback.");
        var json = options.Remove("--json");
        var verbose = options.Remove("--verbose");
        var dryRun = options.Remove("--dry-run");
        long? Number(string name) => options.Remove(name, out var value)
            ? long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id > 0 ? id
                : throw new ArgumentException($"Invalid ID for {name}.")
            : null;
        var request = args[1] switch
        {
            "scan" => new LibraryRunRequest(Scan: new ScanOptions(Number("--root"), Number("--platform-scope"), Number("--assign-platform"), options.Remove("--full"))),
            "import" => new LibraryRunRequest(DownloadId: Number("--download") ?? throw new ArgumentException("--download is required.")),
            "apply" when !dryRun && options.Remove("--preview", out var value) && Guid.TryParse(value, out var id)
                => new LibraryRunRequest(PreviewId: id),
            _ => throw new ArgumentException("Choose scan, import, or apply with a preview ID.")
        };
        if (options.Count != 0) throw new ArgumentException($"Unexpected option {options.Keys.First()}.");
        return (request, uri, json, verbose);
    }
}
