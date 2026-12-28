using System.Collections.Immutable;
using IridiumFrontier.Core;

namespace IridiumFrontier.Engine;

public sealed record PlanPreview(ImmutableArray<CommandOutcome> Outcomes, long Cash, Inventory Inventory);

/// <summary>Authoritative, pure state transitions. No I/O, clocks or ambient randomness.</summary>
public sealed class GameEngine : IGameEngine
{
    public const int MaxCommandsPerDecision = 32;

    public GameState CreateGame(GameConfiguration configuration)
    {
        Validate(configuration);
        var rules = configuration.Ruleset;
        var players = configuration.Players
            .Select((p, seat) => new PlayerState(
                new PlayerId(seat), p.Name.Trim(), p.Kind, p.Strategy, p.Color,
                rules.StartingCash, rules.StartingInventory, 0, 0))
            .ToImmutableArray();

        return new GameState(
            GameState.CurrentSchemaVersion,
            rules,
            configuration.Seed,
            configuration.RoundLimit,
            Round: 1,
            Phase.Planning,
            PhaseSequence: 0,
            GameStatus.Active,
            rules.StartingHealth,
            new Pcg32(configuration.Seed, RngStreams.Initiative).NextInt(players.Length),
            WorldGenerator.Generate(rules, configuration.Seed, players.Length),
            players,
            new MarketState(rules.InitialPrices, []),
            Effects: [],
            PriceHistory: [],
            PcgState.Seed(configuration.Seed, RngStreams.Events),
            [.. players.Select(p => PcgState.Seed(configuration.Seed, RngStreams.PlayerBase + (ulong)p.Id.Value))]);
    }

    public static void Validate(GameConfiguration configuration)
    {
        var rules = configuration.Ruleset;
        var players = configuration.Players;
        if (players.IsDefault || players.Length < rules.MinPlayers || players.Length > rules.MaxPlayers)
        {
            throw new GameRuleException($"A game needs {rules.MinPlayers} to {rules.MaxPlayers} players.");
        }

        if (configuration.RoundLimit < rules.MinRounds || configuration.RoundLimit > rules.MaxRounds)
        {
            throw new GameRuleException($"Rounds must be between {rules.MinRounds} and {rules.MaxRounds}.");
        }

        if (players.Any(p => string.IsNullOrWhiteSpace(p.Name) || p.Name.Trim().Length > 32 || p.Name.Any(char.IsControl)))
        {
            throw new GameRuleException("Each player needs a name of at most 32 characters.");
        }

        if (players.Select(p => p.Name.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Count() != players.Length)
        {
            throw new GameRuleException("Player names must be unique.");
        }

        if (players.Any(p => !Enum.IsDefined(p.Kind)))
        {
            throw new GameRuleException("Unknown controller kind.");
        }

        if (players.Count(p => p.Kind == ControllerKind.Human) > 1)
        {
            throw new GameRuleException("This release supports at most one human player per game.");
        }
    }

    public PlayerObservation Observe(GameState state, PlayerId playerId)
    {
        var rules = state.Ruleset;
        var self = PlayerAt(state, playerId) ?? throw new GameRuleException("Unknown seat.");
        var netWorth = Economy.NetWorth(state, self);
        var allowance = Economy.DevelopmentActions(rules, self);
        var (high, next) = state.PlayerRngs[playerId.Value].Next();
        var (low, _) = next.Next();

        return new PlayerObservation(
            playerId,
            state.Round,
            state.RoundLimit,
            state.Phase,
            state.PhaseSequence,
            state.Health,
            [.. state.InitiativeOrder().Select(seat => state.Players[seat].Id)],
            rules,
            new SelfView(self.Cash, self.Inventory, allowance, self.TotalShortages, netWorth, Economy.Score(netWorth, state.Health)),
            state.Tiles,
            PublicPlayers(state),
            state.Market.Prices,
            state.Market.Quotes,
            state.PriceHistory,
            state.Effects,
            LegalCommands(state, self, allowance),
            ((ulong)high << 32) | low);
    }

    public static ImmutableArray<PublicPlayer> PublicPlayers(GameState state) =>
    [
        .. state.Players.Select(p => new PublicPlayer(
            p.Id, p.Name, p.Kind, p.Strategy, p.Color,
            Economy.Score(Economy.NetWorth(state, p), state.Health),
            state.Tiles.Count(t => t.Owner == p.Id),
            state.Tiles.Count(t => t.Owner == p.Id && t.Facility is not null),
            p.TotalShortages)),
    ];

    private static ImmutableArray<GameCommand> LegalCommands(GameState state, PlayerState self, int allowance)
    {
        if (state.Phase != Phase.Planning || allowance == 0)
        {
            return [];
        }

        var rules = state.Ruleset;
        var legal = ImmutableArray.CreateBuilder<GameCommand>();
        foreach (var tile in state.Tiles)
        {
            if (tile.IsBuildable && tile.Owner is null && self.Cash >= Economy.LandPrice(rules, tile.Terrain))
            {
                legal.Add(GameCommand.BuyLand(tile.Id));
            }
            else if (tile.Owner == self.Id && tile.Facility is null)
            {
                legal.AddRange(rules.Facilities
                    .Where(f => self.Cash >= f.CreditCost && self.Inventory.Alloy >= f.AlloyCost)
                    .Select(f => GameCommand.Build(tile.Id, f.Type)));
            }
            else if (tile.Owner == self.Id)
            {
                legal.Add(GameCommand.Decommission(tile.Id));
            }
        }

        return legal.ToImmutable();
    }

    public string? ValidateEnvelope(GameState state, PlayerDecision decision)
    {
        if (state.Status != GameStatus.Active || state.Phase == Phase.Finished)
        {
            return "The game is over.";
        }

        if (PlayerAt(state, decision.PlayerId) is null)
        {
            return "Unknown or unauthorised seat.";
        }

        if (decision.PhaseSequence != state.PhaseSequence || decision.Round != state.Round || decision.Phase != state.Phase)
        {
            return "Stale or wrong phase: the game has moved on.";
        }

        if (string.IsNullOrWhiteSpace(decision.DecisionId) || decision.DecisionId.Length > 64)
        {
            return "A decision needs an id of at most 64 characters.";
        }

        if (decision.Commands.IsDefault || decision.Commands.Length > MaxCommandsPerDecision)
        {
            return $"A decision may hold at most {MaxCommandsPerDecision} commands.";
        }

        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var command in decision.Commands)
        {
            if (command is null || string.IsNullOrWhiteSpace(command.Id) || command.Id.Length > 64 || !ids.Add(command.Id))
            {
                return "Every command needs a unique id.";
            }

            if (ValidateCommand(state, command) is { } problem)
            {
                return problem;
            }
        }

        return null;
    }

