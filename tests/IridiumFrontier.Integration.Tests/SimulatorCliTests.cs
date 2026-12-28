using System.Diagnostics;
using System.Text.RegularExpressions;
using IridiumFrontier.Simulator;

namespace IridiumFrontier.Integration.Tests;

public sealed class SimulatorCliTests : IAsyncLifetime
{
    private readonly TempDatabase db = new();

    public Task InitializeAsync() => db.InitializeAsync();

    public Task DisposeAsync() => db.DisposeAsync();

    private static async Task<(int Code, string Output)> Cli(params string[] args)
    {
        var text = new StringWriter();
        var code = await SimulatorCli.RunAsync(args, text, text);
        return (code, text.ToString());
    }

    [Theory]
    [InlineData("nonsense")]
    [InlineData("run", "--rounds", "3")]
    [InlineData("run", "--players", "abc")]
    [InlineData("run", "--strategies", "human")]
    [InlineData("run", "--strategies", "llm")]
    [InlineData("run", "--bogus", "1")]
    [InlineData("replay")]
    public async Task Bad_input_exits_with_usage_code(params string[] args) =>
        Assert.Equal(SimulatorCli.Usage, (await Cli(args)).Code);

    [Fact]
    public async Task Cancellation_has_its_own_exit_code()
    {
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        var code = await SimulatorCli.RunAsync(
            ["batch", "--seed", "1", "--games", "3", "--no-persist"], TextWriter.Null, TextWriter.Null, cancelled.Token);
        Assert.Equal(SimulatorCli.Cancelled, code);
    }

    [Fact]
    public async Task Separate_processes_can_run_reopen_and_replay_a_game()
    {
        var first = await Process_("run", "--seed", "4242", "--rounds", "10", "--db", db.File);
        Assert.True(first.Code == 0, first.Output);
        var id = Regex.Match(first.Output, "Game id: ([0-9a-f]{32})").Groups[1].Value;
        var hash = Regex.Match(first.Output, "Final state hash: ([0-9a-f]{64})").Groups[1].Value;

        var second = await Process_("replay", "--game-id", id, "--db", db.File);
        Assert.True(second.Code == 0, second.Output);
        Assert.Contains($"Final hash: {hash}", second.Output);
    }

    /// <summary>The simulator's own build output, exactly what a user would run.</summary>
    private static string SimulatorPath()
    {
        // .../tests/<project>/bin/<configuration>/<framework>/
        var output = new DirectoryInfo(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar));
        var root = output.Parent!.Parent!.Parent!.Parent!.Parent!.FullName;
        return Path.Combine(
            root, "src", "IridiumFrontier.Simulator", "bin", output.Parent.Name, output.Name, "IridiumFrontier.Simulator.dll");
    }

    private static async Task<(int Code, string Output)> Process_(params string[] args)
    {
        var start = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true };
        start.ArgumentList.Add(SimulatorPath());
        foreach (var argument in args)
        {
            start.ArgumentList.Add(argument);
        }

        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        return (process.ExitCode, await output + await error);
    }
}
