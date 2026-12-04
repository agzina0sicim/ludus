using System.ComponentModel.DataAnnotations;
using Ludus.Infrastructure.Operations;
using Microsoft.AspNetCore.Mvc;

namespace Ludus.Api.Features;

[ApiController, Route("api/v1/system/library/runs")]
public sealed class LibraryRunsController(LibraryRuns runs) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> Recent([FromQuery, Range(1, 100)] int limit = 20, CancellationToken cancellationToken = default)
        => Ok(await runs.RecentAsync(limit, cancellationToken));

    [HttpPost]
    public async Task<IActionResult> Start(LibraryRunRequest request, CancellationToken cancellationToken)
    {
        var run = await runs.StartAsync(request, cancellationToken);
        return AcceptedAtAction(nameof(Get), new { id = run.Id }, run);
    }

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> Get(Guid id, CancellationToken cancellationToken) => Ok(await runs.GetAsync(id, cancellationToken));

    [HttpGet("{id:guid}/items")]
    public async Task<IActionResult> Items(Guid id, [Range(0, int.MaxValue - 200)] int offset = 0,
        [Range(1, 200)] int limit = 100, CancellationToken cancellationToken = default)
        => Ok(await runs.ItemsAsync(id, offset, limit, cancellationToken));

    [HttpDelete("{id:guid}")]
    public IActionResult Cancel(Guid id) => runs.Cancel(id) ? Accepted() : Conflict(new { code = "LibraryRunCannotBeCancelled" });
}
