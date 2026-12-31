// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
namespace Xena.Xslt.Tests.Conformance;

/// <summary>One test-set file.</summary>
public sealed record XSLT30TestSet(string Name, string? File, string Dir, List<XSLT30Dependency> Dependencies, Dictionary<string, XSLT30Environment> Environments, List<XSLT30TestCase> TestCases)
{}
