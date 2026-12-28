using System.Collections.Concurrent;
using System.Security.Cryptography;
using IridiumFrontier.Core;
using IridiumFrontier.Data;
using IridiumFrontier.Engine;

namespace IridiumFrontier.Application;

/// <summary>
/// The only path by which stored games change: every action goes through here and the engine.
/// Register as a singleton so that the per-game locks are shared.
/// </summary>
public sealed class GameSessionService(
    GameStore store, GameEngine engine, IControllerFactory controllers, LearningService? learning = null)
{
    private readonly ConcurrentDictionary<string, SemaphoreSlim> locks = new(StringComparer.Ordinal);
    private readonly TurnCoordinator coordinator = new(engine);

    /// <summary>Upper bound for any controller; model clients apply their own shorter timeout.</summary>
    public TimeSpan DecisionTimeout { get; init; } = TimeSpan.FromMinutes(3);

    /// <summary>A readable random seed for games where none was supplied. Not a simulation input.</summary>
    public static ulong NewSeed() => (ulong)RandomNumberGenerator.GetInt32(1, 1_000_000_000);

    public async Task<string> CreateAsync(
        string name, GameConfiguration configuration, CancellationToken cancellationToken = default)
    {
        foreach (var setup in configuration.Players)
        {
            if (controllers.Unsupported(setup) is { } problem)
            {
                throw new GameRuleException(problem);
            }
        }

        configuration = controllers.Annotate(configuration);
        var initial = engine.CreateGame(configuration);
        var id = Guid.NewGuid().ToString("N");
        var title = string.IsNullOrWhiteSpace(name) ? $"Colony {configuration.Seed}" : name.Trim();
        if (title.Length > 60)
        {
            throw new GameRuleException("Game names are limited to 60 characters.");
        }

        await store.CreateAsync(id, title, configuration, initial, cancellationToken);
        if (learning is not null)
        {
            await learning.AssignAsync(id, configuration, cancellationToken);
        }

        return id;
    }

    public Task<StoredGame> GetAsync(string gameId, CancellationToken cancellationToken = default) =>
        store.LoadAsync(gameId, cancellationToken);

    public static PlayerId? HumanSeat(GameState state) =>
        state.Players.FirstOrDefault(p => p.Kind == ControllerKind.Human)?.Id;

    /// <summary>
    /// Resolves the current phase. A game with a human needs that human's decision; automatic
    /// seats are asked from the same snapshot. No transaction is open while they decide.
    /// </summary>
    public async Task<PhaseResult> AdvanceAsync(
        string gameId, int expectedRevision, PlayerDecision? humanDecision,
        CancellationToken cancellationToken = default)
    {
        var gate = locks.GetOrAdd(gameId, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken);
        try
        {
            var game = await store.LoadAsync(gameId, cancellationToken);
            var state = game.State;
            if (game.Revision != expectedRevision)
            {
                await RefuseAsync(game, humanDecision, "Stale revision.", cancellationToken);
                throw new ConcurrencyException("That request was for an earlier phase. The page has been refreshed.");
            }

            if (state.Status != GameStatus.Active)
            {
                throw new GameRuleException("The game is over.");
            }

            var human = HumanSeat(state);
            if (humanDecision is not null)
            {
                var problem = humanDecision.PlayerId != human
                    ? "Only the human seat may be submitted."
                    : engine.ValidateEnvelope(state, humanDecision);
                if (problem is not null)
                {
                    await RefuseAsync(game, humanDecision, problem, cancellationToken);
                    throw new GameRuleException(problem);
                }
            }
            else if (human is not null)
            {
                throw new GameRuleException("Waiting for the human player's decision.");
            }

            var automatic = new Dictionary<PlayerId, IPlayerController>();
            for (var seat = 0; seat < game.Configuration.Players.Length; seat++)
            {
                var setup = game.Configuration.Players[seat];
                if (setup.Kind != ControllerKind.Human)
                {
                    automatic[new PlayerId(seat)] =
                        controllers.Create(setup, await BriefingAsync(gameId, seat, setup, cancellationToken));
                }
            }

            var gathered = await coordinator.GatherAsync(
                state, automatic, humanDecision is null ? [] : [humanDecision], DecisionTimeout,
                game.Configuration.PauseOnModelFailure, cancellationToken);
            var result = engine.ResolvePhase(state, gathered.Accepted);
            await store.CommitAsync(
                gameId, expectedRevision, result,
                [.. gathered.Rejected.Select(r => new AuditRejection(r.Decision, r.Reason))],
                cancellationToken);
            if (learning is not null && result.Next.Status != GameStatus.Active)
            {
                await LearnAsync(gameId);
            }

            return result;
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task<SeatBriefing?> BriefingAsync(
        string gameId, int seat, PlayerSetup setup, CancellationToken cancellationToken)
    {
        if (setup.Kind is not (ControllerKind.Llm or ControllerKind.Hybrid))
        {
            return null;
        }

        var recent = await store.RecentMovesAsync(gameId, seat, MoveHistory.Kept, cancellationToken);
        var lessons = learning is null ? [] : await learning.ForSeatAsync(gameId, seat, cancellationToken);
        return new SeatBriefing([.. recent], lessons);
    }

    /// <summary>
    /// The turn is already saved, so a failed review must not fail it. An unreviewed game is picked up
    /// later by the simulator's learn command.
    /// </summary>
    private async Task LearnAsync(string gameId)
    {
        try
        {
            await learning!.ReviewAsync(gameId, CancellationToken.None);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            System.Diagnostics.Trace.TraceWarning($"Could not learn from game {gameId}: {ex.Message}");
        }
    }

    public PlanPreview Preview(GameState state, PlayerDecision decision) => engine.Preview(state, decision);

    /// <summary>Re-runs the recorded decisions and compares every stored hash.</summary>
    public async Task<ReplayReport> ReplayAsync(string gameId, CancellationToken cancellationToken = default)
    {
        await store.LoadAsync(gameId, cancellationToken);
        var snapshots = await store.SnapshotsAsync(gameId, cancellationToken);
        var decisions = await store.DecisionsAsync(gameId, cancellationToken);

        foreach (var snapshot in snapshots)
        {
            if (Canonical.HashJson(snapshot.StateJson) != snapshot.Hash)
            {
                return new ReplayReport(false, 0, snapshot.PhaseSequence,
                    $"Stored snapshot {snapshot.PhaseSequence} does not match its hash.", snapshot.Hash);
            }
        }

        var initial = Canonical.Deserialize<GameState>(snapshots[0].StateJson);
        return ReplayVerifier.Verify(engine, initial, snapshots[0].Hash, snapshots.Skip(1).Select(s =>
            new RecordedPhase(
                s.PhaseSequence,
                decisions.TryGetValue(s.PhaseSequence, out var list) ? list : [],
                s.Hash)));
    }

    private async Task RefuseAsync(
        StoredGame game, PlayerDecision? decision, string reason, CancellationToken cancellationToken)
    {
        if (decision is null || decision.PlayerId.Value < 0 || decision.PlayerId.Value >= game.State.Players.Length
            || decision.Commands.IsDefault || decision.Commands.Length > GameEngine.MaxCommandsPerDecision
            || decision.DecisionId.Length > 64)
        {
            return; // Too malformed to be worth storing.
        }

        await store.RecordRejectionAsync(
            game.Header.Id, game.Revision, new AuditRejection(decision, reason), cancellationToken);
    }
}
