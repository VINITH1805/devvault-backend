using DevVault.Services;

namespace DevVault.Endpoints;

public static class GenerationEndpoints
{
    public static void MapGenerationEndpoints(this IEndpointRouteBuilder routes)
    {
        routes.MapPost("/api/generate", GenerateAsync)
            .WithName("GenerateReleaseNotes")
            .WithTags("Generation");
    }

    private static async Task<IResult> GenerateAsync(GenerateReleaseRequest request, IGeminiService ai)
    {
        if (string.IsNullOrWhiteSpace(request.RawGitDiff))
        {
            return Results.BadRequest("Git diff cannot be empty.");
        }

        var result = await ai.AnalyzeGitDiffAsync(request.RawGitDiff);

        return result is not null
            ? Results.Ok(result)
            : Results.Problem("AI generation failed to return a valid response.", statusCode: 500);
    }
}
