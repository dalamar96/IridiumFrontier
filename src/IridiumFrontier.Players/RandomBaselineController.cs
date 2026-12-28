using IridiumFrontier.Core;

namespace IridiumFrontier.Players;

/// <summary>
/// Samples legal, bounded decisions. Its randomness comes only from the per-seat seed in the
/// observation, which the engine derives from that seat's persisted PRNG stream.
/// </summary>
public sealed class RandomBaselineController : IPlayerController
{
    public ValueTask<PlayerDecision> DecideAsync(PlayerObservation observation, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(Decide(observation));
    }

    public static PlayerDecision Decide(PlayerObservation o)
    {
        var rng = new Pcg32(o.DecisionSeed, RngStreams.PlayerBase + (ulong)o.Self.Value);
        var commands = new List<GameCommand>();

        if (o.Phase == Phase.Planning)
        {
            var legal = o.LegalCommands.ToList();
            var actions = rng.NextInt(o.Own.DevelopmentActions + 1);
            for (var i = 0; i < actions && legal.Count > 0; i++)
            {
                var pick = rng.NextInt(legal.Count);
                commands.Add(legal[pick]);
                legal.RemoveAt(pick);
            }
        }
        else if (o.Phase == Phase.Market)
        {
            var cash = o.Own.Cash;
            foreach (var commodity in Enum.GetValues<Commodity>())
            {
                var reference = o.Prices[(int)commodity];
                var limit = Math.Clamp(
                    reference * (70 + rng.NextInt(61)) / 100, o.Rules.MinPrice, o.Rules.MaxPrice);
                var choice = rng.NextInt(3);
                var held = o.Own.Inventory[commodity];
                if (choice == 0 && held > 0)
                {
                    var quantity = 1 + rng.NextInt(Math.Min(held, o.Rules.MaxOrderQuantity));
                    commands.Add(GameCommand.Order(commodity, OrderSide.Sell, quantity, limit));
                }
                else if (choice == 1 && cash >= limit)
                {
                    var quantity = 1 + rng.NextInt((int)Math.Min(4, cash / limit));
                    commands.Add(GameCommand.Order(commodity, OrderSide.Buy, quantity, limit));
                    cash -= (long)quantity * limit;
                }
            }
        }

        return PlayerDecision.For(o, commands, $"Random baseline: {commands.Count} sampled command(s).");
    }
}
