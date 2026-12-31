// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using Xena.Xslt.Tests.Conformance;
using static Xena.Xslt.Tests.Conformance.QT3.JUnitAssert;

namespace Xena.Xslt.Tests.ConformanceTests;

/// <summary>Test class for class XSLT30Dependencies.</summary>
[TestClass]
public sealed class XSLT30DependenciesTest
{
    private static XSLT30Dependency D(string type, string value)
    {
        return new XSLT30Dependency(type, value, "");
    }

    private static XSLT30Dependency Not(string type, string value)
    {
        return new XSLT30Dependency(type, value, "false");
    }

    private static string? Skip(params XSLT30Dependency[] caseDeps)
    {
        return XSLT30Dependencies.GetSkipReason([], [.. caseDeps]);
    }

    [TestMethod]
    public void TestSpec()
    {
        AssertNull(Skip());
        AssertNull(Skip(D("spec", "XSLT10+")));
        AssertNull(Skip(D("spec", "XSLT20+")));
        AssertNull(Skip(D("spec", "XSLT30+")));
        AssertNull(Skip(D("spec", "XP31+")));
        AssertEquals("spec:XSLT20", Skip(D("spec", "XSLT20")));
        AssertEquals("spec:XSLT10", Skip(D("spec", "XSLT10")));
        AssertEquals("spec:XSLT10 XSLT20", Skip(D("spec", "XSLT10 XSLT20")));
        // satisfied="false" never restricts the spec
        AssertNull(Skip(Not("spec", "XSLT20")));
    }

    [TestMethod]
    public void TestFeatures()
    {
        AssertEquals("feat:streaming", Skip(D("feature", "streaming")));
        AssertEquals("feat:schema_aware", Skip(D("feature", "schema_aware")));
        AssertEquals("feat:backwards_compatibility", Skip(D("feature", "backwards_compatibility")));
        AssertEquals("feat:streaming-fallback", Skip(D("feature", "streaming-fallback")));
        // A processor without streaming / schema-awareness is what we are
        AssertNull(Skip(Not("feature", "streaming")));
        AssertNull(Skip(Not("feature", "schema_aware")));
        // Claimed features: the variants for a processor without them do not apply
        AssertEquals("feat-not:dynamic_evaluation", Skip(Not("feature", "dynamic_evaluation")));
        AssertEquals("feat-not:disabling_output_escaping", Skip(Not("feature", "disabling_output_escaping")));
        AssertEquals("feat-not:XPath_3.1", Skip(Not("feature", "XPath_3.1")));
        AssertEquals("feat-not:XSD_1.1", Skip(Not("feature", "XSD_1.1")));
        // Neither claimed nor unsupported: always runs
        AssertNull(Skip(D("feature", "higher_order_functions")));
        AssertNull(Skip(D("feature", "serialization")));
        AssertNull(Skip(D("feature", "namespace_axis")));
        AssertNull(Skip(Not("feature", "namespace_axis")));
        AssertNull(Skip(D("feature", "dynamic_evaluation")));
    }

    private static string? SkipStreaming(params XSLT30Dependency[] caseDeps)
    {
        return XSLT30Dependencies.GetSkipReason([], [.. caseDeps], false, true);
    }

    [TestMethod]
    public void TestStreamingClaim()
    {
        // Claimed in both directions
        AssertNull(SkipStreaming(D("feature", "streaming")));
        AssertEquals("feat-not:streaming", SkipStreaming(Not("feature", "streaming")));
        // streaming-fallback stays unsupported
        AssertEquals("feat:streaming-fallback", SkipStreaming(D("feature", "streaming-fallback")));
        // The other claims are untouched
        AssertEquals("feat:schema_aware", SkipStreaming(D("feature", "schema_aware")));
        AssertNull(SkipStreaming(Not("feature", "schema_aware")));
        // Both claims at once
        AssertNull(XSLT30Dependencies.GetSkipReason([], [D("feature", "streaming"), D("feature", "schema_aware")], true, true));
    }

    private static string? SkipBackwards(params XSLT30Dependency[] caseDeps)
    {
        return XSLT30Dependencies.GetSkipReason([], [.. caseDeps], false, false, true);
    }

    [TestMethod]
    public void TestBackwardsCompatibleClaim()
    {
        // Unclaimed: only the variants for a processor without it run
        AssertNull(Skip(Not("feature", "backwards_compatibility")));
        // Claimed in both directions
        AssertNull(SkipBackwards(D("feature", "backwards_compatibility")));
        AssertEquals("feat-not:backwards_compatibility", SkipBackwards(Not("feature", "backwards_compatibility")));
        // Also as a test-set dependency
        AssertEquals("feat-not:backwards_compatibility", XSLT30Dependencies.GetSkipReason([Not("feature", "backwards_compatibility")], [], false, false, true));
        // The other claims are untouched
        AssertEquals("feat:streaming", SkipBackwards(D("feature", "streaming")));
        AssertEquals("feat:schema_aware", SkipBackwards(D("feature", "schema_aware")));
    }

    [TestMethod]
    public void TestOtherDependencies()
    {
        AssertEquals("xsd1.0", Skip(D("xsd-version", "1.0")));
        AssertNull(Skip(D("xsd-version", "1.1")));
        AssertNull(Skip(D("unicode-version", "9.0")));
        AssertEquals("year-component-values-unsupported-variant", Skip(Not("year_component_values", "support negative year")));
        AssertNull(Skip(D("year_component_values", "support year above 9999")));
        AssertNull(Skip(D("languages_for_numbering", "de")));
        AssertNull(Skip(D("languages_for_numbering", "fr-CA")));
        AssertEquals("lang:ja", Skip(D("languages_for_numbering", "ja")));
        AssertNull(Skip(D("default_html_version", "5")));
        AssertEquals("default_html_version:4", Skip(D("default_html_version", "4")));
        AssertNull(Skip(D("enable_assertions", "")));
        AssertEquals("feat:assertions-disabled", Skip(Not("enable_assertions", "")));
        AssertEquals("feat:ignore_doc_failure", Skip(new XSLT30Dependency("ignore_doc_failure", "", "true")));
        AssertNull(Skip(Not("ignore_doc_failure", "")));
        AssertNull(Skip(D("package_version_resolution", "highest_version")));
        AssertNull(Skip(D("package_version_resolution", "unspecified")));
        AssertEquals("package_version_resolution:lowest_version", Skip(D("package_version_resolution", "lowest_version")));
        // Not checked at all
        AssertNull(Skip(D("combinations_for_numbering", "CIRCLED DIGIT ONE")));
    }

    [TestMethod]
    public void TestOrder()
    {
        // The test set's dependencies come first
        List<XSLT30Dependency> set = [D("feature", "schema_aware")];
        List<XSLT30Dependency> @case = [D("spec", "XSLT20")];
        AssertEquals("feat:schema_aware", XSLT30Dependencies.GetSkipReason(set, @case));
        // Within one element, spec before feature regardless of document order
        AssertEquals("spec:XSLT20", Skip(D("feature", "streaming"), D("spec", "XSLT20")));
    }
}
