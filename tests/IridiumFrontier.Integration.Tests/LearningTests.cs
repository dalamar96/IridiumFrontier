using IridiumFrontier.AI;
using IridiumFrontier.Application;
using IridiumFrontier.Core;
using IridiumFrontier.Engine;

namespace IridiumFrontier.Integration.Tests;

internal sealed class FakeWriter : ILessonWriter
{
    public List<string> Facts { get; } = [];
    public Func<IReadOnlyList<LessonDraft>?> Reply { get; set; } =
        () => [new LessonDraft("planning", "Build a generator before any farm.")];

    public Task<IReadOnlyList<LessonDraft>?> WriteAsync(
        string model, Ruleset rules, string factsJson, CancellationToken cancellationToken)
    {
        Facts.Add(factsJson);
        return Task.FromResult(Reply());
    }
}

public sealed class LearningTests
{
    private static readonly GameEngine Engine = new();

    private static GameConfiguration Practice(ulong seed, bool learns = true) => Sample.Headless() with
    {
        Seed = seed,
        RoundLimit = 8,
        Players = [.. new[] { "llm", "balanced", "industrialist", "conservative" }
            .Select((s, i) => SeatSpec.Parse(s).ToSetup(i) with { Learns = learns })],
    };

    private static (FakeModel Model, ModelControllerFactory Factory) Passing()
    {
        var model = FakeModel.Always("""{"commands":[],"summary":"Wait."}""");
        var options = new LocalInferenceOptions { Enabled = true, Model = "test-model", TimeoutSeconds = 5 };
        return (model, new ModelControllerFactory(new LmStudioClient(model, options)));
    }

    private static async Task<string> PlayAsync(GameSessionService service, GameConfiguration configuration)
    {
        var id = await service.CreateAsync("Learn", configuration);
        var game = await service.GetAsync(id);
        while (game.State.Status == GameStatus.Active)
        {
            await service.AdvanceAsync(id, game.Revision, null);
            game = await service.GetAsync(id);
        }

        return id;
    }

    [Fact]
    public async Task A_finished_game_teaches_the_next_one_and_is_reviewed_once()
    {
        await using var db = new TempDatabase();
        await db.InitializeAsync();
        var writer = new FakeWriter();
        var learning = new LearningService(db.Store, writer);
        var (model, factory) = Passing();
        var service = new GameSessionService(db.Store, Engine, factory, learning);

        var first = await PlayAsync(service, Practice(5));
        Assert.DoesNotContain(model.Requests, r => r.Contains("Build a generator before any farm."));
        Assert.Contains("yourProvisionsShortTotal", writer.Facts.Single());
        Assert.Equal(0, await learning.ReviewAsync(first));
        Assert.Single(writer.Facts);

        model.Requests.Clear();
        var second = await PlayAsync(service, Practice(6));
        Assert.Contains(model.Requests, r => r.Contains("Build a generator before any farm."));
        Assert.Contains(model.Requests, r => r.Contains("yourRecentMoves") && r.Contains("Did nothing"));

        // The same advice again is not stored twice, and the lesson that was used is scored.
        var lesson = Assert.Single(await learning.ListAsync());
        Assert.Equal(1, lesson.Uses);
        Assert.NotNull(lesson.AverageScore);
        Assert.True((await service.ReplayAsync(second)).Success);
    }

    [Fact]
    public async Task A_game_with_learning_off_neither_uses_nor_writes_lessons()
    {
        await using var db = new TempDatabase();
        await db.InitializeAsync();
        var writer = new FakeWriter();
        var (_, factory) = Passing();
        var service = new GameSessionService(db.Store, Engine, factory, new LearningService(db.Store, writer));
        await PlayAsync(service, Practice(5, learns: false));
        Assert.Empty(writer.Facts);
    }

    [Fact]
    public async Task A_failed_review_is_caught_up_later()
    {
        await using var db = new TempDatabase();
        await db.InitializeAsync();
        var writer = new FakeWriter { Reply = () => null };
        var learning = new LearningService(db.Store, writer);
        var (_, factory) = Passing();
        await PlayAsync(new GameSessionService(db.Store, Engine, factory, learning), Practice(5));
        Assert.Empty(await learning.ListAsync());

        writer.Reply = () => [new LessonDraft("any", "Keep three Provisions in stock.")];
        Assert.Equal((1, 1), await learning.CatchUpAsync());
        Assert.Equal((0, 0), await learning.CatchUpAsync());
    }

    [Fact]
    public async Task Lessons_that_go_with_poor_results_are_retired()
    {
        await using var db = new TempDatabase();
        await db.InitializeAsync();
        var writer = new FakeWriter { Reply = () => [new LessonDraft("any", "Never build anything at all.")] };
        var learning = new LearningService(db.Store, writer);
        var (_, factory) = Passing();
        var training = new Training(new Simulation(Engine, factory), factory, db.Store, learning);
        await training.TrainAsync([Practice(1)], (_, _, _) => { });

        // Pretend the lesson has so far gone with very poor results.
        await db.ScalarAsync<long>("UPDATE Lessons SET Uses = 3, TotalRelativeScore = 30; SELECT 1");
        await training.TrainAsync([Practice(2)], (_, _, _) => { });

        Assert.True(Assert.Single(await learning.ListAsync()).Retired);
        Assert.Empty(await learning.PickAsync("test-model"));
    }

    [Fact]
    public async Task Compare_plays_both_arms_and_learns_nothing()
    {
        await using var db = new TempDatabase();
        await db.InitializeAsync();
        var writer = new FakeWriter();
        var (_, factory) = Passing();
        var training = new Training(new Simulation(Engine, factory), factory, db.Store, new LearningService(db.Store, writer));
        var scores = new List<ModelSeatScore>();
        await training.CompareAsync([Practice(1)], scores.Add);
        Assert.Equal([false, true], scores.Select(s => s.WithLessons));
        Assert.Empty(writer.Facts);
    }

    [Fact]
    public void Lesson_replies_are_validated()
    {
        var lessons = LessonWriter.Parse("""```json {"lessons":[{"phase":"nonsense","text":"Keep\u0007 cash."},{"phase":"market","text":" "}]} ```""");
        Assert.Equal(new LessonDraft("any", "Keep cash."), Assert.Single(lessons));
        Assert.Throws<FormatException>(() => LessonWriter.Parse("I learned a lot."));
    }
}
