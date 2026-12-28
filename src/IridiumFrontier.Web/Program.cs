using System.Net;
using System.Text.Json.Serialization;
using IridiumFrontier.Application;
using IridiumFrontier.Data;
using IridiumFrontier.Engine;
using IridiumFrontier.Web.Hubs;
using IridiumFrontier.Web.Services;
using Microsoft.AspNetCore.Mvc;

var builder = WebApplication.CreateBuilder(args);

// Machine-specific settings, ignored by Git. Environment variables and the command line still win.
builder.Configuration
    .AddJsonFile("appsettings.Local.json", optional: true)
    .AddEnvironmentVariables()
    .AddCommandLine(args);

// Loopback only: there are no accounts, so the app must not be reachable from the network.
var urls = builder.Configuration["urls"];
if (string.IsNullOrWhiteSpace(urls))
{
    urls = "http://127.0.0.1:5150";
    builder.WebHost.UseUrls(urls);
}

var endpoints = builder.Configuration.GetSection("Kestrel:Endpoints").GetChildren().Select(e => e["Url"]);
foreach (var url in urls.Split(';', StringSplitOptions.RemoveEmptyEntries).Concat(endpoints.OfType<string>()))
{
    var host = Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri.Host.Trim('[', ']') : "";
    if (host != "localhost" && !(IPAddress.TryParse(host, out var address) && IPAddress.IsLoopback(address)))
    {
        throw new InvalidOperationException(
            $"Refusing to listen on '{url}'. This release only serves loopback addresses.");
    }
}

builder.Services
    .AddControllersWithViews(options => options.Filters.Add(new AutoValidateAntiforgeryTokenAttribute()))
    .AddJsonOptions(options => options.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services.AddSignalR();
builder.Services.AddSingleton(provider => new GameStore(
    DatabaseLocation.Resolve(provider.GetRequiredService<IConfiguration>()["Database:Path"])));
builder.Services.AddSingleton<GameEngine>();
builder.Services.AddFrontierControllers(builder.Configuration);
builder.Services.AddSingleton<LearningService>();
builder.Services.AddSingleton<GameSessionService>();
builder.Services.AddSingleton<GameViewBuilder>();

var app = builder.Build();

var store = app.Services.GetRequiredService<GameStore>();
await store.InitializeAsync();
app.Logger.LogInformation("Database: {Path}", store.DatabasePath);

app.Use(async (context, next) =>
{
    var headers = context.Response.Headers;
    headers.ContentSecurityPolicy =
        "default-src 'self'; img-src 'self' data:; frame-ancestors 'none'; base-uri 'self'; form-action 'self'";
    headers.XContentTypeOptions = "nosniff";
    headers.XFrameOptions = "DENY";
    await next();
});

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/error");
}

app.UseStaticFiles();
app.UseRouting();
app.MapControllers();
app.MapHub<GameHub>("/hubs/games");
app.MapGet("/health", () => Results.Text("ok"));
app.Map("/error", () => Results.Problem("Something went wrong. See the server console."));

app.Run();

public partial class Program;
