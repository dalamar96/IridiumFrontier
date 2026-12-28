using IridiumFrontier.Core;
using static IridiumFrontier.Engine.Tests.TestGames;

namespace IridiumFrontier.Engine.Tests;

public class StateMachineTests
{
    [Fact]
    public void Phases_alternate_and_sequence_advances()
    {
        var state = New();
        Assert.Equal((Phase.Planning, 1, 0), (state.Phase, state.Round, state.PhaseSequence));
        state = Resolve(state).Next;
        Assert.Equal((Phase.Market, 1, 1), (state.Phase, state.Round, state.PhaseSequence));
        state = Resolve(state).Next;
        Assert.Equal((Phase.Planning, 2, 2), (state.Phase, state.Round, state.PhaseSequence));
    }

    [Fact]
    public void Stale_duplicate_unauthorised_and_wrong_phase_submissions_do_not_advance()
    {
        var state = New();
        var decision = Decide(state, 0, GameCommand.BuyLand(state.FreeTile()));
        var next = Resolve(state, decision).Next;

        Assert.Throws<GameRuleException>(() => Resolve(next, decision));
        Assert.Throws<GameRuleException>(() => Resolve(state, decision, decision));
        Assert.Throws<GameRuleException>(() => Resolve(state, decision with { PlayerId = new PlayerId(9) }));
        Assert.Throws<GameRuleException>(() => Resolve(state, decision with { Phase = Phase.Market }));
        Assert.Throws<GameRuleException>(() =>
            Resolve(state, Decide(state, 0, GameCommand.Order(Commodity.Power, OrderSide.Buy, 1, 20))));
    }

    public static TheoryData<GameCommand> BadCommands => new()
    {
        GameCommand.BuyLand(-1, "a"),
        GameCommand.BuyLand(80, "a"),
        new GameCommand("a", CommandKind.Build, TileId: 1),
        new GameCommand("a", CommandKind.Build, TileId: 1, Facility: (FacilityType)9),
        new GameCommand("a", (CommandKind)42),
    };

    [Theory]
    [MemberData(nameof(BadCommands))]
    public void Malformed_commands_reject_the_envelope(GameCommand command)
    {
        var state = New();
        Assert.NotNull(Sut.ValidateEnvelope(state, Decide(state, 0, command)));
    }

    [Theory]
    [InlineData(0, 10)]
    [InlineData(-3, 10)]
    [InlineData(1000, 10)]
    [InlineData(1, 0)]
    [InlineData(1, 501)]
    public void Order_bounds_are_enforced(int quantity, int limit)
    {
        var state = AtMarket();
        var decision = Decide(state, 0, GameCommand.Order(Commodity.Power, OrderSide.Buy, quantity, limit));
        Assert.NotNull(Sut.ValidateEnvelope(state, decision));
    }

    [Fact]
    public void Duplicate_command_ids_are_refused()
    {
        var state = New();
        var decision = Decide(state, 0, GameCommand.BuyLand(state.FreeTile(), "x"), GameCommand.BuyLand(state.FreeTile(1), "x"));
        Assert.Throws<GameRuleException>(() => Resolve(state, decision));
    }

    [Fact]
    public void Missing_seats_are_recorded_as_passes()
    {
        var result = Resolve(New());
        Assert.Equal(4, result.Decisions.Length);
        Assert.All(result.Decisions, d => Assert.Equal(DecisionStatus.Passed, d.Status));
    }
}

public class DevelopmentTests
{
    [Theory]
    [InlineData(1, 0)]
    [InlineData(2, 1)]
    public void Initiative_rotates_and_the_loser_pays_nothing(int round, int winner)
    {
        var state = New() with { Round = round, InitiativeOffset = 0 };
        var tile = state.FreeTile();
        var price = Economy.LandPrice(state.Ruleset, state.Tiles[tile].Terrain);
        var result = Resolve(state,
            Decide(state, 0, GameCommand.BuyLand(tile)),
            Decide(state, 1, GameCommand.BuyLand(tile)));

        Assert.Equal(new PlayerId(winner), result.Next.Tiles[tile].Owner);
        Assert.Equal(1000 - price, result.Next.Players[winner].Cash);
        Assert.Equal(1000, result.Next.Players[1 - winner].Cash);
        Assert.Single(result.Outcomes, o => !o.Accepted && o.PlayerId == new PlayerId(1 - winner));
    }

