using System.Security.Cryptography;
using System.Text.Json;
using Ludus.Application.Downloads;
using Ludus.Application.Indexers;
using Ludus.Application.Metadata;
using Ludus.Infrastructure.Imports;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Ludus.Api.Security;

public sealed class ApiErrorMiddleware(RequestDelegate next, ILogger<ApiErrorMiddleware> logger)
{
    public async Task InvokeAsync(HttpContext context)
    {
        try { await next(context); }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested) { }
        catch (Exception exception) when (!context.Response.HasStarted)
        {
            var (status, code) = exception switch
            {
                KeyNotFoundException or FileNotFoundException => (404, "NotFound"),
                CryptographicException => (400, "InvalidToken"),
                ArgumentException or JsonException or InvalidDataException => (400, "InvalidRequest"),
                DbUpdateConcurrencyException => (409, "ConcurrentModification"),
                DbUpdateException { InnerException: SqliteException { SqliteExtendedErrorCode: 787 or 1555 or 2067 } }
                    => (409, "DatabaseConstraint"),
                DbUpdateException { InnerException: SqliteException { SqliteExtendedErrorCode: 1811 } constraint }
                    when constraint.Message.Contains("FOREIGN KEY constraint failed", StringComparison.Ordinal)
                    => (409, "DatabaseConstraint"),
                SqliteException { SqliteErrorCode: 5 or 6 or 8 or 10 or 13 or 14 }
                    or DbUpdateException { InnerException: SqliteException { SqliteErrorCode: 5 or 6 or 8 or 10 or 13 or 14 } }
                    => (503, "DatabaseUnavailable"),
                MetadataException error => (502, error.Code),
                IndexerException error => (502, error.Code),
                DownloadClientException error => (502, error.Code),
                ImportException error => (409, error.Code),
                IOException or UnauthorizedAccessException => (503, "StorageUnavailable"),
                _ => (500, "InternalError")
            };
            logger.Log(status >= 500 ? LogLevel.Error : LogLevel.Warning,
                "API request {TraceId} failed with {Code} ({ExceptionType}).",
                context.TraceIdentifier, code, exception.GetType().Name);
            context.Response.Clear();
            context.Response.StatusCode = status;
            context.Response.Headers.CacheControl = "no-store";
            await context.Response.WriteAsJsonAsync(new { status, code, traceId = context.TraceIdentifier }, context.RequestAborted);
        }
    }
}
