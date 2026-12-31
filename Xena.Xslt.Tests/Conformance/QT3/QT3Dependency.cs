// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
namespace Xena.Xslt.Tests.Conformance.QT3;

/// <summary>A FOTS <c>&lt;dependency type="..." value="..." satisfied="..."/&gt;</c>.</summary>
public sealed record QT3Dependency(string Type, string Value, string Satisfied)
{
    /// <summary>Check whether the dependency is declared as satisfied.</summary>
    public bool IsSatisfied => !"false".Equals(Satisfied);
}
