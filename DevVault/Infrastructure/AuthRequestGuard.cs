namespace DevVault.Infrastructure;

internal sealed class AuthRequestGuard(RequestDelegate next, IConfiguration config)
{
    public async Task InvokeAsync(HttpContext context)
    {
        var request = context.Request;
        if (request.Path.StartsWithSegments("/api"))
        {
            context.Response.Headers.CacheControl = "no-store";
            context.Response.Headers["Referrer-Policy"] = "no-referrer";
            context.Response.Headers["X-Content-Type-Options"] = "nosniff";
        }

        if (request.Path.StartsWithSegments("/api/auth") && HttpMethods.IsPost(request.Method)
            && !string.Equals(request.Headers.Origin.ToString(), config["Cors:FrontendUrl"], StringComparison.OrdinalIgnoreCase))
        {
            await Results.Problem(statusCode: 403, title: "Frontend origin required").ExecuteAsync(context);
            return;
        }
        await next(context);
    }
}
