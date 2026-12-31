// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of ph-unittest-property of ph-commons, Copyright 2015-2026 Philip Helger.
namespace Xena.Xslt.Tests.Property;

/// <summary>
/// A generator creates values from a ChoiceSequence (IGenerator of ph-unittest-property). Implementations must be
/// deterministic: the same choices must always create the same value. To shrink well, smaller choices must create
/// simpler values. Use the factory methods in Generators as building blocks; Map, Filter and FlatMap are in GeneratorExtensions.
/// </summary>
/// <typeparam name="T">The type of the generated values.</typeparam>
/// <param name="choices">The choices to draw from.</param>
/// <returns>The generated value.</returns>
public delegate T Generator<out T>(ChoiceSequence choices);
