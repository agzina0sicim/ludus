using System.Text.Json;
using Ludus.Api.Security;
using Ludus.Infrastructure.Imports;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Ludus.Infrastructure.Tests;

public sealed class ApiErrorTests
{
    [Theory]
    [InlineData("conflict", 409, "DestinationChanged")]
    [InlineData("constraint", 409, "DatabaseConstraint")]
    [InlineData("invalid-operation", 500, "InternalError")]
    [InlineData("database-update", 500, "InternalError")]
    [InlineData("database-busy", 503, "DatabaseUnavailable")]
    public async Task ExpectedConflictsAndUnexpectedFailuresHaveDistinctRedactedResponses(
        string scenario, int status, string code)
    {
        const string privateDetail = "secret internal details";
        Exception exception = scenario switch
        {
            "conflict" => new ImportException("DestinationChanged", false),
            "constraint" => new DbUpdateException(privateDetail, new SqliteException(privateDetail, 19, 2067)),
            "invalid-operation" => new InvalidOperationException(privateDetail),
            "database-update" => new DbUpdateException(privateDetail),
            "database-busy" => new DbUpdateException(privateDetail, new SqliteException(privateDetail, 5)),
            _ => throw new ArgumentOutOfRangeException(nameof(scenario))
        };
        var logger = new RecordingLogger();
        var middleware = new ApiErrorMiddleware(_ => Task.FromException(exception), logger);
        using var body = new MemoryStream();
        var context = new DefaultHttpContext { TraceIdentifier = "trace-for-test" };
        context.Response.Body = body;

        await middleware.InvokeAsync(context);

        Assert.Equal(status, context.Response.StatusCode);
        body.Position = 0;
        using var document = await JsonDocument.ParseAsync(body);
        Assert.Equal(code, document.RootElement.GetProperty("code").GetString());
        Assert.Equal(context.TraceIdentifier, document.RootElement.GetProperty("traceId").GetString());
        Assert.Equal(context.TraceIdentifier, logger.TraceId);
        Assert.DoesNotContain(privateDetail, document.RootElement.GetRawText());
        Assert.DoesNotContain(privateDetail, logger.Message);
    }

    private sealed class RecordingLogger : ILogger<ApiErrorMiddleware>
    {
        public string Message { get; private set; } = "";
        public object? TraceId { get; private set; }
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            Message = formatter(state, exception);
            TraceId = (state as IEnumerable<KeyValuePair<string, object?>>)?.Single(x => x.Key == "TraceId").Value;
        }
    }
}
