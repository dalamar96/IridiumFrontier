using System.Net;
using System.Text;
using System.Text.Json;
using IridiumFrontier.AI;
using IridiumFrontier.Application;
using IridiumFrontier.Core;
using IridiumFrontier.Engine;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace IridiumFrontier.Integration.Tests;

/// <summary>Stands in for the model server.</summary>
internal sealed class FakeModel(Func<string, CancellationToken, Task<HttpResponseMessage>> respond)
    : HttpMessageHandler, IHttpClientFactory
{
    private int running;

    public List<string> Requests { get; } = [];
    public int MostConcurrent { get; private set; }

    public HttpClient CreateClient(string name) => new(this, disposeHandler: false);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(token);
        lock (Requests)
        {
            Requests.Add(body);
            MostConcurrent = Math.Max(MostConcurrent, ++running);
        }

        try
        {
            return await respond(body, token);
        }
        finally
        {
            lock (Requests)
            {
                running--;
            }
        }
    }

    public static HttpResponseMessage Reply(string content, string finish = "stop") => new(HttpStatusCode.OK)
    {
        Content = new StringContent(JsonSerializer.Serialize(new
        {
            choices = new[] { new { message = new { role = "assistant", content }, finish_reason = finish } },
            usage = new { prompt_tokens = 100, completion_tokens = 20 },
        }), Encoding.UTF8, "application/json"),
    };

    public static FakeModel Always(string content) => new((_, _) => Task.FromResult(Reply(content)));
}

public sealed class InferenceTests
{
    private const string Pass = """{"commands":[],"summary":"Wait."}""";

    private static readonly GameEngine Engine = new();

    private static LocalInferenceOptions Options(Action<LocalInferenceOptions>? change = null)
    {
        var options = new LocalInferenceOptions { Enabled = true, Model = "test-model", TimeoutSeconds = 5 };
        change?.Invoke(options);
        return options;
    }

    private static LmStudioClient Client(FakeModel model, Action<LocalInferenceOptions>? change = null) =>
        new(model, Options(change));

    private static (GameState State, PlayerObservation Observation) Start()
    {
        var state = Engine.CreateGame(Sample.Headless());
        return (state, Engine.Observe(state, new PlayerId(0)));
    }

    [Fact]
    public async Task Valid_output_becomes_an_ordinary_legal_decision()
    {
        var (state, observation) = Start();
        var tile = state.Tiles.First(t => t.Owner == new PlayerId(0)).Id;
        var json = $$"""{"commands":[{"kind":"Build","tileId":{{tile}},"facility":"GeneratorArray"}],"summary":"Power\nfirst"}""";
        var model = FakeModel.Always("```json\n" + json + "\n```");
        var decision = await new LlmController(Client(model), "test-model").DecideAsync(observation, default);

        Assert.False(decision.Fallback);
        Assert.Equal(("ok", 1, 100, 20), (decision.ModelCall!.Status, decision.ModelCall.Attempts, decision.ModelCall.PromptTokens, decision.ModelCall.CompletionTokens));
        Assert.Equal("Powerfirst", decision.Summary);
        Assert.Null(Engine.ValidateEnvelope(state, decision));
        Assert.Contains("json_schema", model.Requests.Single());
    }

    [Theory]
    [InlineData("I think I will build a farm.")]
    [InlineData("""{"commands":[{"kind":"StealCash","tileId":1}],"summary":""}""")]
    [InlineData("""{"commands":[{"kind":"BuyLand","tileId":1,"playerId":2}],"summary":""}""")]
    [InlineData("""{"commands":[{"kind":"BuyLand","tileId":5000}],"summary":""}""")]
    [InlineData("""{"commands":[{"kind":"Build","tileId":1,"facility":"1"}],"summary":""}""")]
    [InlineData("""{"commands":[{"kind":"PlaceOrder","commodity":"Power","side":"Buy","quantity":1,"limitPrice":5}],"summary":""}""")]
    [InlineData("""{"commands":[{"kind":"BuyLand","tileId":"1"}],"summary":""}""")]
    [InlineData("""{"summary":"nothing"}""")]
    public async Task Bad_output_is_repaired_once_then_falls_back(string content)
    {
        var (state, observation) = Start();
        var model = FakeModel.Always(content);
        var decision = await new LlmController(Client(model), "test-model").DecideAsync(observation, default);

        Assert.Equal(2, model.Requests.Count);
        Assert.True(decision.Fallback);
        Assert.Equal(("invalid_output", 2), (decision.ModelCall!.Status, decision.ModelCall.Attempts));
        Assert.Contains("balanced policy used", decision.Summary);
        Assert.Null(Engine.ValidateEnvelope(state, decision));
    }

