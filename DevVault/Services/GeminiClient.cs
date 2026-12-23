using System.Diagnostics;
using System.Net;
using System.Text.RegularExpressions;

namespace DevVault.Services;

public sealed record GeminiReply(string Json, string Model, bool FallbackUsed, long DurationMs);

public sealed class GeminiClient(HttpClient http, IConfiguration config, ILogger<GeminiClient> logger)
{
    private const string Lite = "gemini-3.5-flash-lite";
    private const string Flash = "gemini-3.8-flash";

    private static string PrimaryModel(IConfiguration config)
    {
        var primary = config["Gemini:PrimaryModel"]?.Trim();
        if (!string.IsNullOrEmpty(primary)) return primary;

        var oldUrl = config["Gemini:EndPoint"]?.Trim();
        if (string.IsNullOrEmpty(oldUrl)) return Lite;
        var match = Regex.Match(oldUrl,
            @"^https://generativelanguage\.googleapis\.com/v1beta/models/([A-Za-z0-9._-]+):generateContent(\?key=)?$");
        if (!match.Success) throw new InvalidOperationException("Set Gemini:PrimaryModel to a model ID.");
        return match.Groups[1].Value;
    }

    internal static (string Primary, string Fallback, bool Enabled) ResolveModels(IConfiguration config)
    {
        var primary = PrimaryModel(config);
        var fallback = config["Gemini:FallbackModel"]?.Trim() ?? Flash;
        var enabled = config.GetValue("Gemini:EnableFallback", false);
        if (!ValidModel(primary) || (enabled && !ValidModel(fallback)))
            throw new InvalidOperationException("Check Gemini model IDs.");
        return (primary, fallback, enabled);
    }

    public async Task<GeminiReply> GenerateAsync(
        string prompt, string input, object schema, CancellationToken ct)
    {
        var key = config["Gemini:ApiKey"]?.Trim();
        var (primary, fallback, enabled) = ResolveModels(config);
        var seconds = config.GetValue("Gemini:TimeoutSeconds", 25);
        if (string.IsNullOrEmpty(key) || seconds is < 1 or > 120)
            throw new InvalidOperationException("Check Gemini key and timeout (1-120 seconds).");

        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(seconds));
        var timer = Stopwatch.StartNew();
        var model = primary;
        var retry = false;
        try
        {
            while (true)
            {
                budget.Token.ThrowIfCancellationRequested();
                var generation = new Dictionary<string, object>
                {
                    ["responseMimeType"] = "application/json",
                    ["responseSchema"] = schema
                };
                if (model == Flash)
                    generation["thinkingConfig"] = new { thinkingLevel = "LOW" };

                var payload = new
                {
                    systemInstruction = new { parts = new[] { new { text = prompt } } },
                    contents = new[] { new { role = "user", parts = new[] { new { text = input } } } },
                    generationConfig = generation
                };
                using var request = new HttpRequestMessage(HttpMethod.Post,
                    $"https://generativelanguage.googleapis.com/v1beta/models/{model}:generateContent")
                {
                    Content = JsonContent.Create(payload)
                };
                request.Headers.Add("x-goog-api-key", key);
                using var response = await http.SendAsync(request, budget.Token);
                logger.LogInformation("Gemini {Model} fallback={Fallback} HTTP {Status} elapsed={ElapsedMs}ms",
                    model, retry, (int)response.StatusCode, timer.ElapsedMilliseconds);

                if (enabled && !retry && primary != fallback &&
                    response.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable)
                {
                    logger.LogWarning("Switching Gemini from {Primary} to {Fallback} after HTTP {Status}",
                        primary, fallback, (int)response.StatusCode);
                    retry = true;
                    model = fallback;
                    continue;
                }

                response.EnsureSuccessStatusCode();
                var json = await response.Content.ReadAsStringAsync(budget.Token);
                return new GeminiReply(json, model, retry, timer.ElapsedMilliseconds);
            }
        }
        catch (OperationCanceledException)
        {
            logger.LogWarning("Gemini {Model} stopped after {ElapsedMs}ms. Caller cancelled={Cancelled}",
                model, timer.ElapsedMilliseconds, ct.IsCancellationRequested);
            throw;
        }
        catch (HttpRequestException ex) when (ex.StatusCode is null)
        {
            logger.LogWarning("Gemini {Model} transport failure {Error} after {ElapsedMs}ms",
                model, ex.HttpRequestError, timer.ElapsedMilliseconds);
            throw;
        }
    }

    private static bool ValidModel(string model) =>
        Regex.IsMatch(model, @"^[a-z0-9][a-z0-9._-]{0,127}\z");
}
