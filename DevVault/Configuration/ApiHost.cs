using DevVault.Data;
using DevVault.Endpoints;
using DevVault.Infrastructure;
using DevVault.Services;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.EntityFrameworkCore;

namespace DevVault.Configuration;

public static class ApiHost
{
    public static WebApplication Build(WebApplicationBuilder builder)
    {
        var origin = ApiConfiguration.Validate(builder.Configuration, builder.Environment);

        builder.WebHost.ConfigureKestrel(options => options.Limits.MaxRequestBodySize = 2_097_152);
        builder.Services.AddDbContext<AppDbContext>(options =>
            options.UseNpgsql(builder.Configuration.GetConnectionString("DefaultConnection")));
        builder.Services.AddHttpClient<GeminiClient>(client =>
        {
            client.Timeout = Timeout.InfiniteTimeSpan;
            client.MaxResponseContentBufferSize = 2_097_152;
        }).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
        builder.Services.AddScoped<IGeminiService, GeminiService>();
        builder.Services.AddScoped<ICareerImpactService, CareerImpactService>();
        builder.Services.AddSessionAuthentication(builder.Configuration, builder.Environment);
        builder.Services.AddApiInfrastructure(builder.Configuration, origin);
        builder.Services.AddOpenApi();

        builder.Services.Configure<RouteHandlerOptions>(options => options.ThrowOnBadRequest = false);

        var app = builder.Build();
        app.UseForwardedHeaders();
        app.UseExceptionHandler();
        app.UseStatusCodePages();
        if (!app.Environment.IsDevelopment())
        {
            app.UseHsts();
            app.UseHttpsRedirection();
        }
        app.UseRouting();
        app.UseCors("Frontend");
        app.UseMiddleware<AuthRequestGuard>();
        app.UseAuthentication();
        app.UseAuthorization();
        app.UseRateLimiter();

        if (app.Environment.IsDevelopment()) app.MapOpenApi();
        app.MapGet("/", () => "DevVault API Engine is Running!");
        app.MapHealthChecks("/api/health", new HealthCheckOptions { Predicate = _ => false });
        app.MapHealthChecks("/api/ready");
        app.MapAuthEndpoints();
        app.MapGenerationEndpoints();
        app.MapVaultEndpoints();
        app.MapProjectEndpoints();
        app.MapCareerEndpoints();
        return app;
    }
}
