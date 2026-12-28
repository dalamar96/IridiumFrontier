using IridiumFrontier.Application;
using IridiumFrontier.Core;
using IridiumFrontier.Data;
using IridiumFrontier.Engine;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace IridiumFrontier.Integration.Tests;

public sealed class PersistenceTests : IAsyncLifetime
{
    private readonly TempDatabase db = new();

    public Task InitializeAsync() => db.InitializeAsync();

    public Task DisposeAsync() => db.DisposeAsync();

    [Fact]
    public async Task Migration_creates_a_wal_database_with_foreign_keys_and_is_repeatable()
    {
        await db.Store.InitializeAsync();
        await using var context = db.Store.Open();
        Assert.Equal(2, (await context.Database.GetAppliedMigrationsAsync()).Count());
        Assert.Empty(await context.Database.GetPendingMigrationsAsync());
        Assert.False(context.Database.HasPendingModelChanges());
        Assert.Equal("wal", await db.ScalarAsync<string>("PRAGMA journal_mode"));

        await context.Database.OpenConnectionAsync();
        foreach (var (pragma, expected) in new[] { ("foreign_keys", 1L), ("busy_timeout", 5000L) })
        {
            await using var command = context.Database.GetDbConnection().CreateCommand();
            command.CommandText = $"PRAGMA {pragma}";
            Assert.Equal(expected, await command.ExecuteScalarAsync());
        }
    }

    [Fact]
    public async Task A_stored_game_reopens_and_replays_to_the_original_hashes()
    {
        var service = Sample.Service(db.Store);
        var id = await service.CreateAsync("Round trip", Sample.Headless());
        var revision = 0;
        var hashes = new List<string>();
        for (var i = 0; i < 6; i++)
        {
            hashes.Add((await service.AdvanceAsync(id, revision++, null)).StateHash);
        }

        SqliteConnection.ClearAllPools();
        var reopened = Sample.Service(new GameStore(db.File));
        var game = await reopened.GetAsync(id);
        Assert.Equal((6, hashes[^1]), (game.Revision, game.Hash));
        Assert.Equal(game.Hash, Canonical.Hash(game.State));

        // Resume to the end, then verify every phase.
        while (game.State.Status == GameStatus.Active)
        {
            await reopened.AdvanceAsync(id, game.Revision, null);
            game = await reopened.GetAsync(id);
        }

        var report = await reopened.ReplayAsync(id);
        Assert.True(report.Success, report.Message);
        Assert.Equal(game.Revision, report.PhasesVerified);
        Assert.Equal(game.Hash, report.FinalHash);
    }

    [Fact]
    public async Task Resumed_and_uninterrupted_games_are_identical()
    {
        var service = Sample.Service(db.Store);
        var id = await service.CreateAsync("Stepwise", Sample.Headless());
        var game = await service.GetAsync(id);
        while (game.State.Status == GameStatus.Active)
        {
            await Sample.Service(new GameStore(db.File)).AdvanceAsync(id, game.Revision, null);
            game = await service.GetAsync(id);
        }

        var direct = await new Simulation(new GameEngine(), new DeterministicControllerFactory()).RunAsync(Sample.Headless());
        Assert.Equal(direct.Phases[^1].StateHash, game.Hash);
    }

    [Fact]
    public async Task A_failed_commit_leaves_no_trace()
    {
        var service = Sample.Service(db.Store);
        var id = await service.CreateAsync("Atomic", Sample.Headless());
        await db.ExecuteAsync("CREATE TRIGGER Boom BEFORE INSERT ON GameEvents BEGIN SELECT RAISE(ABORT, 'boom'); END;");

        await Assert.ThrowsAnyAsync<Exception>(() => service.AdvanceAsync(id, 0, null));

        Assert.Equal(0, (await service.GetAsync(id)).Revision);
        Assert.Equal(1L, await db.ScalarAsync<long>("SELECT COUNT(*) FROM GameSnapshots"));
        Assert.Equal(0L, await db.ScalarAsync<long>("SELECT COUNT(*) FROM PlayerDecisions"));

        await db.ExecuteAsync("DROP TRIGGER Boom");
        await service.AdvanceAsync(id, 0, null);
        Assert.Equal(1, (await service.GetAsync(id)).Revision);
    }

    [Fact]
    public async Task Stale_and_concurrent_advances_cannot_double_commit()
    {
        var service = Sample.Service(db.Store);
        var id = await service.CreateAsync("Race", Sample.Headless());

        // Two services do not share a lock, so only the revision check protects the game.
        var attempts = await Task.WhenAll(Enumerable.Range(0, 4).Select(async _ =>
        {
            try
            {
                await Sample.Service(new GameStore(db.File)).AdvanceAsync(id, 0, null);
                return true;
            }
            catch (Exception ex) when (ex is ConcurrencyException or DbUpdateException or SqliteException)
            {
                return false;
            }
        }));

        Assert.Single(attempts, ok => ok);
        Assert.Equal(1, (await service.GetAsync(id)).Revision);
        await Assert.ThrowsAsync<ConcurrencyException>(() => service.AdvanceAsync(id, 0, null));
    }

