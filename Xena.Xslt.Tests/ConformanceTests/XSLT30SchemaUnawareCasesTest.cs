// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using Xena.Xslt.Tests.Conformance.QT3;

using Xena.Xslt.Tests.Conformance;
using static Xena.Xslt.Tests.Conformance.QT3.JUnitAssert;

namespace Xena.Xslt.Tests.ConformanceTests;

/// <summary>
/// The canary for schema-awareness, a port of go-xslt's
/// <code>TestXSLT30SchemaUnawareCases</code>: the 31 catalog cases that declare
/// <code>feature schema_aware satisfied="false"</code>, i.e. that are written for
/// a processor which is not schema-aware and check its XTSE1660-family
/// rejections and untyped results. Without the claim they must all run and
/// none may fail; with the claim they must all be skipped. The list is what
/// <code>grep -rl 'feature value="schema_aware" satisfied="false"' tests/</code>
/// yields case by case; derive it again if the suite is updated.
/// </summary>
[TestClass]
public sealed class XSLT30SchemaUnawareCasesTest
{
    private static readonly HashSet<string> Cases = ["built-in-templates-0301", "error-1535b", "error-1650a", "error-1660a", "error-1660b", "error-1660c", "error-1660d", "error-1660e", "error-1665a", "error-3245a", "import-schema-191", "json-to-xml-typed-010", "strip-type-annotations-023", "strip-type-annotations-024", "strip-type-annotations-025", "try-015", "try-017", "try-025", "try-026", "type-0303", "type-available-0148", "validation-0101", "validation-0102a", "validation-0102b", "validation-0103a", "validation-0103b", "validation-0104", "validation-0105a", "validation-0105b", "validation-0106", "validation-0106a"];

    private static SortedDictionary<string, string> RunImpl(XSLT30Catalog catalog, bool schemaAware)
    {
        var runner = new XSLT30CaseRunner(catalog, IXSLT30Compiler.Engine, new XSLT30StylesheetCache(), DateTimeOffset.Now, false, false, schemaAware);
        var ret = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var @ref in catalog.TestSets)
        {
            var file = Path.Combine(catalog.RootDir, @ref.File);
            if (!File.Exists(file))
                continue;
            var set = XSLT30CatalogReader.ReadTestSet(file);
            var docs = new XSLT30DocumentCache();
            foreach (var @case in set.TestCases)
                if (Cases.Contains(@case.Name))
                {
                    var result = runner.Run(set, @case, docs);
                    ret[@case.Name] = result.Outcome.Status + " " + result.Outcome.Reason;
                }
        }
        return ret;
    }

    [TestMethod]
    [Timeout(10 * 60 * 1000, CooperativeCancellation = true)]
    public async Task TestSchemaUnawareCases()
    {
        var settings = await XSLT30Settings.FromEnvironmentAsync(XSLT30Suite.GetDirectoryAsync);
        var catalog = XSLT30CatalogReader.ReadCatalog(settings.CatalogFile);

        // Without the claim: they run, and none fails (a few are pinned to XSLT
        // 2.0 and skip on the spec version)
        var basic = RunImpl(catalog, false);
        List<string> missing = [];
        foreach (var @case in Cases)
            if (!basic.ContainsKey(@case))
                missing.Add(@case);
        AssertTrue("not found in the catalog (suite updated?): " + string.Join(", ", missing), missing.Count == 0);
        var pass = 0;
        foreach (var entry in basic)
        {
            AssertTrue(entry.Key + " fails without the schema-awareness claim: " + entry.Value, !entry.Value.StartsWith(nameof(QT3Status.Fail), StringComparison.Ordinal));
            if (entry.Value.StartsWith(nameof(QT3Status.Pass), StringComparison.Ordinal))
                pass++;
        }
        AssertTrue("none of the cases ran; the canary is vacuous", pass > 0);

        // With the claim: all are skipped
        var schemaAware = RunImpl(catalog, true);
        foreach (var entry in schemaAware)
            AssertTrue(entry.Key + " is not skipped with the schema-awareness claim: " + entry.Value, entry.Value.StartsWith(nameof(QT3Status.Skip), StringComparison.Ordinal));
    }
}