    [Fact]
    public void Starting_initiative_is_seeded_so_no_seat_always_leads()
    {
        var leaders = Enumerable.Range(0, 100).Select(seed => New((ulong)seed).InitiativeOrder().First()).ToList();
        Assert.All(Enumerable.Range(0, 4), seat => Assert.InRange(leaders.Count(l => l == seat), 10, 45));
    }

    [Fact]
    public void Buy_then_build_charges_credits_and_alloy_and_produces_this_round()
    {
        var state = New().WithPlayer(0, p => p with { Inventory = p.Inventory with { Alloy = 5 } });
        var tile = state.FreeTile();
        state = state.WithTile(tile, t => t with { Terrain = Terrain.Delta });
        var result = Resolve(state,
            Decide(state, 0, GameCommand.BuyLand(tile), GameCommand.Build(tile, FacilityType.HydroponicFarm)));

        var player = result.Next.Players[0];
        Assert.Equal(1000 - 165 - 140, player.Cash);
        Assert.Equal(new Inventory(12, 5, 3, 0), player.Inventory); // 4 x 1.5 = 6 Provisions, 1 Power used
        Assert.Equal(165, result.Next.Tiles[tile].PurchaseBasis);
    }

    [Fact]
    public void Every_attempt_uses_a_slot_and_extra_commands_are_refused()
    {
        var state = New();
        var rival = state.StarterTile(1);
        var result = Resolve(state, Decide(state, 0,
            GameCommand.BuyLand(rival), GameCommand.BuyLand(state.FreeTile()), GameCommand.BuyLand(state.FreeTile(1))));

        Assert.Equal([false, true, false], result.Outcomes.Select(o => o.Accepted).ToArray());
        Assert.Contains("allowance", result.Outcomes[2].Reason);
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(2, 0)]
    [InlineData(3, 0)]
    public void Shortage_penalty_reduces_the_allowance(int missing, int allowed)
    {
        var state = New().WithPlayer(0, p => p with { DevelopmentPenalty = missing });
        var result = Resolve(state, Decide(state, 0,
            GameCommand.BuyLand(state.FreeTile()), GameCommand.BuyLand(state.FreeTile(1))));
        Assert.Equal(allowed, result.Outcomes.Count(o => o.Accepted));
    }

    [Fact]
    public void Unaffordable_build_changes_nothing()
    {
        var state = New().WithPlayer(0, p => p with { Cash = 10 });
        var result = Resolve(state, Decide(state, 0, GameCommand.Build(state.StarterTile(0), FacilityType.GeneratorArray)));
        Assert.False(result.Outcomes.Single().Accepted);
        Assert.Equal((10L, 2), (result.Next.Players[0].Cash, result.Next.Players[0].Inventory.Alloy));
    }

    [Fact]
    public void Decommission_returns_nothing_and_keeps_the_land()
    {
        var state = New();
        var tile = state.StarterTile(0);
        state = state.WithTile(tile, t => t with { Facility = FacilityType.GeneratorArray });
        var result = Resolve(state, Decide(state, 0, GameCommand.Decommission(tile)));
        Assert.Equal((new PlayerId(0), (FacilityType?)null), (result.Next.Tiles[tile].Owner!.Value, result.Next.Tiles[tile].Facility));
        Assert.Equal(1000, result.Next.Players[0].Cash);
    }
}

