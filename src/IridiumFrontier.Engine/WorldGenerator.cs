using System.Collections.Immutable;
using IridiumFrontier.Core;

namespace IridiumFrontier.Engine;

/// <summary>
/// Seeded map generation. Fairness policy: every seat receives one Steppe starter parcel with
/// identical survey grades; parcels sit at mirrored positions around the map and the seeded
/// generator decides which seat gets which position.
/// </summary>
public static class WorldGenerator
{
    private const int RegionCount = 16;
    private const int MaxAttempts = 50;

    /// <summary>Terrain weights: Steppe, Delta, Ridge, Salt Flats, Geothermal.</summary>
    private static readonly int[] TerrainWeights = [28, 18, 18, 18, 18];

    private static readonly (int X, int Y)[] StarterPositions =
        [(1, 1), (8, 6), (8, 1), (1, 6), (4, 0), (5, 7), (0, 3), (9, 4)];

    public static ImmutableArray<TileState> Generate(Ruleset rules, ulong seed, int playerCount)
    {
        var rng = new Pcg32(seed, RngStreams.World);
        var hubX = (rules.MapWidth / 2) - 1 + rng.NextInt(2);
        var hubY = (rules.MapHeight / 2) - 1 + rng.NextInt(2);

        var positions = StarterPositions.Take(playerCount).ToArray();
        for (var i = positions.Length - 1; i > 0; i--)
        {
            var j = rng.NextInt(i + 1);
            (positions[i], positions[j]) = (positions[j], positions[i]);
        }

        for (var attempt = 0; attempt < MaxAttempts; attempt++)
        {
            var terrain = Regions(rules, rng);
            var tiles = Assemble(rules, terrain, rng, hubX, hubY, positions);
            if (IsValid(rules, tiles))
            {
                return tiles;
            }
        }

        // Deterministic fallback: a repeating stripe pattern that always satisfies validation.
        var pattern = new Terrain[rules.MapWidth * rules.MapHeight];
        for (var id = 0; id < pattern.Length; id++)
        {
            pattern[id] = (Terrain)(((id % rules.MapWidth) + (2 * (id / rules.MapWidth))) % 5);
        }

        return Assemble(rules, pattern, rng, hubX, hubY, positions);
    }

    /// <summary>Enough unowned viable sites for each facility, and spare neutral parcels.</summary>
    public static bool IsValid(Ruleset rules, ImmutableArray<TileState> tiles)
    {
        var open = tiles.Where(t => t.IsBuildable && t.Owner is null).ToList();
        var players = tiles.Count(t => t.Owner is not null);
        return open.Count >= players * 4
            && rules.Facilities.All(f =>
                open.Count(t => rules.TerrainYields[(int)t.Terrain][(int)f.Type] >= rules.ViableYieldPermille)
                >= rules.MinViableSitesPerResource);
    }

    private static Terrain[] Regions(Ruleset rules, Pcg32 rng)
    {
        var centres = new (int X, int Y, Terrain Terrain)[RegionCount];
        for (var i = 0; i < centres.Length; i++)
        {
            centres[i] = (rng.NextInt(rules.MapWidth), rng.NextInt(rules.MapHeight), WeightedTerrain(rng));
        }

        var terrain = new Terrain[rules.MapWidth * rules.MapHeight];
        for (var id = 0; id < terrain.Length; id++)
        {
            int x = id % rules.MapWidth, y = id / rules.MapWidth;
            var nearest = centres
                .Select((c, index) => (c.Terrain, Distance: Square(c.X - x) + Square(c.Y - y), index))
                .OrderBy(c => c.Distance)
                .ThenBy(c => c.index)
                .First();
            terrain[id] = rng.NextInt(100) < 12 ? WeightedTerrain(rng) : nearest.Terrain;
        }

        return terrain;
    }

    private static int Square(int value) => value * value;

    private static Terrain WeightedTerrain(Pcg32 rng)
    {
        var roll = rng.NextInt(TerrainWeights.Sum());
        for (var i = 0; i < TerrainWeights.Length; i++)
        {
            roll -= TerrainWeights[i];
            if (roll < 0)
            {
                return (Terrain)i;
            }
        }

        throw new InvalidOperationException("Terrain weights are inconsistent.");
    }

    private static ImmutableArray<TileState> Assemble(
        Ruleset rules, Terrain[] terrain, Pcg32 rng, int hubX, int hubY, (int X, int Y)[] positions)
    {
        var tiles = ImmutableArray.CreateBuilder<TileState>(terrain.Length);
        for (var id = 0; id < terrain.Length; id++)
        {
            int x = id % rules.MapWidth, y = id / rules.MapWidth;
            var seat = Array.IndexOf(positions, (x, y));

            if (x == hubX && y == hubY)
            {
                tiles.Add(new TileState(id, x, y, Terrain.Hub, 0, 0, 0, null, null, 0));
            }
            else if (seat >= 0)
            {
                tiles.Add(new TileState(id, x, y, Terrain.Steppe, 50, 50, 50, new PlayerId(seat), null, 0));
            }
            else
            {
                var type = terrain[id];
                tiles.Add(new TileState(
                    id, x, y, type,
                    Grade(rng, type == Terrain.Delta ? 75 : type == Terrain.Steppe ? 60 : 30),
                    Grade(rng, type is Terrain.GeothermalField ? 75 : type == Terrain.SaltFlats ? 65 : 35),
                    Grade(rng, type == Terrain.Ridge ? 75 : type == Terrain.SaltFlats ? 60 : 30),
                    null, null, 0));
            }
        }

        return tiles.ToImmutable();
    }

    private static int Grade(Pcg32 rng, int centre) => centre - 15 + rng.NextInt(31);
}
