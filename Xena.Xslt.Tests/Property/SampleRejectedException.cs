// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of ph-unittest-property of ph-commons, Copyright 2015-2026 Philip Helger.
namespace Xena.Xslt.Tests.Property;

/// <summary>
/// Thrown by a generator or a property to reject the current sample (see PropertyAssume.That): the sample
/// is neither a success nor a failure, and another one is drawn.
/// </summary>
public sealed class SampleRejectedException : Exception
{
    /// <summary>Create with a message.</summary>
    public SampleRejectedException(string message)
        : base(message)
    {
    }
}
