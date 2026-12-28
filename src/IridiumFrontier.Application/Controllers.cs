using IridiumFrontier.Core;
using IridiumFrontier.Players;

namespace IridiumFrontier.Application;

/// <summary>Builds the controller for a non-human seat.</summary>
public interface IControllerFactory
{
    /// <summary>Returns a reason when this seat cannot be played, otherwise null.</summary>
    string? Unsupported(PlayerSetup setup);

    IPlayerController Create(PlayerSetup setup, SeatBriefing? briefing = null);

    /// <summary>Adds any controller metadata worth storing with a new game.</summary>
    GameConfiguration Annotate(GameConfiguration configuration) => configuration;
}

/// <summary>Deterministic and random controllers. Model controllers are added by the AI-aware factory.</summary>
public sealed class DeterministicControllerFactory : IControllerFactory
{
    public string? Unsupported(PlayerSetup setup) => setup.Kind switch
    {
        ControllerKind.Human => null,
        ControllerKind.Deterministic => Strategies.IsKnown(setup.Strategy) && setup.Strategy != Strategies.Random
            ? null
            : $"Unknown deterministic strategy '{setup.Strategy}'.",
        ControllerKind.Random => null,
        _ => $"{setup.Kind} players are not available: local inference is not configured.",
    };

    public IPlayerController Create(PlayerSetup setup, SeatBriefing? briefing = null) => setup.Kind switch
    {
        ControllerKind.Deterministic => Strategies.Create(setup.Strategy),
        ControllerKind.Random => Strategies.Create(Strategies.Random),
        _ => throw new GameRuleException(Unsupported(setup) ?? "Human seats have no automatic controller."),
    };
}
