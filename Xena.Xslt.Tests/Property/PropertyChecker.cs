// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of ph-unittest-property of ph-commons, Copyright 2015-2026 Philip Helger.
using System.Globalization;

namespace Xena.Xslt.Tests.Property;

/// <summary>
/// Checks a property against many generated samples; a failing sample is shrunk to a simple one by
/// shrinking its choice sequence. The number of tries and the seed can be set per checker or for the
/// whole run by the environment variables PH_PROPERTY_TRIES, PH_PROPERTY_TRIES_FACTOR and PH_PROPERTY_SEED
/// (the Java system properties ph.property.tries, ph.property.tries.factor and ph.property.seed).
/// </summary>
public sealed class PropertyChecker
{
    /// <summary>The environment variable of the number of tries of every checker.</summary>
    public const string EnvironmentTries = "PH_PROPERTY_TRIES";

    /// <summary>The environment variable of a factor of the tries of every checker.</summary>
    public const string EnvironmentTriesFactor = "PH_PROPERTY_TRIES_FACTOR";

    /// <summary>The environment variable of the seed of every checker.</summary>
    public const string EnvironmentSeed = "PH_PROPERTY_SEED";

    /// <summary>The default number of tries.</summary>
    public const int DefaultTries = 200;

    /// <summary>The default maximum number of shrink attempts.</summary>
    public const int DefaultMaxShrinkAttempts = 10_000;

    /// <summary>The number of rejected samples allowed per try.</summary>
    public const int DefaultMaxRejectsPerTry = 5;

    private long? seed;
    private int maxShrinkAttempts = DefaultMaxShrinkAttempts;
    private int maxChoices = ChoiceSequence.DefaultMaxChoices;

    /// <summary>Create a checker with the default (or the environment's) number of tries.</summary>
    public PropertyChecker()
    {
        var tries = GetLongEnvironment(EnvironmentTries, 1, int.MaxValue);
        this.Tries = tries.HasValue ? (int)tries.Value : DefaultTries;
    }

    /// <summary>The number of successful samples to check.</summary>
    public int Tries { get; private set; }

    /// <summary>Set the number of successful samples to check.</summary>
    public PropertyChecker SetTries(int tries)
    {
        if (tries <= 0)
            throw new ArgumentException("Tries must be > 0: " + tries);
        this.Tries = tries;
        return this;
    }

    /// <summary>Set a fixed seed (the environment's seed still wins).</summary>
    public PropertyChecker SetSeed(long newSeed)
    {
        this.seed = newSeed;
        return this;
    }

    /// <summary>Set the maximum number of shrink attempts.</summary>
    public PropertyChecker SetMaxShrinkAttempts(int newMaxShrinkAttempts)
    {
        if (newMaxShrinkAttempts < 0)
            throw new ArgumentException("MaxShrinkAttempts must be >= 0: " + newMaxShrinkAttempts);
        this.maxShrinkAttempts = newMaxShrinkAttempts;
        return this;
    }

    /// <summary>Set the maximum number of choices of one sample.</summary>
    public PropertyChecker SetMaxChoices(int newMaxChoices)
    {
        if (newMaxChoices <= 0)
            throw new ArgumentException("MaxChoices must be > 0: " + newMaxChoices);
        this.maxChoices = newMaxChoices;
        return this;
    }

    /// <summary>Check the property for generated samples; throws PropertyFailedException with the shrunk sample.</summary>
    public void ForAll<TA>(Generator<TA> generator, Action<TA> property)
    {
        var effectiveSeed = this.GetEffectiveSeed();
        var random = new Random(unchecked((int)(effectiveSeed ^ (effectiveSeed >> 32))));
        var tries = this.GetEffectiveTries();
        var maxRejects = (long)tries * DefaultMaxRejectsPerTry;
        var rejects = 0;
        var @try = 0;
        while (@try < tries)
        {
            var outcome = Check(generator, property, ChoiceSequence.CreateRandom(random, this.maxChoices));
            if (outcome == null)
            {
                if (++rejects > maxRejects)
                    throw new AssertFailedException("Too many rejected samples: " + rejects + " rejected, " + @try + " checked (seed " + effectiveSeed + ")");
                continue;
            }

            @try++;
            if (outcome.Failure != null)
                throw this.CreateFailure(generator, property, effectiveSeed, @try, outcome);
        }
    }

