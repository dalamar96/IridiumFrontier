using IridiumFrontier.Core;

namespace IridiumFrontier.Players;

/// <summary>Tuning for a deterministic policy. Weights are per thousand, in facility order.</summary>
public sealed record StrategyProfile(
    string Name,
    int ProvisionReserve,
    long CashReserve,
    int[] FacilityWeights,
    int RepeatPenalty,
    int MaxPaybackRounds,
    int ShortageBidPercent,
    int SellFloorPercent)
{
    public static StrategyProfile Balanced { get; } =
        new("balanced", 6, 150, [1000, 1000, 1000, 1000], 120, 14, 8, 55);

    public static StrategyProfile Industrialist { get; } =
        new("industrialist", 4, 80, [900, 1300, 1350, 1150], 40, 20, 8, 45);

    public static StrategyProfile Conservative { get; } =
        new("conservative", 9, 350, [1250, 1150, 900, 500], 80, 9, 12, 65);
}

/// <summary>Transparent forecast-driven policy. The same observation always gives the same decision.</summary>
public sealed class StrategyController(StrategyProfile profile) : IPlayerController
{
    public const string Version = "1.2";

    /// <summary>Sites worth at least this share of the best are treated as equally good.</summary>
    private const int NearBestPercent = 85;

    public StrategyProfile Profile => profile;

    public ValueTask<PlayerDecision> DecideAsync(PlayerObservation observation, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(Decide(observation));
    }

    public PlayerDecision Decide(PlayerObservation observation) => observation.Phase switch
    {
        Phase.Planning => Plan(observation),
        Phase.Market => Trade(observation),
        _ => PlayerDecision.For(observation, []),
    };

    private sealed record Candidate(TileState Tile, FacilityType Facility, bool NeedsLand, long Value, string Reason);

    private PlayerDecision Plan(PlayerObservation o)
    {
        var commands = new List<GameCommand>();
        var notes = new List<string>();
        var tiles = o.Tiles.ToArray();
        var cash = o.Own.Cash;
        var alloy = o.Own.Inventory.Alloy;
        var slots = o.Own.DevelopmentActions;

        // Rivals plan at the same moment. Spreading choices across near-equal sites, using this
        // seat's own seeded value, avoids every policy bidding for one parcel.
        var rng = new Pcg32(o.DecisionSeed, RngStreams.PlayerBase + (ulong)o.Self.Value);
        while (slots > 0)
        {
            var ranked = Candidates(o, tiles, cash, alloy, slots)
                .OrderByDescending(c => c.Value)
                .ThenBy(c => c.Tile.Id)
                .ThenBy(c => c.Facility)
                .ToList();
            if (ranked.Count == 0)
            {
                break;
            }

            var near = ranked.TakeWhile(c => c.Value * 100 >= ranked[0].Value * NearBestPercent).ToList();
            var best = near[rng.NextInt(near.Count)];

            var tile = best.Tile;
            if (best.NeedsLand)
            {
                commands.Add(GameCommand.BuyLand(tile.Id));
                cash -= Economy.LandPrice(o.Rules, tile.Terrain);
                slots--;
            }

            var spec = o.Rules.Facility(best.Facility);
            commands.Add(GameCommand.Build(tile.Id, best.Facility));
            cash -= spec.CreditCost;
            alloy -= spec.AlloyCost;
            slots--;
            tiles[tile.Id] = tile with { Owner = o.Self, Facility = best.Facility };
            notes.Add($"{Names.Of(best.Facility)} on parcel {tile.Id} ({best.Reason})");
        }

        var summary = notes.Count > 0
            ? $"Develop {string.Join("; ", notes)}."
            : "Hold: no affordable investment clears the policy's payback and reserve tests.";
        return PlayerDecision.For(o, commands, summary);
    }

