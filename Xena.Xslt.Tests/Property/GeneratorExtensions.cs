// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of ph-unittest-property of ph-commons, Copyright 2015-2026 Philip Helger.
namespace Xena.Xslt.Tests.Property;

/// <summary>The default methods of IGenerator of ph-unittest-property.</summary>
public static class GeneratorExtensions
{
    /// <summary>The number of values Filter tries before the sample is rejected.</summary>
    public const int MaxFilterAttempts = 100;

    /// <summary>Generate a value.</summary>
    public static T Generate<T>(this Generator<T> generator, ChoiceSequence choices) => generator(choices);

    /// <summary>
    /// Create a generator that converts each value. Shrinking still works, because the mapping is
    /// applied to the shrunk value.
    /// </summary>
    public static Generator<TU> Map<T, TU>(this Generator<T> generator, Func<T, TU> mapper)
    {
        return choices => mapper(generator(choices));
    }

    /// <summary>
    /// Create a generator that only returns values matching the filter. Prefer generators that create
    /// matching values directly, as each rejected value costs time.
    /// </summary>
    public static Generator<T> Filter<T>(this Generator<T> generator, Func<T, bool> filter)
    {
        return choices =>
        {
            for (var i = 0; i < MaxFilterAttempts; ++i)
            {
                var value = generator(choices);
                if (filter(value))
                    return value;
            }

            throw new SampleRejectedException("The filter rejected " + MaxFilterAttempts + " values in a row");
        };
    }

    /// <summary>
    /// Create a generator that uses each value to select the next generator, e.g. to first generate a
    /// length and then an array of that length.
    /// </summary>
    public static Generator<TU> FlatMap<T, TU>(this Generator<T> generator, Func<T, Generator<TU>> mapper)
    {
        return choices => mapper(generator(choices))(choices);
    }
}
