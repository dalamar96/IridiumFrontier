using System.Collections.Immutable;
using IridiumFrontier.Core;
using IridiumFrontier.Engine;
using IridiumFrontier.Players;

namespace IridiumFrontier.Engine.Tests;

internal static class TestGames
{
    public static readonly GameEngine Sut = new();

    public static GameConfiguration Config(ulong seed = 12345, int players = 4, int rounds = 20, params string[] strategies)
    {
        if (strategies.Length == 0)
        {
            strategies = ["balanced", "industrialist", "conservative", "random"];
        }

        return new GameConfiguration(
            seed,
            rounds,
            [.. Enumerable.Range(0, players).Select(i => new PlayerSetup(
                $"Seat{i + 1}", ControllerKind.Deterministic, strategies[i % strategies.Length], "#fff"))],
            Ruleset.Default);
    }

    public static GameState New(ulong seed = 12345, int players = 4, int rounds = 20) =>
        Sut.CreateGame(Config(seed, players, rounds));

    public static PlayerDecision Decide(GameState state, int seat, params GameCommand[] commands) =>
        PlayerDecision.For(Sut.Observe(state, new PlayerId(seat)), commands);

    public static PhaseResult Resolve(GameState state, params PlayerDecision[] decisions) =>
        Sut.ResolvePhase(state, decisions);

    public static GameState WithPlayer(this GameState state, int seat, Func<PlayerState, PlayerState> change) =>
        state with { Players = state.Players.SetItem(seat, change(state.Players[seat])) };

    public static GameState WithTile(this GameState state, int id, Func<TileState, TileState> change) =>
        state with { Tiles = state.Tiles.SetItem(id, change(state.Tiles[id])) };

    public static int StarterTile(this GameState state, int seat) =>
        state.Tiles.First(t => t.Owner == new PlayerId(seat)).Id;

    public static int FreeTile(this GameState state, int skip = 0) =>
        state.Tiles.Where(t => t.IsBuildable && t.Owner is null).Skip(skip).First().Id;

    /// <summary>A market-phase state with the standard opening quotes.</summary>
    public static GameState AtMarket(ulong seed = 12345, int players = 4) => Resolve(New(seed, players)).Next;

    /// <summary>Removes the hub from the book so that only player orders can match.</summary>
    public static GameState WithoutHub(this GameState state) => state with
    {
        Market = state.Market with
        {
            Quotes = [.. state.Market.Quotes.Select(q => q with { AskQuantity = 0, BidQuantity = 0 })],
        },
    };

    public sealed record Run(GameState Initial, GameState Final, List<PhaseResult> Phases);

    public static Run Play(GameConfiguration configuration)
    {
        var state = Sut.CreateGame(configuration);
        var initial = state;
        var controllers = configuration.Players
            .Select((p, i) => (Id: new PlayerId(i), Controller: Strategies.Create(p.Strategy)))
            .ToDictionary(x => x.Id, x => x.Controller);
        var coordinator = new TurnCoordinator(Sut);
        var phases = new List<PhaseResult>();
        while (state.Status == GameStatus.Active)
        {
            var gathered = coordinator
                .GatherAsync(state, controllers, [], TimeSpan.FromSeconds(30), false, CancellationToken.None)
                .GetAwaiter().GetResult();
            Assert.Empty(gathered.Rejected);
            var result = Sut.ResolvePhase(state, gathered.Accepted);
            phases.Add(result);
            state = result.Next;
        }

        return new Run(initial, state, phases);
    }
}
