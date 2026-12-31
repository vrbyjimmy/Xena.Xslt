// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of ph-unittest-property of ph-commons, Copyright 2015-2026 Philip Helger.
namespace Xena.Xslt.Tests.Property;

/// <summary>Assumptions of a property: a sample that does not meet them is rejected, not failed.</summary>
public static class PropertyAssume
{
    /// <summary>Reject the current sample if the condition is false.</summary>
    public static void That(bool condition)
    {
        if (!condition)
            throw new SampleRejectedException("Assumption not met");
    }
}
