// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using Xena.XPath.Xdm;
using Xena.Xslt.Tests.Conformance;
using static Xena.Xslt.Tests.Conformance.QT3.JUnitAssert;

namespace Xena.Xslt.Tests.ConformanceTests;

/// <summary>Tests of <see cref="XSLT30UnicodeExclusions"/>.</summary>
[TestClass]
public sealed class XSLT30UnicodeExclusionsTest
{
    private static XSLT30TestCase Case(string name, string? modeText)
    {
        var mode = modeText == null ? null : new XSLT30Invocation.Entry(new XdmQName(modeText), modeText, "", [], []);
        return new XSLT30TestCase(name, [], null, new XSLT30Invocation([], [], null, mode, null, [], null, null, []), null);
    }

    [TestMethod]
    public void TestRegexClasses()
    {
        AssertEquals("unicode-version", XSLT30UnicodeExclusions.GetExclusionReason("regex-classes", Case("regex-classes-001", null)));
        AssertNull(XSLT30UnicodeExclusions.GetExclusionReason("regex-classes", Case("regex-classes-002", null)));
        // Only in its own test set
        AssertNull(XSLT30UnicodeExclusions.GetExclusionReason("other", Case("regex-classes-001", null)));
    }

    [TestMethod]
    public void TestUnicode90()
    {
        AssertEquals("suite-defect", XSLT30UnicodeExclusions.GetExclusionReason("unicode-90", Case("unicode90-003", null)));
        AssertEquals("suite-defect", XSLT30UnicodeExclusions.GetExclusionReason("unicode-90", Case("unicode90-Ll-033", "fn-matches1")));
        AssertEquals("unicode-version", XSLT30UnicodeExclusions.GetExclusionReason("unicode-90", Case("unicode90-Ll-005", "fn-matches1")));
        // The other Ll cases run
        AssertNull(XSLT30UnicodeExclusions.GetExclusionReason("unicode-90", Case("unicode90-Ll-001", "fn-matches1")));
        // charclass is never passed: category modes test Ll instead
        AssertEquals("suite-defect", XSLT30UnicodeExclusions.GetExclusionReason("unicode-90", Case("unicode90-Zs-001", "fn-matches1")));
        AssertNull(XSLT30UnicodeExclusions.GetExclusionReason("unicode-90", Case("unicode90-Zs-002", "fn-string-length1")));
        AssertNull(XSLT30UnicodeExclusions.GetExclusionReason("unicode-90", Case("unicode90-Zs-003", null)));
    }
}
