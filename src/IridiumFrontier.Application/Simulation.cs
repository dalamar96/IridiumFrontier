using System.Collections.Immutable;
using System.Diagnostics;
using IridiumFrontier.Core;
using IridiumFrontier.Data;
using IridiumFrontier.Engine;

namespace IridiumFrontier.Application;

public sealed record SimulationRun(
    GameConfiguration Configuration,
    GameState Initial,
    GameState Final,
    IReadOnlyList<PhaseResult> Phases,
    IReadOnlyList<IReadOnlyList<RejectedSubmission>> Rejections,
    TimeSpan Elapsed);

/// <summary>Plays complete games with no human seats, using the same engine and controllers as the web app.</summary>
public sealed class Simulation(GameEngine engine, IControllerFactory controllers)
{
    private readonly TurnCoordinator coordinator = new(engine);

    public async Task<SimulationRun> RunAsync(
        GameConfiguration configuration, CancellationToken cancellationToken = default,
        IReadOnlyDictionary<int, ImmutableArray<Lesson>>? lessons = null)
    {
        foreach (var setup in configuration.Players)
        {
            if (setup.Kind == ControllerKind.Human)
            {
                throw new GameRuleException("A headless run cannot include a human player.");
            }

            if (controllers.Unsupported(setup) is { } problem)
            {
                throw new GameRuleException(problem);
            }
        }

        configuration = controllers.Annotate(configuration);
        var watch = Stopwatch.StartNew();
        var seats = configuration.Players
            .Select((setup, seat) => (Id: new PlayerId(seat), Controller: controllers.Create(setup)))
            .ToDictionary(x => x.Id, x => x.Controller);
        var models = configuration.Players
            .Select((setup, seat) => (setup, seat))
            .Where(x => x.setup.Kind is ControllerKind.Llm or ControllerKind.Hybrid)
            .ToList();
        var recent = models.ToDictionary(x => x.seat, _ => new List<PastMove>());
        var initial = engine.CreateGame(configuration);
        var state = initial;
        var phases = new List<PhaseResult>();
        var rejections = new List<IReadOnlyList<RejectedSubmission>>();
        while (state.Status == GameStatus.Active)
        {
            // Model seats are rebuilt each phase so that they know what they have just done.
            foreach (var (setup, seat) in models)
            {
                seats[new PlayerId(seat)] = controllers.Create(setup, new SeatBriefing(
                    [.. recent[seat].TakeLast(MoveHistory.Kept)],
                    lessons?.GetValueOrDefault(seat) is { IsDefault: false } given ? given : []));
            }

            var gathered = await coordinator.GatherAsync(
                state, seats, [], TimeSpan.FromMinutes(3), configuration.PauseOnModelFailure, cancellationToken);
            var result = engine.ResolvePhase(state, gathered.Accepted);
            phases.Add(result);
            foreach (var (_, seat) in models)
            {
                recent[seat].AddRange(MoveHistory.Of(
                    result.Decisions.Single(d => d.PlayerId.Value == seat), result.Outcomes, result.Orders));
            }

            rejections.Add(gathered.Rejected);
            state = result.Next;
        }

        return new SimulationRun(configuration, initial, state, phases, rejections, watch.Elapsed);
    }

    /// <summary>Stores a finished run, one transaction per phase, and returns the game id.</summary>
    public static async Task<string> PersistAsync(
        GameStore store, string name, SimulationRun run, CancellationToken cancellationToken = default)
    {
        var id = Guid.NewGuid().ToString("N");
        await store.CreateAsync(id, name, run.Configuration, run.Initial, cancellationToken);
        var revision = 0;
        for (var i = 0; i < run.Phases.Count; i++)
        {
            var result = run.Phases[i];
            await store.CommitAsync(
                id, revision, result,
                [.. run.Rejections[i].Select(r => new AuditRejection(r.Decision, r.Reason))],
                cancellationToken);
            revision = result.Next.PhaseSequence;
        }

        return id;
    }
}
