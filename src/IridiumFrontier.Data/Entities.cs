namespace IridiumFrontier.Data;

public sealed class GameEntity
{
    public required string Id { get; set; }
    public required string Name { get; set; }
    public required string ConfigJson { get; set; }
    public required string Seed { get; set; }
    public DateTime CreatedUtc { get; set; }
    public DateTime UpdatedUtc { get; set; }
    public int RoundLimit { get; set; }
    public int Round { get; set; }
    public required string Phase { get; set; }
    public required string Status { get; set; }
    public int Health { get; set; }
    public required string Controllers { get; set; }

    /// <summary>Optimistic concurrency token; equals the latest phase sequence.</summary>
    public int Revision { get; set; }

    public List<PlayerEntity> Players { get; set; } = [];
}

public sealed class PlayerEntity
{
    public required string GameId { get; set; }
    public int Seat { get; set; }
    public required string Name { get; set; }
    public required string ControllerKind { get; set; }
    public required string ControllerConfigJson { get; set; }
    public required string Color { get; set; }
}

public sealed class GameSnapshotEntity
{
    public required string GameId { get; set; }
    public int PhaseSequence { get; set; }
    public required string StateJson { get; set; }
    public required string Hash { get; set; }
    public required string RngStateJson { get; set; }
}

public sealed class PlayerDecisionEntity
{
    public long Id { get; set; }
    public required string GameId { get; set; }
    public int PhaseSequence { get; set; }
    public int Round { get; set; }
    public required string Phase { get; set; }
    public int Seat { get; set; }
    public required string DecisionId { get; set; }
    public required string DecisionJson { get; set; }
    public required string ResultJson { get; set; }
    public bool Accepted { get; set; }
    public bool Fallback { get; set; }
    public required string Status { get; set; }
}

public sealed class GameEventEntity
{
    public required string GameId { get; set; }
    public int PhaseSequence { get; set; }
    public int Sequence { get; set; }
    public int Round { get; set; }
    public required string Type { get; set; }
    public required string PayloadJson { get; set; }
    public int? PrivateSeat { get; set; }
}

public sealed class MarketOrderEntity
{
    public required string GameId { get; set; }
    public int Round { get; set; }
    public int OrderId { get; set; }
    public int Seat { get; set; }
    public required string Commodity { get; set; }
    public required string Side { get; set; }
    public int LimitPrice { get; set; }
    public int Requested { get; set; }
    public int Filled { get; set; }
    public required string Status { get; set; }
    public required string Reason { get; set; }
}

public sealed class MarketTransactionEntity
{
    public required string GameId { get; set; }
    public int Round { get; set; }
    public int Sequence { get; set; }

    /// <summary>Null means the neutral hub.</summary>
    public int? BuyerSeat { get; set; }

    public int? SellerSeat { get; set; }
    public required string Commodity { get; set; }
    public int Units { get; set; }
    public int Price { get; set; }
}

public sealed class EconomicFlowEntity
{
    public long Id { get; set; }
    public required string GameId { get; set; }
    public int Round { get; set; }
    public required string Kind { get; set; }
    public int Seat { get; set; }
    public required string Commodity { get; set; }
    public long Amount { get; set; }
}

public sealed class PriceHistoryEntity
{
    public required string GameId { get; set; }
    public int Round { get; set; }
    public required string Commodity { get; set; }
    public int ReferencePrice { get; set; }
    public int Volume { get; set; }
}

public sealed class RoundMetricEntity
{
    public required string GameId { get; set; }
    public int Round { get; set; }
    public int Seat { get; set; }
    public long Cash { get; set; }
    public int Provisions { get; set; }
    public int Power { get; set; }
    public int Alloy { get; set; }
    public int Catalyst { get; set; }
    public long InventoryValue { get; set; }
    public long AssetValue { get; set; }
    public long NetWorth { get; set; }
    public long Score { get; set; }
    public int Shortage { get; set; }
    public int TotalShortages { get; set; }
    public int Health { get; set; }
}

public sealed class ExperimentEntity
{
    public required string Id { get; set; }
    public DateTime CreatedUtc { get; set; }
    public required string ConfigJson { get; set; }
    public required string SeedsJson { get; set; }
    public required string Status { get; set; }
}

public sealed class ExperimentRunEntity
{
    public required string ExperimentId { get; set; }
    public int RunIndex { get; set; }
    public string? GameId { get; set; }
    public required string Seed { get; set; }
    public required string Outcome { get; set; }
    public double RuntimeMilliseconds { get; set; }
    public string? Failure { get; set; }
}

public sealed class ModelCallEntity
{
    public long Id { get; set; }
    public string? GameId { get; set; }
    public int? PhaseSequence { get; set; }
    public int? Seat { get; set; }
    public required string Model { get; set; }
    public long ElapsedMilliseconds { get; set; }
    public required string Status { get; set; }
    public int? PromptTokens { get; set; }
    public int? CompletionTokens { get; set; }
    public int Attempts { get; set; }
    public required string Detail { get; set; }
}

/// <summary>Advice learned from a finished game. It outlives the game it came from.</summary>
public sealed class LessonEntity
{
    public long Id { get; set; }
    public required string Model { get; set; }
    public required string Phase { get; set; }
    public required string Text { get; set; }
    public required string SourceGameId { get; set; }
    public DateTime CreatedUtc { get; set; }

    /// <summary>Finished games played with this lesson, and the sum of their relative scores (100 = average).</summary>
    public int Uses { get; set; }

    public double TotalRelativeScore { get; set; }
    public bool Retired { get; set; }
}

/// <summary>Which lessons a seat was given, fixed when the game was created.</summary>
public sealed class GameLessonEntity
{
    public required string GameId { get; set; }
    public int Seat { get; set; }
    public long LessonId { get; set; }
}

/// <summary>A model seat's finished game that has already been learned from.</summary>
public sealed class ReviewEntity
{
    public required string GameId { get; set; }
    public int Seat { get; set; }
    public required string Model { get; set; }
    public double RelativeScore { get; set; }
    public DateTime CreatedUtc { get; set; }
}