    [Fact]
    public async Task A_successful_repair_is_labelled()
    {
        var calls = 0;
        var model = new FakeModel((_, _) => Task.FromResult(FakeModel.Reply(calls++ == 0 ? "oops" : Pass)));
        var decision = await new LlmController(Client(model), "test-model").DecideAsync(Start().Observation, default);
        Assert.False(decision.Fallback);
        Assert.Equal(("repaired", 200), (decision.ModelCall!.Status, decision.ModelCall.PromptTokens));
    }

    [Fact]
    public async Task A_server_without_structured_output_is_asked_in_plain_text()
    {
        var model = new FakeModel((body, _) => Task.FromResult(body.Contains("json_schema")
            ? new HttpResponseMessage(HttpStatusCode.BadRequest)
            : FakeModel.Reply(Pass)));
        var decision = await new LlmController(Client(model), "test-model").DecideAsync(Start().Observation, default);
        Assert.False(decision.Fallback);
        Assert.Equal(2, model.Requests.Count);
    }

    [Theory]
    [InlineData("timeout")]
    [InlineData("unavailable")]
    [InlineData("http_error")]
    public async Task Transport_failures_fall_back_without_retrying(string expected)
    {
        var model = new FakeModel(async (_, token) =>
        {
            if (expected == "timeout")
            {
                await Task.Delay(Timeout.Infinite, token);
            }

            return expected == "unavailable"
                ? throw new HttpRequestException("connection refused")
                : new HttpResponseMessage(HttpStatusCode.InternalServerError);
        });
        var client = Client(model, o => o.TimeoutSeconds = 1);
        var decision = await new LlmController(client, "test-model").DecideAsync(Start().Observation, default);
        Assert.True(decision.Fallback);
        Assert.Equal((expected, 1), (decision.ModelCall!.Status, decision.ModelCall.Attempts));
    }

