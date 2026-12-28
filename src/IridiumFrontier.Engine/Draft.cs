using System.Collections.Immutable;
using IridiumFrontier.Core;

namespace IridiumFrontier.Engine;

/// <summary>Private mutable working copy used while one phase is being resolved.</summary>
internal sealed class Draft
{
    public Draft(GameState state)
    {
        State = state;
        Tiles = [.. state.Tiles];
        Players = [.. state.Players];
        Health = state.Health;
    }

    public GameState State { get; }
    public Ruleset Rules => State.Ruleset;
    public int Round => State.Round;
    public TileState[] Tiles { get; }
    public PlayerState[] Players { get; }
    public int Health { get; set; }

    public List<CommandOutcome> Outcomes { get; } = [];
    public List<GameEvent> Events { get; } = [];
    public List<OrderRecord> Orders { get; } = [];
    public List<Trade> Trades { get; } = [];
    public List<EconomicFlow> Flows { get; } = [];
    public List<RoundMetric> Metrics { get; } = [];

    public void Log(string type, string message, PlayerId? player = null, int? tileId = null, bool isPrivate = false) =>
        Events.Add(new GameEvent(Events.Count, Round, State.Phase, type, message, player, tileId, isPrivate));

    public ImmutableArray<TileState> TilesImmutable() => [.. Tiles];
}
