namespace EvalQueue.UnitTests.TestDoubles;

/// <summary>A <see cref="Random"/> that always returns the same value, for deterministic jitter and failure rolls.</summary>
public sealed class FixedRandom(double value) : Random
{
    public override double NextDouble() => value;
}
