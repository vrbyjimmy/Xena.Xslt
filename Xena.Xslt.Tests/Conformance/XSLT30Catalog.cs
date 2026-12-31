// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
namespace Xena.Xslt.Tests.Conformance;

/// <summary>The xslt30-test <code>catalog.xml</code>.</summary>
public sealed record XSLT30Catalog(string RootDir, Dictionary<string, XSLT30Environment> Environments, List<XSLT30Catalog.TestSetRef> TestSets)
{
    /// <summary>A <code>&lt;test-set name="..." file="..."/&gt;</code>.</summary>
    public sealed record TestSetRef(string Name, string File)
    {}
}
