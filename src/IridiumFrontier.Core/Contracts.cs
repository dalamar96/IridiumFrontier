namespace IridiumFrontier.Core;

public interface IPlayerController
{
    ValueTask<PlayerDecision> DecideAsync(PlayerObservation observation, CancellationToken cancellationToken);
}

public interface IGameEngine
{
    GameState CreateGame(GameConfiguration configuration);

    PlayerObservation Observe(GameState state, PlayerId playerId);

    PhaseResult ResolvePhase(GameState previous, IReadOnlyList<PlayerDecision> decisions);

    /// <summary>Returns a reason when the envelope would be rejected, otherwise null.</summary>
    string? ValidateEnvelope(GameState state, PlayerDecision decision);
}

/// <summary>A submission or configuration that breaks the rules. State is never advanced.</summary>
public sealed class GameRuleException(string message) : Exception(message);
