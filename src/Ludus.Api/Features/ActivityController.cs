using System.ComponentModel.DataAnnotations;
using Ludus.Application.Downloads;
using Ludus.Domain.Activity;
using Ludus.Domain.Common;
using Ludus.Domain.Library;
using Ludus.Infrastructure.Downloads;
using Ludus.Infrastructure.Imports;
using Ludus.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Ludus.Api.Features;

[ApiController, Route("api/v1/activity")]
public sealed class ActivityController(AppDbContext database, IEnumerable<IDownloadClientAdapter> clients, DownloadGate gate,
    DownloadCoordinator coordinator, ImportService importer) : ControllerBase
{
    [HttpGet("queue")]
    public async Task<IActionResult> Queue(CancellationToken cancellationToken) => Ok(await database.Downloads.AsNoTracking()
        .Where(x => x.Status != DownloadStatus.Imported && x.Status != DownloadStatus.Failed || x.CleanupPending || x.ReplacementSearchPending)
        .OrderBy(x => x.Id).Select(x => new { x.Id, x.GameId, x.DownloadClientId, x.DownloadId, x.ReleaseTitle, x.Status, x.Score, x.Size,
            x.DownloadedBytes, x.SpeedBytesPerSecond, x.EtaSeconds, x.FailureCode, x.ImportAttempts, x.CleanupPending, x.ReplacementSearchPending, x.Origin }).ToArrayAsync(cancellationToken));
    [HttpPost("queue/{id:long}/import")]
    public async Task<IActionResult> Import(long id, CancellationToken cancellationToken)
    {
        await coordinator.ImportCompletedAsync(id, cancellationToken);
        return Accepted();
    }
    [HttpGet("history")]
    public async Task<IActionResult> History([FromQuery] long? gameId, [FromQuery, Range(1, int.MaxValue)] int page = 1,
        [FromQuery, Range(1, 200)] int pageSize = 50, CancellationToken cancellationToken = default)
    {
        var query = database.History.AsNoTracking().Where(x => gameId == null || x.GameId == gameId);
        var total = await query.CountAsync(cancellationToken);
        var offset = ((long)page - 1) * pageSize;
        if (offset >= total) return Ok(new { total, page, pageSize, items = Array.Empty<object>() });
        return Ok(new { total, page, pageSize,
            items = await query.OrderByDescending(x => x.Id).Skip((int)offset).Take(pageSize)
                .Select(x => new { x.Id, x.GameId, x.DownloadId, x.GameTitle, x.ReleaseTitle, x.Event, x.ContentKind, x.Score, x.Message, x.CreatedAtUtc }).ToArrayAsync(cancellationToken) });
    }
    [HttpGet("blocklist")]
    public async Task<IActionResult> Blocks(CancellationToken cancellationToken) => Ok((await database.ReleaseBlocks.AsNoTracking().OrderByDescending(x => x.CreatedAtUtc).ToArrayAsync(cancellationToken)).Select(ConfigurationSupport.View));
    [HttpDelete("blocklist/{id:long}")]
    public async Task<IActionResult> RemoveBlock(long id, CancellationToken cancellationToken)
    {
        var block = await database.ReleaseBlocks.FindAsync([id], cancellationToken) ?? throw new KeyNotFoundException();
        database.ReleaseBlocks.Remove(block); await database.SaveChangesAsync(cancellationToken); return NoContent();
    }
    [HttpDelete("queue/{id:long}")]
    public async Task<IActionResult> RemoveDownload(long id, CancellationToken cancellationToken)
    {
        await gate.Semaphore.WaitAsync(cancellationToken);
        try
        {
            var item = await database.Downloads.Include(x => x.DownloadClient).Include(x => x.Game).SingleOrDefaultAsync(x => x.Id == id, cancellationToken) ?? throw new KeyNotFoundException();
            if (importer.HasPendingJournal(item.Id)) return Conflict(new { code = "ImportInProgress" });
            var adapter = clients.Single(x => x.Kind == item.DownloadClient.Kind);
            if (item.FailureCode is "SubmissionPending" or "SubmissionUnconfirmed" or "SubmissionExpired")
            {
                var snapshots = await adapter.GetDownloadsAsync(item.DownloadClient, cancellationToken);
                var match = snapshots.FirstOrDefault(snapshot => DownloadCoordinator.MatchesSubmission(item, snapshot));
                if (match is not null) await adapter.RemoveAsync(item.DownloadClient, match.Id, false, cancellationToken);
            }
            else await adapter.RemoveAsync(item.DownloadClient, item.DownloadId, false, cancellationToken);
            item.Status = DownloadStatus.Failed; item.FailureCode = "RemovedByUser"; item.CleanupPending = item.ReplacementSearchPending = false;
            item.Game.Status = LibraryAvailability.Evaluate(await database.GameFiles.Where(x => x.GameId == item.GameId).ToArrayAsync(cancellationToken));
            database.History.Add(new HistoryEntry { GameId = item.GameId, GameTitle = item.Game.Title, ReleaseTitle = item.ReleaseTitle, DownloadId = item.Id,
                Event = HistoryEvent.Deleted, Message = "Download removed by user; data retained." });
            await database.SaveChangesAsync(cancellationToken); return NoContent();
        }
        finally { gate.Semaphore.Release(); }
    }
}
