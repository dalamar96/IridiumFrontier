using System.Collections.Immutable;
using System.Diagnostics;
using IridiumFrontier.Core;
using IridiumFrontier.Data;
using IridiumFrontier.Players;

namespace IridiumFrontier.Application;

public sealed record SeatSpec(ControllerKind Kind, string Strategy, string? Model = null)
{
    private static readonly string[] Colors =
        ["#338ced", "#e76624", "#00a888", "#d28e05", "#e24d8b", "#0aac23", "#9887ef", "#eb6263"];

    public static string ColorFor(int seat) => Colors[seat % Colors.Length];

    /// <summary>Reads "balanced", "random", "llm", "hybrid" and so on.</summary>
    public static SeatSpec Parse(string text) => text.Trim().ToLowerInvariant() switch
    {
        Strategies.Random => new(ControllerKind.Random, Strategies.Random),
        "llm" => new(ControllerKind.Llm, Strategies.Balanced),
        "hybrid" => new(ControllerKind.Hybrid, Strategies.Balanced),
        var name when Strategies.IsKnown(name) => new(ControllerKind.Deterministic, name),
        var name => throw new GameRuleException(
            $"Unknown strategy '{name}'. Use: {string.Join(", ", Strategies.All)}, llm, hybrid."),
    };

    public string Label => Kind switch
    {
        ControllerKind.Llm => "llm",
        ControllerKind.Hybrid => "hybrid",
        ControllerKind.Random => Strategies.Random,
        _ => Strategy,
    };

    public PlayerSetup ToSetup(int seat) => new(
        $"{char.ToUpperInvariant(Label[0])}{Label[1..]} {seat + 1}", Kind, Strategy, ColorFor(seat), Model);
}

public sealed record BatchOptions(
    IReadOnlyList<ulong> Seeds,
    IReadOnlyList<SeatSpec> Mix,
    int Players,
    int Rounds,
    bool Paired,
    int Parallelism,
    Ruleset Ruleset,
    bool PauseOnModelFailure = false);

public sealed record RunSummary(
    int Index, ulong Seed, int Rotation, string? GameId, string Outcome, int RoundsPlayed, int Health,
    double RuntimeMilliseconds, string? Failure, string FinalHash,
    ImmutableArray<SeatResult> Seats, ImmutableArray<RoundRow> Rounds);

public sealed record SeatResult(
    int Seat, string Controller, string Kind, string Version, long NetWorth, long Score, int Rank, bool SharedRank,
    long Cash, Inventory Inventory, int Shortages, int Trades, int Units, int RejectedCommands, int InvalidDecisions,
    int ModelCalls, int Fallbacks, long ModelLatencyMilliseconds, long PromptTokens, long CompletionTokens);

public sealed record RoundRow(
    int Round, int Seat, string Controller, long Cash, long NetWorth, long Score, int Shortage, int Health,
    int ProvisionsPrice, int PowerPrice, int AlloyPrice, int CatalystPrice);

public sealed record StrategySummary(
    string Controller, int Samples, int OutrightWins, int SharedWins, int CollapsedSamples,
    double MeanScore, double MedianScore, double StandardDeviation, long MinimumScore, long MaximumScore,
    double MeanNetWorth, double MeanShortages, double RejectedPerGame, double FallbackRate);

public sealed record BatchReport(
    string ExperimentId, BatchOptions Options, IReadOnlyList<RunSummary> Runs,
    IReadOnlyList<StrategySummary> Strategies, int Completed, int Collapsed, int Failed,
    double SetupMilliseconds, double TotalMilliseconds, double MeanRunMilliseconds);

