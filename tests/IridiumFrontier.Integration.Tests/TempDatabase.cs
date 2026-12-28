using IridiumFrontier.Application;
using IridiumFrontier.Core;
using IridiumFrontier.Data;
using IridiumFrontier.Engine;
using Microsoft.Data.Sqlite;

namespace IridiumFrontier.Integration.Tests;

/// <summary>A real SQLite file in its own temporary folder.</summary>
public sealed class TempDatabase : IAsyncLifetime
{
    public string Folder { get; } = Path.Combine(Path.GetTempPath(), "iridium-tests", Guid.NewGuid().ToString("N"));
    public string File => Path.Combine(Folder, "frontier.db");
    public GameStore Store { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        Store = new GameStore(File);
        await Store.InitializeAsync();
    }

    public Task DisposeAsync()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(Folder))
        {
            Directory.Delete(Folder, recursive: true);
        }

        return Task.CompletedTask;
    }

    public async Task<T> ScalarAsync<T>(string sql)
    {
        await using var connection = new SqliteConnection($"Data Source={File};Pooling=False");
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return (T)(await command.ExecuteScalarAsync())!;
    }

    public async Task ExecuteAsync(string sql)
    {
        await using var connection = new SqliteConnection($"Data Source={File};Pooling=False");
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }
}

public static class Sample
{
    public static GameConfiguration Headless(ulong seed = 777, int rounds = 8) => new(
        seed, rounds,
        [.. new[] { "balanced", "industrialist", "conservative", "random" }
            .Select((s, i) => SeatSpec.Parse(s).ToSetup(i))],
        Ruleset.Default);

    public static GameConfiguration Human(ulong seed = 777, int rounds = 8) => Headless(seed, rounds) with
    {
        Players = Headless().Players.SetItem(0, new PlayerSetup("Chad", ControllerKind.Human, "", "#ffb000")),
    };

    public static GameSessionService Service(GameStore store, IControllerFactory? factory = null) =>
        new(store, new GameEngine(), factory ?? new DeterministicControllerFactory());
}