public class ProductionTests
{
    [Theory]
    [InlineData(Terrain.Delta, FacilityType.HydroponicFarm, 6)]
    [InlineData(Terrain.Ridge, FacilityType.HydroponicFarm, 2)]
    [InlineData(Terrain.GeothermalField, FacilityType.GeneratorArray, 7)]
    [InlineData(Terrain.Ridge, FacilityType.OreRefinery, 4)]
    [InlineData(Terrain.SaltFlats, FacilityType.ExtractionStation, 2)]
    [InlineData(Terrain.Delta, FacilityType.OreRefinery, 1)]
    public void Output_is_floored_from_integer_multipliers(Terrain terrain, FacilityType facility, int expected) =>
        Assert.Equal(expected, Economy.Output(Ruleset.Default, terrain, facility));

    [Fact]
    public void Generators_run_first_so_their_power_is_usable_immediately()
    {
        var state = New().WithPlayer(0, p => p with { Inventory = p.Inventory with { Power = 0 } });
        int farm = state.FreeTile(), generator = state.FreeTile(1); // farm has the lower id
        state = state
            .WithTile(farm, t => t with { Owner = new PlayerId(0), Terrain = Terrain.Steppe, Facility = FacilityType.HydroponicFarm })
            .WithTile(generator, t => t with { Owner = new PlayerId(0), Terrain = Terrain.Steppe, Facility = FacilityType.GeneratorArray });

        var inventory = Resolve(state).Next.Players[0].Inventory;
        Assert.Equal((10, 4), (inventory.Provisions, inventory.Power));
    }

    [Fact]
    public void Insufficient_power_idles_without_partial_consumption()
    {
        var state = New().WithPlayer(0, p => p with { Inventory = p.Inventory with { Power = 1 } });
        var tile = state.StarterTile(0);
        state = state.WithTile(tile, t => t with { Facility = FacilityType.ExtractionStation });
        var result = Resolve(state);

        Assert.Equal((1, 0), (result.Next.Players[0].Inventory.Power, result.Next.Players[0].Inventory.Catalyst));
        Assert.Contains(result.Events, e => e.Type == "FacilityIdle");
    }
}

public class MarketTests
{
    private static GameCommand Buy(int quantity, int limit, Commodity c = Commodity.Power) =>
        GameCommand.Order(c, OrderSide.Buy, quantity, limit);

    private static GameCommand Sell(int quantity, int limit, Commodity c = Commodity.Power) =>
        GameCommand.Order(c, OrderSide.Sell, quantity, limit);

    [Fact]
    public void Best_prices_match_first_with_midpoint_price_and_partial_fill()
    {
        var state = AtMarket().WithoutHub();
        var result = Resolve(state,
            Decide(state, 0, Buy(2, 20)),
            Decide(state, 1, Buy(2, 31)),
            Decide(state, 2, Sell(3, 10)),
            Decide(state, 3, Sell(3, 25)));

        Assert.Equal(
            [(1, 2, 2, 20), (0, 2, 1, 15)],
            result.Trades.Select(t => (t.Buyer!.Value.Value, t.Seller!.Value.Value, t.Units, t.Price)).ToArray());
        Assert.Equal(OrderStatus.PartiallyFilled, result.Orders.Single(o => o.PlayerId.Value == 0).Status);
        Assert.Equal(OrderStatus.Expired, result.Orders.Single(o => o.PlayerId.Value == 3).Status);
    }

    [Fact]
    public void Equal_prices_are_broken_by_initiative()
    {
        var state = AtMarket().WithoutHub();
        state = state with { Round = 3, InitiativeOffset = 0 }; // initiative: seat 2, 3, 0, 1
        var result = Resolve(state,
            Decide(state, 0, Buy(1, 20)),
            Decide(state, 3, Buy(1, 20)),
            Decide(state, 2, Sell(1, 20)));
        Assert.Equal(new PlayerId(3), result.Trades.Single().Buyer);
    }

