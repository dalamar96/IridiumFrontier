using System.Globalization;
using System.Text;
using System.Text.Json;
using IridiumFrontier.Core;
using IridiumFrontier.Data;
using IridiumFrontier.Players;

namespace IridiumFrontier.Application;

public static class Csv
{
    /// <summary>Quotes as needed and neutralises text a spreadsheet would treat as a formula.</summary>
    public static string Field(object? value)
    {
        var text = Convert.ToString(value, CultureInfo.InvariantCulture) ?? "";
        if (value is string && text.Length > 0 && "=+-@\t\r".Contains(text[0]))
        {
            text = "'" + text;
        }

        return text.IndexOfAny([',', '"', '\n', '\r']) >= 0 ? $"\"{text.Replace("\"", "\"\"")}\"" : text;
    }

    public static string Row(params object?[] values) => string.Join(',', values.Select(Field));

    public static string Table(string header, IEnumerable<string> rows)
    {
        var text = new StringBuilder().AppendLine(header);
        foreach (var row in rows)
        {
            text.AppendLine(row);
        }

        return text.ToString();
    }

    public static string Metrics(IEnumerable<RoundMetricEntity> metrics, IReadOnlyList<string> names) => Table(
        "round,seat,player,cash,provisions,power,alloy,catalyst,inventory_value,asset_value,net_worth,score,shortage,total_shortages,health",
        metrics.Select(m => Row(
            m.Round, m.Seat + 1, names[m.Seat], m.Cash, m.Provisions, m.Power, m.Alloy, m.Catalyst,
            m.InventoryValue, m.AssetValue, m.NetWorth, m.Score, m.Shortage, m.TotalShortages, m.Health)));
}

/// <summary>The same per-round figures as <see cref="Csv.Metrics"/>, as JSON.</summary>
public static class MetricsJson
{
    private static readonly JsonSerializerOptions Indented = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public static string Write(IEnumerable<RoundMetricEntity> metrics, IReadOnlyList<string> names) =>
        JsonSerializer.Serialize(
            metrics.Select(m => new
            {
                m.Round, Seat = m.Seat + 1, Player = names[m.Seat], m.Cash, m.Provisions, m.Power, m.Alloy, m.Catalyst,
                m.InventoryValue, m.AssetValue, m.NetWorth, m.Score, m.Shortage, m.TotalShortages, m.Health,
            }),
            Indented);
}

/// <summary>Writes a batch to a folder: configuration, per-run, per-seat and per-round data.</summary>
public static class BatchExport
{
    private static readonly JsonSerializerOptions Indented = new(Canonical.Options) { WriteIndented = true };

    public static async Task WriteAsync(
        string directory, BatchReport report, CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(directory);
        Task Write(string name, string content) =>
            File.WriteAllTextAsync(Path.Combine(directory, name), content, cancellationToken);

        await Write("config.json", JsonSerializer.Serialize(new
        {
            report.ExperimentId,
            rulesetVersion = report.Options.Ruleset.Version,
            strategyVersion = StrategyController.Version,
            stateSchemaVersion = GameState.CurrentSchemaVersion,
            runtime = Environment.Version.ToString(),
            report.Options,
        }, Indented));
        await Write("summary.json", JsonSerializer.Serialize(new
        {
            report.ExperimentId,
            games = report.Runs.Count,
            report.Completed,
            report.Collapsed,
            report.Failed,
            report.SetupMilliseconds,
            report.TotalMilliseconds,
            report.MeanRunMilliseconds,
            report.Strategies,
        }, Indented));
        await Write("runs.csv", Csv.Table(
            "run,seed,rotation,game_id,outcome,rounds,health,runtime_ms,final_hash,failure",
            report.Runs.Select(r => Csv.Row(
                r.Index + 1, r.Seed, r.Rotation, r.GameId, r.Outcome, r.RoundsPlayed, r.Health,
                Math.Round(r.RuntimeMilliseconds, 3), r.FinalHash, r.Failure))));
        await Write("players.csv", Csv.Table(
            "run,seed,seat,controller,kind,version,net_worth,score,rank,cash,provisions,power,alloy,catalyst,shortages,trades,units,rejected,invalid,model_calls,fallbacks,model_latency_ms,prompt_tokens,completion_tokens",
            report.Runs.SelectMany(r => r.Seats.Select(s => Csv.Row(
                r.Index + 1, r.Seed, s.Seat + 1, s.Controller, s.Kind, s.Version, s.NetWorth, s.Score, s.Rank, s.Cash,
                s.Inventory.Provisions, s.Inventory.Power, s.Inventory.Alloy, s.Inventory.Catalyst, s.Shortages,
                s.Trades, s.Units, s.RejectedCommands, s.InvalidDecisions, s.ModelCalls, s.Fallbacks,
                s.ModelLatencyMilliseconds, s.PromptTokens, s.CompletionTokens)))));
        await Write("rounds.csv", Csv.Table(
            "run,seed,round,seat,controller,cash,net_worth,score,shortage,health,price_provisions,price_power,price_alloy,price_catalyst",
            report.Runs.SelectMany(r => r.Rounds.Select(x => Csv.Row(
                r.Index + 1, r.Seed, x.Round, x.Seat + 1, x.Controller, x.Cash, x.NetWorth, x.Score, x.Shortage,
                x.Health, x.ProvisionsPrice, x.PowerPrice, x.AlloyPrice, x.CatalystPrice)))));
    }
}
