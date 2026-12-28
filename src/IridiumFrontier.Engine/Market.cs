using System.Collections.Immutable;
using IridiumFrontier.Core;

namespace IridiumFrontier.Engine;

/// <summary>Sealed simultaneous limit-order market.</summary>
internal static class Market
{
    private sealed class Order
    {
        public required PlayerId? Owner { get; init; }
        public required Commodity Commodity { get; init; }
        public required OrderSide Side { get; init; }
        public required int Price { get; init; }
        public required int Quantity { get; init; }
        public required int Rank { get; init; }
        public required int Index { get; init; }
        public int OrderId { get; init; }
        public int Remaining { get; set; }
    }

    public static ImmutableArray<HubQuote> Quotes(Ruleset rules, ImmutableArray<int> prices, bool convoy) =>
    [
        .. Enum.GetValues<Commodity>().Select(c =>
        {
            var index = (int)c;
            var forSale = rules.HubSellQuantity[index];
            if (forSale > 0 && convoy)
            {
                forSale += rules.ConvoyExtraUnits;
            }

            return new HubQuote(
                c, Economy.HubAsk(rules, prices[index]), forSale,
                Economy.HubBid(rules, prices[index]), rules.HubBuyQuantity[index]);
        }),
    ];

    /// <summary>
    /// Admits orders in initiative order, reserving stock and the maximum buy cost so that
    /// no settlement can overdraw or double-sell.
    /// </summary>
    private static List<Order> Admit(Draft draft, IReadOnlyDictionary<PlayerId, PlayerDecision> decisions)
    {
        var orders = new List<Order>();
        var orderId = 0;
        var rank = 0;
        foreach (var seat in draft.State.InitiativeOrder())
        {
            var player = draft.Players[seat];
            if (decisions.TryGetValue(player.Id, out var decision))
            {
                long reservedCash = 0;
                var reserved = new int[4];
                var count = new int[4];
                for (var i = 0; i < decision.Commands.Length; i++)
                {
                    var command = decision.Commands[i];
                    var commodity = command.Commodity!.Value;
                    var side = command.Side!.Value;
                    var id = ++orderId;
                    string? refusal = null;

                    if (++count[(int)commodity] > draft.Rules.OrdersPerCommodity)
                    {
                        refusal = $"Only {draft.Rules.OrdersPerCommodity} orders per commodity each round.";
                    }
                    else if (side == OrderSide.Sell)
                    {
                        var free = player.Inventory[commodity] - reserved[(int)commodity];
                        if (command.Quantity > free)
                        {
                            refusal = $"Selling {command.Quantity} {commodity} but only {free} unreserved.";
                        }
                        else
                        {
                            reserved[(int)commodity] += command.Quantity;
                        }
                    }
                    else
                    {
                        var cost = checked((long)command.Quantity * command.LimitPrice);
                        if (cost > player.Cash - reservedCash)
                        {
                            refusal = $"Order could cost {cost} credits but only {player.Cash - reservedCash} unreserved.";
                        }
                        else
                        {
                            reservedCash += cost;
                        }
                    }

                    draft.Outcomes.Add(new CommandOutcome(player.Id, command, refusal is null, refusal ?? "Accepted."));
                    if (refusal is not null)
                    {
                        draft.Orders.Add(new OrderRecord(
                            draft.Round, id, player.Id, commodity, side, command.LimitPrice,
                            command.Quantity, 0, OrderStatus.Rejected, refusal));
                        draft.Log("OrderRejected", $"{side} {command.Quantity} {commodity} rejected: {refusal}", player.Id, isPrivate: true);
                        continue;
                    }

                    orders.Add(new Order
                    {
                        Owner = player.Id,
                        Commodity = commodity,
                        Side = side,
                        Price = command.LimitPrice,
                        Quantity = command.Quantity,
                        Remaining = command.Quantity,
                        Rank = rank,
                        Index = i,
                        OrderId = id,
                    });
                }
            }

            rank++;
        }

        return orders;
    }

