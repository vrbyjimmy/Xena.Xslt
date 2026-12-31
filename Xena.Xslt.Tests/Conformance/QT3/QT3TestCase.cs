// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
namespace Xena.Xslt.Tests.Conformance.QT3;

/// <summary>A FOTS <c>&lt;test-case&gt;</c>.</summary>
public sealed record QT3TestCase(string Name, List<QT3Dependency> Dependencies, QT3Environment? Environment, string TestExpr, string TestFile, QT3Assertion? Result)
{}
