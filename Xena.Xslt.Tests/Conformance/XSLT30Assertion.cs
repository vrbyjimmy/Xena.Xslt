// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
namespace Xena.Xslt.Tests.Conformance;

/// <summary>
/// One assertion element below <code>&lt;result&gt;</code> (e.g.
/// <code>assert</code>, <code>assert-xml</code>, <code>error</code>,
/// <code>all-of</code>).
/// </summary>
public sealed record XSLT30Assertion(string Kind, OrderedDictionary<string, string> Attributes, string Value, OrderedDictionary<string, string> Namespaces, List<XSLT30Assertion> Children)
{
    /// <summary>Get the value of an attribute of the assertion.</summary>
    public string GetAttribute(string name)
    {
        string? ret = Attributes.Get(name);
        return ret == null ? "" : ret;
    }
}
