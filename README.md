# DevVault API

ASP.NET Core 10 Minimal API with EF Core, PostgreSQL, GitHub or Google sign-in and Gemini. The Angular frontend remains a separate project. Read REVIEW.md before deployment.

## Local setup on Windows

1. Extract into a new directory. Keep your existing local configuration private. The supplied ZIP did not contain appsettings.Development.json. Copy your own file into DevVault if you use it, or configure user secrets. Do not overwrite your existing project before comparing changes.
2. Install the .NET 10 SDK and PostgreSQL. Run the commands below in PowerShell from the folder containing DevVault.slnx.

```powershell
dotnet restore DevVault.slnx
dotnet dev-certs https --trust
```

In Visual Studio, right-click DevVault and choose Manage User Secrets. Merge the following keys into the private JSON and replace the examples. Keep your existing JWT settings if upgrading. Remove Google or GitHub entirely if you use only one. For a new development key, use a password manager to generate at least 32 random bytes encoded as Base64. Do not use a sample string.

```json
{
  "ConnectionStrings:DefaultConnection": "Host=localhost;Database=devvault;Username=YOUR_USER;Password=YOUR_PASSWORD",
  "Jwt:Issuer": "DevVault.Api",
  "Jwt:Audience": "DevVault.UI",
  "Jwt:Key": "",
  "GitHub:ClientId": "",
  "GitHub:ClientSecret": "",
  "Google:ClientId": "",
  "Google:ClientSecret": "",
  "Gemini:ApiKey": "",
  "Gemini:PrimaryModel": "YOUR_ENABLED_MODEL_ID",
  "Cors:FrontendUrl": "http://localhost:4200"
}
```

3. Set provider redirect URLs to https://localhost:7003/signin-github and https://localhost:7003/signin-google for the providers you enable. Use separate development OAuth clients. The API redirects the browser to Angular at http://localhost:4200/auth/callback after sign-in.
4. Use a local database first. Review migrations and back up existing data before applying pending changes. Install dotnet-ef 10 if it is missing.

```powershell
$env:ASPNETCORE_ENVIRONMENT = "Development"
dotnet tool install --global dotnet-ef --version 10.0.8
dotnet ef migrations list --project DevVault
dotnet ef database update --project DevVault
dotnet run --project DevVault --launch-profile https
```

5. In Angular's src/environments/environment.development.ts use the following value, without a trailing slash. Restart npm start.

```typescript
export const environment = { production: false, apiUrl: 'https://localhost:7003' };
```

The http profile uses http://localhost:5282. Never send HTTPS to 5282. Prefer the https profile for OAuth. The local https profile sets SameSite=None for HTTP Angular and HTTPS API development. If the browser blocks cross-site cookies, serve Angular with trusted HTTPS too and update Cors__FrontendUrl in launchSettings.json and the configured frontend URL to match.

## Quick diagnosis

| Request | Expected |
|---|---|
| GET /api/health | HTTP 200 when the process is running |
| GET /api/ready | HTTP 200 when PostgreSQL is reachable and applied migrations are current |
| GET /api/auth/providers | JSON with configured provider names |
| POST /api/auth/refresh from Angular before sign-in | HTTP 401 when no refresh cookie exists |
| POST /api/auth/* with missing or mismatched Origin | HTTP 403 |
| POST /api/generate without a bearer token | HTTP 401 |

If startup fails, check the reported setting names. The archived files contain no working database password, signing key, OAuth secret or AI key. Do not send credentials or callback URLs containing codes in screenshots.

## Run checks

```powershell
dotnet build DevVault.slnx -c Release
dotnet run --project FallbackChecks -c Release --no-build
$env:DEVVAULT_TEST_DB = "Host=127.0.0.1;Database=devvault_test;Username=YOUR_USER;Password=YOUR_TEST_PASSWORD"
dotnet run --project IntegrationChecks -c Release --no-build
dotnet publish DevVault/DevVault.csproj -c Release -o ./publish
```

Use a dedicated disposable local PostgreSQL database ending in _test. The checks apply migrations and write synthetic users. Create the test database beforehand if the test role lacks CREATE DATABASE. FallbackChecks uses an isolated HTTP simulation. IntegrationChecks uses real Kestrel and PostgreSQL with fixture configuration. Neither needs a live provider account.

## Deployment

Build from the solution root with docker build -t devvault-api . and expose container port 8080 behind an HTTPS ingress. Set ASPNETCORE_ENVIRONMENT=Production. Replace colons in configuration keys with double underscores for environment variables. Supply secrets at runtime. Set Cors__FrontendUrl to a single HTTPS frontend origin, AllowedHosts to your API hostname and Proxy__KnownProxies__0 to the trusted ingress IP if forwarding headers. Additional addresses use successive indices. The default forwarding limit is one hop. Confirm the scheme and client address in staging before enabling traffic. Avoid trusting arbitrary incoming forwarding headers.

Use Auth__CookieSameSite=Lax for same-site deployments. For distinct sites use None with HTTPS and verify browser cookie acceptance. Prefer same-site domains. Configure Gemini__PrimaryModel for a model available to your account. Fallback is off unless Gemini__EnableFallback=true and a suitable Gemini__FallbackModel is available. Keep secrets and provider URLs with credentials out of source control.

Apply reviewed EF migrations once in a release job. Containers do not migrate on boot. Use /api/ready for traffic admission and /api/health for liveness. Start with one API instance. Pending sign-in codes and rate limits are held in process. See REVIEW.md for scale-out requirements.
