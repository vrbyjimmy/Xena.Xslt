// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
namespace Xena.Xslt.Tests.Conformance.QT3;

/// <summary>
/// One assertion element below <c>&lt;result&gt;</c> (e.g.
/// <c>assert-eq</c>, <c>error</c>, <c>all-of</c>).
/// </summary>
public sealed record QT3Assertion(string Kind, OrderedDictionary<string, string> Attributes, string Value, List<QT3Assertion> Children)
{
    /// <summary>Get the value of an attribute of the assertion.</summary>
    public string GetAttribute(string name)
    {
        var ret = Attributes.GetValueOrDefault(name);
        return ret == null ? "" : ret;
    }
}
