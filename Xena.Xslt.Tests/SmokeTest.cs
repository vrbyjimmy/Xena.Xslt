// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using Xena.XPath.Value;
using Xena.XPath.Xdm;

namespace Xena.Xslt.Tests;

[TestClass]
public sealed class SmokeTest
{
    [TestMethod]
    public void TransformsADocument()
    {
        var exe = XsltCompiler.Compile("""
            <xsl:stylesheet version="3.0" xmlns:xsl="http://www.w3.org/1999/XSL/Transform">
              <xsl:output method="xml" omit-xml-declaration="yes"/>
              <xsl:template match="/">
                <out><xsl:for-each select="//item"><xsl:sort select="." order="descending"/><i n="{position()}"><xsl:value-of select="upper-case(.)"/></i></xsl:for-each></out>
              </xsl:template>
            </xsl:stylesheet>
            """, new XsltCompileOptions());
        var doc = XdmParser.Parse("<r><item>a</item><item>c</item><item>b</item></r>");
        var result = exe.Transform(new XsltTransformRequest().SetInitialMatchSelection(XdmSequence.Of(doc)));
        Assert.AreEqual("<out><i n=\"1\">C</i><i n=\"2\">B</i><i n=\"3\">A</i></out>", result.PrincipalSerialized);
    }
}
