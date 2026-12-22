using Microsoft.AspNetCore.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace DevVault.Infrastructure;

internal sealed class ApiExceptionHandler(ILogger<ApiExceptionHandler> log) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext context, Exception exception, CancellationToken ct)
    {
        var status = exception switch
        {
            BadHttpRequestException bad => bad.StatusCode,
            DbUpdateConcurrencyException => 409,
            DbUpdateException { InnerException: PostgresException { SqlState: PostgresErrorCodes.UniqueViolation } } => 409,
            NpgsqlException { IsTransient: true } or DbUpdateException { InnerException: NpgsqlException { IsTransient: true } } => 503,
            TimeoutException or OperationCanceledException => 504,
            _ => 500
        };
        log.Log(status >= 500 ? LogLevel.Error : LogLevel.Warning,
            "Request {TraceId} failed on {Endpoint} with {Type} ({Status})",
            context.TraceIdentifier, context.GetEndpoint()?.DisplayName, exception.GetType().Name, status);
        await Results.Problem(statusCode: status).ExecuteAsync(context);
        return true;
    }
}
