using StepScripts.Data;
using StepScripts.Endpoints;
using StepScripts.Services;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddSingleton<Database>();
builder.Services.AddSingleton<AuthService>();
builder.Services.AddSingleton<YouTubeSyncService>();
builder.Services.AddSingleton<SiteRenderer>();
builder.Services.AddHostedService<YouTubeSyncBackgroundService>();

builder.Services.AddHttpClient("YouTube", client =>
{
    client.Timeout = TimeSpan.FromSeconds(25);
    client.DefaultRequestHeaders.UserAgent.ParseAdd("StepScriptsBot/1.0 (+https://stepscripts.com)");
});

var app = builder.Build();

// Initialize SQLite schema and seed default admin & @step003 channel configuration
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<Database>();
    var auth = scope.ServiceProvider.GetRequiredService<AuthService>();
    await db.InitializeAsync(auth.HashPassword);
}

app.UseStaticFiles();

app.MapPublicEndpoints();
app.MapAdminEndpoints();

app.Run();

