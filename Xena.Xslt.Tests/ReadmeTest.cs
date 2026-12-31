// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using Xena.XPath.Value;
using Xena.XPath.Xdm;

namespace Xena.Xslt.Tests;

/// <summary>
/// The examples of README.md, as they are written there (the printed values asserted): <see cref="TheExamplesAreThoseOfTheReadme"/>
/// fails when the two drift apart.
/// </summary>
[TestClass]
public sealed class ReadmeTest
{
    [TestMethod]
    public void QuickStart()
    {
        var stylesheet = XsltCompiler.Compile("""
            <xsl:stylesheet version="3.0" xmlns:xsl="http://www.w3.org/1999/XSL/Transform">
              <xsl:output method="xml" omit-xml-declaration="yes"/>
              <xsl:template match="/orders">
                <big>
                  <xsl:for-each select="order[total > 100]">
                    <xsl:sort select="total" data-type="number" order="descending"/>
                    <id><xsl:value-of select="@id"/></id>
                  </xsl:for-each>
                </big>
              </xsl:template>
            </xsl:stylesheet>
            """, new XsltCompileOptions());

        var document = XdmParser.Parse(
            "<orders><order id='1'><total>40</total></order><order id='2'><total>120</total></order></orders>");

        var result = stylesheet.Transform(new XsltTransformRequest()
            .SetGlobalContextItem(document)
            .SetInitialMatchSelection(XdmSequence.Of(document)));

        Assert.AreEqual("<big><id>2</id></big>", result.PrincipalSerialized);
    }

    [TestMethod]
    public void ParametersAndTheInitialTemplate()
    {
        var stylesheet = XsltCompiler.Compile("""
            <xsl:stylesheet version="3.0" xmlns:xsl="http://www.w3.org/1999/XSL/Transform">
              <xsl:param name="name" as="xs:string" xmlns:xs="http://www.w3.org/2001/XMLSchema"/>
              <xsl:output method="text"/>
              <xsl:template name="xsl:initial-template">Hello, <xsl:value-of select="$name"/>!</xsl:template>
            </xsl:stylesheet>
            """, new XsltCompileOptions());

        var request = new XsltTransformRequest()
            .SetInitialTemplate(new XdmQName("http://www.w3.org/1999/XSL/Transform", "initial-template"));
        request.Params()[new XdmQName("name")] = XdmSequence.Of(XdmAtomic.String("world"));

        Assert.AreEqual("Hello, world!", stylesheet.Transform(request).PrincipalSerialized);
    }

    [TestMethod]
    public void SchemaAwareness()
    {
        var stylesheet = XsltCompiler.Compile("""
            <xsl:stylesheet version="3.0" xmlns:xsl="http://www.w3.org/1999/XSL/Transform">
              <xsl:import-schema>
                <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema">
                  <xs:element name="total" type="xs:decimal"/>
                </xs:schema>
              </xsl:import-schema>
              <xsl:output method="xml" omit-xml-declaration="yes"/>
              <xsl:template name="xsl:initial-template">
                <total xsl:validation="strict">12.50</total>
              </xsl:template>
            </xsl:stylesheet>
            """, new XsltCompileOptions().SetSchemaAware(true));

        Assert.AreEqual("<total>12.50</total>", stylesheet.Transform(new XsltTransformRequest()).PrincipalSerialized);
    }

    [TestMethod]
    public void Streaming()
    {
        var dir = Directory.CreateTempSubdirectory("xena-xslt-readme").FullName;
        var current = Environment.CurrentDirectory;
        try
        {
            File.WriteAllText(Path.Combine(dir, "invoices.xml"), "<Invoices><Invoice><Total>10</Total></Invoice><Invoice><Total>2.5</Total></Invoice></Invoices>");
            Environment.CurrentDirectory = dir;
            var before = Xena.Xslt.Streaming.StreamedRun.StreamedRunCount;
            var stylesheet = XsltCompiler.Compile("""
                <xsl:stylesheet version="3.0" xmlns:xsl="http://www.w3.org/1999/XSL/Transform">
                  <xsl:output method="text"/>
                  <xsl:template name="xsl:initial-template">
                    <xsl:source-document streamable="yes" href="invoices.xml">
                      <xsl:iterate select="Invoices/Invoice">
                        <xsl:param name="total" select="0"/>
                        <xsl:on-completion><xsl:value-of select="$total"/></xsl:on-completion>
                        <xsl:next-iteration><xsl:with-param name="total" select="$total + Total"/></xsl:next-iteration>
                      </xsl:iterate>
                    </xsl:source-document>
                  </xsl:template>
                </xsl:stylesheet>
                """, new XsltCompileOptions().SetStreamingClaim(true).SetBaseUri(new Uri(Path.GetFullPath("invoices.xml")).AbsoluteUri));

            var result = stylesheet.Transform(new XsltTransformRequest().SetResolver(FileResourceResolver.Instance));
            Assert.AreEqual("12.5", result.PrincipalSerialized);
            Assert.AreEqual(1, Xena.Xslt.Streaming.StreamedRun.StreamedRunCount - before);
        }
        finally
        {
            Environment.CurrentDirectory = current;
            Directory.Delete(dir, true);
        }
    }

    [TestMethod]
    public void TheExamplesAreThoseOfTheReadme()
    {
        var dir = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(dir, "README.md")))
        {
            dir = Path.GetDirectoryName(dir) ?? throw new AssertInconclusiveException("README.md not found");
        }

        var readme = File.ReadAllText(Path.Combine(dir, "README.md")).ReplaceLineEndings("\n");
        var source = File.ReadAllText(Path.Combine(dir, "Xena.Xslt.Tests", "ReadmeTest.cs")).ReplaceLineEndings("\n");
        foreach (System.Text.RegularExpressions.Match block in System.Text.RegularExpressions.Regex.Matches(readme, "```csharp\n(.*?)```", System.Text.RegularExpressions.RegexOptions.Singleline))
        {
            foreach (var line in block.Groups[1].Value.Split('\n'))
            {
                var code = line.Trim();
                if (code.Length == 0 || code.StartsWith("using ", StringComparison.Ordinal) || code.StartsWith("Console.WriteLine(", StringComparison.Ordinal))
                {
                    continue;
                }

                Assert.Contains(code, source, "README line missing from ReadmeTest: " + code);
            }
        }
    }
}
