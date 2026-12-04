using System.Collections.Concurrent;
using System.Text.Json;
using System.Threading.Channels;
using Ludus.Application.Downloads;
using Ludus.Infrastructure.Configuration;
using Ludus.Infrastructure.Downloads;
using Ludus.Infrastructure.Imports;
using Ludus.Infrastructure.Library;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Ludus.Infrastructure.Operations;

public sealed record LibraryRunRequest(ScanOptions? Scan = null, long? DownloadId = null, Guid? PreviewId = null);

public sealed record LibraryRun(Guid Id, LibraryRunRequest Request, string Status, DateTime CreatedAtUtc,
    string? ErrorCode = null, string? Fingerprint = null, int Files = 0, int Added = 0,
    int Relocated = 0, int Missing = 0, int Skipped = 0, int ItemCount = 0, LibraryOperationItem? LatestItem = null);

public sealed class LibraryRuns(LudusPaths paths, IServiceScopeFactory scopes, ILogger<LibraryRuns> logger) : BackgroundService
{
    private readonly Channel<LibraryRun> queue = Channel.CreateBounded<LibraryRun>(8);
    private readonly ConcurrentDictionary<Guid, ActiveRun> active = [];
    private readonly string directory = Path.Combine(paths.ConfigDirectory, "LibraryRuns");
    private const int IndexStride = 64;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<LibraryRun> StartAsync(LibraryRunRequest request, CancellationToken cancellationToken)
    {
        var choices = (request.Scan is null ? 0 : 1) + (request.DownloadId is null ? 0 : 1) + (request.PreviewId is null ? 0 : 1);
        if (choices != 1 || request.DownloadId is <= 0 || request.Scan?.LegacyAssignment == true)
            throw new ArgumentException("Specify one scan, completed download or preview to apply.");
        if (request.PreviewId is Guid previewId)
        {
            var preview = await GetAsync(previewId, cancellationToken);
            if (preview.Status != "PreviewReady" || preview.Fingerprint is null)
                throw new ImportException("LibraryPreviewRequired", false);
        }
        var run = new LibraryRun(Guid.NewGuid(), request, "Queued", DateTime.UtcNow);
        var entry = new ActiveRun(run);
        try
        {
            await SaveAsync(run, cancellationToken);
            active[run.Id] = entry;
            if (!queue.Writer.TryWrite(run)) throw new ImportException("LibraryRunQueueFull", false);
            return run;
        }
        catch
        {
            active.TryRemove(run.Id, out _);
            entry.Cancellation.Dispose();
            if (File.Exists(PathFor(run.Id, "json"))) File.Delete(PathFor(run.Id, "json"));
            throw;
        }
    }

    public async Task<LibraryRun> GetAsync(Guid id, CancellationToken cancellationToken)
    {
        if (active.TryGetValue(id, out var current)) return current.Snapshot;
        var file = PathFor(id, "json");
        if (!File.Exists(file)) throw new KeyNotFoundException();
        await using var stream = OpenRead(file);
        var run = await JsonSerializer.DeserializeAsync<LibraryRun>(stream, cancellationToken: cancellationToken)
            ?? throw new InvalidDataException("Invalid library run.");
        return run.Status is "Running" or "Queued" ? run with { Status = "Interrupted" } : run;
    }

    public async Task<IReadOnlyList<LibraryRun>> RecentAsync(int count, CancellationToken cancellationToken)
    {
        SafePaths.RejectLinks(directory);
        if (!Directory.Exists(directory)) return [];
        var ids = Directory.EnumerateFiles(directory, "*.json").OrderByDescending(File.GetLastWriteTimeUtc)
            .Select(Path.GetFileNameWithoutExtension).Where(x => Guid.TryParseExact(x, "N", out _))
            .Take(count).Select(x => Guid.ParseExact(x!, "N")).ToArray();
        var runs = new List<LibraryRun>(ids.Length);
        foreach (var id in ids)
        {
            try { runs.Add(await GetAsync(id, cancellationToken)); }
            catch (Exception exception) when (exception is FileNotFoundException or KeyNotFoundException) { }
        }
        return runs;
    }

