using IridiumFrontier.Core;
using IridiumFrontier.Players;
using Xunit.Abstractions;
using static IridiumFrontier.Engine.Tests.TestGames;

namespace IridiumFrontier.Engine.Tests;

public class SimulationTests(ITestOutputHelper output)
{
    [Fact]
    public void Same_configuration_gives_identical_phase_hashes()
    {
        var first = Play(Config());
        var second = Play(Config());
        Assert.Equal(first.Phases.Select(p => p.StateHash), second.Phases.Select(p => p.StateHash));
        Assert.NotEqual(first.Phases[^1].StateHash, Play(Config(seed: 54321)).Phases[^1].StateHash);
    }

    [Fact]
    public void Recorded_decisions_replay_to_the_same_hashes_and_tampering_is_caught()
    {
        var run = Play(Config(rounds: 12));
        var records = run.Phases
            .Select(p => new RecordedPhase(p.Next.PhaseSequence, p.Decisions, p.StateHash))
            .ToList();
        var hash = Canonical.Hash(run.Initial);

        var report = ReplayVerifier.Verify(Sut, run.Initial, hash, records);
        Assert.True(report.Success, report.Message);
        Assert.Equal(records.Count, report.PhasesVerified);
        Assert.Equal(Canonical.Hash(run.Final), report.FinalHash);

        records[3] = records[3] with { ExpectedHash = new string('0', 64) };
        var bad = ReplayVerifier.Verify(Sut, run.Initial, hash, records);
        Assert.False(bad.Success);
        Assert.Equal(4, bad.DivergedAt);
    }

    [Fact]
    public void Canonical_state_round_trips()
    {
        var state = Play(Config(rounds: 8)).Final;
        var json = Canonical.Serialize(state);
        Assert.Equal(json, Canonical.Serialize(Canonical.Deserialize<GameState>(json)));
    }

    [Fact]
    public void Observation_exposes_no_rival_holdings_or_game_seed()
    {
        var state = New(seed: 987654321).WithPlayer(1, p => p with { Cash = 77123, Inventory = new Inventory(61_017, 0, 0, 0) });
        var json = Canonical.Serialize(Sut.Observe(state, new PlayerId(0)) with { Players = [] });
        Assert.DoesNotContain("77123", json);
        Assert.DoesNotContain("61017", json);
        Assert.DoesNotContain("987654321", json);
        Assert.DoesNotContain("eventRng", json, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("balanced")]
    [InlineData("industrialist")]
    [InlineData("conservative")]
    [InlineData("random")]
    public async Task Strategies_repeat_themselves_and_submit_valid_envelopes(string name)
    {
        foreach (var state in new[] { New(), AtMarket() })
        {
            var observation = Sut.Observe(state, new PlayerId(0));
            var a = await Strategies.Create(name).DecideAsync(observation, default);
            var b = await Strategies.Create(name).DecideAsync(observation, default);
            Assert.Equal(a.Commands.ToArray(), b.Commands.ToArray());
            Assert.Null(Sut.ValidateEnvelope(state, a));
        }
    }

    [Fact]
    public void Hundreds_of_generated_games_keep_every_invariant()
    {
        const int games = 420;
        var completed = 0;
        var collapsed = 0;
        for (var i = 0; i < games; i++)
        {
            string[] mix = i % 3 == 0
                ? ["random"]
                : ["balanced", "industrialist", "conservative", "random"];
            var run = Play(Config((ulong)i, players: 2 + (i % 7), rounds: 8 + (i % 13), strategies: mix));
            var previous = run.Initial;
            foreach (var phase in run.Phases)
            {
                AssertInvariants(previous, phase);
                previous = phase.Next;
            }

            completed += run.Final.Status == GameStatus.Completed ? 1 : 0;
            collapsed += run.Final.Status == GameStatus.Collapsed ? 1 : 0;
        }

        Assert.Equal(games, completed + collapsed);
        output.WriteLine($"{games} games: {completed} completed, {collapsed} collapsed.");
    }

    private static void AssertInvariants(GameState before, PhaseResult phase)
    {
        var after = phase.Next;
        Assert.InRange(after.Health, 0, 100);
        Assert.All(after.Players, p =>
        {
            Assert.True(p.Cash >= 0, "negative cash");
            foreach (var c in Enum.GetValues<Commodity>())
            {
                Assert.True(p.Inventory[c] >= 0, "negative inventory");
            }
        });
        Assert.All(after.Market.Prices, price => Assert.InRange(price, 1, 500));
        Assert.All(after.Tiles, t => Assert.True(t.Facility is null || t.Owner is not null));
        Assert.All(phase.Trades, t => Assert.NotEqual(t.Buyer, t.Seller));

        if (before.Phase != Phase.Market)
        {
            return;
        }

        // Cash changes only through hub flows.
        var created = phase.Flows.Where(f => f.Kind == FlowKind.HubPayment).Sum(f => f.Amount);
        var removed = phase.Flows.Where(f => f.Kind == FlowKind.HubReceipt).Sum(f => f.Amount);
        Assert.Equal(before.Players.Sum(p => p.Cash) + created - removed, after.Players.Sum(p => p.Cash));

        // Goods change only through hub flows and upkeep.
        foreach (var c in Enum.GetValues<Commodity>())
        {
            var imported = phase.Flows.Where(f => f.Kind == FlowKind.HubImport && f.Commodity == c).Sum(f => f.Amount);
            var exported = phase.Flows.Where(f => f.Kind == FlowKind.HubExport && f.Commodity == c).Sum(f => f.Amount);
            long eaten = c != Commodity.Provisions ? 0 : before.Players.Sum(p =>
                before.Ruleset.UpkeepProvisions
                - (after.Players[p.Id.Value].TotalShortages - p.TotalShortages));
            Assert.Equal(
                before.Players.Sum(p => (long)p.Inventory[c]) + imported - exported - eaten,
                after.Players.Sum(p => (long)p.Inventory[c]));
        }
    }
}
