using System.Collections.Immutable;

namespace IridiumFrontier.Core;

/// <summary>Something this seat tried earlier in the game, and what came of it.</summary>
public sealed record PastMove(int Round, Phase Phase, string Action, string Outcome);

/// <summary>Advice learned from an earlier game. <paramref name="Phase"/> is planning, market or any.</summary>
public sealed record Lesson(long Id, string Phase, string Text)
{
    public bool AppliesTo(Core.Phase phase) =>
        Phase == "any" || Phase.Equals(phase.ToString(), StringComparison.OrdinalIgnoreCase);
}

/// <summary>What a model seat is told beyond the current position. Never part of game state.</summary>
public sealed record SeatBriefing(ImmutableArray<PastMove> Recent, ImmutableArray<Lesson> Lessons)
{
    public static SeatBriefing Empty { get; } = new([], []);
}

public static class MoveHistory
{
    public const int Kept = 10;

    /// <summary>Describes one seat's moves in one phase from the engine's own records.</summary>
    public static IEnumerable<PastMove> Of(
        PlayerDecision decision, IEnumerable<CommandOutcome> outcomes, IEnumerable<OrderRecord> orders)
    {
        if (decision.Commands.Length == 0)
        {
            return [new PastMove(decision.Round, decision.Phase, "Did nothing", "-")];
        }

        if (decision.Phase == Phase.Planning)
        {
            return outcomes.Where(o => o.PlayerId == decision.PlayerId).Select(o => new PastMove(
                decision.Round, decision.Phase, Describe(o.Command), o.Accepted ? "Done." : $"REFUSED: {o.Reason}"));
        }

        return orders.Where(o => o.PlayerId == decision.PlayerId).Select(o => new PastMove(
            decision.Round, decision.Phase,
            $"{o.Side} {o.Requested} {o.Commodity} at limit {o.LimitPrice}",
            o.Status == OrderStatus.Rejected ? $"REFUSED: {o.Reason}" : $"Filled {o.Filled} of {o.Requested}."));
    }

    private static string Describe(GameCommand c) => c.Kind switch
    {
        CommandKind.Build => $"Build {c.Facility} on parcel {c.TileId}",
        CommandKind.BuyLand => $"Buy parcel {c.TileId}",
        _ => $"{c.Kind} parcel {c.TileId}",
    };
}
