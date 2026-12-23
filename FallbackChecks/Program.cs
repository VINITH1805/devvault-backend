using System.Net;
using System.Text.Json;
using DevVault.Endpoints;
using DevVault.Services;

var builder = WebApplication.CreateBuilder(args);
builder.Logging.ClearProviders();
builder.Services.AddAuthorization();
builder.Configuration["Gemini:ApiKey"] = "simulation";
builder.Configuration["Gemini:PrimaryModel"] = "gemini-3.5-flash-lite";
builder.Configuration["Gemini:FallbackModel"] = "gemini-3.8-flash";
builder.Configuration["Gemini:TimeoutSeconds"] = "2";
builder.WebHost.UseUrls("http://127.0.0.1:0");
var fake = new Simulation();
builder.Services.AddSingleton(new HttpClient(fake));
builder.Services.AddScoped<GeminiClient>();
builder.Services.AddScoped<IGeminiService, GeminiService>();
builder.Services.AddScoped<ICareerImpactService, CareerImpactService>();
await using var app = builder.Build();
app.MapGroup("").AllowAnonymous().MapGenerationEndpoints();
await app.StartAsync();
using var api = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

async Task Check(string label, int expected, bool enabled, params int[] replies)
{
    builder.Configuration["Gemini:EnableFallback"] = enabled.ToString();
    fake.Replies = new Queue<int>(replies);
    fake.Models.Clear();
    using var response = await api.PostAsJsonAsync("/api/generate",
        new { rawGitDiff = "Added export", audience = "Executive" });
    if ((int)response.StatusCode != expected || fake.Replies.Count != 0 || fake.Models.Count != replies.Length)
        throw new Exception($"{label}: HTTP {(int)response.StatusCode}, {fake.Models.Count} attempts");
    if (expected == 200)
    {
        var json = await response.Content.ReadFromJsonAsync<JsonElement>();
        var meta = json.GetProperty("generationMetadata");
        if (meta.GetProperty("fallbackUsed").GetBoolean() != (replies.Length == 2)
            || meta.GetProperty("modelUsed").GetString() != fake.Models.Last()
            || json.GetProperty("primaryContent").GetString() != "Summary")
            throw new Exception(label);
    }
    Console.WriteLine($"PASS {label}: HTTP {expected}, {replies.Length} attempt(s)");
}

await Check("Primary", 200, true, 200);
await Check("Quota", 200, true, 429, 200);
await Check("Unavailable", 200, true, 503, 200);
await Check("Both unavailable", 503, true, 429, 503);
await Check("Disabled", 429, false, 429);
await Check("Rejected request", 502, true, 400);
await Check("Credentials rejected", 502, true, 403);
await Check("Malformed response", 502, false, 901);
await Check("Incomplete candidate", 502, false, 902);
await Check("Unsavable notes", 502, false, 903);
await Check("Timeout", 504, true, 0);
builder.Configuration["Gemini:PrimaryModel"] = "";
builder.Configuration["Gemini:EndPoint"] =
    "https://generativelanguage.googleapis.com/v1beta/models/gemini-3.5-flash-lite:generateContent?key=";
await Check("Legacy endpoint", 200, false, 200);
await using (var scope = app.Services.CreateAsyncScope())
{
    var career = scope.ServiceProvider.GetRequiredService<ICareerImpactService>();
    foreach (var status in new[] { 904, 905 })
    {
        fake.Models.Clear();
        fake.Replies.Enqueue(status);
        var draft = await career.CreateAsync([], "Developer", "", default);
        if (status == 904 ? draft?.AppraisalSummary != "Summary" : draft is not null)
            throw new InvalidOperationException("Career response validation failed");
        Console.WriteLine(status == 904 ? "PASS career draft" : "PASS oversized career bullet list rejected");
    }
}
await app.StopAsync();

sealed class Simulation : HttpMessageHandler
{
    public Queue<int> Replies { get; set; } = new();
    public List<string> Models { get; } = new();

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var model = request.RequestUri!.Segments.Last().Split(':')[0];
        var expected = Models.Count == 0 ? "gemini-3.5-flash-lite" : "gemini-3.8-flash";
        if (model != expected || request.Headers.GetValues("x-goog-api-key").Single() != "simulation")
            throw new Exception("Incorrect model or key");
        Models.Add(model);
        var payload = await request.Content!.ReadFromJsonAsync<JsonElement>(ct);
        var config = payload.GetProperty("generationConfig");
        if (model == "gemini-3.8-flash" &&
            config.GetProperty("thinkingConfig").GetProperty("thinkingLevel").GetString() != "LOW")
            throw new Exception("Expected low thinking");
        var code = Replies.Dequeue();
        if (code == 0) await Task.Delay(Timeout.Infinite, ct);
        var text = JsonSerializer.Serialize(new AIReleaseResponse("Minor", "Notes", "Summary", "Post"));
        if (code == 901) text = "invalid";
        if (code == 903) text = JsonSerializer.Serialize(new AIReleaseResponse("Minor", new string('x', 100001), "Summary", "Post"));
        if (code is 904 or 905)
            text = JsonSerializer.Serialize(new CareerDraft("Summary",
                Enumerable.Repeat("Contributed", code == 904 ? 1 : 7).ToArray(), []));
        var finishReason = code == 902 ? "MAX_TOKENS" : "STOP";
        var content = new { parts = new[] { new { text } } };
        return new HttpResponseMessage(code >= 900 ? HttpStatusCode.OK : (HttpStatusCode)code)
        {
            Content = JsonContent.Create(new { candidates = new[] { new { finishReason, content } } })
        };
    }
}
