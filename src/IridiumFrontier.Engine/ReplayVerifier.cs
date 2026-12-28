using IridiumFrontier.Core;

namespace IridiumFrontier.Engine;

public sealed record RecordedPhase(int PhaseSequence, IReadOnlyList<PlayerDecision> Decisions, string ExpectedHash);

public sealed record ReplayReport(
    bool Success, int PhasesVerified, int? DivergedAt, string Message, string FinalHash);

/// <summary>Re-applies recorded decisions. It never calls a controller or a model.</summary>
public static class ReplayVerifier
{
    public static ReplayReport Verify(
        IGameEngine engine, GameState initial, string initialHash, IEnumerable<RecordedPhase> phases)
    {
        var state = initial;
        var hash = Canonical.Hash(state);
        if (hash != initialHash)
        {
            return new ReplayReport(false, 0, 0, "Initial snapshot hash does not match.", hash);
        }

        var verified = 0;
        foreach (var phase in phases.OrderBy(p => p.PhaseSequence))
        {
            if (phase.PhaseSequence != state.PhaseSequence + 1)
            {
                return new ReplayReport(false, verified, state.PhaseSequence + 1, "A phase record is missing.", hash);
            }

            PhaseResult result;
            try
            {
                result = engine.ResolvePhase(state, phase.Decisions);
            }
            catch (GameRuleException ex)
            {
                return new ReplayReport(false, verified, phase.PhaseSequence, $"Recorded decisions were refused: {ex.Message}", hash);
            }

            hash = result.StateHash;
            if (hash != phase.ExpectedHash)
            {
                return new ReplayReport(false, verified, phase.PhaseSequence, $"Hash divergence at phase {phase.PhaseSequence}.", hash);
            }

            state = result.Next;
            verified++;
        }

        return new ReplayReport(true, verified, null, $"Verified {verified} phases.", hash);
    }
}