    /// <summary>Check a property of two generated arguments.</summary>
    public void ForAll<TA, TB>(Generator<TA> generatorA, Generator<TB> generatorB, Action<TA, TB> property)
    {
        Generator<object?[]> tuple = choices => [generatorA(choices), generatorB(choices)];
        this.ForAll(tuple, args => property((TA)args[0]!, (TB)args[1]!));
    }

    /// <summary>Check a property of three generated arguments.</summary>
    public void ForAll<TA, TB, TC>(Generator<TA> generatorA, Generator<TB> generatorB, Generator<TC> generatorC, Action<TA, TB, TC> property)
    {
        Generator<object?[]> tuple = choices => [generatorA(choices), generatorB(choices), generatorC(choices)];
        this.ForAll(tuple, args => property((TA)args[0]!, (TB)args[1]!, (TC)args[2]!));
    }

    /// <summary>Check a property of four generated arguments.</summary>
    public void ForAll<TA, TB, TC, TD>(Generator<TA> generatorA, Generator<TB> generatorB, Generator<TC> generatorC, Generator<TD> generatorD, Action<TA, TB, TC, TD> property)
    {
        Generator<object?[]> tuple = choices => [generatorA(choices), generatorB(choices), generatorC(choices), generatorD(choices)];
        this.ForAll(tuple, args => property((TA)args[0]!, (TB)args[1]!, (TC)args[2]!, (TD)args[3]!));
    }

    private static long? GetLongEnvironment(string name, long min, long max)
    {
        var value = Environment.GetEnvironmentVariable(name);
        if (value == null)
            return null;
        if (!long.TryParse(value.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var result))
            throw new ArgumentException("The environment variable '" + name + "' must be a number, but is '" + value + "'");
        if (result < min || result > max)
            throw new ArgumentException("The environment variable '" + name + "' must be between " + min + " and " + max + ", but is " + result);
        return result;
    }

    private int GetEffectiveTries()
    {
        var factor = GetLongEnvironment(EnvironmentTriesFactor, 1, int.MaxValue);
        if (factor == null)
            return this.Tries;
        return (int)Math.Min(this.Tries * factor.Value, int.MaxValue);
    }

    private long GetEffectiveSeed()
    {
        return GetLongEnvironment(EnvironmentSeed, long.MinValue, long.MaxValue) ?? this.seed ?? Random.Shared.NextInt64(long.MinValue, long.MaxValue);
    }

    private static Outcome? Check<T>(Generator<T> generator, Action<T> property, ChoiceSequence choices)
    {
        T sample;
        try
        {
            sample = generator(choices);
        }
        catch (SampleRejectedException)
        {
            return null;
        }

        var usedChoices = choices.GetAllChoices();
        try
        {
            property(sample);
            return new Outcome(usedChoices, null);
        }
        catch (SampleRejectedException)
        {
            return null;
        }
        catch (Exception ex)
        {
            return new Outcome(usedChoices, ex);
        }
    }

    private PropertyFailedException CreateFailure<T>(Generator<T> generator, Action<T> property, long effectiveSeed, int @try, Outcome failedOutcome)
    {
        var failureType = failedOutcome.Failure!.GetType();
        var shrinker = new ChoiceShrinker(
            candidate =>
            {
                var outcome = Check(generator, property, ChoiceSequence.CreateReplay(candidate));
                return outcome?.Failure != null && outcome.Failure.GetType() == failureType ? outcome.Choices : null;
            },
            this.maxShrinkAttempts);
        var shrunkChoices = shrinker.Shrink(failedOutcome.Choices);
        object? originalSample = generator(ChoiceSequence.CreateReplay(failedOutcome.Choices));
        object? shrunkSample = generator(ChoiceSequence.CreateReplay(shrunkChoices));
        var shrunkOutcome = Check(generator, property, ChoiceSequence.CreateReplay(shrunkChoices));
        var cause = shrunkOutcome?.Failure ?? failedOutcome.Failure;
        return new PropertyFailedException(effectiveSeed, @try, shrinker.Steps, originalSample, shrunkSample, cause);
    }

    private sealed record Outcome(long[] Choices, Exception? Failure);
}
