// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using Xena.XPath.Value;
using Xena.XPath.Xdm;

namespace Xena.Xslt.Tests;

/// <summary>Faults of the port found by the W3C suite, each in a small case of its own.</summary>
[TestClass]
public sealed class FixesTest
{
    private static string Run(string body)
    {
        var exe = XsltCompiler.Compile(
            "<xsl:stylesheet version='3.0' xmlns:xsl='http://www.w3.org/1999/XSL/Transform'><xsl:output method='text'/>"
            + "<xsl:template name='xsl:initial-template'>" + body + "</xsl:template></xsl:stylesheet>",
            new XsltCompileOptions());
        return exe.Transform(new XsltTransformRequest()
            .SetInitialTemplate(new XdmQName("http://www.w3.org/1999/XSL/Transform", "initial-template"))).PrincipalSerialized!;
    }

    /// <summary>xsl:number groups every group of digits (it took a group's end for its length and failed past the first).</summary>
    [TestMethod]
    public void NumberGroupsAllDigits()
    {
        Assert.AreEqual("1,234,567", Run("<xsl:number value='1234567' grouping-separator=',' grouping-size='3'/>"));
        Assert.AreEqual("12.34.56.78", Run("<xsl:number value='12345678' grouping-separator='.' grouping-size='2'/>"));
    }

    /// <summary>fn:transform has the processor of Xena.Xslt once a stylesheet compiled (it raised FOXT0004, no processor).</summary>
    [TestMethod]
    public void TransformHasItsProcessor()
    {
        var inner = "<xsl:stylesheet version='3.0' xmlns:xsl='http://www.w3.org/1999/XSL/Transform'>"
            + "<xsl:template name='main'><v>42</v></xsl:template></xsl:stylesheet>";
        Assert.AreEqual("42", Run(
            "<xsl:variable name='text'>" + System.Security.SecurityElement.Escape(inner) + "</xsl:variable>"
            + "<xsl:variable name='r' select=\"transform(map{'stylesheet-text': string($text), 'initial-template': QName('', 'main')})\"/>"
            + "<xsl:value-of select=\"$r?output\"/>"));
    }
}
