using System.Text.Json;
using System.Text.Json.Nodes;
using IridiumFrontier.Core;
using IridiumFrontier.Players;

namespace IridiumFrontier.AI;

/// <summary>Compact, structured view of one observation, plus the reply schemas.</summary>
public static class Prompts
{
    public const string Version = "2.0";

    private const int CandidateParcels = 8;

    /// <summary>The rules a player needs to survive, stated outright rather than left to be inferred.</summary>
    public static string Rules(Ruleset rules)
    {
        var facilities = string.Join('\n', rules.Facilities.Select(f =>
            $"- {f.Type}: costs {f.CreditCost} credits and {f.AlloyCost} Alloy; makes {f.Output}; uses {f.PowerInput} Power each round."));
        return $"""
            You run one enterprise in a turn-based colony economy game. Goal: finish with the highest net worth
            (cash + stock at market prices + land price paid + half of facility credit cost) while the colony stays fed.
            Rules that matter:
            - Each round you eat {rules.UpkeepProvisions} Provisions. Being short harms the colony and costs you actions.
            - Land by itself produces nothing. Only a facility on land you own produces.
            - A facility that needs Power stands idle without it. Generators need none and run first each round.
            - Build with credits and Alloy. Catalyst is never needed to build; it is only worth selling.
            - Spending all your cash leaves you unable to recover. Keep a reserve.
            Facilities:
            {facilities}
            """;
    }

    public static string System(PlayerObservation o, SeatBriefing? briefing = null)
    {
        var phase = o.Phase == Phase.Planning
            ? $$"""
                PLANNING phase: at most {{o.Own.DevelopmentActions}} commands, executed in order. Buying a parcel and building
                on it are two commands. Choose only from "youCanAfford"; a parcel holds one facility.
                {"commands":[{"kind":"BuyLand","tileId":12},{"kind":"Build","tileId":12,"facility":"GeneratorArray"}],"summary":"..."}
                kind: BuyLand, Build or Decommission. An empty array passes.
                """
            : $$"""
                MARKET phase: sealed limit orders, at most {{o.Rules.OrdersPerCommodity}} per commodity. Trade price is the midpoint of bid and ask.
                {"commands":[{"kind":"PlaceOrder","commodity":"Alloy","side":"Buy","quantity":2,"limitPrice":36}],"summary":"..."}
                To buy from the hub bid at least its ask; to sell to the hub ask at most its bid. You cannot sell more than you hold
                or bid more cash than you have. Sell surplus to raise cash. An empty array passes.
                """;
        return $"{Rules(o.Rules)}\n{phase}{Advice(o, briefing)}\nReply with a single JSON object and nothing else. Keep \"summary\" under 25 words.";
    }

    public static string Advice(PlayerObservation o, SeatBriefing? briefing)
    {
        var lessons = briefing?.Lessons.IsDefaultOrEmpty == false
            ? briefing.Lessons.Where(l => l.AppliesTo(o.Phase)).ToList()
            : [];
        return lessons.Count == 0
            ? ""
            : "\nLessons from your earlier games (advice; the rules above always win):\n"
                + string.Join('\n', lessons.Select(l => "- " + l.Text));
    }

