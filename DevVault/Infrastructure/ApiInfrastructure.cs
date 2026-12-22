using System.Net;
using System.Security.Claims;
using System.Threading.RateLimiting;
using DevVault.Data;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace DevVault.Infrastructure;

internal static class ApiInfrastructure
{
    public static void AddApiInfrastructure(this IServiceCollection services, IConfiguration config, string origin)
    {
        services.AddCors(options => options.AddPolicy("Frontend", policy =>
            policy.WithOrigins(origin).AllowAnyHeader().AllowAnyMethod().AllowCredentials()));

        services.Configure<ForwardedHeadersOptions>(options =>
        {
            options.ForwardedHeaders = ForwardedHeaders.XForwardedProto | ForwardedHeaders.XForwardedFor;
            foreach (var ip in config.GetSection("Proxy:KnownProxies").Get<string[]>() ?? [])
                options.KnownProxies.Add(IPAddress.Parse(ip));
        });
        services.AddProblemDetails(options => options.CustomizeProblemDetails = context =>
            context.ProblemDetails.Extensions["traceId"] = context.HttpContext.TraceIdentifier);
        services.AddExceptionHandler<ApiExceptionHandler>();
        services.AddHealthChecks().AddCheck<DatabaseCheck>("postgres", timeout: TimeSpan.FromSeconds(5));
        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.AddPolicy("ai", context => Window(
                context.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "anonymous", 10));
            options.AddPolicy("auth", context => Window(
                context.Connection.RemoteIpAddress?.ToString() ?? "unknown", 90));
        });
    }

    private static RateLimitPartition<string> Window(string key, int limit) =>
        RateLimitPartition.GetFixedWindowLimiter(key, _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = limit,
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0
        });
}

internal sealed class DatabaseCheck(AppDbContext db) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        try
        {
            if (!await db.Database.CanConnectAsync(cancellationToken) ||
                (await db.Database.GetPendingMigrationsAsync(cancellationToken)).Any())
                return HealthCheckResult.Unhealthy();
            return HealthCheckResult.Healthy();
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            return HealthCheckResult.Unhealthy();
        }
    }
}
