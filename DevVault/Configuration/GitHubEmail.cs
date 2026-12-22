using Microsoft.AspNetCore.Authentication.OAuth;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text.Json;

namespace DevVault.Configuration;

internal static class GitHubEmail
{
    // A public profile address alone is insufficient for cross-provider linking.
    public static async Task VerifyAsync(OAuthCreatingTicketContext context)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://api.github.com/user/emails");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", context.AccessToken);
        request.Headers.UserAgent.ParseAdd("DevVault/1.0");
        using var response = await context.Backchannel.SendAsync(request, context.HttpContext.RequestAborted);
        response.EnsureSuccessStatusCode();
        var entries = await response.Content.ReadFromJsonAsync<JsonElement>(context.HttpContext.RequestAborted);
        foreach (var entry in entries.EnumerateArray())
        {
            if (!entry.GetProperty("primary").GetBoolean() || !entry.GetProperty("verified").GetBoolean())
                continue;
            var email = entry.GetProperty("email").GetString();
            if (!string.IsNullOrWhiteSpace(email))
                context.Identity!.AddClaim(new Claim("devvault:verified_email", email));
            break;
        }
    }
}
