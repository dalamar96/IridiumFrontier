using IridiumFrontier.Core;

namespace IridiumFrontier.Players;

/// <summary>Names of the built-in deterministic strategies.</summary>
public static class Strategies
{
    public const string Balanced = "balanced";
    public const string Industrialist = "industrialist";
    public const string Conservative = "conservative";
    public const string Random = "random";

    public static IReadOnlyList<string> All { get; } = [Balanced, Industrialist, Conservative, Random];

    public static bool IsKnown(string name) => All.Contains(name, StringComparer.Ordinal);

    public static IPlayerController Create(string name) => name switch
    {
        Balanced => new StrategyController(StrategyProfile.Balanced),
        Industrialist => new StrategyController(StrategyProfile.Industrialist),
        Conservative => new StrategyController(StrategyProfile.Conservative),
        Random => new RandomBaselineController(),
        _ => throw new GameRuleException($"Unknown strategy '{name}'. Use one of: {string.Join(", ", All)}."),
    };
}