    [Fact]
    public void No_self_trades_and_the_next_compatible_order_is_used()
    {
        var state = AtMarket().WithoutHub();
        var result = Resolve(state,
            Decide(state, 0, Buy(2, 30), Sell(2, 10)),
            Decide(state, 1, Sell(2, 12)));
        var trade = result.Trades.Single();
        Assert.Equal((new PlayerId(0), new PlayerId(1), 21), (trade.Buyer!.Value, trade.Seller!.Value, trade.Price));
    }

    [Fact]
    public void Reservations_prevent_overdraft_and_double_selling()
    {
        var state = AtMarket().WithPlayer(0, p => p with { Cash = 100, Inventory = new Inventory(0, 4, 0, 0) });
        var result = Resolve(state,
            Decide(state, 0,
                Sell(3, 1), Sell(2, 1),
                Buy(4, 20, Commodity.Alloy), Buy(2, 20, Commodity.Provisions)));

        Assert.Equal([true, false, true, false], result.Outcomes.Select(o => o.Accepted).ToArray());
        Assert.True(result.Next.Players[0].Cash >= 0);
    }

    [Fact]
    public void Sale_proceeds_cannot_fund_a_same_round_purchase()
    {
        var state = AtMarket().WithPlayer(0, p => p with { Cash = 0 });
        var result = Resolve(state, Decide(state, 0, Sell(3, 1), Buy(1, 30, Commodity.Alloy)));
        Assert.Equal([true, false], result.Outcomes.Select(o => o.Accepted).ToArray());
    }

    [Fact]
    public void Third_order_for_a_commodity_is_refused()
    {
        var state = AtMarket();
        var result = Resolve(state, Decide(state, 0, Sell(1, 99), Sell(1, 99), Sell(1, 99)));
        Assert.Equal([true, true, false], result.Outcomes.Select(o => o.Accepted).ToArray());
    }

    [Fact]
    public void Hub_trades_are_bounded_and_recorded_as_external_flows()
    {
        var state = AtMarket();
        var result = Resolve(state, Decide(state, 0, Buy(20, 40, Commodity.Alloy)));
        Assert.Equal(8, result.Trades.Sum(t => t.Units));
        Assert.Equal(8, result.Flows.Where(f => f.Kind == FlowKind.HubImport).Sum(f => f.Amount));
        Assert.Equal(8 * ((40 + 36) / 2), result.Flows.Where(f => f.Kind == FlowKind.HubReceipt).Sum(f => f.Amount));
    }

    [Fact]
    public void Catalyst_is_export_demand_only()
    {
        var state = AtMarket().WithPlayer(0, p => p with { Inventory = p.Inventory with { Catalyst = 10 } });
        var result = Resolve(state, Decide(state, 0, Sell(10, 1, Commodity.Catalyst)));
        Assert.Equal(6, result.Flows.Where(f => f.Kind == FlowKind.HubExport).Sum(f => f.Amount));
        Assert.Equal(4, result.Next.Players[0].Inventory.Catalyst);
    }

    [Theory]
    [InlineData(100, 2, 280, 0, 0, 110)] // weighted price 140: (300 + 140) / 4
    [InlineData(20, 0, 0, 5, 0, 21)]     // 5% of 20 is one credit
    [InlineData(10, 0, 0, 5, 0, 11)]     // guaranteed one-credit movement
    [InlineData(200, 0, 0, 0, 3, 190)]
    [InlineData(200, 0, 0, 3, 3, 200)]
    [InlineData(1, 0, 0, 0, 3, 1)]
    [InlineData(500, 0, 0, 3, 0, 500)]
    public void Reference_price_rules(int previous, long volume, long notional, long bids, long asks, int expected) =>
        Assert.Equal(expected, Market.NextPrice(Ruleset.Default, previous, volume, notional, bids, asks));
}

public class UpkeepAndScoreTests
{
    [Fact]
    public void Shortages_reduce_health_and_set_the_penalty()
    {
        var state = AtMarket().WithPlayer(0, p => p with { Inventory = p.Inventory with { Provisions = 1 } });
        var result = Resolve(state);
        Assert.Equal(96, result.Next.Health);
        Assert.Equal((2, 2, 0), (result.Next.Players[0].TotalShortages, result.Next.Players[0].DevelopmentPenalty, result.Next.Players[0].Inventory.Provisions));
    }

