using IridiumFrontier.Application;
using IridiumFrontier.Core;
using IridiumFrontier.Data;
using IridiumFrontier.Engine;
using Microsoft.EntityFrameworkCore;

namespace IridiumFrontier.Web.Services;

/// <summary>
/// Projects stored state into what the browser may see: the human seat's observation, or
/// public information only for a spectator. Rival cash and stock never leave the server
/// while a game is running.
/// </summary>
public sealed class GameViewBuilder(GameStore store, GameEngine engine)
{
    public async Task<object> BuildAsync(string gameId, CancellationToken cancellationToken)
    {
        var game = await store.LoadAsync(gameId, cancellationToken);
        var state = game.State;
        var rules = state.Ruleset;
        var human = GameSessionService.HumanSeat(state);
        var finished = state.Status != GameStatus.Active;
        var observation = engine.Observe(state, human ?? new PlayerId(0));
        var events = await store.EventsAsync(gameId, human?.Value, 0, 60, cancellationToken);
        var decisions = await store.DecisionsAsync(gameId, cancellationToken);
        var orders = human is { } seat
            ? await store.OrdersAsync(gameId, seat.Value, 16, cancellationToken)
            : [];

        // A rival's market reasoning reveals holdings, so only their development notes are shown.
        string Summary(PlayerId id)
        {
            var seeAll = finished || human is null || id == human;
            return decisions.OrderByDescending(d => d.Key)
                .SelectMany(d => d.Value)
                .FirstOrDefault(d => d.PlayerId == id && (seeAll || d.Phase == Phase.Planning) && d.Summary.Length > 0)
                ?.Summary ?? "";
        }

        return new
        {
            id = gameId,
            name = game.Header.Name,
            seed = game.Header.Seed,
            revision = game.Revision,
            round = state.Round,
            roundLimit = state.RoundLimit,
            phase = state.Phase,
            status = state.Status,
            health = state.Health,
            mode = human is null ? "spectate" : "play",
            you = human is null ? null : new
            {
                seat = human.Value.Value,
                observation.Own.Cash,
                observation.Own.Inventory,
                observation.Own.DevelopmentActions,
                observation.Own.NetWorth,
                observation.Own.Score,
                observation.Own.TotalShortages,
            },
            initiative = observation.Initiative.Select(p => p.Value),
            map = new { width = rules.MapWidth, height = rules.MapHeight },
            tiles = state.Tiles.Select(t => new
            {
                t.Id,
                t.X,
                t.Y,
                t.Terrain,
                t.Fertility,
                t.EnergyPotential,
                t.MineralGrade,
                owner = t.Owner?.Value,
                t.Facility,
                landPrice = t.IsBuildable ? Economy.LandPrice(rules, t.Terrain) : (int?)null,
                outputs = t.IsBuildable
                    ? rules.Facilities.Select(f => Economy.Output(
                        rules, t.Terrain, f.Type,
                        Economy.EffectPermille(rules, state.Effects, state.Round, f.Type))).ToArray()
                    : [],
                idle = state.Effects.Any(e => e.Round == state.Round && e.Type == EventType.EquipmentWear && e.TileId == t.Id),
            }),
            players = observation.Players.Select(p => new
            {
                seat = p.Id.Value,
                p.Name,
                p.Kind,
                p.Strategy,
                p.Color,
                p.Score,
                tiles = p.TilesOwned,
                p.Facilities,
                shortages = p.TotalShortages,
                activity = Summary(p.Id),
                fallback = decisions.Values.SelectMany(d => d).Any(d => d.PlayerId == p.Id && d.Fallback),
            }),
            prices = state.Market.Prices,
            quotes = state.Market.Quotes,
            priceHistory = state.PriceHistory,
            effects = state.Effects.Where(e => e.Type != EventType.QuietRound)
                .Select(e => new { text = Describe(e, rules), e.Round }),
            rules = new
            {
                facilities = rules.Facilities,
                rules.OrdersPerCommodity,
                rules.UpkeepProvisions,
                rules.MaxOrderQuantity,
                rules.MinPrice,
                rules.MaxPrice,
                initialPrices = rules.InitialPrices,
            },
            events = events.Select(e => new { e.Round, e.Phase, e.Type, e.Message }),
            orders = orders.Select(o => new
            {
                o.Round, o.Commodity, o.Side, o.LimitPrice, o.Requested, o.Filled, o.Status, o.Reason,
            }),
            results = finished ? await ResultsAsync(state, gameId, cancellationToken) : null,
        };
    }

    private async Task<object> ResultsAsync(GameState state, string gameId, CancellationToken cancellationToken)
    {
        await using var db = store.Open();
        var trades = await db.MarketTransactions.AsNoTracking()
            .Where(t => t.GameId == gameId).ToListAsync(cancellationToken);
        return new
        {
            collapsed = state.Status == GameStatus.Collapsed,
            state.Health,
            standings = Economy.Standings(state).Select(s => new
            {
                s.Rank, seat = s.PlayerId.Value, s.Name, s.NetWorth, s.Score, shortages = s.TotalShortages,
            }),
            market = Enum.GetValues<Commodity>().Select(c => new
            {
                commodity = c,
                openingPrice = state.Ruleset.InitialPrices[(int)c],
                finalPrice = state.Market.Prices[(int)c],
                units = trades.Where(t => t.Commodity == c.ToString()).Sum(t => t.Units),
                trades = trades.Count(t => t.Commodity == c.ToString()),
            }),
        };
    }

    private static string Describe(ActiveEffect effect, Ruleset rules) => effect.Type switch
    {
        EventType.SupplyConvoy => $"Supply convoy: +{rules.ConvoyExtraUnits} hub units of each basic commodity",
        EventType.SoilBloom => "Soil bloom: farms yield more",
        EventType.DustVeil => "Dust veil: generators yield less",
        EventType.EquipmentWear => $"Equipment wear: parcel {effect.TileId} is idle",
        _ => "Quiet round",
    };
}
