// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
namespace Xena.Xslt.Tests.Conformance;

/// <summary>
/// One child of a <code>&lt;dependencies&gt;</code> element, e.g.
/// <code>&lt;spec value="XSLT30+"/&gt;</code> or
/// <code>&lt;feature value="streaming" satisfied="false"/&gt;</code>.
/// </summary>
public sealed record XSLT30Dependency(string Type, string Value, string Satisfied)
{
    /// <summary>Check whether the dependency is declared as not satisfied.</summary>
    public bool IsNotSatisfied => "false".Equals(Satisfied);
}
