namespace IridiumFrontier.Core;

/// <summary>Serializable state of one PCG-XSH-RR 64/32 stream.</summary>
public readonly record struct PcgState(ulong State, ulong Increment)
{
    private const ulong Multiplier = 6364136223846793005UL;

    public static PcgState Seed(ulong seed, ulong stream)
    {
        unchecked
        {
            var increment = (stream << 1) | 1UL;
            var (_, first) = new PcgState(0, increment).Next();
            var (_, ready) = new PcgState(first.State + seed, increment).Next();
            return ready;
        }
    }

    public (uint Value, PcgState Next) Next()
    {
        unchecked
        {
            var xorShifted = (uint)(((State >> 18) ^ State) >> 27);
            var rotation = (int)(State >> 59);
            var value = (xorShifted >> rotation) | (xorShifted << ((-rotation) & 31));
            return (value, this with { State = State * Multiplier + Increment });
        }
    }
}

/// <summary>Stream numbers. Each consumer of randomness owns its own stream.</summary>
public static class RngStreams
{
    public const ulong World = 1;
    public const ulong Events = 2;
    public const ulong Initiative = 3;
    public const ulong PlayerBase = 100;
}

/// <summary>Mutable cursor over a PCG stream, for use inside a single computation.</summary>
public sealed class Pcg32(PcgState state)
{
    public PcgState State { get; private set; } = state;

    public Pcg32(ulong seed, ulong stream) : this(PcgState.Seed(seed, stream)) { }

    public uint NextUInt()
    {
        var (value, next) = State.Next();
        State = next;
        return value;
    }

    /// <summary>Uniform value in [0, bound), without modulo bias.</summary>
    public int NextInt(int bound)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(bound);
        unchecked
        {
            var range = (uint)bound;
            var threshold = (0u - range) % range;
            while (true)
            {
                var value = NextUInt();
                if (value >= threshold)
                {
                    return (int)(value % range);
                }
            }
        }
    }

    public ulong NextULong() => ((ulong)NextUInt() << 32) | NextUInt();
}
