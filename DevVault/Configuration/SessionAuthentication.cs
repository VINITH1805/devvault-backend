using DevVault.Data;
using Microsoft.EntityFrameworkCore;
using System.Security.Claims;
using DevVault.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;
using System.Text;

namespace DevVault.Configuration;

internal static class SessionAuthentication
{
    public static void AddSessionAuthentication(this IServiceCollection services, IConfiguration config, IHostEnvironment environment)
    {
        services.AddMemoryCache();
        services.AddScoped<ITokenService, TokenService>();
        services.AddScoped<IAuthSessionService, AuthSessionService>();
        var authBuilder = services.AddAuthentication(options =>
        {
            options.DefaultAuthenticateScheme = JwtBearerDefaults.AuthenticationScheme;
            options.DefaultChallengeScheme = JwtBearerDefaults.AuthenticationScheme;
            options.DefaultSignInScheme = CookieAuthenticationDefaults.AuthenticationScheme;
        })
        .AddCookie(options =>
        {
            options.ExpireTimeSpan = TimeSpan.FromMinutes(3);
            options.SlidingExpiration = false;
            options.Cookie.HttpOnly = true;
            options.Cookie.SecurePolicy = environment.IsDevelopment()
                ? CookieSecurePolicy.SameAsRequest : CookieSecurePolicy.Always;
            options.LoginPath = "/api/auth/login";
            options.Events.OnRedirectToLogin = context =>
            {
                if (context.Request.Path.StartsWithSegments("/api"))
                {
                    context.Response.StatusCode = 401;
                    return Task.CompletedTask;
                }
                context.Response.Redirect(context.RedirectUri);
                return Task.CompletedTask;
            };
        })
        .AddJwtBearer(options =>
        {
            options.IncludeErrorDetails = false;
            // A valid signature alone does not mean this session is still active.
            options.Events.OnTokenValidated = async context =>
            {
                if (!Guid.TryParse(context.Principal?.FindFirstValue(ClaimTypes.NameIdentifier), out var userId)
                    || !Guid.TryParse(context.Principal?.FindFirstValue("session_id"), out var sessionId))
                {
                    context.Fail("Missing session.");
                    return;
                }

                var db = context.HttpContext.RequestServices.GetRequiredService<AppDbContext>();
                var active = await db.UserSessions.AnyAsync(s =>
                    s.Id == sessionId && s.UserId == userId && s.RevokedAt == null && s.ExpiresAt > DateTime.UtcNow,
                    context.HttpContext.RequestAborted);
                if (!active) context.Fail("Inactive session.");
            };
            options.TokenValidationParameters = new TokenValidationParameters
            {
                ValidateIssuer = true,
                ValidateAudience = true,
                ValidateLifetime = true,
                ClockSkew = TimeSpan.Zero,
                ValidateIssuerSigningKey = true,
                ValidIssuer = config["Jwt:Issuer"],
                ValidAudience = config["Jwt:Audience"],
                IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(config["Jwt:Key"]!))
            };
        });

        Task LoginFailed(RemoteFailureContext context)
        {
            context.HandleResponse();
            context.Response.Redirect(config["Cors:FrontendUrl"] + "/login?error=login_failed");
            return Task.CompletedTask;
        }

        if (!string.IsNullOrWhiteSpace(config["GitHub:ClientId"]))
        {
            authBuilder.AddGitHub("GitHub", options =>
            {
                options.ClientId = config["GitHub:ClientId"]!;
                options.ClientSecret = config["GitHub:ClientSecret"]!;
                options.Events.OnRemoteFailure = LoginFailed;
                options.CallbackPath = "/signin-github";
                options.Scope.Add("user:email");
                options.Events.OnCreatingTicket = GitHubEmail.VerifyAsync;
                options.ClaimActions.MapJsonKey("avatar_url", "avatar_url");
            });
        }

        var googleClientId = config["Google:ClientId"];
        var googleClientSecret = config["Google:ClientSecret"];
        if (!string.IsNullOrWhiteSpace(googleClientId) && !string.IsNullOrWhiteSpace(googleClientSecret))
        {
            authBuilder.AddGoogle("Google", options =>
            {
                options.ClientId = googleClientId;
                options.ClientSecret = googleClientSecret;
                options.Events.OnRemoteFailure = LoginFailed;
                options.CallbackPath = "/signin-google";
                options.Scope.Add("email");
                options.Scope.Add("profile");
                options.ClaimActions.MapJsonKey("email_verified", "email_verified");
                options.ClaimActions.MapJsonKey("email_verified", "verified_email");
                options.ClaimActions.MapJsonKey("picture", "picture");
            });
        }

        services.AddAuthorization();

    }
}
