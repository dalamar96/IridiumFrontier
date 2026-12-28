using System.Collections.Immutable;
using IridiumFrontier.Core;

namespace IridiumFrontier.Players;

/// <summary>Read-only estimates from public prices and terrain. Events are not predicted.</summary>
public static class Forecast
{
    public static long ProfitPerRound(PlayerObservation o, Terrain terrain, FacilityType facility)
    {
        var spec = o.Rules.Facility(facility);
        return ((long)Economy.Output(o.Rules, terrain, facility) * o.Prices[(int)spec.Output])
            - ((long)spec.PowerInput * o.Prices[(int)Commodity.Power]);
    }

    public static long Investment(PlayerObservation o, FacilityType facility, Terrain? landToBuy = null)
    {
        var spec = o.Rules.Facility(facility);
        return spec.CreditCost
            + ((long)spec.AlloyCost * o.Prices[(int)Commodity.Alloy])
            + (landToBuy is { } t ? Economy.LandPrice(o.Rules, t) : 0);
    }

    /// <summary>Expected output per round of one commodity from a player's facilities.</summary>
    public static int Supply(PlayerObservation o, IEnumerable<TileState> tiles, Commodity commodity) =>
        tiles.Where(t => t.Owner == o.Self && t.Facility is { } f && o.Rules.Facility(f).Output == commodity)
            .Sum(t => Economy.Output(o.Rules, t.Terrain, t.Facility!.Value));

    public static int PowerDemand(PlayerObservation o, IEnumerable<TileState> tiles) =>
        tiles.Where(t => t.Owner == o.Self && t.Facility is not null)
            .Sum(t => o.Rules.Facility(t.Facility!.Value).PowerInput);

    /// <summary>A transparent heuristic used to rank candidate plans.</summary>
    public static long PlanScore(PlayerObservation o, ImmutableArray<GameCommand> commands)
    {
        long score = 0;
        var horizon = Math.Min(10, o.RoundLimit - o.Round + 1);
        foreach (var command in commands)
        {
            switch (command.Kind)
            {
                case CommandKind.Build:
                    var tile = o.Tiles[command.TileId!.Value];
                    var facility = command.Facility!.Value;
                    score += (ProfitPerRound(o, tile.Terrain, facility) * horizon) - (Investment(o, facility) / 2);
                    break;
                case CommandKind.PlaceOrder:
                    var commodity = command.Commodity!.Value;
                    var reference = o.Prices[(int)commodity];
                    if (command.Side == OrderSide.Sell)
                    {
                        score += command.Quantity * (long)(command.LimitPrice - (reference * 3 / 4));
                    }
                    else if (commodity == Commodity.Provisions)
                    {
                        var needed = Math.Max(0, o.Rules.UpkeepProvisions - o.Own.Inventory.Provisions);
                        score += Math.Min(needed, command.Quantity) * 3L * reference;
                    }
                    else
                    {
                        score += command.Quantity * (long)reference / 4;
                    }

                    break;
            }
        }

        return score;
    }
}
