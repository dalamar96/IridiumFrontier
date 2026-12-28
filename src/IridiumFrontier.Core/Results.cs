using System.Collections.Immutable;

namespace IridiumFrontier.Core;

/// <summary>A history entry. When <paramref name="Private"/> is set only <paramref name="Player"/> may see it.</summary>
public sealed record GameEvent(
    int Sequence,
    int Round,
    Phase Phase,
    string Type,
    string Message,
    PlayerId? Player = null,
    int? TileId = null,
    bool Private = false);

public sealed record CommandOutcome(PlayerId PlayerId, GameCommand Command, bool Accepted, string Reason);

public sealed record OrderRecord(
    int Round,
    int OrderId,
    PlayerId PlayerId,
    Commodity Commodity,
    OrderSide Side,
    int LimitPrice,
    int Requested,
    int Filled,
    OrderStatus Status,
    string Reason);

/// <summary>A null buyer or seller means the neutral hub.</summary>
public sealed record Trade(
    int Round, int Sequence, PlayerId? Buyer, PlayerId? Seller, Commodity Commodity, int Units, int Price);

public sealed record EconomicFlow(int Round, FlowKind Kind, PlayerId PlayerId, Commodity Commodity, long Amount);

public sealed record RoundMetric(
    int Round,
    PlayerId PlayerId,
    long Cash,
    Inventory Inventory,
    long InventoryValue,
    long AssetValue,
    long NetWorth,
    long Score,
    int Shortage,
    int TotalShortages,
    int Health);

public sealed record PhaseResult(
    GameState Next,
    ImmutableArray<PlayerDecision> Decisions,
    ImmutableArray<CommandOutcome> Outcomes,
    ImmutableArray<GameEvent> Events,
    ImmutableArray<OrderRecord> Orders,
    ImmutableArray<Trade> Trades,
    ImmutableArray<EconomicFlow> Flows,
    ImmutableArray<RoundMetric> Metrics,
    string StateHash);

public sealed record Standing(
    int Rank, PlayerId PlayerId, string Name, long NetWorth, long Score, int TotalShortages);