    private IEnumerable<Candidate> Candidates(
        PlayerObservation o, TileState[] tiles, long cash, int alloy, int slots)
    {
        var remaining = o.RoundLimit - o.Round + 1;
        var foodSupply = Forecast.Supply(o, tiles, Commodity.Provisions);
        var powerSupply = Forecast.Supply(o, tiles, Commodity.Power);
        var powerDemand = Forecast.PowerDemand(o, tiles);
        var owned = tiles.Where(t => t.Owner == o.Self && t.Facility is not null).ToList();

        foreach (var tile in tiles)
        {
            var vacantOwned = tile.Owner == o.Self && tile.Facility is null;
            var purchasable = tile.Owner is null && tile.IsBuildable && slots >= 2;
            if (!vacantOwned && !purchasable)
            {
                continue;
            }

            foreach (var spec in o.Rules.Facilities)
            {
                var cost = spec.CreditCost + (purchasable ? Economy.LandPrice(o.Rules, tile.Terrain) : 0);
                var needsFood = spec.Output == Commodity.Provisions && foodSupply < o.Rules.UpkeepProvisions;
                var needsPower = spec.Output == Commodity.Power && powerSupply < powerDemand;
                var floor = needsFood || needsPower ? 0 : profile.CashReserve;
                if (cash - cost < floor || alloy < spec.AlloyCost)
                {
                    continue;
                }

                var profit = Forecast.ProfitPerRound(o, tile.Terrain, spec.Type);
                var investment = Forecast.Investment(o, spec.Type, purchasable ? tile.Terrain : null);
                var reason = "best return";

                // A price well below its opening level signals a saturated market.
                if (!needsFood && !needsPower
                    && o.Prices[(int)spec.Output] * 100 < o.Rules.InitialPrices[(int)spec.Output] * 75)
                {
                    profit /= 2;
                }

                // Output nobody will buy is worth little: the hub absorbs only so much each round.
                if (!needsFood && !needsPower
                    && (o.Own.Inventory[spec.Output] > 12
                        || Forecast.Supply(o, tiles, spec.Output) >= o.Rules.HubBuyQuantity[(int)spec.Output]))
                {
                    profit /= 4;
                }

                // A consumer without spare power would idle, so discount it heavily.
                if (spec.PowerInput > 0 && powerSupply - powerDemand < spec.PowerInput && o.Own.Inventory.Power < 4)
                {
                    profit /= 2;
                }

                if (needsFood)
                {
                    profit += 60;
                    reason = "secure Provisions";
                }
                else if (needsPower)
                {
                    profit += 40;
                    reason = "cover a Power deficit";
                }

                if (profit <= 0)
                {
                    continue;
                }

                var limit = Math.Min(profile.MaxPaybackRounds, remaining + 2);
                if (!needsFood && investment > profit * limit)
                {
                    continue;
                }

                var repeats = owned.Count(t => t.Facility == spec.Type);
                var weight = Math.Max(100, profile.FacilityWeights[(int)spec.Type] - (repeats * profile.RepeatPenalty));
                var value = profit * weight / Math.Max(1, investment);
                yield return new Candidate(tile, spec.Type, purchasable, value, reason);
            }
        }
    }

    private PlayerDecision Trade(PlayerObservation o)
    {
        var commands = new List<GameCommand>();
        var notes = new List<string>();
        var cash = o.Own.Cash;
        var inventory = o.Own.Inventory;
        var lastRound = o.Round >= o.RoundLimit;

        var powerTarget = lastRound ? 0 : Forecast.PowerDemand(o, o.Tiles) + 2;
        var wantsToBuild = !lastRound
            && (o.Tiles.Any(t => t.Owner == o.Self && t.Facility is null) || cash > profile.CashReserve + 320);
        var alloyTarget = wantsToBuild ? 3 : 0;
        var foodTarget = lastRound ? o.Rules.UpkeepProvisions : profile.ProvisionReserve;

        Balance(Commodity.Provisions, foodTarget, profile.ShortageBidPercent, essential: true);
        Balance(Commodity.Power, powerTarget, 0, essential: true);
        Balance(Commodity.Alloy, alloyTarget, 0, essential: false);
        Balance(Commodity.Catalyst, 0, 0, essential: false);

        var summary = notes.Count > 0 ? char.ToUpperInvariant(notes[0][0]) + string.Join("; ", notes)[1..] + "." : "Hold current stock; no trades.";
        return PlayerDecision.For(o, commands, summary);

        void Balance(Commodity commodity, int target, int premiumPercent, bool essential)
        {
            var index = (int)commodity;
            var reference = o.Prices[index];
            var quote = o.Quotes.FirstOrDefault(q => q.Commodity == commodity);
            if (quote is null)
            {
                return;
            }

            var held = inventory[commodity];
            if (held < target)
            {
                var critical = commodity == Commodity.Provisions && held < o.Rules.UpkeepProvisions;
                var limit = quote.Ask + (critical ? reference * premiumPercent / 100 : 0);
                limit = Math.Clamp(limit, o.Rules.MinPrice, o.Rules.MaxPrice);
                var spendable = essential ? cash : Math.Max(0, cash - profile.CashReserve);
                var quantity = (int)Math.Min(target - held, spendable / limit);
                if (quantity > 0)
                {
                    commands.Add(GameCommand.Order(commodity, OrderSide.Buy, quantity, limit));
                    cash -= (long)quantity * limit;
                    notes.Add($"buy {quantity} {commodity} up to {limit}");
                }
            }
            else if (held > target && quote.Bid * 100 >= o.Rules.InitialPrices[index] * profile.SellFloorPercent)
            {
                // Below the floor the policy keeps its stock: dumping would only push the price down.
                // Offer half to rivals at the reference price and the rest where the hub will take it.
                var surplus = held - target;
                var toRivals = surplus / 2;
                var toHub = surplus - toRivals;
                commands.Add(GameCommand.Order(commodity, OrderSide.Sell, toHub, quote.Bid));
                if (toRivals > 0)
                {
                    commands.Add(GameCommand.Order(commodity, OrderSide.Sell, toRivals, reference));
                }

                notes.Add($"sell {surplus} surplus {commodity}");
            }
        }
    }
}
