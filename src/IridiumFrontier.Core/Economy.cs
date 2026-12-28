using System.Collections.Immutable;

namespace IridiumFrontier.Core;

/// <summary>
/// Pure, integer-only economic formulas shared by the engine, strategies and UI forecasts.
/// </summary>
public static class Economy
{
    public static int LandPrice(Ruleset rules, Terrain terrain) =>
        terrain == Terrain.Hub
            ? throw new ArgumentException("The hub cannot be owned.", nameof(terrain))
            : rules.LandBasePrice + rules.TerrainPremiums[(int)terrain];

    /// <summary>floor(base output x terrain multiplier x effect multiplier).</summary>
    public static int Output(Ruleset rules, Terrain terrain, FacilityType facility, int effectPermille = 1000)
    {
        long scaled = (long)rules.Facility(facility).BaseOutput
            * rules.TerrainYields[(int)terrain][(int)facility]
            * effectPermille;
        return checked((int)(scaled / 1_000_000));
    }

    /// <summary>Event modifier applying to a facility type in a round.</summary>
    public static int EffectPermille(
        Ruleset rules, ImmutableArray<ActiveEffect> effects, int round, FacilityType facility)
    {
        var permille = 1000;
        foreach (var effect in effects.Where(e => e.Round == round))
        {
            if (effect.Type == EventType.SoilBloom && facility == FacilityType.HydroponicFarm)
            {
                permille = rules.SoilBloomPermille;
            }
            else if (effect.Type == EventType.DustVeil && facility == FacilityType.GeneratorArray)
            {
                permille = rules.DustVeilPermille;
            }
        }

        return permille;
    }

    public static int HubAsk(Ruleset rules, int reference) =>
        Math.Max(rules.MinPrice, (int)((long)reference * (100 + rules.HubSpreadPercent) / 100));

    public static int HubBid(Ruleset rules, int reference) =>
        Math.Max(rules.MinPrice, (int)((long)reference * (100 - rules.HubSpreadPercent) / 100));

    public static long InventoryValue(Inventory inventory, ImmutableArray<int> prices)
    {
        long total = 0;
        foreach (var commodity in Enum.GetValues<Commodity>())
        {
            total += (long)inventory[commodity] * prices[(int)commodity];
        }

        return total;
    }

    /// <summary>Land purchase basis plus half of each facility's credit cost.</summary>
    public static long AssetValue(Ruleset rules, ImmutableArray<TileState> tiles, PlayerId owner) =>
        tiles.Where(t => t.Owner == owner)
            .Sum(t => t.PurchaseBasis + (t.Facility is { } f ? rules.Facility(f).CreditCost / 2 : 0));

    public static long NetWorth(GameState state, PlayerState player) =>
        checked(player.Cash
            + InventoryValue(player.Inventory, state.Market.Prices)
            + AssetValue(state.Ruleset, state.Tiles, player.Id));

    public static long Score(long netWorth, int health) => checked(netWorth * (50 + health / 2)) / 100;

    public static int DevelopmentActions(Ruleset rules, PlayerState player) =>
        Math.Max(0, rules.DevelopmentActions - player.DevelopmentPenalty);

    /// <summary>Competition ranking: equal scores share a rank.</summary>
    public static ImmutableArray<Standing> Standings(GameState state)
    {
        var scored = state.Players
            .Select(p => (Player: p, Worth: NetWorth(state, p)))
            .Select(x => (x.Player, x.Worth, Score: Score(x.Worth, state.Health)))
            .OrderByDescending(x => x.Score)
            .ThenBy(x => x.Player.Id.Value)
            .ToList();

        return
        [
            .. scored.Select(x => new Standing(
                1 + scored.Count(other => other.Score > x.Score),
                x.Player.Id,
                x.Player.Name,
                x.Worth,
                x.Score,
                x.Player.TotalShortages)),
        ];
    }
}