    [Fact]
    public async Task Cancellation_is_not_turned_into_a_fallback()
    {
        using var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
        var model = new FakeModel(async (_, token) =>
        {
            await Task.Delay(Timeout.Infinite, token);
            return FakeModel.Reply(Pass);
        });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await new LlmController(Client(model), "test-model").DecideAsync(Start().Observation, cancel.Token));
    }

    [Fact]
    public async Task Requests_respect_the_concurrency_limit()
    {
        var model = new FakeModel(async (_, token) =>
        {
            await Task.Delay(30, token);
            return FakeModel.Reply(Pass);
        });
        var controller = new LlmController(Client(model, o => o.MaxConcurrentRequests = 2), "test-model");
        var observation = Start().Observation;
        await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => controller.DecideAsync(observation, default).AsTask()));
        Assert.Equal(2, model.MostConcurrent);
    }

    [Fact]
    public async Task Hybrid_uses_the_chosen_candidate_or_the_best_scored_one()
    {
        var observation = Start().Observation;
        var candidates = HybridController.Candidates(observation);
        Assert.True(candidates.Count >= 2);

        var chosen = await new HybridController(Client(FakeModel.Always("""{"choice":2,"summary":"ok"}""")), "test-model")
            .DecideAsync(observation, default);
        Assert.Equal(candidates[1].Decision.Commands.ToArray(), chosen.Commands.ToArray());
        Assert.False(chosen.Fallback);

        var failed = await new HybridController(Client(FakeModel.Always("""{"choice":99}""")), "test-model")
            .DecideAsync(observation, default);
        var best = candidates.MaxBy(c => c.Score)!;
        Assert.Equal(best.Decision.Commands.ToArray(), failed.Commands.ToArray());
        Assert.True(failed.Fallback);
    }

    [Theory]
    [InlineData("http://example.com/v1/", false)]
    [InlineData("http://192.168.1.20:1234/v1", false)]
    [InlineData("file:///c:/secrets", false)]
    [InlineData("http://user:pw@127.0.0.1/v1", false)]
    [InlineData("http://localhost:1234/v1", true)]
    [InlineData("http://[::1]:1234/v1/", true)]
    public void Only_local_or_listed_endpoints_are_allowed(string url, bool allowed)
    {
        var options = Options(o => o.BaseUrl = url);
        if (allowed)
        {
            Assert.EndsWith("/", options.Endpoint().AbsoluteUri);
        }
        else
        {
            Assert.Throws<InvalidOperationException>(() => options.Endpoint());
        }
    }

    private static GameConfiguration Mixed(bool pause = false) => Sample.Headless() with
    {
        PauseOnModelFailure = pause,
        Players = [.. new[] { "llm", "hybrid", "balanced", "random" }.Select((s, i) => SeatSpec.Parse(s).ToSetup(i))],
    };

    [Fact]
    public async Task A_mixed_game_is_audited_and_replays_without_calling_the_model()
    {
        await using var db = new Disposable();
        var broken = false;
        var model = new FakeModel((body, _) => broken
            ? throw new InvalidOperationException("The model must not be called during replay.")
            : Task.FromResult(FakeModel.Reply(body.Contains("\\u0022choice\\u0022") || body.Contains("candidates") ? """{"choice":1,"summary":"a"}""" : "junk")));
        var service = Sample.Service(db.Database.Store, new ModelControllerFactory(Client(model)));
        var id = await service.CreateAsync("Mixed", Mixed());
        var game = await service.GetAsync(id);
        while (game.State.Status == GameStatus.Active)
        {
            await service.AdvanceAsync(id, game.Revision, null);
            game = await service.GetAsync(id);
        }

        Assert.Equal("test-model", game.Configuration.Players[0].Model);
        Assert.Equal("2.0", game.Configuration.ModelSettings!.PromptVersion);
        Assert.True(await db.Database.ScalarAsync<long>("SELECT COUNT(*) FROM ModelCalls WHERE Status = 'invalid_output'") > 0);
        Assert.True(await db.Database.ScalarAsync<long>("SELECT COUNT(*) FROM ModelCalls WHERE Status = 'ok'") > 0);
        Assert.True(await db.Database.ScalarAsync<long>("SELECT COUNT(*) FROM PlayerDecisions WHERE Fallback = 1 AND Seat = 0") > 0);

        broken = true;
        var requests = model.Requests.Count;
        var report = await service.ReplayAsync(id);
        Assert.True(report.Success, report.Message);
        Assert.Equal(requests, model.Requests.Count);
    }

    [Fact]
    public async Task Pause_mode_refuses_to_advance_when_the_model_fails()
    {
        await using var db = new Disposable();
        var model = new FakeModel((_, _) => throw new HttpRequestException("down"));
        var service = Sample.Service(db.Database.Store, new ModelControllerFactory(Client(model)));
        var id = await service.CreateAsync("Pause", Mixed(pause: true));
        await Assert.ThrowsAsync<ModelUnavailableException>(() => service.AdvanceAsync(id, 0, null));
        Assert.Equal(0, (await service.GetAsync(id)).Revision);
    }

    [Fact]
    public async Task Deterministic_play_makes_no_inference_requests_even_when_enabled()
    {
        var model = new FakeModel((_, _) => throw new InvalidOperationException("No model request expected."));
        var run = await new Simulation(Engine, new ModelControllerFactory(Client(model))).RunAsync(Sample.Headless());
        Assert.Equal(GameStatus.Completed, run.Final.Status);
        Assert.Empty(model.Requests);
    }

    [Fact]
    public void Model_seats_are_unavailable_until_inference_is_configured()
    {
        var services = new ServiceCollection();
        services.AddFrontierControllers(new ConfigurationBuilder().Build());
        using var provider = services.BuildServiceProvider();
        var factory = provider.GetRequiredService<IControllerFactory>();
        Assert.Contains("disabled", factory.Unsupported(SeatSpec.Parse("llm").ToSetup(0)));
        Assert.Null(factory.Unsupported(SeatSpec.Parse("balanced").ToSetup(0)));
    }

    private sealed class Disposable : IAsyncDisposable
    {
        public Disposable()
        {
            Database = new TempDatabase();
            Database.InitializeAsync().GetAwaiter().GetResult();
        }

        public TempDatabase Database { get; }

        public async ValueTask DisposeAsync() => await Database.DisposeAsync();
    }
}
