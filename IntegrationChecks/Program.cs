using DevVault.Configuration;
using DevVault.Data;
using DevVault.Models;
using DevVault.Services;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;

var connection = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("DEVVAULT_TEST_DB")
    ?? throw new InvalidOperationException("Set DEVVAULT_TEST_DB to a disposable local database ending in _test."));
if (connection.Host is not ("localhost" or "127.0.0.1") || connection.Database?.EndsWith("_test") != true)
    throw new InvalidOperationException("Only a local _test database is allowed.");

var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development" });
builder.WebHost.UseUrls("http://127.0.0.1:0");
builder.Logging.SetMinimumLevel(LogLevel.Warning);
builder.Configuration.Sources.Clear();
const string origin = "http://localhost:4200";
builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
{
    ["ConnectionStrings:DefaultConnection"] = connection.ConnectionString,
    ["Cors:FrontendUrl"] = origin,
    ["Jwt:Issuer"] = "test-api",
    ["Jwt:Audience"] = "test-client",
    ["Jwt:Key"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(48)),
    ["GitHub:ClientId"] = "fixture",
    ["GitHub:ClientSecret"] = "fixture",
    ["Gemini:ApiKey"] = "fixture"
});
await using var app = ApiHost.Build(builder);
await using var scope = app.Services.CreateAsyncScope();
var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
await db.Database.MigrateAsync();
var sessions = scope.ServiceProvider.GetRequiredService<IAuthSessionService>();
async Task<SessionIssueResult> SignIn(User user, string browser)
{
    var code = await sessions.CreateOneTimeCodeAsync(user, "GitHub", browser, default);
    return await sessions.ExchangeCodeAsync(code, default) ?? throw new InvalidOperationException("Exchange failed");
}
var first = new User { Id = Guid.NewGuid(), Username = "One", GitHubId = Guid.NewGuid().ToString() };
var second = new User { Id = Guid.NewGuid(), Username = "Two", GitHubId = Guid.NewGuid().ToString() };
db.AddRange(first, second);
await db.SaveChangesAsync();
await app.StartAsync();
using var client = new HttpClient(new HttpClientHandler { UseCookies = false, AllowAutoRedirect = false })
{ BaseAddress = new Uri(app.Urls.Single()) };

static void Assert(bool value, string label)
{
    if (!value) throw new InvalidOperationException(label);
    Console.WriteLine("PASS " + label);
}

async Task<JsonElement> Check(HttpMethod method, string path, int expected, object? body = null)
{
    using var request = new HttpRequestMessage(method, "/api/" + path);
    if (body != null) request.Content = JsonContent.Create(body);
    using var response = await client.SendAsync(request);
    Assert((int)response.StatusCode == expected, $"{method} {path} expected {expected}, got {(int)response.StatusCode}");
    return response.Content.Headers.ContentType?.MediaType == "application/json"
        ? await response.Content.ReadFromJsonAsync<JsonElement>() : default;
}