    private static string? ValidateCommand(GameState state, GameCommand command)
    {
        var rules = state.Ruleset;
        var tileValid = command.TileId is { } id && id >= 0 && id < state.Tiles.Length;
        switch (command.Kind)
        {
            case CommandKind.BuyLand or CommandKind.Decommission or CommandKind.Build when state.Phase != Phase.Planning:
                return "Development commands are only accepted during planning.";
            case CommandKind.BuyLand or CommandKind.Decommission:
                return tileValid ? null : "Unknown parcel.";
            case CommandKind.Build:
                return !tileValid ? "Unknown parcel."
                    : command.Facility is { } f && Enum.IsDefined(f) ? null : "Unknown facility.";
            case CommandKind.PlaceOrder:
                if (state.Phase != Phase.Market)
                {
                    return "Orders are only accepted during the market phase.";
                }

                if (command.Commodity is not { } c || !Enum.IsDefined(c) || command.Side is not { } s || !Enum.IsDefined(s))
                {
                    return "Unknown commodity or order side.";
                }

                if (command.Quantity < 1 || command.Quantity > rules.MaxOrderQuantity)
                {
                    return $"Quantity must be between 1 and {rules.MaxOrderQuantity}.";
                }

                return command.LimitPrice >= rules.MinPrice && command.LimitPrice <= rules.MaxPrice
                    ? null
                    : $"Limit price must be between {rules.MinPrice} and {rules.MaxPrice}.";
            default:
                return "Unknown command.";
        }
    }

    public PhaseResult ResolvePhase(GameState previous, IReadOnlyList<PlayerDecision> decisions)
    {
        if (previous.Status != GameStatus.Active || previous.Phase == Phase.Finished)
        {
            throw new GameRuleException("The game is over.");
        }

        var bySeat = new Dictionary<PlayerId, PlayerDecision>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var decision in decisions)
        {
            if (ValidateEnvelope(previous, decision) is { } problem)
            {
                throw new GameRuleException(problem);
            }

            if (!bySeat.TryAdd(decision.PlayerId, decision) || !ids.Add(decision.DecisionId))
            {
                throw new GameRuleException("Duplicate decision.");
            }
        }

