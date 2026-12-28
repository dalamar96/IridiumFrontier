using System.Collections.Immutable;

namespace IridiumFrontier.Core;

public sealed record FacilitySpec(
    FacilityType Type, int CreditCost, int AlloyCost, int BaseOutput, Commodity Output, int PowerInput);

/// <summary>
/// Every tuning value of the game. A copy is stored inside each game state so that
/// saved games and replays keep the rules they were started with.
/// Arrays are indexed by the integer value of the matching enum.
/// </summary>
public sealed record Ruleset
{
    public string Version { get; init; } = "frontier-1.0";

    public int MapWidth { get; init; } = 10;
    public int MapHeight { get; init; } = 8;
    public int MinPlayers { get; init; } = 2;
    public int MaxPlayers { get; init; } = 8;
    public int MinRounds { get; init; } = 8;
    public int MaxRounds { get; init; } = 60;
    public int DefaultRounds { get; init; } = 20;

    public long StartingCash { get; init; } = 1000;
    public Inventory StartingInventory { get; init; } = new(6, 6, 2, 0);
    public int DevelopmentActions { get; init; } = 2;
    public int OrdersPerCommodity { get; init; } = 2;
    public int MaxOrderQuantity { get; init; } = 999;
    public int UpkeepProvisions { get; init; } = 3;

    public int LandBasePrice { get; init; } = 120;
    /// <summary>Added to the base price, by terrain (Steppe, Delta, Ridge, Salt Flats, Geothermal).</summary>
    public ImmutableArray<int> TerrainPremiums { get; init; } = [20, 45, 40, 30, 60];

    public ImmutableArray<FacilitySpec> Facilities { get; init; } =
    [
        new(FacilityType.HydroponicFarm, 140, 2, 4, Commodity.Provisions, 1),
        new(FacilityType.GeneratorArray, 160, 2, 5, Commodity.Power, 0),
        new(FacilityType.OreRefinery, 180, 2, 3, Commodity.Alloy, 1),
        new(FacilityType.ExtractionStation, 230, 3, 2, Commodity.Catalyst, 2),
    ];

    /// <summary>Yield multipliers per thousand: [terrain][facility].</summary>
    public ImmutableArray<ImmutableArray<int>> TerrainYields { get; init; } =
    [
        [1200, 1000, 800, 800],   // Steppe
        [1500, 800, 600, 700],    // Delta
        [700, 900, 1500, 1100],   // Ridge
        [600, 1300, 900, 1400],   // Salt Flats
        [850, 1500, 1000, 900],   // Geothermal Field
    ];

    public ImmutableArray<int> InitialPrices { get; init; } = [22, 18, 32, 55];
    public int MinPrice { get; init; } = 1;
    public int MaxPrice { get; init; } = 500;
    public int HubSpreadPercent { get; init; } = 15;
    public ImmutableArray<int> HubSellQuantity { get; init; } = [8, 8, 8, 0];
    public ImmutableArray<int> HubBuyQuantity { get; init; } = [8, 8, 8, 6];
    public int UnfilledPriceStepPercent { get; init; } = 5;

    /// <summary>Integer weights in <see cref="EventType"/> order.</summary>
    public ImmutableArray<int> EventWeights { get; init; } = [40, 15, 15, 15, 15];
    public int ConvoyExtraUnits { get; init; } = 4;
    public int SoilBloomPermille { get; init; } = 1250;
    public int DustVeilPermille { get; init; } = 750;

    public int StartingHealth { get; init; } = 100;
    public int HealthLossPerMissingProvision { get; init; } = 2;
    public int HealthRecovery { get; init; } = 2;

    /// <summary>A terrain counts as a viable site for a facility at or above this multiplier.</summary>
    public int ViableYieldPermille { get; init; } = 1200;
    public int MinViableSitesPerResource { get; init; } = 3;

    public static Ruleset Default { get; } = new();

    public FacilitySpec Facility(FacilityType type) => Facilities[(int)type];
}
