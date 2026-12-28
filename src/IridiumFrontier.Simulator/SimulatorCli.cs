using System.Globalization;
using IridiumFrontier.AI;
using IridiumFrontier.Application;
using IridiumFrontier.Core;
using IridiumFrontier.Data;
using IridiumFrontier.Engine;
using IridiumFrontier.Players;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace IridiumFrontier.Simulator;

/// <summary>Headless runner. Exit codes: 0 ok, 1 failure, 2 usage, 3 replay mismatch, 130 cancelled.</summary>
public static class SimulatorCli
{
    public const int Ok = 0;
    public const int Failure = 1;
    public const int Usage = 2;
    public const int Diverged = 3;
    public const int Cancelled = 130;

    private const string Help = """
        Iridium Frontier simulator

        run     --seed N [--players 4] [--rounds 20] [--strategies a,b,c,d] [--output DIR] [--no-persist] [--db FILE]
        batch   --seed BASE [--games 100] | --seeds 1,2,3  [--players 4] [--rounds 20] [--strategies ...]
                [--paired] [--parallel N] [--output DIR] [--no-persist] [--db FILE]
        replay  --game-id ID [--db FILE]
        export  --game-id ID --output FILE.csv|FILE.json [--db FILE]
        list    [--db FILE]
        backup  --output FILE.db [--db FILE]
        train   --seed BASE [--games 5] [--rounds 20] [--strategies ...] [--db FILE]
                Practice games for model seats; learns after each one.
        compare --seed BASE [--games 3] [--rounds 20] [--strategies ...] [--db FILE]
                Plays each seed without and with the current lessons.
        learn   [--db FILE]     Learn from finished games not yet reviewed.
        lessons [--forget ID|all] [--db FILE]

        Strategies: balanced, industrialist, conservative, random, llm, hybrid.
        llm and hybrid need a local model: --model ID [--inference-url URL] [--pause-on-model-failure],
        or the LocalInference settings (appsettings.Local.json or LocalInference__* variables).
        The database defaults to Data/frontier.db in the repository, or IRIDIUM_DB.
        batch uses seeds BASE, BASE+1, ...; --paired plays each seed once per seat rotation.
        """;

    private static readonly Dictionary<string, string[]> Allowed = new(StringComparer.Ordinal)
    {
        ["run"] = ["seed", "players", "rounds", "strategies", "output", "no-persist", "db", "model", "inference-url", "pause-on-model-failure"],
        ["batch"] = ["seed", "seeds", "games", "players", "rounds", "strategies", "paired", "parallel", "output", "no-persist", "db", "model", "inference-url", "pause-on-model-failure"],
        ["replay"] = ["game-id", "db"],
        ["export"] = ["game-id", "output", "db"],
        ["list"] = ["db"],
        ["backup"] = ["output", "db"],
        ["train"] = ["seed", "games", "rounds", "strategies", "db", "model", "inference-url"],
        ["compare"] = ["seed", "games", "rounds", "strategies", "db", "model", "inference-url"],
        ["learn"] = ["db", "model", "inference-url"],
        ["lessons"] = ["forget", "db"],
    };

    private static readonly string[] Flags = ["no-persist", "paired", "pause-on-model-failure"];

    private sealed class UsageException(string message) : Exception(message);

