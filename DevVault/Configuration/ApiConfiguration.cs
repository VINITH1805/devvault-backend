using System.Text;
using DevVault.Services;
using Npgsql;

namespace DevVault.Configuration;

internal static class ApiConfiguration
{
    public static string Validate(IConfiguration config, IHostEnvironment environment)
    {
        var errors = new List<string>();
        foreach (var key in new[] { "ConnectionStrings:DefaultConnection", "Jwt:Issuer",
                     "Jwt:Audience", "Gemini:ApiKey" })
            if (string.IsNullOrWhiteSpace(config[key])) errors.Add(key);

        if (Encoding.UTF8.GetByteCount(config["Jwt:Key"]?.Trim() ?? "") < 32)
            errors.Add("Jwt:Key (minimum 32 UTF-8 bytes)");

        var origin = config["Cors:FrontendUrl"]?.Trim().TrimEnd('/') ?? "";
        if (!Uri.TryCreate(origin, UriKind.Absolute, out var uri) ||
            uri.GetLeftPart(UriPartial.Authority) != origin || uri.UserInfo.Length != 0 ||
            !(uri.Scheme == "https" || (environment.IsDevelopment() && uri.IsLoopback && uri.Scheme == "http")))
            errors.Add("Cors:FrontendUrl (one origin without a path)");

        var enabled = false;
        foreach (var provider in new[] { "GitHub", "Google" })
        {
            var id = !string.IsNullOrWhiteSpace(config[$"{provider}:ClientId"]);
            var secret = !string.IsNullOrWhiteSpace(config[$"{provider}:ClientSecret"]);
            if (id != secret) errors.Add($"{provider} credentials (incomplete pair)");
            enabled |= id && secret;
        }
        try
        {
            _ = GeminiClient.ResolveModels(config);
        }
        catch (InvalidOperationException)
        {
            errors.Add("Gemini model IDs or fallback configuration");
        }

        try
        {
            var database = new NpgsqlConnectionStringBuilder(config.GetConnectionString("DefaultConnection") ?? "");
            if (string.IsNullOrWhiteSpace(database.Host)) errors.Add("PostgreSQL host");
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException or OverflowException)
        {
            errors.Add("PostgreSQL connection string format");
        }
        if (!enabled) errors.Add("GitHub or Google credentials");
        if (config.GetValue("Gemini:TimeoutSeconds", 25) is < 1 or > 120)
            errors.Add("Gemini:TimeoutSeconds (1 to 120)");
        if (config["Auth:CookieSameSite"]?.ToLowerInvariant() is not (null or "none" or "strict" or "lax"))
            errors.Add("Auth:CookieSameSite (None, Strict or Lax)");
        if (config.GetValue("Auth:RefreshTokenDays", 14) is < 1 or > 90)
            errors.Add("Auth:RefreshTokenDays (1 to 90)");
        if (errors.Count > 0)
            throw new InvalidOperationException("Missing or invalid settings: " + string.Join(", ", errors));

        config["Cors:FrontendUrl"] = origin;
        return origin;
    }
}
