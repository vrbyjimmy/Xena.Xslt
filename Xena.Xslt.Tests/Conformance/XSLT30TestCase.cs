// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
namespace Xena.Xslt.Tests.Conformance;

/// <summary>One <code>&lt;test-case&gt;</code>.</summary>
public sealed record XSLT30TestCase(string Name, List<XSLT30Dependency> Dependencies, XSLT30Environment? Environment, XSLT30Invocation Test, XSLT30Assertion? Result)
{}
