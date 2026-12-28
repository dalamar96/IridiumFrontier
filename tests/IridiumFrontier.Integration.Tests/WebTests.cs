using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace IridiumFrontier.Integration.Tests;

public sealed class FrontierWeb(string databasePath, Action<IWebHostBuilder>? configure = null)
    : WebApplicationFactory<IridiumFrontier.Web.Controllers.GamesController>
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("Database:Path", databasePath);
        builder.UseSetting("LocalInference:Enabled", "false"); // Whatever this machine's own settings say.
        builder.UseEnvironment(Environments.Production);
        configure?.Invoke(builder);
    }

    public HttpClient Browser() => CreateClient(new WebApplicationFactoryClientOptions
    {
        AllowAutoRedirect = false,
        BaseAddress = new Uri("http://localhost"),
    });
}

public sealed class WebTests : IAsyncLifetime
{
    private readonly TempDatabase db = new();
    private FrontierWeb app = null!;
    private HttpClient http = null!;

    public async Task InitializeAsync()
    {
        await db.InitializeAsync();
        app = new FrontierWeb(db.File);
        http = app.Browser();
    }

    public async Task DisposeAsync()
    {
        http.Dispose();
        await app.DisposeAsync();
        await db.DisposeAsync();
    }

    public static async Task<string> TokenAsync(HttpClient client, string page = "/games/new")
    {
        var html = await client.GetStringAsync(page);
        return Regex.Match(html, "name=\"__RequestVerificationToken\" type=\"hidden\" value=\"([^\"]+)\"").Groups[1].Value;
    }

    public static async Task<string> CreateAsync(
        HttpClient client, string[] controllers, int rounds = 8, string seed = "31337")
    {
        var fields = new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = await TokenAsync(client),
            ["Name"] = "Test colony",
            ["Seed"] = seed,
            ["PlayerCount"] = controllers.Length.ToString(),
            ["Rounds"] = rounds.ToString(),
        };
        for (var i = 0; i < controllers.Length; i++)
        {
            fields[$"Seats[{i}].Name"] = controllers[i] == "human" ? "Chad" : $"Bot {i}";
            fields[$"Seats[{i}].Controller"] = controllers[i];
        }

