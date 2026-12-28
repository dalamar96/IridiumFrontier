using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace IridiumFrontier.Core;

public readonly record struct PlayerId(int Value)
{
    public override string ToString() => $"P{Value + 1}";
}

public sealed record Inventory(int Provisions, int Power, int Alloy, int Catalyst)
{
    public static Inventory Empty { get; } = new(0, 0, 0, 0);

    public int this[Commodity commodity] => commodity switch
    {
        Commodity.Provisions => Provisions,
        Commodity.Power => Power,
        Commodity.Alloy => Alloy,
        Commodity.Catalyst => Catalyst,
        _ => throw new ArgumentOutOfRangeException(nameof(commodity)),
    };

    public Inventory Add(Commodity commodity, int delta) => commodity switch
    {
        Commodity.Provisions => this with { Provisions = Checked(Provisions + delta) },
        Commodity.Power => this with { Power = Checked(Power + delta) },
        Commodity.Alloy => this with { Alloy = Checked(Alloy + delta) },
        Commodity.Catalyst => this with { Catalyst = Checked(Catalyst + delta) },
        _ => throw new ArgumentOutOfRangeException(nameof(commodity)),
    };

    private static int Checked(int value) =>
        value >= 0 ? value : throw new InvalidOperationException("Inventory cannot be negative.");
}

public sealed record PlayerSetup(
    string Name,
    ControllerKind Kind,
    string Strategy,
    string Color,
    string? Model = null,
    bool Learns = true);

public sealed record GameConfiguration(
    ulong Seed,
    int RoundLimit,
    ImmutableArray<PlayerSetup> Players,
    Ruleset Ruleset,
    bool PauseOnModelFailure = false,
    ModelSettings? ModelSettings = null);

/// <summary>Model configuration a game was created with. Never holds secrets.</summary>
public sealed record ModelSettings(
    string Endpoint, string PromptVersion, string Temperature, int MaxTokens, int TimeoutSeconds);

public sealed record TileState(
    int Id,
    int X,
    int Y,
    Terrain Terrain,
    int Fertility,
    int EnergyPotential,
    int MineralGrade,
    PlayerId? Owner,
    FacilityType? Facility,
    long PurchaseBasis)
{
    [JsonIgnore]
    public bool IsBuildable => Terrain != Terrain.Hub;
}

public sealed record PlayerState(
    PlayerId Id,
    string Name,
    ControllerKind Kind,
    string Strategy,
    string Color,
    long Cash,
    Inventory Inventory,
    int TotalShortages,
    int DevelopmentPenalty);

public sealed record HubQuote(Commodity Commodity, int Ask, int AskQuantity, int Bid, int BidQuantity);

public sealed record MarketState(ImmutableArray<int> Prices, ImmutableArray<HubQuote> Quotes);

/// <summary>A round event that is in force during <paramref name="Round"/>.</summary>
public sealed record ActiveEffect(EventType Type, int Round, int? TileId);

public sealed record PricePoint(int Round, ImmutableArray<int> Prices, ImmutableArray<int> Volumes);

public sealed record GameState(
    int SchemaVersion,
    Ruleset Ruleset,
    ulong Seed,
    int RoundLimit,
    int Round,
    Phase Phase,
    int PhaseSequence,
    GameStatus Status,
    int Health,
    int InitiativeOffset,
    ImmutableArray<TileState> Tiles,
    ImmutableArray<PlayerState> Players,
    MarketState Market,
    ImmutableArray<ActiveEffect> Effects,
    ImmutableArray<PricePoint> PriceHistory,
    PcgState EventRng,
    ImmutableArray<PcgState> PlayerRngs)
{
    public const int CurrentSchemaVersion = 1;

    /// <summary>Seats in this round's order of play: rotates each round from a seeded starting seat.</summary>
    public IEnumerable<int> InitiativeOrder() =>
        Enumerable.Range(0, Players.Length).Select(i => (i + InitiativeOffset + Round - 1) % Players.Length);
}
