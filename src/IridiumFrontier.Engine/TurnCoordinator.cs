using System.Collections.Immutable;
using IridiumFrontier.Core;

namespace IridiumFrontier.Engine;

public sealed record RejectedSubmission(PlayerDecision Decision, string Reason);

public sealed record GatheredDecisions(
    IReadOnlyList<PlayerDecision> Accepted, IReadOnlyList<RejectedSubmission> Rejected);

/// <summary>Raised when a game is set to pause rather than fall back when a model fails.</summary>
public sealed class ModelUnavailableException(string message) : Exception(message);

/// <summary>
/// Collects every decision for one phase from the same state before anything is resolved.
/// The coordinator, never the controller, assigns seat and phase identity.
/// </summary>
public sealed class TurnCoordinator(IGameEngine engine)
{
    public async Task<GatheredDecisions> GatherAsync(
        GameState state,
        IReadOnlyDictionary<PlayerId, IPlayerController> controllers,
        IReadOnlyList<PlayerDecision> submitted,
        TimeSpan timeout,
        bool pauseOnModelFailure,
        CancellationToken cancellationToken)
    {
        var accepted = new List<PlayerDecision>();
        var rejected = new List<RejectedSubmission>();

        foreach (var player in state.Players)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (submitted.FirstOrDefault(d => d.PlayerId == player.Id) is { } given)
            {
                accepted.Add(given);
                continue;
            }

            if (!controllers.TryGetValue(player.Id, out var controller))
            {
                throw new GameRuleException($"No decision or controller for {player.Name}.");
            }

            var decision = await AskAsync(state, player.Id, controller, timeout, cancellationToken);
            if (pauseOnModelFailure && decision.Fallback)
            {
                throw new ModelUnavailableException(
                    $"The model for {player.Name} failed ({decision.ModelCall?.Status}). The phase was not advanced.");
            }

            if (engine.ValidateEnvelope(state, decision) is { } problem)
            {
                rejected.Add(new RejectedSubmission(decision, problem));
                decision = decision with
                {
                    DecisionId = decision.DecisionId + "-invalid",
                    Commands = [],
                    Status = DecisionStatus.Invalid,
                    Summary = $"Invalid submission: {problem}",
                };
            }

            accepted.Add(decision);
        }

        return new GatheredDecisions(accepted, rejected);
    }

    private async Task<PlayerDecision> AskAsync(
        GameState state, PlayerId seat, IPlayerController controller, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var observation = engine.Observe(state, seat);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(timeout);
        try
        {
            var decision = await controller.DecideAsync(observation, limit.Token).AsTask().WaitAsync(limit.Token);
            return decision with
            {
                DecisionId = $"{state.PhaseSequence}-{seat.Value}",
                PlayerId = seat,
                Round = state.Round,
                Phase = state.Phase,
                PhaseSequence = state.PhaseSequence,
                Commands = decision.Commands.IsDefault ? [] : decision.Commands,
            };
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return Pass(state, seat, DecisionStatus.TimedOut, "Timed out; passed.");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return Pass(state, seat, DecisionStatus.Invalid, $"Controller failed ({ex.GetType().Name}); passed.");
        }
    }

    private static PlayerDecision Pass(GameState state, PlayerId seat, DecisionStatus status, string summary) =>
        new($"{state.PhaseSequence}-{seat.Value}", seat, state.Round, state.Phase, state.PhaseSequence,
            ImmutableArray<GameCommand>.Empty, status, Summary: summary);
}