        // Seats without a decision are recorded as explicit passes.
        var recorded = previous.Players.Select(p => bySeat.TryGetValue(p.Id, out var d)
            ? d
            : new PlayerDecision($"{previous.PhaseSequence}-{p.Id.Value}-pass", p.Id, previous.Round, previous.Phase,
                previous.PhaseSequence, [], DecisionStatus.Passed)).ToImmutableArray();

        var draft = new Draft(previous);
        var next = previous.Phase == Phase.Planning ? ResolvePlanning(draft, bySeat) : ResolveMarket(draft, bySeat);
        next = next with
        {
            PhaseSequence = previous.PhaseSequence + 1,
            PlayerRngs = [.. previous.PlayerRngs.Select(r => r.Next().Next.Next().Next)],
        };

        return new PhaseResult(
            next, recorded, [.. draft.Outcomes], [.. draft.Events], [.. draft.Orders],
            [.. draft.Trades], [.. draft.Flows], [.. draft.Metrics], Canonical.Hash(next));
    }

    /// <summary>Checks one seat's plan in isolation; rivals acting first may still change the result.</summary>
    public PlanPreview Preview(GameState state, PlayerDecision decision)
    {
        if (ValidateEnvelope(state, decision) is { } problem)
        {
            throw new GameRuleException(problem);
        }

        var draft = new Draft(state);
        var only = new Dictionary<PlayerId, PlayerDecision> { [decision.PlayerId] = decision };
        if (state.Phase == Phase.Planning)
        {
            Development.Resolve(draft, only);
        }
        else
        {
            Market.Clear(draft, only);
        }

        var before = state.Players[decision.PlayerId.Value];
        var after = draft.Players[decision.PlayerId.Value];

        // Market fills depend on rivals, so a market preview reports holdings before clearing.
        return state.Phase == Phase.Planning
            ? new PlanPreview([.. draft.Outcomes], after.Cash, after.Inventory)
            : new PlanPreview([.. draft.Outcomes], before.Cash, before.Inventory);
    }

    private static GameState ResolvePlanning(Draft draft, IReadOnlyDictionary<PlayerId, PlayerDecision> decisions)
    {
        Development.Resolve(draft, decisions);
        Production.Resolve(draft);

        var convoy = draft.State.Effects.Any(e => e.Round == draft.Round && e.Type == EventType.SupplyConvoy);
        return draft.State with
        {
            Phase = Phase.Market,
            Tiles = draft.TilesImmutable(),
            Players = [.. draft.Players],
            Market = draft.State.Market with { Quotes = Market.Quotes(draft.Rules, draft.State.Market.Prices, convoy) },
        };
    }

    private static GameState ResolveMarket(Draft draft, IReadOnlyDictionary<PlayerId, PlayerDecision> decisions)
    {
        var (prices, history) = Market.Clear(draft, decisions);
        var shortages = UpkeepAndEvents.Upkeep(draft);

        var collapsed = draft.Health <= 0;
        var last = draft.Round >= draft.State.RoundLimit;
        var rng = new Pcg32(draft.State.EventRng);
        ImmutableArray<ActiveEffect> effects = collapsed || last ? [] : UpkeepAndEvents.NextEvent(draft, rng);

        var next = draft.State with
        {
            Health = draft.Health,
            Tiles = draft.TilesImmutable(),
            Players = [.. draft.Players],
            Market = new MarketState(prices, []),
            PriceHistory = draft.State.PriceHistory.Add(history),
            Effects = effects,
            EventRng = rng.State,
            Round = collapsed || last ? draft.Round : draft.Round + 1,
            Phase = collapsed || last ? Phase.Finished : Phase.Planning,
            Status = collapsed ? GameStatus.Collapsed : last ? GameStatus.Completed : GameStatus.Active,
        };

        foreach (var player in next.Players)
        {
            var inventoryValue = Economy.InventoryValue(player.Inventory, prices);
            var assets = Economy.AssetValue(next.Ruleset, next.Tiles, player.Id);
            var worth = checked(player.Cash + inventoryValue + assets);
            draft.Metrics.Add(new RoundMetric(
                draft.Round, player.Id, player.Cash, player.Inventory, inventoryValue, assets, worth,
                Economy.Score(worth, next.Health), shortages[player.Id.Value], player.TotalShortages, next.Health));
        }

        if (collapsed)
        {
            draft.Log("Collapse", "The settlement has collapsed. The match ends as a collective failure.");
        }
        else if (last)
        {
            draft.Log("Finished", "The final round is complete.");
        }

        return next;
    }

    private static PlayerState? PlayerAt(GameState state, PlayerId id) =>
        id.Value >= 0 && id.Value < state.Players.Length ? state.Players[id.Value] : null;
}