    public static (ImmutableArray<int> Prices, PricePoint History) Clear(
        Draft draft, IReadOnlyDictionary<PlayerId, PlayerDecision> decisions)
    {
        var orders = Admit(draft, decisions);
        var previous = draft.State.Market.Prices;
        var prices = ImmutableArray.CreateBuilder<int>(4);
        var volumes = ImmutableArray.CreateBuilder<int>(4);
        var hubRank = draft.Players.Length;

        foreach (var quote in draft.State.Market.Quotes.OrderBy(q => q.Commodity))
        {
            var commodity = quote.Commodity;
            var book = orders.Where(o => o.Commodity == commodity).ToList();
            var fundedBids = book.Where(o => o.Side == OrderSide.Buy).Sum(o => (long)o.Quantity);
            var fundedAsks = book.Where(o => o.Side == OrderSide.Sell).Sum(o => (long)o.Quantity);

            void AddHub(OrderSide side, int price, int quantity)
            {
                if (quantity > 0)
                {
                    book.Add(new Order
                    {
                        Owner = null, Commodity = commodity, Side = side, Price = price,
                        Quantity = quantity, Remaining = quantity, Rank = hubRank, Index = 0,
                    });
                }
            }

            AddHub(OrderSide.Sell, quote.Ask, quote.AskQuantity);
            AddHub(OrderSide.Buy, quote.Bid, quote.BidQuantity);

            var bids = book.Where(o => o.Side == OrderSide.Buy)
                .OrderByDescending(o => o.Price).ThenBy(o => o.Rank).ThenBy(o => o.Index).ToList();
            var asks = book.Where(o => o.Side == OrderSide.Sell)
                .OrderBy(o => o.Price).ThenBy(o => o.Rank).ThenBy(o => o.Index).ToList();

            long volume = 0, notional = 0;
            foreach (var bid in bids)
            {
                while (bid.Remaining > 0)
                {
                    // Owner inequality also stops the hub from trading with itself.
                    var ask = asks.FirstOrDefault(a => a.Remaining > 0 && a.Price <= bid.Price && a.Owner != bid.Owner);
                    if (ask is null)
                    {
                        break;
                    }

                    var price = checked((int)(((long)bid.Price + ask.Price) / 2));
                    var units = Math.Min(bid.Remaining, ask.Remaining);
                    Settle(draft, bid.Owner, ask.Owner, commodity, units, price);
                    bid.Remaining -= units;
                    ask.Remaining -= units;
                    volume += units;
                    notional = checked(notional + ((long)units * price));
                }
            }

            prices.Add(NextPrice(draft.Rules, previous[(int)commodity], volume, notional, fundedBids, fundedAsks));
            volumes.Add(checked((int)volume));
        }

        foreach (var order in orders.OrderBy(o => o.OrderId))
        {
            var filled = order.Quantity - order.Remaining;
            var status = order.Remaining == 0 ? OrderStatus.Filled
                : filled > 0 ? OrderStatus.PartiallyFilled
                : OrderStatus.Expired;
            var reason = status == OrderStatus.Filled ? "Filled." : "Unfilled units expired at the end of the market phase.";
            draft.Orders.Add(new OrderRecord(
                draft.Round, order.OrderId, order.Owner!.Value, order.Commodity, order.Side, order.Price,
                order.Quantity, filled, status, reason));
        }

        var newPrices = prices.ToImmutable();
        var history = new PricePoint(draft.Round, newPrices, volumes.ToImmutable());
        draft.Log("MarketCleared", "Reference prices: " + string.Join(", ",
            Enum.GetValues<Commodity>().Select(c => $"{c} {newPrices[(int)c]} ({history.Volumes[(int)c]} traded)")) + ".");
        return (newPrices, history);
    }

    public static int NextPrice(
        Ruleset rules, int previous, long volume, long notional, long fundedBids, long fundedAsks)
    {
        long next = previous;
        if (volume > 0)
        {
            var weighted = notional / volume;
            next = ((3L * previous) + weighted) / 4;
        }
        else if (fundedBids != fundedAsks)
        {
            var step = Math.Max(1, (long)previous * rules.UnfilledPriceStepPercent / 100);
            next = fundedBids > fundedAsks ? previous + step : previous - step;
        }

        return (int)Math.Clamp(next, rules.MinPrice, rules.MaxPrice);
    }

    private static void Settle(Draft draft, PlayerId? buyer, PlayerId? seller, Commodity commodity, int units, int price)
    {
        var total = checked((long)units * price);
        if (buyer is { } b)
        {
            var player = draft.Players[b.Value];
            draft.Players[b.Value] = player with
            {
                Cash = checked(player.Cash - total),
                Inventory = player.Inventory.Add(commodity, units),
            };
            if (seller is null)
            {
                draft.Flows.Add(new EconomicFlow(draft.Round, FlowKind.HubImport, b, commodity, units));
                draft.Flows.Add(new EconomicFlow(draft.Round, FlowKind.HubReceipt, b, commodity, total));
            }
        }

        if (seller is { } s)
        {
            var player = draft.Players[s.Value];
            draft.Players[s.Value] = player with
            {
                Cash = checked(player.Cash + total),
                Inventory = player.Inventory.Add(commodity, -units),
            };
            if (buyer is null)
            {
                draft.Flows.Add(new EconomicFlow(draft.Round, FlowKind.HubExport, s, commodity, units));
                draft.Flows.Add(new EconomicFlow(draft.Round, FlowKind.HubPayment, s, commodity, total));
            }
        }

        draft.Trades.Add(new Trade(draft.Round, draft.Trades.Count + 1, buyer, seller, commodity, units, price));
    }
}
