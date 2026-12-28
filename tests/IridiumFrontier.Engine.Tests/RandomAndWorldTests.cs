using IridiumFrontier.Core;
using IridiumFrontier.Engine;

namespace IridiumFrontier.Engine.Tests;

public class RandomTests
{
    [Fact]
    public void Pcg32_matches_published_test_vector()
    {
        var rng = new Pcg32(seed: 42, stream: 54);
        uint[] expected = [0xa15c02b7, 0x7b47f409, 0xba1d3330, 0x83d2f293, 0xbfa4784b, 0xcbed606e];
        Assert.Equal(expected, expected.Select(_ => rng.NextUInt()).ToArray());
    }

    [Fact]
    public void Bounded_values_are_roughly_uniform()
    {
        var rng = new Pcg32(7, 1);
        var counts = new int[10];
        for (var i = 0; i < 100_000; i++)
        {
            counts[rng.NextInt(10)]++;
        }

        Assert.All(counts, c => Assert.InRange(c, 9_500, 10_500));
    }

    [Fact]
    public void Streams_are_independent_and_state_is_restorable()
    {
        var a = new Pcg32(5, RngStreams.World);
        var b = new Pcg32(5, RngStreams.Events);
        var first = Enumerable.Range(0, 8).Select(_ => a.NextUInt()).ToArray();
        Assert.NotEqual(first, Enumerable.Range(0, 8).Select(_ => b.NextUInt()).ToArray());

        var resumed = new Pcg32(a.State);
        Assert.Equal(a.NextUInt(), resumed.NextUInt());
    }
}

public class WorldTests
{
    [Fact]
    public void Same_seed_gives_same_map_and_different_seed_differs()
    {
        var one = WorldGenerator.Generate(Ruleset.Default, 99, 4);
        Assert.True(one.SequenceEqual(WorldGenerator.Generate(Ruleset.Default, 99, 4)));
        Assert.False(one.SequenceEqual(WorldGenerator.Generate(Ruleset.Default, 100, 4)));
    }

    [Fact]
    public void Maps_are_valid_and_starters_equal_for_every_player_count()
    {
        var checkedMaps = 0;
        for (var players = 2; players <= 8; players++)
        {
            for (ulong seed = 0; seed < 100; seed++)
            {
                var tiles = WorldGenerator.Generate(Ruleset.Default, seed, players);
                Assert.Equal(80, tiles.Length);
                Assert.Single(tiles, t => t.Terrain == Terrain.Hub && t.Owner is null);
                Assert.True(WorldGenerator.IsValid(Ruleset.Default, tiles), $"seed {seed}, {players} players");

                var starters = tiles.Where(t => t.Owner is not null).ToList();
                Assert.Equal(players, starters.Count);
                Assert.Equal(players, starters.Select(t => t.Owner).Distinct().Count());
                Assert.All(starters, t =>
                {
                    Assert.Equal(Terrain.Steppe, t.Terrain);
                    Assert.Equal((50, 50, 50, 0L), (t.Fertility, t.EnergyPotential, t.MineralGrade, t.PurchaseBasis));
                });
                checkedMaps++;
            }
        }

        Assert.Equal(700, checkedMaps);
    }

    [Fact]
    public void First_seat_does_not_always_get_the_same_position()
    {
        var positions = Enumerable.Range(0, 50)
            .Select(seed => WorldGenerator.Generate(Ruleset.Default, (ulong)seed, 4)
                .Single(t => t.Owner == new PlayerId(0)).Id)
            .Distinct();
        Assert.Equal(4, positions.Count());
    }

    [Theory]
    [InlineData(1, 20)]
    [InlineData(9, 20)]
    [InlineData(4, 7)]
    [InlineData(4, 61)]
    public void Invalid_configurations_are_refused(int players, int rounds) =>
        Assert.Throws<GameRuleException>(() => TestGames.Sut.CreateGame(TestGames.Config(1, players, rounds)));
}