    public async Task RecordAppliedAsync(LibraryRunRequest request, LibraryOperationReport report)
    {
        var run = new LibraryRun(Guid.NewGuid(), request, "Applied", DateTime.UtcNow, Fingerprint: report.Fingerprint,
            Files: report.Files, Added: report.Added, Relocated: report.Relocated, Missing: report.Missing,
            Skipped: report.Skipped, ItemCount: report.Items.Count);
        try
        {
            Directory.CreateDirectory(directory);
            await SaveItemsAsync(run.Id, report.Items);
            await SaveAsync(run, CancellationToken.None);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ImportException)
        {
            logger.LogWarning("Cannot store library report {RunId} ({ExceptionType}).", run.Id, exception.GetType().Name);
        }
    }

    public async Task<IReadOnlyList<LibraryOperationItem>> ItemsAsync(Guid id, int offset, int limit, CancellationToken cancellationToken)
    {
        var run = await GetAsync(id, cancellationToken);
        var path = PathFor(id, "ndjson");
        if (offset >= run.ItemCount || !File.Exists(path)) return [];
        await using var stream = OpenRead(path);
        var first = 0;
        if (offset >= IndexStride)
        {
            var offsets = await ReadOffsetsAsync(id, stream, cancellationToken);
            var block = offset / IndexStride;
            if (block < offsets.Count && offsets[block] > 0 && offsets[block] < stream.Length)
            {
                stream.Position = offsets[block];
                first = block * IndexStride;
            }
        }
        using var reader = new StreamReader(stream);
        var items = new List<LibraryOperationItem>();
        var end = Math.Min((long)offset + limit, run.ItemCount);
        for (var index = first; index < end && await reader.ReadLineAsync(cancellationToken) is { } line; index++)
            if (index >= offset && JsonSerializer.Deserialize<LibraryOperationItem>(line, Json) is { } item) items.Add(item);
        return items;
    }

