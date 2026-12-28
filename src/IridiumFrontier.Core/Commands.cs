using System.Collections.Immutable;

namespace IridiumFrontier.Core;

public sealed record GameCommand(
    string Id,
    CommandKind Kind,
    int? TileId = null,
    FacilityType? Facility = null,
    Commodity? Commodity = null,
    OrderSide? Side = null,
    int Quantity = 0,
    int LimitPrice = 0)
{
    public static GameCommand BuyLand(int tileId, string id = "") => new(id, CommandKind.BuyLand, TileId: tileId);

    public static GameCommand Build(int tileId, FacilityType facility, string id = "") =>
        new(id, CommandKind.Build, TileId: tileId, Facility: facility);

    public static GameCommand Decommission(int tileId, string id = "") =>
        new(id, CommandKind.Decommission, TileId: tileId);

    public static GameCommand Order(Commodity commodity, OrderSide side, int quantity, int limitPrice, string id = "") =>
        new(id, CommandKind.PlaceOrder, Commodity: commodity, Side: side, Quantity: quantity, LimitPrice: limitPrice);
}

/// <summary>Diagnostics for a model request. Never part of game state or its hash.</summary>
public sealed record ModelCallInfo(
    string Model,
    long ElapsedMilliseconds,
    string Status,
    int? PromptTokens,
    int? CompletionTokens,
    int Attempts,
    string Detail);

public sealed record PlayerDecision(
    string DecisionId,
    PlayerId PlayerId,
    int Round,
    Phase Phase,
    int PhaseSequence,
    ImmutableArray<GameCommand> Commands,
    DecisionStatus Status = DecisionStatus.Submitted,
    bool Fallback = false,
    string Summary = "",
    ModelCallInfo? ModelCall = null)
{
    public static PlayerDecision For(
        PlayerObservation observation, IEnumerable<GameCommand> commands, string summary = "")
    {
        var numbered = commands.Select((c, i) => c.Id.Length > 0 ? c : c with { Id = $"c{i + 1}" }).ToImmutableArray();
        return new PlayerDecision(
            $"{observation.PhaseSequence}-{observation.Self.Value}",
            observation.Self,
            observation.Round,
            observation.Phase,
            observation.PhaseSequence,
            numbered,
            numbered.Length == 0 ? DecisionStatus.Passed : DecisionStatus.Submitted,
            Summary: summary);
    }
}
