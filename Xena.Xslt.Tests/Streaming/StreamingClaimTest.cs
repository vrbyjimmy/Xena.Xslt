// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
namespace Xena.Xslt.Tests.Streaming;

/// <summary>
/// Test class for the streaming claim
/// (XsltCompileOptions.setStreamingClaim(boolean)), the binding
/// streamability option and the streamed-source flag of the request.
/// </summary>
[TestClass]
public sealed class StreamingClaimTest
{
    private static readonly string Sheet = "<xsl:stylesheet version='3.0' xmlns:xsl='http://www.w3.org/1999/XSL/Transform'>" +
        "<xsl:output method='text'/>" +
        "<xsl:template name='xsl:initial-template'>" +
        "<xsl:value-of select=\"system-property('xsl:supports-streaming')\"/>" +
        "<xsl:text use-when=\"system-property('xsl:supports-streaming') = 'yes'\">+</xsl:text>" +
        "</xsl:template>" +
        "</xsl:stylesheet>";

    private static string Run(XsltCompileOptions options)
    {
        return XsltCompiler.Compile(Sheet, options).Transform(new XsltTransformRequest()).PrincipalSerialized;
    }

    [TestMethod]
    public void TestDefaults()
    {
        var options = new XsltCompileOptions();
        Assert.IsFalse(options.IsStreamingClaim);
        Assert.IsFalse(options.IsEnforceStreamability);
        Assert.IsFalse(new XsltTransformRequest().IsSourceStreamed);
    }

    [TestMethod]
    public void TestSystemProperty()
    {
        // At run time and in static expressions
        Assert.AreEqual("no", Run(new XsltCompileOptions()));
        Assert.AreEqual("yes+", Run(new XsltCompileOptions().SetStreamingClaim(true)));
        // Binding streamability declarations alone claim nothing
        Assert.AreEqual("no", Run(new XsltCompileOptions().SetEnforceStreamability(true)));
    }

    [TestMethod]
    public void TestSourceStreamed()
    {
        var request = new XsltTransformRequest().SetSourceStreamed(true);
        Assert.IsTrue(request.IsSourceStreamed);
        // Recorded only: the transformation runs as before
        Assert.AreEqual("no", XsltCompiler.Compile(Sheet, new XsltCompileOptions()).Transform(request).PrincipalSerialized);
    }
}
