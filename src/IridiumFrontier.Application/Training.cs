using System.Collections.Immutable;
using IridiumFrontier.Core;
using IridiumFrontier.Data;

namespace IridiumFrontier.Application;

public sealed record ModelSeatScore(
    ulong Seed, int Seat, bool WithLessons, long Score, int Rank, int Shortages, int Refused, int Fallbacks);

/// <summary>Headless practice games for model seats, and a like-for-like check of whether lessons help.</summary>
public sealed class Training(
    Simulation simulation, IControllerFactory controllers, GameStore store, LearningService learning)
{
    /// <summary>
    /// Plays games one after another, learning from each before the next starts. They are stored as an
    /// experiment, so they appear under Research rather than among the player's colonies.
    /// </summary>
    public async Task TrainAsync(
        IReadOnlyList<GameConfiguration> games, Action<int, SimulationRun, int> done,
        CancellationToken cancellationToken = default)
    {
        var experimentId = Guid.NewGuid().ToString("N");
        await using (var db = store.Open())
        {
            db.Experiments.Add(new ExperimentEntity
            {
                Id = experimentId, CreatedUtc = DateTime.UtcNow, ConfigJson = Canonical.Serialize(games),
                SeedsJson = Canonical.Serialize(games.Select(g => g.Seed).ToList()), Status = "Training",
            });
            await db.SaveChangesAsync(cancellationToken);
        }

        for (var index = 0; index < games.Count; index++)
        {
            var configuration = controllers.Annotate(games[index]);
            var lessons = await PickAsync(configuration, cancellationToken);
            var run = await simulation.RunAsync(configuration, cancellationToken, lessons);
            var gameId = await Simulation.PersistAsync(store, $"Training {experimentId[..8]} #{index + 1}", run, cancellationToken);
            await using (var db = store.Open())
            {
                db.ExperimentRuns.Add(new ExperimentRunEntity
                {
                    ExperimentId = experimentId, RunIndex = index, GameId = gameId,
                    Seed = configuration.Seed.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    Outcome = run.Final.Status.ToString(), RuntimeMilliseconds = run.Elapsed.TotalMilliseconds,
                });
                await db.SaveChangesAsync(cancellationToken);
            }

            foreach (var (seat, given) in lessons)
            {
                await learning.RecordAsync(gameId, seat, given, cancellationToken);
            }

            done(index, run, await learning.ReviewAsync(gameId, cancellationToken));
        }
    }

    /// <summary>
    /// Plays each seed twice, without and with the current lessons. Nothing is stored or learned, so
    /// the lessons stay the same throughout.
    /// </summary>
    public async Task CompareAsync(
        IReadOnlyList<GameConfiguration> games, Action<ModelSeatScore> scored,
        CancellationToken cancellationToken = default)
    {
        var configurations = games.Select(controllers.Annotate).ToList();
        var lessons = await PickAsync(configurations[0], cancellationToken);
        foreach (var configuration in configurations)
        {
            foreach (var withLessons in new[] { false, true })
            {
                var run = await simulation.RunAsync(configuration, cancellationToken, withLessons ? lessons : null);
                var standings = Economy.Standings(run.Final);
                foreach (var (setup, seat) in configuration.Players.Select((p, i) => (p, i)).Where(x => IsModel(x.p)))
                {
                    var standing = standings.Single(s => s.PlayerId.Value == seat);
                    scored(new ModelSeatScore(
                        configuration.Seed, seat, withLessons, standing.Score, standing.Rank, standing.TotalShortages,
                        run.Phases.Sum(p => p.Outcomes.Count(o => o.PlayerId.Value == seat && !o.Accepted)),
                        run.Phases.Sum(p => p.Decisions.Count(d => d.PlayerId.Value == seat && d.Fallback))));
                }
            }
        }
    }

    private static bool IsModel(PlayerSetup setup) => setup.Kind is ControllerKind.Llm or ControllerKind.Hybrid;

    private async Task<IReadOnlyDictionary<int, ImmutableArray<Lesson>>> PickAsync(
        GameConfiguration configuration, CancellationToken cancellationToken)
    {
        var picked = new Dictionary<int, ImmutableArray<Lesson>>();
        for (var seat = 0; seat < configuration.Players.Length; seat++)
        {
            var setup = configuration.Players[seat];
            if (IsModel(setup) && setup.Model is { Length: > 0 } model)
            {
                picked[seat] = await learning.PickAsync(model, cancellationToken);
            }
        }

        return picked;
    }
}
