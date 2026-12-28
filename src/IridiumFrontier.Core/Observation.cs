using System.Collections.Immutable;

namespace IridiumFrontier.Core;

public sealed record PublicPlayer(
    PlayerId Id,
    string Name,
    ControllerKind Kind,
    string Strategy,
    string Color,
    long Score,
    int TilesOwned,
    int Facilities,
    int TotalShortages);

public sealed record SelfView(
    long Cash,
    Inventory Inventory,
    int DevelopmentActions,
    int TotalShortages,
    long NetWorth,
    long Score);

/// <summary>
/// Everything one seat is allowed to know. Built only from immutable values, so a
/// controller cannot reach authoritative state through it.
/// </summary>
public sealed record PlayerObservation(
    PlayerId Self,
    int Round,
    int RoundLimit,
    Phase Phase,
    int PhaseSequence,
    int Health,
    ImmutableArray<PlayerId> Initiative,
    Ruleset Rules,
    SelfView Own,
    ImmutableArray<TileState> Tiles,
    ImmutableArray<PublicPlayer> Players,
    ImmutableArray<int> Prices,
    ImmutableArray<HubQuote> Quotes,
    ImmutableArray<PricePoint> History,
    ImmutableArray<ActiveEffect> Effects,
    ImmutableArray<GameCommand> LegalCommands,
    ulong DecisionSeed);
