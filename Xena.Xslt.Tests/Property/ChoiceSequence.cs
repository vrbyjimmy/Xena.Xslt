// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of ph-unittest-property of ph-commons, Copyright 2015-2026 Philip Helger.
namespace Xena.Xslt.Tests.Property;

/// <summary>
/// The source of all randomness of a generator: a sequence of non-negative numbers, each drawn with an
/// inclusive maximum. While generating, the numbers come from a random source and are recorded; while
/// shrinking, a recorded (and simplified) sequence is replayed. Smaller numbers must mean simpler values.
/// </summary>
public sealed class ChoiceSequence
{
    /// <summary>The default maximum number of choices of one sample.</summary>
    public const int DefaultMaxChoices = 64 * 1024;

    private readonly Random? random;
    private readonly long[]? replay;
    private readonly int maxChoices;
    private long[] recorded = new long[32];
    private int count;

    private ChoiceSequence(Random? random, long[]? replay, int maxChoices)
    {
        this.random = random;
        this.replay = replay;
        this.maxChoices = maxChoices;
    }

    /// <summary>The number of choices drawn so far.</summary>
    public int Count => this.count;

    /// <summary>True while generating new values, false while replaying.</summary>
    public bool IsGenerating => this.replay == null;

    /// <summary>Create a sequence that draws random numbers.</summary>
    public static ChoiceSequence CreateRandom(Random random, int maxChoices)
    {
        if (maxChoices <= 0)
            throw new ArgumentException("MaxChoices must be > 0: " + maxChoices);
        return new ChoiceSequence(random, null, maxChoices);
    }

    /// <summary>Create a sequence that replays recorded choices; beyond their end every draw is 0.</summary>
    public static ChoiceSequence CreateReplay(long[] choices)
    {
        return new ChoiceSequence(null, choices, choices.Length);
    }

    /// <summary>Draw a number from 0 to the inclusive maximum.</summary>
    public long Draw(long maxInclusive)
    {
        CheckDraw(maxInclusive);
        long value;
        if (this.replay != null)
            value = Math.Min(this.replay[this.count], maxInclusive);
        else if (maxInclusive == long.MaxValue)
            value = this.random!.NextInt64() & long.MaxValue;
        else
            value = this.random!.NextInt64(maxInclusive + 1);
        this.Record(value);
        return value;
    }

    /// <summary>
    /// Draw a number from 0 to the inclusive maximum: while generating, the hint (clamped to the range)
    /// is taken as the value; while replaying, the recorded value.
    /// </summary>
    public long Draw(long maxInclusive, long hint)
    {
        CheckDraw(maxInclusive);
        long value;
        if (this.replay != null)
            value = Math.Min(this.replay[this.count], maxInclusive);
        else
            value = Math.Max(0, Math.Min(hint, maxInclusive));
        this.Record(value);
        return value;
    }

    /// <summary>A random number that is not recorded, only to choose hints while generating.</summary>
    public long NextUnrecordedRandom(long maxInclusive)
    {
        if (this.random == null)
            throw new InvalidOperationException("No random numbers available while replaying");
        return this.random.NextInt64(maxInclusive + 1);
    }

    /// <summary>A copy of the choices drawn so far.</summary>
    public long[] GetAllChoices()
    {
        return this.recorded[..this.count];
    }

    private void CheckDraw(long maxInclusive)
    {
        if (maxInclusive < 0)
            throw new ArgumentException("MaxInclusive must be >= 0: " + maxInclusive);
        if (this.count >= this.maxChoices)
            throw new SampleRejectedException("The generator needs more than " + this.maxChoices + " choices");
    }

    private void Record(long value)
    {
        if (this.count == this.recorded.Length)
            Array.Resize(ref this.recorded, this.count * 2);
        this.recorded[this.count++] = value;
    }
}
