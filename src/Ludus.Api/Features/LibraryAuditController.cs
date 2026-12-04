using System.ComponentModel.DataAnnotations;
using Ludus.Infrastructure.Library;
using Microsoft.AspNetCore.Mvc;

namespace Ludus.Api.Features;

[ApiController, Route("api/v1/library")]
public sealed class LibraryAuditController(LibraryAudit audit) : ControllerBase
{
    [HttpGet("duplicates")]
    public async Task<IActionResult> Duplicates([FromQuery, Range(0, int.MaxValue - 200)] int offset = 0,
        [FromQuery, Range(1, 200)] int limit = 25, CancellationToken cancellationToken = default)
        => Ok(await audit.DuplicatesAsync(offset, limit, cancellationToken));

    [HttpGet("duplicates/{platform:long}/{sha1}/files")]
    public async Task<IActionResult> DuplicateFiles(long platform, string sha1, [FromQuery, Range(0, int.MaxValue - 200)] int offset = 0,
        [FromQuery, Range(1, 200)] int limit = 25, CancellationToken cancellationToken = default)
        => Ok(await audit.DuplicateMembersAsync(platform, sha1, offset, limit, cancellationToken));

    [HttpGet("conflicts")]
    public async Task<IActionResult> Conflicts([FromQuery, Range(0, int.MaxValue - 200)] int offset = 0,
        [FromQuery, Range(1, 200)] int limit = 25, CancellationToken cancellationToken = default)
        => Ok(await audit.ConflictsAsync(offset, limit, cancellationToken));

    [HttpGet("games/{gameId:long}/audit")]
    public async Task<IActionResult> Game(long gameId, CancellationToken cancellationToken)
        => Ok(await audit.GameAsync(gameId, cancellationToken));
}