    [Fact]
    public async Task Human_submissions_are_validated_audited_and_cannot_be_duplicated()
    {
        var service = Sample.Service(db.Store);
        var id = await service.CreateAsync("Human", Sample.Human());
        var game = await service.GetAsync(id);
        var engine = new GameEngine();
        var observation = engine.Observe(game.State, new PlayerId(0));
        var decision = PlayerDecision.For(observation, []);

        await Assert.ThrowsAsync<GameRuleException>(() => service.AdvanceAsync(id, 0, null));
        await Assert.ThrowsAsync<GameRuleException>(() =>
            service.AdvanceAsync(id, 0, decision with { PlayerId = new PlayerId(1) }));
        await service.AdvanceAsync(id, 0, decision);
        await Assert.ThrowsAsync<ConcurrencyException>(() => service.AdvanceAsync(id, 0, decision));
        await Assert.ThrowsAsync<GameRuleException>(() => service.AdvanceAsync(id, 1, decision));

        Assert.Equal(1, (await service.GetAsync(id)).Revision);
        Assert.Equal(4L, await db.ScalarAsync<long>("SELECT COUNT(*) FROM PlayerDecisions WHERE Accepted = 1"));
        Assert.Equal(3L, await db.ScalarAsync<long>("SELECT COUNT(*) FROM PlayerDecisions WHERE Accepted = 0"));
        Assert.True((await service.ReplayAsync(id)).Success);
    }

    [Fact]
    public async Task Replay_reports_the_first_divergence()
    {
        var service = Sample.Service(db.Store);
        var id = await service.CreateAsync("Tamper", Sample.Headless());
        for (var revision = 0; revision < 4; revision++)
        {
            await service.AdvanceAsync(id, revision, null);
        }

        await db.ExecuteAsync(
            "UPDATE GameSnapshots SET StateJson = replace(StateJson, '\"health\":100', '\"health\":99') WHERE PhaseSequence = 3");
        var report = await service.ReplayAsync(id);
        Assert.False(report.Success);
        Assert.Equal(3, report.DivergedAt);
    }

    [Fact]
    public async Task Delete_cascades_and_backup_is_a_usable_copy()
    {
        var service = Sample.Service(db.Store);
        var id = await service.CreateAsync("Keep", Sample.Headless());
        await service.AdvanceAsync(id, 0, null);
        await service.AdvanceAsync(id, 1, null);

        var copy = Path.Combine(db.Folder, "copy", "backup.db");
        db.Store.Backup(copy);
        Assert.Throws<IOException>(() => db.Store.Backup(copy));
        Assert.Equal(2, (await new GameStore(copy).LoadAsync(id)).Revision);

        Assert.True(await db.Store.DeleteAsync(id));
        foreach (var table in new[] { "Players", "GameSnapshots", "PlayerDecisions", "GameEvents", "MarketOrders", "RoundMetrics", "PriceHistory" })
        {
            Assert.Equal(0L, await db.ScalarAsync<long>($"SELECT COUNT(*) FROM {table}"));
        }
    }

    [Fact]
    public async Task Batches_are_recorded_paired_and_kept_out_of_the_catalogue()
    {
        var runner = new BatchRunner(new Simulation(new GameEngine(), new DeterministicControllerFactory()), db.Store);
        var mix = new[] { "balanced", "industrialist" }.Select(SeatSpec.Parse).ToList();
        var report = await runner.RunAsync(new BatchOptions([5, 6], mix, 2, 8, Paired: true, Parallelism: 4, Ruleset.Default));

        Assert.Equal((4, 0), (report.Runs.Count, report.Failed));
        Assert.Equal([(5UL, 0), (5UL, 1), (6UL, 0), (6UL, 1)], report.Runs.Select(r => (r.Seed, r.Rotation)).ToArray());
        Assert.All(report.Strategies, s => Assert.Equal(4, s.Samples));
        Assert.Equal(4L, await db.ScalarAsync<long>("SELECT COUNT(*) FROM ExperimentRuns"));
        Assert.Equal("Completed", await db.ScalarAsync<string>("SELECT Status FROM Experiments"));
        Assert.Empty(await db.Store.ListAsync(includeExperiments: false));
        Assert.Equal(4, (await db.Store.ListAsync()).Count);

        var folder = Path.Combine(db.Folder, "export");
        await BatchExport.WriteAsync(folder, report);
        Assert.Equal(5, File.ReadAllLines(Path.Combine(folder, "runs.csv")).Length);
        Assert.Contains("frontier-1.0", File.ReadAllText(Path.Combine(folder, "config.json")));
        Assert.Contains("meanScore", File.ReadAllText(Path.Combine(folder, "summary.json")));
        Assert.StartsWith("{\"events\":{\"increment\"", await db.ScalarAsync<string>("SELECT RngStateJson FROM GameSnapshots LIMIT 1"));
    }

    [Theory]
    [InlineData("=SUM(A1)", "'=SUM(A1)")]
    [InlineData("a,b", "\"a,b\"")]
    [InlineData("say \"hi\"", "\"say \"\"hi\"\"\"")]
    public void Csv_fields_are_escaped(string value, string expected) => Assert.Equal(expected, Csv.Field(value));
}
