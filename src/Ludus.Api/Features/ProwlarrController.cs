using System.ComponentModel.DataAnnotations;
using Ludus.Application.Security;
using Ludus.Domain.Common;
using Ludus.Domain.Integrations;
using Ludus.Infrastructure.Persistence;
using Ludus.Infrastructure.Workers;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Ludus.Api.Features;

public sealed record ProwlarrRequest([Required, MaxLength(2048)] string BaseUrl, [MaxLength(4096)] string? ApiKey, bool Enabled);

[ApiController, Route("api/v1/settings/prowlarr")]
public sealed class ProwlarrController(AppDbContext database, ISecretProtector secrets, ManualTaskQueue tasks) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> Get(CancellationToken cancellationToken)
    {
        var settings = await database.ProwlarrSettings.AsNoTracking().SingleOrDefaultAsync(cancellationToken);
        var schedule = await database.ScheduledTasks.AsNoTracking().SingleAsync(x => x.Kind == TaskKind.ProwlarrSync, cancellationToken);
        var run = await database.TaskRuns.AsNoTracking().Where(x => x.ScheduledTaskId == schedule.Id)
            .OrderByDescending(x => x.Id).FirstOrDefaultAsync(cancellationToken);
        return Ok(new
        {
            baseUrl = settings?.BaseUrl ?? "",
            apiKeyConfigured = settings?.ApiKey is not null,
            enabled = schedule.Enabled,
            pending = tasks.Pending.Contains(TaskKind.ProwlarrSync) || schedule.Enabled && schedule.NextRunAtUtc <= DateTime.UtcNow,
            status = run?.Status,
            finishedAtUtc = run?.FinishedAtUtc,
            errorCode = run?.ErrorCode,
        });
    }

    [HttpPut]
    public async Task<IActionResult> Save(ProwlarrRequest request, CancellationToken cancellationToken)
    {
        var baseUrl = new Uri(ConfigurationSupport.BaseUrl(request.BaseUrl)).AbsoluteUri.TrimEnd('/');
        var supplied = request.ApiKey?.Trim();
        if (supplied?.Any(c => c is < '!' or > '~') == true) return BadRequest(new { code = "InvalidProwlarrApiKey" });

        var settings = await database.ProwlarrSettings.SingleOrDefaultAsync(cancellationToken);
        if (settings is not null && settings.BaseUrl != baseUrl && settings.ApiKey is not null && supplied is null)
            return BadRequest(new { code = "ProwlarrApiKeyRequiredForNewUrl" });

        var apiKey = ConfigurationSupport.Secret(supplied, settings?.ApiKey, secrets);
        if (request.Enabled && apiKey is null) return BadRequest(new { code = "ProwlarrApiKeyRequired" });

        var schedule = await database.ScheduledTasks.SingleAsync(x => x.Kind == TaskKind.ProwlarrSync, cancellationToken);
        if (settings is null)
        {
            settings = new ProwlarrSettings { Id = 1, BaseUrl = baseUrl, ApiKey = apiKey };
            database.ProwlarrSettings.Add(settings);
        }
        else if (settings.BaseUrl != baseUrl || settings.ApiKey != apiKey)
        {
            settings.BaseUrl = baseUrl;
            settings.ApiKey = apiKey;
            var indexers = await database.Indexers.Where(x => x.ProwlarrIndexerId != null).ToArrayAsync(cancellationToken);
            foreach (var indexer in indexers)
            {
                ProwlarrSyncTask.Disable(indexer);
                indexer.ApiKey = null;
            }
        }
        schedule.Enabled = request.Enabled;
        schedule.NextRunAtUtc = request.Enabled ? DateTime.UtcNow : null;
        await database.SaveChangesAsync(cancellationToken);
        return NoContent();
    }

    [HttpPost("sync")]
    public async Task<IActionResult> Sync(CancellationToken cancellationToken)
    {
        if (!await database.ProwlarrSettings.AnyAsync(x => x.ApiKey != null, cancellationToken))
            return BadRequest(new { code = "ProwlarrNotConfigured" });
        return Accepted(new { queued = tasks.Enqueue(TaskKind.ProwlarrSync) });
    }
}
