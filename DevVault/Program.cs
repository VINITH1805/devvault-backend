using DevVault.Configuration;

var app = ApiHost.Build(WebApplication.CreateBuilder(args));
app.Run();