    public async Task PruneAsync(DateTime cutoffUtc, CancellationToken cancellationToken)
    {
        SafePaths.RejectLinks(directory);
        if (!Directory.Exists(directory)) return;
        foreach (var file in Directory.EnumerateFiles(directory, "*.json"))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!Guid.TryParseExact(Path.GetFileNameWithoutExtension(file), "N", out var id)
                || active.ContainsKey(id) || active.Values.Any(entry => entry.Snapshot.Request.PreviewId == id)
                || File.GetLastWriteTimeUtc(file) >= cutoffUtc) continue;
            var run = await GetAsync(id, cancellationToken);
            if (run.CreatedAtUtc >= cutoffUtc) continue;
            File.Delete(PathFor(id, "ndjson"));
            File.Delete(PathFor(id, "idx"));
            File.Delete(PathFor(id, "json"));
        }
    }

    private async Task<IReadOnlyList<long>> ReadOffsetsAsync(Guid id, FileStream items, CancellationToken cancellationToken)
    {
        var path = PathFor(id, "idx");
        if (File.Exists(path))
        {
            await using var index = OpenRead(path);
            return await JsonSerializer.DeserializeAsync<long[]>(index, cancellationToken: cancellationToken) ?? [];
        }

        var offsets = new List<long> { 0 };
        var buffer = new byte[65536];
        long start = 0;
        var lines = 0;
        int read;
        while ((read = await items.ReadAsync(buffer, cancellationToken)) > 0)
        {
            for (var i = 0; i < read; i++)
                if (buffer[i] == '\n' && ++lines % IndexStride == 0) offsets.Add(start + i + 1);
            start += read;
        }
        items.Position = 0;
        await WriteOffsetsAsync(path, offsets, cancellationToken);
        return offsets;
    }

    private static async Task WriteOffsetsAsync(string path, List<long> offsets, CancellationToken cancellationToken)
    {
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".new";
        try
        {
            await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                await JsonSerializer.SerializeAsync(stream, offsets, cancellationToken: cancellationToken);
            File.Move(temporary, path, true);
        }
        finally { File.Delete(temporary); }
    }

    public bool Cancel(Guid id)
    {
        if (!active.TryGetValue(id, out var entry)) return false;
        lock (entry)
        {
            if (entry.Snapshot.Status is not ("Queued" or "Running") || entry.Snapshot.Request.PreviewId is not null) return false;
            entry.Cancellation.Cancel();
            return true;
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var run in queue.Reader.ReadAllAsync(stoppingToken))
        {
            if (!active.TryGetValue(run.Id, out var entry)) continue;
            try { await WorkAsync(entry, stoppingToken); }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                logger.LogError(exception, "Could not persist library run {RunId}.", run.Id);
            }
            finally
            {
                lock (entry)
                {
                    active.TryRemove(run.Id, out _);
                    entry.Cancellation.Dispose();
                }
            }
        }
    }

    private async Task WorkAsync(ActiveRun entry, CancellationToken stoppingToken)
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(entry.Cancellation.Token, stoppingToken);
        var token = cancellation.Token;
        var latest = entry.Snapshot;
        var items = new List<LibraryOperationItem>();
        await using var scope = scopes.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var realtime = services.GetRequiredService<IRealtimePublisher>();
        var lastUpdate = DateTime.UtcNow;

        async Task PublishAsync(CancellationToken ct)
        {
            entry.Snapshot = latest;
            await realtime.PublishAsync("libraryRunUpdated", latest, ct);
        }

        async Task ProgressAsync(LibraryOperationItem item, CancellationToken ct)
        {
            if (item.Outcome != "Inspecting") items.Add(item);
            latest = latest with { LatestItem = item, ItemCount = items.Count };
            entry.Snapshot = latest;
            if (DateTime.UtcNow - lastUpdate < TimeSpan.FromMilliseconds(250)) return;
            lastUpdate = DateTime.UtcNow;
            await PublishAsync(ct);
        }

        try
        {
            token.ThrowIfCancellationRequested();
            latest = latest with { Status = "Running" };
            await PublishAsync(token);
            var preview = latest.Request.PreviewId is Guid id ? await GetAsync(id, token) : null;
            var request = preview?.Request ?? latest.Request;
            var report = request.Scan is { } scan
                ? (await services.GetRequiredService<LibraryScanner>().RunAsync(scan, preview is null, preview?.Fingerprint, ProgressAsync, token)).Report
                : await services.GetRequiredService<DownloadCoordinator>().ReviewCompletedAsync(request.DownloadId!.Value,
                    preview?.Fingerprint, ProgressAsync, token);
            latest = latest with
            {
                Status = preview is null ? "PreviewReady" : "Applied",
                Fingerprint = report.Fingerprint,
                Files = report.Files,
                Added = report.Added,
                Relocated = report.Relocated,
                Missing = report.Missing,
                Skipped = report.Skipped,
                ItemCount = report.Items.Count
            };
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            latest = latest with { Status = stoppingToken.IsCancellationRequested ? "Interrupted" : "Cancelled" };
        }
        catch (Exception exception)
        {
            var code = exception switch
            {
                ImportException error => error.Code,
                KeyNotFoundException => "NotFound",
                IOException or UnauthorizedAccessException => "StorageUnavailable",
                Microsoft.EntityFrameworkCore.DbUpdateConcurrencyException => "LibraryPlanChanged",
                _ => "LibraryRunFailed"
            };
            logger.LogWarning("Library run {RunId} failed with {Code} ({ExceptionType}).", latest.Id, code, exception.GetType().Name);
            latest = latest with { Status = "Failed", ErrorCode = code };
        }
        await SaveItemsAsync(latest.Id, items);
        await SaveAsync(latest, CancellationToken.None);
        await PublishAsync(CancellationToken.None);
    }

    private string PathFor(Guid id, string extension) => SafePaths.Within(directory, $"{id:N}.{extension}");

    private Task SaveAsync(LibraryRun run, CancellationToken cancellationToken) =>
        AtomicFiles.WriteJsonAsync(PathFor(run.Id, "json"), run, cancellationToken);

    private async Task SaveItemsAsync(Guid id, IReadOnlyList<LibraryOperationItem> items)
    {
        if (items.Count == 0) return;
        var path = PathFor(id, "ndjson");
        var temp = PathFor(id, "ndjson.new");
        try
        {
            var offsets = new List<long>();
            await using (var writer = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
                for (var i = 0; i < items.Count; i++)
                {
                    if (i % IndexStride == 0) offsets.Add(writer.Position);
                    await writer.WriteAsync(JsonSerializer.SerializeToUtf8Bytes(items[i], Json));
                    writer.WriteByte((byte)'\n');
                }
            File.Move(temp, path, true);
            await WriteOffsetsAsync(PathFor(id, "idx"), offsets, CancellationToken.None);
        }
        finally { File.Delete(temp); }
    }

    private static FileStream OpenRead(string path) => new(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete,
        65536, FileOptions.Asynchronous | FileOptions.SequentialScan);

    private sealed class ActiveRun(LibraryRun initial)
    {
        public readonly CancellationTokenSource Cancellation = new();
        public volatile LibraryRun Snapshot = initial;
    }
}
