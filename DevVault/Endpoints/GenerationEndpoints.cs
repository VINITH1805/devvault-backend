using System.Net;
using DevVault.Services;

namespace DevVault.Endpoints;

public static class GenerationEndpoints
{
    public static void MapGenerationEndpoints(this IEndpointRouteBuilder routes)
    {
        routes.MapPost("/api/generate", GenerateAsync)
            .WithName("GenerateReleaseNotes")
            .RequireAuthorization().RequireRateLimiting("ai")
            .WithTags("Generation");
    }

    private static async Task<IResult> GenerateAsync(
        GenerateReleaseRequest request, IGeminiService ai, CancellationToken ct)
    {
        if (request.RawGitDiff?.Length > 250_000 || request.RawGitDiff?.Contains('\0') == true)
            return Results.Problem(statusCode: 400, title: "Use a text diff up to 250,000 characters.");
        if (string.IsNullOrWhiteSpace(request.RawGitDiff))
            return Results.Problem(statusCode: 400, title: "Git diff cannot be empty.");

        var audience = request.Audience?.Trim().ToLowerInvariant() switch
        {
            null or "technical" => "Technical",
            "executive" => "Executive",
            "social" => "Social",
            _ => null
        };
        if (audience is null)
            return Results.Problem(statusCode: 400, title: "Choose Technical, Executive or Social.");

        try
        {
            var result = await ai.AnalyzeGitDiffAsync(request.RawGitDiff, audience, ct);
            if (result is null)
                return Results.Problem("Gemini returned an incomplete release package.", statusCode: 502);

            var primaryContent = audience switch
            {
                "Executive" => result.ExecutiveSummary,
                "Social" => result.SocialPost,
                _ => result.MarkdownNotes
            };
            return Results.Ok(new
            {
                audience,
                primaryContent,
                result.SemanticVersion,
                result.MarkdownNotes,
                result.ExecutiveSummary,
                result.SocialPost,
                result.GenerationMetadata
            });
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return Results.Problem("Gemini timed out.", statusCode: 504);
        }
        catch (HttpRequestException ex)
        {
            return ex.StatusCode switch
            {
                HttpStatusCode.TooManyRequests => Results.Problem("Gemini quota or rate limit reached.", statusCode: 429),
                HttpStatusCode.ServiceUnavailable => Results.Problem("Gemini is temporarily unavailable.", statusCode: 503),
                _ => Results.Problem("Gemini request failed. Check API configuration and connectivity.", statusCode: 502)
            };
        }
    }
}