    [Theory]
    [InlineData(99, 100)]
    [InlineData(100, 100)]
    [InlineData(50, 52)]
    public void Fully_supplied_settlements_recover_up_to_the_cap(int before, int after) =>
        Assert.Equal(after, Resolve(AtMarket() with { Health = before }).Next.Health);

    [Fact]
    public void Zero_health_is_a_collective_failure()
    {
        var state = AtMarket() with { Health = 3 };
        for (var seat = 0; seat < 4; seat++)
        {
            state = state.WithPlayer(seat, p => p with { Inventory = Inventory.Empty });
        }

        var result = Resolve(state);
        Assert.Equal((GameStatus.Collapsed, Phase.Finished, 0), (result.Next.Status, result.Next.Phase, result.Next.Health));
        Assert.Throws<GameRuleException>(() => Resolve(result.Next));
    }

    [Fact]
    public void Score_uses_health_adjustment_and_ties_share_a_rank()
    {
        Assert.Equal(1000, Economy.Score(1000, 100));
        Assert.Equal(750, Economy.Score(1000, 50));
        Assert.Equal(505, Economy.Score(1000, 1) + 5);

        var standings = Economy.Standings(New());
        Assert.All(standings, s => Assert.Equal(1, s.Rank));

        var ahead = New().WithPlayer(2, p => p with { Cash = 5000 });
        Assert.Equal([1, 2, 2, 2], Economy.Standings(ahead).Select(s => s.Rank).ToArray());
    }

    [Fact]
    public void Net_worth_counts_cash_stock_land_and_half_of_facilities()
    {
        var state = New();
        var tile = state.FreeTile();
        state = state.WithTile(tile, t => t with { Owner = new PlayerId(0), PurchaseBasis = 150, Facility = FacilityType.OreRefinery });
        // 1000 cash + (6*22 + 6*18 + 2*32) stock + 150 land + 90 facility
        Assert.Equal(1000 + 304 + 150 + 90, Economy.NetWorth(state, state.Players[0]));
    }

    [Fact]
    public void Events_last_exactly_one_round_and_wear_targets_a_facility()
    {
        var wear = Ruleset.Default with { EventWeights = [0, 0, 0, 0, 1] };
        var state = AtMarket() with { Ruleset = wear };
        var tile = state.StarterTile(0);
        state = state.WithTile(tile, t => t with { Facility = FacilityType.GeneratorArray });

        var planning = Resolve(state).Next;
        Assert.Equal(new ActiveEffect(EventType.EquipmentWear, 2, tile), planning.Effects.Single());

        var power = planning.Players[0].Inventory.Power;
        var produced = Resolve(planning);
        Assert.Equal(power, produced.Next.Players[0].Inventory.Power);
        Assert.Equal(3, Resolve(produced.Next).Next.Effects.Single().Round);
    }

    [Theory]
    [InlineData(EventType.DustVeil, FacilityType.GeneratorArray, 3)]
    [InlineData(EventType.SoilBloom, FacilityType.HydroponicFarm, 6)]
    public void Weather_modifies_output(EventType type, FacilityType facility, int expected)
    {
        var permille = Economy.EffectPermille(Ruleset.Default, [new ActiveEffect(type, 1, null)], 1, facility);
        Assert.Equal(expected, Economy.Output(Ruleset.Default, Terrain.Steppe, facility, permille));
    }

    [Fact]
    public void Convoy_enlarges_the_hub_offer_next_round()
    {
        var state = New() with { Effects = [new ActiveEffect(EventType.SupplyConvoy, 1, null)] };
        var quotes = Resolve(state).Next.Market.Quotes;
        Assert.Equal([12, 12, 12, 0], quotes.Select(q => q.AskQuantity).ToArray());
        Assert.Equal((25, 18), (quotes[0].Ask, quotes[0].Bid));
    }
}