        var response = await client.PostAsync("/games", new FormUrlEncodedContent(fields));
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        return response.Headers.Location!.OriginalString.Split('/')[^1];
    }

    private static readonly string[] Solo = ["human", "balanced", "industrialist", "conservative"];

    private async Task<(HttpStatusCode Status, JsonElement Body)> PostAsync(string path, object body, string token)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body) };
        request.Headers.Add("RequestVerificationToken", token);
        var response = await http.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        return (response.StatusCode, text.StartsWith('{') ? JsonDocument.Parse(text).RootElement : default);
    }

    private async Task<JsonElement> GetAsync(string path) =>
        JsonDocument.Parse(await http.GetStringAsync(path)).RootElement;

    [Fact]
    public async Task Pages_render_with_security_headers()
    {
        foreach (var path in new[] { "/", "/games/new", "/research", "/health" })
        {
            var response = await http.GetAsync(path);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Contains("default-src 'self'", response.Headers.GetValues("Content-Security-Policy").Single());
        }

        Assert.Contains("value=\"Chad\"", await http.GetStringAsync("/games/new"));
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync("/games/nope")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync("/api/games/nope/state")).StatusCode);
        var id = await CreateAsync(http, Solo);
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync($"/games/{id}")).StatusCode);
    }

    [Fact]
    public async Task Foreign_host_names_are_refused()
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "/") { Headers = { Host = "evil.example" } };
        Assert.Equal(HttpStatusCode.BadRequest, (await http.SendAsync(request)).StatusCode);
    }

    [Fact]
    public async Task State_changes_require_the_antiforgery_token()
    {
        var id = await CreateAsync(http, Solo);
        var response = await http.PostAsJsonAsync($"/api/games/{id}/decisions", new { revision = 0, phase = "Planning" });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var form = await http.PostAsync($"/games/{id}/delete", new FormUrlEncodedContent([]));
        Assert.Equal(HttpStatusCode.BadRequest, form.StatusCode);
        Assert.Equal(0, (await GetAsync($"/api/games/{id}/state")).GetProperty("revision").GetInt32());
    }

    [Fact]
    public async Task Invalid_game_setup_is_explained_on_the_form()
    {
        var token = await TokenAsync(http);
        var response = await http.PostAsync("/games", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = token,
            ["PlayerCount"] = "2",
            ["Rounds"] = "20",
            ["Seats[0].Name"] = "A",
            ["Seats[0].Controller"] = "human",
            ["Seats[1].Name"] = "B",
            ["Seats[1].Controller"] = "human",
        }));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("at most one human", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Human_view_hides_rival_holdings_and_submissions_are_checked()
    {
        var id = await CreateAsync(http, Solo);
        var token = await TokenAsync(http, $"/games/{id}");
        var state = await GetAsync($"/api/games/{id}/state");
        Assert.Equal("play", state.GetProperty("mode").GetString());
        Assert.Equal(1000, state.GetProperty("you").GetProperty("cash").GetInt32());
        foreach (var player in state.GetProperty("players").EnumerateArray())
        {
            Assert.False(player.TryGetProperty("cash", out _));
            Assert.False(player.TryGetProperty("inventory", out _));
        }

        var mine = state.GetProperty("tiles").EnumerateArray()
            .First(t => t.GetProperty("owner").ValueKind == JsonValueKind.Number && t.GetProperty("owner").GetInt32() == 0)
            .GetProperty("id").GetInt32();
        var build = new { kind = "Build", tileId = mine, facility = "HydroponicFarm" };
        var url = $"/api/games/{id}/decisions";

        var preview = await PostAsync($"/api/games/{id}/preview", new { revision = 0, phase = "Planning", commands = new[] { build } }, token);
        Assert.Equal(HttpStatusCode.OK, preview.Status);
        Assert.Equal(860, preview.Body.GetProperty("cash").GetInt32());
        Assert.Equal(0, (await GetAsync($"/api/games/{id}/state")).GetProperty("revision").GetInt32());

        var unknown = await PostAsync(url, new { revision = 0, phase = "Planning", commands = new[] { new { kind = "Teleport" } } }, token);
        Assert.Equal(HttpStatusCode.BadRequest, unknown.Status);
        var badTile = await PostAsync(url, new { revision = 0, phase = "Planning", commands = new[] { new { kind = "BuyLand", tileId = 999 } } }, token);
        Assert.Equal(HttpStatusCode.BadRequest, badTile.Status);
        var wrongPhase = await PostAsync(url, new { revision = 0, phase = "Market", commands = Array.Empty<object>() }, token);
        Assert.Equal(HttpStatusCode.BadRequest, wrongPhase.Status);

        var request = new { revision = 0, phase = "Planning", decisionId = "abc", commands = new[] { build } };
        var accepted = await PostAsync(url, request, token);
        Assert.Equal(HttpStatusCode.OK, accepted.Status);
        Assert.True(accepted.Body.GetProperty("outcomes")[0].GetProperty("accepted").GetBoolean());
        Assert.Equal(HttpStatusCode.Conflict, (await PostAsync(url, request, token)).Status);

        var after = await GetAsync($"/api/games/{id}/state");
        Assert.Equal((1, "Market", 860), (after.GetProperty("revision").GetInt32(), after.GetProperty("phase").GetString(), after.GetProperty("you").GetProperty("cash").GetInt32()));

        var advance = await PostAsync($"/api/games/{id}/advance", new { revision = 1, unit = "phase" }, token);
        Assert.Equal(HttpStatusCode.BadRequest, advance.Status);
    }

    [Fact]
    public async Task A_human_can_play_a_whole_match_over_http_and_see_the_results()
    {
        var id = await CreateAsync(http, Solo);
        var token = await TokenAsync(http, $"/games/{id}");
        var state = await GetAsync($"/api/games/{id}/state");
        var turns = 0;
        while (state.GetProperty("status").GetString() == "Active")
        {
            var phase = state.GetProperty("phase").GetString()!;
            var commands = new List<object>();
            var held = state.GetProperty("you").GetProperty("inventory").GetProperty("provisions").GetInt32();
            if (phase == "Market" && held < 3)
            {
                commands.Add(new { kind = "PlaceOrder", commodity = "Provisions", side = "Buy", quantity = 3 - held, limitPrice = state.GetProperty("quotes")[0].GetProperty("ask").GetInt32() + 3 });
            }

            var result = await PostAsync($"/api/games/{id}/decisions", new
            {
                revision = state.GetProperty("revision").GetInt32(), phase, decisionId = $"turn-{turns}", commands,
            }, token);
            Assert.Equal(HttpStatusCode.OK, result.Status);
            state = await GetAsync($"/api/games/{id}/state");
            turns++;
        }

        Assert.Equal(16, turns);
        Assert.Equal("Completed", state.GetProperty("status").GetString());
        var results = state.GetProperty("results");
        Assert.Equal(4, results.GetProperty("standings").GetArrayLength());
        Assert.Equal(4, results.GetProperty("market").GetArrayLength());
        Assert.Equal(8, state.GetProperty("priceHistory").GetArrayLength());

        Assert.Equal(32, (await GetAsync($"/api/games/{id}/metrics")).GetArrayLength());
        Assert.True((await GetAsync($"/api/games/{id}/replay")).GetProperty("success").GetBoolean());
        Assert.Contains("Test colony", await http.GetStringAsync("/research"));
        Assert.Contains("View", await http.GetStringAsync("/"));
    }

    [Fact]
    public async Task Metrics_and_export_show_only_your_own_figures_during_play()
    {
        var id = await CreateAsync(http, Solo);
        var token = await TokenAsync(http, $"/games/{id}");
        await PostAsync($"/api/games/{id}/decisions", new { revision = 0, phase = "Planning" }, token);
        await PostAsync($"/api/games/{id}/decisions", new { revision = 1, phase = "Market" }, token);

        var metrics = await GetAsync($"/api/games/{id}/metrics");
        Assert.Equal(1, metrics.GetArrayLength());
        Assert.Equal(0, metrics[0].GetProperty("seat").GetInt32());

        var response = await http.GetAsync($"/api/games/{id}/export");
        Assert.Equal("text/csv", response.Content.Headers.ContentType!.MediaType);
        var lines = (await response.Content.ReadAsStringAsync()).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(2, lines.Length);

        var json = await GetAsync($"/api/games/{id}/export?format=json");
        Assert.Equal(1, json.GetArrayLength());
        Assert.Equal(1, json[0].GetProperty("seat").GetInt32());

        Assert.NotEqual(0, (await GetAsync($"/api/games/{id}/history?take=5")).GetArrayLength());
    }

    [Fact]
    public async Task Observers_step_rounds_and_colonies_can_be_deleted()
    {
        var id = await CreateAsync(http, ["balanced", "random"]);
        var token = await TokenAsync(http, $"/games/{id}");
        var state = await GetAsync($"/api/games/{id}/state");
        Assert.Equal("spectate", state.GetProperty("mode").GetString());
        Assert.Equal(JsonValueKind.Null, state.GetProperty("you").ValueKind);

        var step = await PostAsync($"/api/games/{id}/advance", new { revision = 0, unit = "round" }, token);
        Assert.Equal(2, step.Body.GetProperty("revision").GetInt32());
        Assert.Equal(HttpStatusCode.Conflict, (await PostAsync($"/api/games/{id}/advance", new { revision = 0, unit = "phase" }, token)).Status);

        var confirm = await TokenAsync(http, $"/games/{id}/delete");
        var deleted = await http.PostAsync($"/games/{id}/delete", new FormUrlEncodedContent(
            new Dictionary<string, string> { ["__RequestVerificationToken"] = confirm }));
        Assert.Equal(HttpStatusCode.Redirect, deleted.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync($"/games/{id}")).StatusCode);
    }
}