    public static string User(PlayerObservation o, SeatBriefing? briefing = null)
    {
        var rules = o.Rules;
        var planning = o.Phase == Phase.Planning;
        var mine = o.Tiles.Where(t => t.Owner == o.Self).ToList();
        var parcels = o.Tiles
            .Where(t => t.Owner == o.Self
                || (planning && t.Owner is null && t.IsBuildable && o.Own.Cash >= Economy.LandPrice(rules, t.Terrain)))
            .Select(t =>
            {
                var price = t.Owner == o.Self ? 0 : Economy.LandPrice(rules, t.Terrain);
                return new
                {
                    tileId = t.Id,
                    owned = t.Owner == o.Self,
                    terrain = t.Terrain.ToString(),
                    price,
                    facility = t.Facility?.ToString(),
                    output = rules.Facilities.ToDictionary(f => f.Type.ToString(), f => Economy.Output(rules, t.Terrain, f.Type)),
                    canBuildNow = !planning || t.Facility is not null
                        ? []
                        : rules.Facilities
                            .Where(f => o.Own.Cash - price >= f.CreditCost && o.Own.Inventory.Alloy >= f.AlloyCost)
                            .Select(f => f.Type.ToString()).ToArray(),
                    best = rules.Facilities.Max(f => Forecast.ProfitPerRound(o, t.Terrain, f.Type)),
                };
            })
            .OrderByDescending(p => p.owned).ThenByDescending(p => p.best).ThenBy(p => p.price).ThenBy(p => p.tileId)
            .ToList();
        var shown = parcels.Where(p => p.owned).Concat(parcels.Where(p => !p.owned).Take(CandidateParcels)).ToList();

        var affordable = !planning ? [] : shown.SelectMany(p => p.owned
                ? p.canBuildNow.Select(f => $"Build {f} on parcel {p.tileId}")
                : p.canBuildNow.Length == 0
                    ? [$"BuyLand {p.tileId} (no money or Alloy left to build on it)"]
                    : p.canBuildNow.Select(f => $"BuyLand {p.tileId} then Build {f}"))
            .ToArray();

        var powerUsed = mine.Where(t => t.Facility is not null).Sum(t => rules.Facility(t.Facility!.Value).PowerInput);
        var made = Enum.GetValues<Commodity>().ToDictionary(
            c => c.ToString(),
            c => mine.Where(t => t.Facility is { } f && rules.Facility(f).Output == c)
                .Sum(t => Economy.Output(rules, t.Terrain, t.Facility!.Value)));

        return JsonSerializer.Serialize(new
        {
            round = o.Round,
            rounds = o.RoundLimit,
            phase = o.Phase.ToString(),
            health = o.Health,
            you = new { o.Own.Cash, o.Own.Inventory, actions = o.Own.DevelopmentActions, o.Own.NetWorth },
            yourColony = new
            {
                facilities = mine.Where(t => t.Facility is not null).Select(t => t.Facility!.Value.ToString()).ToArray(),
                emptyParcels = mine.Count(t => t.Facility is null),
                madeEachRoundWhenPowered = made,
                powerNeededEachRound = powerUsed,
                powerShortfallEachRound = Math.Max(0, powerUsed - made[nameof(Commodity.Power)] - o.Own.Inventory.Power),
                provisionsShortThisRound = Math.Max(0, rules.UpkeepProvisions - o.Own.Inventory.Provisions),
            },
            yourRecentMoves = (briefing?.Recent ?? []).Select(m => new { m.Round, phase = m.Phase.ToString(), m.Action, m.Outcome }),
            youCanAfford = planning ? affordable : null,
            market = Enum.GetValues<Commodity>().Select(c =>
            {
                var quote = o.Quotes.FirstOrDefault(q => q.Commodity == c);
                return new
                {
                    commodity = c.ToString(),
                    reference = o.Prices[(int)c],
                    hubAsk = quote?.Ask,
                    hubAskQuantity = quote?.AskQuantity,
                    hubBid = quote?.Bid,
                    hubBidQuantity = quote?.BidQuantity,
                    mostYouCanBuy = quote is null ? 0 : (int)Math.Min(rules.MaxOrderQuantity, o.Own.Cash / Math.Max(1, quote.Ask)),
                    mostYouCanSell = o.Own.Inventory[c],
                };
            }),
            recentPrices = o.History.TakeLast(4).Select(h => h.Prices),
            parcels = planning ? shown : parcels.Where(p => p.owned).ToList(),
            scores = o.Players.Select(p => new { p.Name, p.Score }),
        }, JsonSerializerOptions.Web);
    }

    public static JsonObject PlanSchema(PlayerObservation o)
    {
        JsonObject Text(params string[] allowed) =>
            new() { ["type"] = "string", ["enum"] = new JsonArray([.. allowed.Select(a => (JsonNode)a)]) };
        JsonObject Integer() => new() { ["type"] = "integer" };

        var planning = o.Phase == Phase.Planning;
        var properties = planning
            ? new JsonObject
            {
                ["kind"] = Text("BuyLand", "Build", "Decommission"),
                ["tileId"] = Integer(),
                ["facility"] = Text(Enum.GetNames<FacilityType>()),
            }
            : new JsonObject
            {
                ["kind"] = Text("PlaceOrder"),
                ["commodity"] = Text(Enum.GetNames<Commodity>()),
                ["side"] = Text("Buy", "Sell"),
                ["quantity"] = Integer(),
                ["limitPrice"] = Integer(),
            };
        var required = planning ? new[] { "kind", "tileId" } : ["kind", "commodity", "side", "quantity", "limitPrice"];

        return Object(
            new JsonObject
            {
                ["commands"] = new JsonObject
                {
                    ["type"] = "array",
                    ["maxItems"] = planning ? Math.Max(0, o.Own.DevelopmentActions) : DecisionParser.MaxCommands,
                    ["items"] = Object(properties, required),
                },
                ["summary"] = new JsonObject { ["type"] = "string" },
            },
            "commands", "summary");
    }

    public static JsonObject ChoiceSchema(int candidates) => Object(
        new JsonObject
        {
            ["choice"] = new JsonObject { ["type"] = "integer", ["minimum"] = 1, ["maximum"] = candidates },
            ["summary"] = new JsonObject { ["type"] = "string" },
        },
        "choice", "summary");

    private static JsonObject Object(JsonObject properties, params string[] required) => new()
    {
        ["type"] = "object",
        ["properties"] = properties,
        ["required"] = new JsonArray([.. required.Select(r => (JsonNode)r)]),
        ["additionalProperties"] = false,
    };
}