/// <summary>
/// Runs independent games, optionally concurrently in memory. Persistence goes through one
/// writer. Results are ordered by run index, whatever order they finished in.
/// </summary>
public sealed class BatchRunner(Simulation simulation, GameStore? store)
{
    public async Task<BatchReport> RunAsync(
        BatchOptions options, IProgress<(int Done, int Total)>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var setup = Stopwatch.StartNew();
        if (options.Mix.Count == 0 || options.Seeds.Count == 0)
        {
            throw new GameRuleException("A batch needs at least one seed and one strategy.");
        }

        // A paired run plays every seed once per seat rotation, so each strategy sits in each seat.
        var rotations = Math.Min(options.Mix.Count, options.Players);
        var plan = options.Paired
            ? options.Seeds.SelectMany(seed => Enumerable.Range(0, rotations).Select(r => (Seed: seed, Rotation: r))).ToList()
            : options.Seeds.Select((seed, i) => (Seed: seed, Rotation: i % rotations)).ToList();

        var experimentId = Guid.NewGuid().ToString("N");
        if (store is not null)
        {
            await using var db = store.Open();
            db.Experiments.Add(new ExperimentEntity
            {
                Id = experimentId,
                CreatedUtc = DateTime.UtcNow,
                ConfigJson = Canonical.Serialize(options),
                SeedsJson = Canonical.Serialize(options.Seeds),
                Status = "Running",
            });
            await db.SaveChangesAsync(cancellationToken);
        }

        var runs = new RunSummary[plan.Count];
        using var writer = new SemaphoreSlim(1, 1);
        var done = 0;
        setup.Stop();
        var total = Stopwatch.StartNew();
        var finished = false;
        try
        {
            await Parallel.ForAsync(
                0, plan.Count,
                new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, options.Parallelism), CancellationToken = cancellationToken },
                async (index, token) =>
                {
                    var (seed, rotation) = plan[index];
                    RunSummary summary;
                    SimulationRun? run = null;
                    try
                    {
                        run = await simulation.RunAsync(Configure(options, seed, rotation), token);
                        summary = Summarise(index, seed, rotation, run);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        summary = new RunSummary(index, seed, rotation, null, "Failed", 0, 0, 0, ex.Message, "", [], []);
                    }

                    if (store is not null)
                    {
                        await writer.WaitAsync(token);
                        try
                        {
                            if (run is not null)
                            {
                                var gameId = await Simulation.PersistAsync(store, $"Batch {experimentId[..8]} #{index + 1}", run, token);
                                summary = summary with { GameId = gameId };
                            }

                            await using var db = store.Open();
                            db.ExperimentRuns.Add(new ExperimentRunEntity
                            {
                                ExperimentId = experimentId,
                                RunIndex = index,
                                GameId = summary.GameId,
                                Seed = seed.ToString(System.Globalization.CultureInfo.InvariantCulture),
                                Outcome = summary.Outcome,
                                RuntimeMilliseconds = summary.RuntimeMilliseconds,
                                Failure = summary.Failure,
                            });
                            await db.SaveChangesAsync(token);
                        }
                        finally
                        {
                            writer.Release();
                        }
                    }

                    runs[index] = summary;
                    progress?.Report((Interlocked.Increment(ref done), plan.Count));
                });
            finished = true;
        }
        finally
        {
            if (store is not null)
            {
                await using var db = store.Open();
                var experiment = await db.Experiments.FindAsync([experimentId], CancellationToken.None);
                if (experiment is not null)
                {
                    experiment.Status = finished ? "Completed" : "Interrupted";
                    await db.SaveChangesAsync(CancellationToken.None);
                }
            }
        }

        total.Stop();
        var succeeded = runs.Where(r => r.Failure is null).ToList();
        return new BatchReport(
            experimentId, options, runs, Aggregate(succeeded),
            succeeded.Count(r => r.Outcome == nameof(GameStatus.Completed)),
            succeeded.Count(r => r.Outcome == nameof(GameStatus.Collapsed)),
            runs.Length - succeeded.Count,
            setup.Elapsed.TotalMilliseconds,
            total.Elapsed.TotalMilliseconds,
            succeeded.Count > 0 ? succeeded.Average(r => r.RuntimeMilliseconds) : 0);
    }

    public static GameConfiguration Configure(BatchOptions options, ulong seed, int rotation) => new(
        seed,
        options.Rounds,
        [.. Enumerable.Range(0, options.Players)
            .Select(seat => options.Mix[(seat + rotation) % options.Mix.Count].ToSetup(seat))],
        options.Ruleset,
        options.PauseOnModelFailure);

    public static RunSummary Summarise(int index, ulong seed, int rotation, SimulationRun run)
    {
        var final = run.Final;
        var standings = Economy.Standings(final);
        var seats = final.Players.Select(player =>
        {
            var id = player.Id;
            var standing = standings.Single(s => s.PlayerId == id);
            var decisions = run.Phases.SelectMany(p => p.Decisions).Where(d => d.PlayerId == id).ToList();
            var calls = decisions.Where(d => d.ModelCall is not null).ToList();
            var trades = run.Phases.SelectMany(p => p.Trades).Where(t => t.Buyer == id || t.Seller == id).ToList();
            var setup = run.Configuration.Players[id.Value];
            var controller = setup.Kind switch
            {
                ControllerKind.Llm => "llm",
                ControllerKind.Hybrid => "hybrid",
                ControllerKind.Random => Players.Strategies.Random,
                _ => setup.Strategy,
            };
            return new SeatResult(
                id.Value, controller, setup.Kind.ToString(), StrategyController.Version,
                standing.NetWorth, standing.Score, standing.Rank, standings.Count(s => s.Rank == standing.Rank) > 1,
                player.Cash, player.Inventory, player.TotalShortages, trades.Count, trades.Sum(t => t.Units),
                run.Phases.Sum(p => p.Outcomes.Count(o => o.PlayerId == id && !o.Accepted)),
                decisions.Count(d => d.Status is DecisionStatus.Invalid or DecisionStatus.TimedOut),
                calls.Count, calls.Count(d => d.Fallback),
                calls.Sum(d => d.ModelCall!.ElapsedMilliseconds),
                calls.Sum(d => (long)(d.ModelCall!.PromptTokens ?? 0)),
                calls.Sum(d => (long)(d.ModelCall!.CompletionTokens ?? 0)));
        }).ToImmutableArray();

        var rounds = run.Phases.Where(p => p.Metrics.Length > 0).SelectMany(p => p.Metrics.Select(m =>
        {
            var prices = p.Next.Market.Prices;
            return new RoundRow(
                m.Round, m.PlayerId.Value, seats[m.PlayerId.Value].Controller, m.Cash, m.NetWorth, m.Score,
                m.Shortage, m.Health, prices[0], prices[1], prices[2], prices[3]);
        })).ToImmutableArray();

        return new RunSummary(
            index, seed, rotation, null, final.Status.ToString(), final.PriceHistory.Length, final.Health,
            run.Elapsed.TotalMilliseconds, null, run.Phases[^1].StateHash, seats, rounds);
    }

    public static IReadOnlyList<StrategySummary> Aggregate(IReadOnlyList<RunSummary> runs) =>
    [
        .. runs.SelectMany(r => r.Seats.Select(s => (Run: r, Seat: s)))
            .GroupBy(x => x.Seat.Controller, StringComparer.Ordinal)
            .OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(g =>
            {
                var scores = g.Select(x => x.Seat.Score).OrderBy(s => s).ToList();
                var mean = scores.Average();
                var median = scores.Count % 2 == 1
                    ? scores[scores.Count / 2]
                    : (scores[(scores.Count / 2) - 1] + scores[scores.Count / 2]) / 2.0;
                var deviation = scores.Count > 1
                    ? Math.Sqrt(scores.Sum(s => Math.Pow(s - mean, 2)) / (scores.Count - 1))
                    : 0;
                var calls = g.Sum(x => x.Seat.ModelCalls);

                // A collapsed settlement has no winner.
                var winners = g.Where(x => x.Seat.Rank == 1 && x.Run.Outcome == nameof(GameStatus.Completed)).ToList();
                return new StrategySummary(
                    g.Key, scores.Count,
                    winners.Count(x => !x.Seat.SharedRank), winners.Count(x => x.Seat.SharedRank),
                    g.Count(x => x.Run.Outcome == nameof(GameStatus.Collapsed)),
                    mean, median, deviation, scores[0], scores[^1],
                    g.Average(x => x.Seat.NetWorth), g.Average(x => x.Seat.Shortages),
                    g.Average(x => x.Seat.RejectedCommands),
                    calls > 0 ? g.Sum(x => x.Seat.Fallbacks) / (double)calls : 0);
            }),
    ];
}