    public static async Task<int> RunAsync(
        string[] args, TextWriter output, TextWriter error,
        CancellationToken cancellationToken = default, IControllerFactory? controllers = null,
        ILessonWriter? writer = null)
    {
        if (args.Length == 0 || args[0] is "help" or "--help" or "-h")
        {
            output.WriteLine(Help);
            return args.Length == 0 ? Usage : Ok;
        }

        ServiceProvider? services = null;
        try
        {
            var command = args[0];
            var options = Parse(command, args[1..]);
            if (controllers is null)
            {
                services = Compose(options);
                controllers = services.GetRequiredService<IControllerFactory>();
                writer = services.GetRequiredService<ILessonWriter>();
            }

            return command switch
            {
                "run" => await Batch(options, single: true, controllers, output, cancellationToken),
                "batch" => await Batch(options, single: false, controllers, output, cancellationToken),
                "replay" => await Replay(options, controllers, output, cancellationToken),
                "export" => await Export(options, output, cancellationToken),
                "list" => await List(options, output, cancellationToken),
                "backup" => await Backup(options, output, cancellationToken),
                "train" or "compare" => await Practise(command == "train", options, controllers, writer, output, cancellationToken),
                "learn" => await Learn(options, writer, output, cancellationToken),
                "lessons" => await Lessons(options, writer, output, cancellationToken),
                _ => throw new UsageException($"Unknown command '{command}'."),
            };
        }
        catch (Exception ex) when (ex is UsageException or GameRuleException)
        {
            error.WriteLine($"Error: {ex.Message}");
            error.WriteLine("Run with --help for usage.");
            return Usage;
        }
        catch (OperationCanceledException)
        {
            error.WriteLine("Cancelled.");
            return Cancelled;
        }
        catch (Exception ex)
        {
            error.WriteLine($"Error: {ex.Message}");
            return Failure;
        }
        finally
        {
            services?.Dispose();
        }
    }

    private static ServiceProvider Compose(Dictionary<string, string> options)
    {
        var overrides = new Dictionary<string, string?>();
        if (options.TryGetValue("model", out var model))
        {
            overrides["LocalInference:Model"] = model;
            overrides["LocalInference:Enabled"] = "true";
        }

        if (options.TryGetValue("inference-url", out var url))
        {
            overrides["LocalInference:BaseUrl"] = url;
        }

        var configuration = new ConfigurationBuilder()
            .AddJsonFile(Path.Combine(AppContext.BaseDirectory, "appsettings.json"), optional: true)
            .AddJsonFile(Path.Combine(Environment.CurrentDirectory, "appsettings.Local.json"), optional: true)
            .AddEnvironmentVariables()
            .AddInMemoryCollection(overrides)
            .Build();
        var services = new ServiceCollection();
        services.AddFrontierControllers(configuration);
        return services.BuildServiceProvider();
    }