try
{
    await Check(HttpMethod.Get, "ready", 200);
    await Check(HttpMethod.Get, "auth/providers", 200);
    using (var login = await client.GetAsync("/api/auth/login/github"))
    {
        Assert((int)login.StatusCode == 302 && login.Headers.Location?.Host == "github.com",
            "GitHub challenge without following external redirects");
    }
    await Check(HttpMethod.Post, "generate", 401, new { rawGitDiff = "sample" });
    await Check(HttpMethod.Post, "auth/refresh", 403);
    client.DefaultRequestHeaders.Add("Origin", origin);
    await Check(HttpMethod.Post, "auth/refresh", 401);
    var browserCode = await sessions.CreateOneTimeCodeAsync(second, "GitHub", "Test", default);
    using (var exchange = await client.PostAsJsonAsync("/api/auth/exchange", new { code = browserCode }))
    {
        Assert(exchange.IsSuccessStatusCode, "browser exchange");
        var cookie = exchange.Headers.GetValues("Set-Cookie").Single();
        Assert(cookie.Contains("httponly", StringComparison.OrdinalIgnoreCase) &&
            cookie.Contains("path=/api/auth", StringComparison.OrdinalIgnoreCase), "refresh cookie scope");
        client.DefaultRequestHeaders.Add("Cookie", cookie.Split(';')[0]);
    }
    await Check(HttpMethod.Post, "auth/exchange", 401, new { code = browserCode });
    await Check(HttpMethod.Post, "auth/refresh", 200);
    client.DefaultRequestHeaders.Remove("Cookie");
    var code = await sessions.CreateOneTimeCodeAsync(first, "GitHub", null, default);
    async Task<SessionIssueResult?> Exchange()
    {
        await using var isolated = app.Services.CreateAsyncScope();
        return await isolated.ServiceProvider.GetRequiredService<IAuthSessionService>().ExchangeCodeAsync(code, default);
    }
    var results = await Task.WhenAll(Exchange(), Exchange());
    Assert(results.Count(x => x != null) == 1, "one redemption per code");
    var issued = results.Single(x => x != null)!;
    var rotated = await sessions.RefreshAsync(issued.RawRefreshToken, null, default);
    Assert(rotated != null && rotated.RawRefreshToken != issued.RawRefreshToken, "refresh rotation");
    client.DefaultRequestHeaders.Authorization = new("Bearer", issued.Payload.AccessToken);
    await Check(HttpMethod.Get, "auth/sessions", 401);
    client.DefaultRequestHeaders.Authorization = new("Bearer", rotated!.Payload.AccessToken);
    await Check(HttpMethod.Get, "auth/sessions", 200);
    await sessions.RevokeAllSessionsAsync(first.Id, default);
    Assert(!await db.UserSessions.AnyAsync(s => s.UserId == first.Id && s.RevokedAt == null), "session revocation");
    var chrome = await SignIn(first, "Chrome");
    var edge = await SignIn(first, "Edge");
    var independent = await SignIn(second, "Another account");
    client.DefaultRequestHeaders.Add("Cookie", TokenService.RefreshCookieName + "=" + chrome.RawRefreshToken);
    await Check(HttpMethod.Get, "auth/session-status", 204);
    client.DefaultRequestHeaders.Remove("Cookie");
    client.DefaultRequestHeaders.Authorization = new("Bearer", chrome.Payload.AccessToken);
    for (var attempt = 0; attempt < 10; attempt++)
        await Check(HttpMethod.Post, "generate", 400, new { rawGitDiff = "" });
    await Check(HttpMethod.Post, "generate", 429, new { rawGitDiff = "" });
    using (var invalid = await client.PostAsJsonAsync("/api/vault", new { title = "" }))
    {
        var problem = await invalid.Content.ReadFromJsonAsync<JsonElement>();
        Assert(invalid.Content.Headers.ContentType?.MediaType == "application/problem+json" &&
            problem.TryGetProperty("traceId", out _), "problem response with trace ID");
    }
    await Check(HttpMethod.Post, "vault", 400, new { title = "" });
    var project = await Check(HttpMethod.Post, "projects", 201, new { name = "Docs" });
    var projectId = project.GetProperty("id").GetGuid();
    var release = await Check(HttpMethod.Post, "vault", 201, new { title = "Change", markdownNotes = "Notes", projectId });
    var id = release.GetProperty("id").GetGuid();
    var history = await Check(HttpMethod.Get, "vault/history?limit=1", 200);
    Assert(history.GetArrayLength() == 1, "history page");
    await Check(HttpMethod.Get, "vault/history?limit=0", 400);
    client.DefaultRequestHeaders.Authorization = new("Bearer", edge.Payload.AccessToken);
    await Check(HttpMethod.Post, "auth/logout-all", 204);
    await Check(HttpMethod.Get, "auth/sessions", 401);
    client.DefaultRequestHeaders.Authorization = new("Bearer", chrome.Payload.AccessToken);
    client.DefaultRequestHeaders.Add("Cookie", TokenService.RefreshCookieName + "=" + chrome.RawRefreshToken);
    await Check(HttpMethod.Get, "auth/session-status", 401);
    await Check(HttpMethod.Post, "auth/refresh", 401);
    client.DefaultRequestHeaders.Remove("Cookie");
    await Check(HttpMethod.Get, "vault/history", 401);
    await Check(HttpMethod.Delete, $"vault/{id}", 401);
    var fresh = await SignIn(first, "Fresh sign-in");
    Assert(await sessions.RefreshAsync(chrome.RawRefreshToken, null, default) is null, "old refresh denied");
    client.DefaultRequestHeaders.Authorization = new("Bearer", fresh.Payload.AccessToken);
    await Check(HttpMethod.Get, $"vault/{id}", 200);
    client.DefaultRequestHeaders.Authorization = new("Bearer", independent.Payload.AccessToken);
    await Check(HttpMethod.Get, $"vault/{id}", 404);
    await Check(HttpMethod.Delete, $"vault/{id}", 404);
    await Check(HttpMethod.Get, $"projects/{projectId}", 404);
    await Check(HttpMethod.Post, "generate", 400, new { rawGitDiff = "" });
    var empty = await Check(HttpMethod.Get, "vault/history", 200);
    Assert(empty.GetArrayLength() == 0, "separate account histories");
}
finally
{
    await app.StopAsync();
    await db.Users.Where(u => u.Id == first.Id || u.Id == second.Id).ExecuteDeleteAsync();
}
