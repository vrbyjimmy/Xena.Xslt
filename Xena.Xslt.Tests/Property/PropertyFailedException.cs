// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of ph-unittest-property of ph-commons, Copyright 2015-2026 Philip Helger.
namespace Xena.Xslt.Tests.Property;

/// <summary>A property failed (PropertyFailedError of ph-unittest-property): the seed, the shrunk and the original sample, the cause.</summary>
public sealed class PropertyFailedException : Exception
{
    /// <summary>Create the failure.</summary>
    public PropertyFailedException(long seed, int @try, int shrinkSteps, object? originalSample, object? shrunkSample, Exception cause)
        : base("Property failed on try " + @try + " (seed " + seed + ")\n" +
               "  Shrunk sample (" + shrinkSteps + " steps): " + SampleFormatter.Format(shrunkSample) + "\n" +
               "  Original sample: " + SampleFormatter.Format(originalSample) + "\n" +
               "  Failure: " + cause + "\n" +
               "  Reproduce with the environment variable " + PropertyChecker.EnvironmentSeed + "=" + seed + " or SetSeed(" + seed + ")", cause)
    {
        this.Seed = seed;
        this.Try = @try;
        this.ShrinkSteps = shrinkSteps;
        this.OriginalSample = originalSample;
        this.ShrunkSample = shrunkSample;
    }

    /// <summary>The seed of the run.</summary>
    public long Seed { get; }

    /// <summary>The number of the failed try, from 1.</summary>
    public int Try { get; }

    /// <summary>The number of successful shrink steps.</summary>
    public int ShrinkSteps { get; }

    /// <summary>The sample that failed first.</summary>
    public object? OriginalSample { get; }

    /// <summary>The simplest failing sample found.</summary>
    public object? ShrunkSample { get; }
}