    private static Dictionary<string, string> Parse(string command, string[] args)
    {
        if (!Allowed.TryGetValue(command, out var allowed))
        {
            throw new UsageException($"Unknown command '{command}'.");
        }

        var options = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 0; i < args.Length; i++)
        {
            var name = args[i].StartsWith("--", StringComparison.Ordinal) ? args[i][2..] : "";
            if (!allowed.Contains(name))
            {
                throw new UsageException($"Unknown option '{args[i]}' for '{command}'.");
            }

            if (Flags.Contains(name))
            {
                options[name] = "true";
            }
            else if (i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal))
            {
                options[name] = args[++i];
            }
            else
            {
                throw new UsageException($"--{name} needs a value.");
            }
        }

        return options;
    }

    private static int Number(Dictionary<string, string> options, string name, int fallback, int min, int max) =>
        !options.TryGetValue(name, out var text) ? fallback
        : int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var value) && value >= min && value <= max
            ? value
            : throw new UsageException($"--{name} must be a whole number from {min} to {max}.");

    private static ulong Seed(string text) =>
        ulong.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var seed)
            ? seed
            : throw new UsageException($"'{text}' is not a valid seed.");

    private static string Required(Dictionary<string, string> options, string name) =>
        options.TryGetValue(name, out var value) ? value : throw new UsageException($"--{name} is required.");

    private static async Task<GameStore> Store(Dictionary<string, string> options, CancellationToken token)
    {
        var store = new GameStore(DatabaseLocation.Resolve(options.GetValueOrDefault("db")));
        await store.InitializeAsync(token);
        return store;
    }

    private static async Task<int> Batch(
        Dictionary<string, string> options, bool single, IControllerFactory controllers,
        TextWriter output, CancellationToken token)
    {
        var rules = Ruleset.Default;
        var players = Number(options, "players", 4, rules.MinPlayers, rules.MaxPlayers);
        var rounds = Number(options, "rounds", rules.DefaultRounds, rules.MinRounds, rules.MaxRounds);
        var names = options.GetValueOrDefault("strategies", "balanced,industrialist,conservative,random")
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var mix = names.Select(SeatSpec.Parse).ToList();

        List<ulong> seeds;
        if (options.TryGetValue("seeds", out var list))
        {
            if (options.ContainsKey("seed") || options.ContainsKey("games"))
            {
                throw new UsageException("Use either --seeds or --seed with --games.");
            }

            seeds = [.. list.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(Seed)];
        }
        else
        {
            var first = options.TryGetValue("seed", out var text) ? Seed(text) : GameSessionService.NewSeed();
            var games = single ? 1 : Number(options, "games", 100, 1, 100_000);
            seeds = [.. Enumerable.Range(0, games).Select(i => checked(first + (ulong)i))];
        }

        var parallel = Number(options, "parallel", Math.Min(4, Environment.ProcessorCount), 1, 64);
        var batch = new BatchOptions(
            seeds, mix, players, rounds, options.ContainsKey("paired"), parallel, rules,
            options.ContainsKey("pause-on-model-failure"));

        // Refuse unplayable mixes before creating any file.
        foreach (var setup in BatchRunner.Configure(batch, seeds[0], 0).Players)
        {
            if (controllers.Unsupported(setup) is { } problem)
            {
                throw new GameRuleException(problem);
            }
        }

        var store = options.ContainsKey("no-persist") ? null : await Store(options, token);
        var runner = new BatchRunner(new Simulation(new GameEngine(), controllers), store);
        var report = await runner.RunAsync(batch, single ? null : new ProgressPrinter(output), token);

        if (single)
        {
            var run = report.Runs[0];
            if (run.Failure is not null)
            {
                output.WriteLine($"Run failed: {run.Failure}");
                return Failure;
            }

            output.WriteLine($"Seed {run.Seed}: {run.Outcome} after {run.RoundsPlayed} rounds, settlement health {run.Health}.");
            foreach (var seat in run.Seats.OrderBy(s => s.Rank).ThenBy(s => s.Seat))
            {
                output.WriteLine($"  {seat.Rank}. seat {seat.Seat + 1} {seat.Controller,-14} score {seat.Score,6}  net worth {seat.NetWorth,6}  shortages {seat.Shortages}");
            }

            foreach (var seat in run.Seats.Where(x => x.ModelCalls > 0))
            {
                output.WriteLine($"  seat {seat.Seat + 1} model: {seat.ModelCalls} calls, {seat.Fallbacks} fallbacks, {seat.ModelLatencyMilliseconds / Math.Max(1, seat.ModelCalls)} ms average, {seat.PromptTokens} prompt / {seat.CompletionTokens} completion tokens.");
            }

            output.WriteLine($"Final state hash: {run.FinalHash}");
            if (run.GameId is not null)
            {
                output.WriteLine($"Game id: {run.GameId}");
                output.WriteLine($"Database: {store!.DatabasePath}");
            }
        }
        else
        {
            output.WriteLine($"Experiment {report.ExperimentId}: {report.Runs.Count} games, {report.Completed} completed, {report.Collapsed} collapsed, {report.Failed} failed.");
            output.WriteLine($"Setup {report.SetupMilliseconds:F0} ms; runs {report.TotalMilliseconds / 1000:F2} s; mean in-memory game {report.MeanRunMilliseconds:F1} ms.");
            output.WriteLine("controller      samples  wins ties  mean    median  stdev   min    max   shortages collapsed");
            foreach (var s in report.Strategies)
            {
                output.WriteLine(string.Create(CultureInfo.InvariantCulture,
                    $"{s.Controller,-15} {s.Samples,7} {s.OutrightWins,5} {s.SharedWins,4} {s.MeanScore,7:F0} {s.MedianScore,7:F0} {s.StandardDeviation,6:F0} {s.MinimumScore,6} {s.MaximumScore,6} {s.MeanShortages,9:F1} {s.CollapsedSamples,9}"));
            }

            var calls = report.Runs.SelectMany(r => r.Seats).Sum(x => x.ModelCalls);
            if (calls > 0)
            {
                output.WriteLine($"Model calls {calls}, fallbacks {report.Runs.SelectMany(r => r.Seats).Sum(x => x.Fallbacks)}.");
            }

            foreach (var failed in report.Runs.Where(r => r.Failure is not null).Take(5))
            {
                output.WriteLine($"Seed {failed.Seed} failed: {failed.Failure}");
            }

            if (store is not null)
            {
                output.WriteLine($"Database: {store.DatabasePath}");
            }
        }

        if (options.TryGetValue("output", out var directory))
        {
            var folder = Path.Combine(directory, $"experiment-{report.ExperimentId[..8]}");
            await BatchExport.WriteAsync(folder, report, token);
            output.WriteLine($"Exports: {Path.GetFullPath(folder)}");
        }

        return report.Failed == 0 ? Ok : Failure;
    }

    private static async Task<LearningService> Learning(
        Dictionary<string, string> options, ILessonWriter? writer, CancellationToken token) =>
        new(await Store(options, token), writer ?? throw new UsageException("No model client is configured."));

    private static async Task<int> Practise(
        bool train, Dictionary<string, string> options, IControllerFactory controllers, ILessonWriter? writer,
        TextWriter output, CancellationToken token)
    {
        var rules = Ruleset.Default;
        var rounds = Number(options, "rounds", rules.DefaultRounds, rules.MinRounds, rules.MaxRounds);
        var games = Number(options, "games", train ? 5 : 3, 1, 1000);
        var first = Seed(Required(options, "seed"));
        var mix = options.GetValueOrDefault("strategies", "llm,balanced,industrialist,conservative")
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(SeatSpec.Parse).ToList();
        if (!mix.Any(s => s.Kind is ControllerKind.Llm or ControllerKind.Hybrid))
        {
            throw new UsageException("Include an llm or hybrid seat in --strategies.");
        }

        var configurations = Enumerable.Range(0, games)
            .Select(i => new GameConfiguration(
                checked(first + (ulong)i), rounds, [.. mix.Select((s, seat) => s.ToSetup(seat))], rules))
            .ToList();
        foreach (var setup in configurations[0].Players)
        {
            if (controllers.Unsupported(setup) is { } problem)
            {
                throw new GameRuleException(problem);
            }
        }

        var store = await Store(options, token);
        var learning = new LearningService(store, writer ?? throw new UsageException("No model client is configured."));
        var training = new Training(new Simulation(new GameEngine(), controllers), controllers, store, learning);
        if (train)
        {
            await training.TrainAsync(configurations, (index, run, added) =>
            {
                var standings = Economy.Standings(run.Final);
                foreach (var seat in run.Configuration.Players.Select((p, i) => (p, i))
                    .Where(x => x.p.Kind is ControllerKind.Llm or ControllerKind.Hybrid))
                {
                    var s = standings.Single(x => x.PlayerId.Value == seat.i);
                    output.WriteLine($"Game {index + 1}/{games} seed {run.Configuration.Seed}: {seat.p.Name} rank {s.Rank}, score {s.Score}, shortages {s.TotalShortages}. New lessons: {added}.");
                }
            }, token);
            await WriteLessons(learning, output, token);
        }
        else
        {
            var all = new List<ModelSeatScore>();
            await training.CompareAsync(configurations, s =>
            {
                all.Add(s);
                output.WriteLine($"seed {s.Seed} seat {s.Seat + 1} {(s.WithLessons ? "with lessons   " : "without lessons")}: score {s.Score,6} rank {s.Rank} shortages {s.Shortages,3} refused {s.Refused,3} fallbacks {s.Fallbacks}");
            }, token);
            foreach (var arm in all.GroupBy(s => s.WithLessons).OrderBy(g => g.Key))
            {
                output.WriteLine(string.Create(CultureInfo.InvariantCulture,
                    $"Mean {(arm.Key ? "with lessons" : "without lessons")}: score {arm.Average(s => s.Score):F0}, shortages {arm.Average(s => s.Shortages):F1}"));
            }
        }

        return Ok;
    }

    private static async Task<int> Learn(
        Dictionary<string, string> options, ILessonWriter? writer, TextWriter output, CancellationToken token)
    {
        var learning = await Learning(options, writer, token);
        var (games, added) = await learning.CatchUpAsync(token);
        output.WriteLine($"Reviewed {games} finished game(s); {added} new lesson(s).");
        await WriteLessons(learning, output, token);
        return Ok;
    }

    private static async Task<int> Lessons(
        Dictionary<string, string> options, ILessonWriter? writer, TextWriter output, CancellationToken token)
    {
        var learning = await Learning(options, writer, token);
        if (options.TryGetValue("forget", out var which))
        {
            long? id = which == "all" ? null
                : long.TryParse(which, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n
                : throw new UsageException("--forget takes a lesson number or 'all'.");
            output.WriteLine($"Forgot {await learning.ForgetAsync(id, token)} lesson(s).");
        }

        await WriteLessons(learning, output, token);
        return Ok;
    }

    private static async Task WriteLessons(LearningService learning, TextWriter output, CancellationToken token)
    {
        var rows = await learning.ListAsync(token);
        if (rows.Count == 0)
        {
            output.WriteLine("No lessons yet.");
        }

        foreach (var l in rows)
        {
            var average = l.AverageScore is { } a ? a.ToString("F0", CultureInfo.InvariantCulture) : "-";
            output.WriteLine($"{l.Id,4} {(l.Retired ? "retired" : "active "),-7} {l.Phase,-8} used {l.Uses,2} avg {average,4}  {l.Text}");
        }
    }

    private sealed class ProgressPrinter(TextWriter output) : IProgress<(int Done, int Total)>
    {
        private readonly Lock gate = new();
        private int reported;

        public void Report((int Done, int Total) value)
        {
            lock (gate)
            {
                var decile = value.Done * 10 / value.Total;
                if (decile > reported)
                {
                    reported = decile;
                    output.WriteLine($"  {value.Done}/{value.Total} games");
                }
            }
        }
    }

    private static async Task<int> Replay(
        Dictionary<string, string> options, IControllerFactory controllers, TextWriter output, CancellationToken token)
    {
        var id = Required(options, "game-id");
        var service = new GameSessionService(await Store(options, token), new GameEngine(), controllers);
        var report = await service.ReplayAsync(id, token);
        output.WriteLine(report.Success ? $"Replay OK. {report.Message}" : $"Replay FAILED. {report.Message}");
        output.WriteLine($"Final hash: {report.FinalHash}");
        return report.Success ? Ok : Diverged;
    }

    private static async Task<int> Export(Dictionary<string, string> options, TextWriter output, CancellationToken token)
    {
        var id = Required(options, "game-id");
        var path = Required(options, "output");
        var store = await Store(options, token);
        var game = await store.LoadAsync(id, token);
        var names = game.State.Players.Select(p => p.Name).ToList();
        var directory = Path.GetDirectoryName(Path.GetFullPath(path))!;
        Directory.CreateDirectory(directory);
        var metrics = await store.MetricsAsync(id, token);
        var json = Path.GetExtension(path).Equals(".json", StringComparison.OrdinalIgnoreCase);
        await File.WriteAllTextAsync(path, json ? MetricsJson.Write(metrics, names) : Csv.Metrics(metrics, names), token);
        output.WriteLine($"Wrote {Path.GetFullPath(path)}");
        return Ok;
    }

    private static async Task<int> List(Dictionary<string, string> options, TextWriter output, CancellationToken token)
    {
        var store = await Store(options, token);
        foreach (var game in await store.ListAsync(50, token))
        {
            output.WriteLine($"{game.Id}  {game.Status,-9} round {game.Round}/{game.RoundLimit}  seed {game.Seed}  {game.Name}");
        }

        output.WriteLine($"Database: {store.DatabasePath}");
        return Ok;
    }

    private static async Task<int> Backup(Dictionary<string, string> options, TextWriter output, CancellationToken token)
    {
        var destination = Required(options, "output");
        var store = await Store(options, token);
        store.Backup(destination);
        output.WriteLine($"Backed up {store.DatabasePath} to {Path.GetFullPath(destination)}");
        return Ok;
    }
}
