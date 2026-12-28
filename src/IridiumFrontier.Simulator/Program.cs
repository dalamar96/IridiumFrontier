using IridiumFrontier.Simulator;

using var cancellation = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    cancellation.Cancel();
};

return await SimulatorCli.RunAsync(args, Console.Out, Console.Error, cancellation.Token);
