using System.Net;
using System.Security.Claims;

namespace DevVault.Endpoints;

internal static class EndpointSupport
{
    public static bool TryGetUserId(this ClaimsPrincipal principal, out Guid userId) =>
        Guid.TryParse(principal.FindFirstValue(ClaimTypes.NameIdentifier), out userId);

    public static IResult GeminiFailure(HttpRequestException error) => error.StatusCode switch
    {
        HttpStatusCode.TooManyRequests => Results.Problem("Gemini quota or rate limit reached.", statusCode: 429),
        HttpStatusCode.ServiceUnavailable => Results.Problem("Gemini is temporarily unavailable.", statusCode: 503),
        _ => Results.Problem("Gemini request failed. Check API configuration and connectivity.", statusCode: 502)
    };
}
