// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using System.Numerics;
using Xena.XPath.Numerics;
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
    /// <summary>A recursion too deep for the stack of the calling thread fails with XPDY0130 (it ended the process).</summary>
    [TestMethod]
    public void DeepRecursionOnASmallStackIsAnError()
    {
        var exe = XsltCompiler.Compile("""
            <xsl:stylesheet version="3.0" xmlns:xsl="http://www.w3.org/1999/XSL/Transform">
              <xsl:template name="xsl:initial-template"><xsl:call-template name="down"><xsl:with-param name="n" select="1"/></xsl:call-template></xsl:template>
              <xsl:template name="down"><xsl:param name="n"/><xsl:if test="$n lt 1000000"><x><xsl:call-template name="down"><xsl:with-param name="n" select="$n + 1"/></xsl:call-template></x></xsl:if></xsl:template>
            </xsl:stylesheet>
            """, new XsltCompileOptions());
        XsltException? error = null;
        var thread = new Thread(
            () =>
            {
                try
                {
                    exe.Transform(new XsltTransformRequest()
                        .SetInitialTemplate(new XdmQName("http://www.w3.org/1999/XSL/Transform", "initial-template"))
                        .SetThreading(XsltThreading.CallingThread)
                        .SetMaxDepth(XsltTransformRequest.UnlimitedDepth));
                }
                catch (XsltException ex)
                {
                    error = ex;
                }
            },
            1024 * 1024);
        thread.Start();
        thread.Join();
        Assert.IsNotNull(error);
        Assert.AreEqual("XPDY0130", error.Code);
    }

    /// <summary>fn:transform calls nest at most <c>MaxNesting</c> levels (each nested run started a thread of its own, and counted from 0).</summary>
    [TestMethod]
    public void NestedTransformsAreLimited()
    {
        var self = "<xsl:stylesheet version='3.0' xmlns:xsl='http://www.w3.org/1999/XSL/Transform'>"
            + "<xsl:param name='self'/>"
            + "<xsl:template name='main'><xsl:sequence select=\"transform(map{'stylesheet-text': $self, 'initial-template': QName('', 'main'), "
            + "'stylesheet-params': map{QName('', 'self'): $self}})?output\"/></xsl:template></xsl:stylesheet>";
        var exe = XsltCompiler.Compile(self, new XsltCompileOptions());
        var request = new XsltTransformRequest().SetInitialTemplate(new XdmQName("", "main"));
        request.Params()[new XdmQName("self")] = XdmSequence.Of(XdmAtomic.String(self));
        var error = Assert.ThrowsExactly<XsltException>(() => exe.Transform(request));
        Assert.AreEqual("XPDY0130", error.Code);
        StringAssert.Contains(error.Message, "fn:transform calls are nested");
    }
    /// <summary>The smallest long is formatted with its digits (Math.Abs of it threw).</summary>
    [TestMethod]
    public void NumberFormatsTheSmallestLong()
    {
        var formatted = Xena.Xslt.Ext.Number.NumberFormatter.Format(new List<BigInteger?> { new BigInteger(long.MinValue) }, "1", ",", 3, null, "");
        Assert.AreEqual("-9,223,372,036,854,775,808", formatted);
    }

    /// <summary>A document without a DOCTYPE is parsed without a resolver even when external entities are allowed: names of XML 1.0 fifth edition are read.</summary>
    [TestMethod]
    public void FifthEditionNamesWithExternalEntitiesAllowed()
    {
        var doc = Xena.Xslt.Util.XmlParsing.Parse("<doc><r\u0133k/></doc>", null, true);
        Assert.AreEqual("r\u0133k", doc.GetAllChildren()[0].GetAllChildren()[0].Name!.LocalName);
    }
    /// <summary>A recursion through a variable fails with XPDY0130 too (each level caught and threw the error again, which overflowed the stack).</summary>
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void DeepRecursionThroughAVariableIsAnError(bool callingThread)
    {
        var exe = XsltCompiler.Compile("""
            <xsl:stylesheet version="3.0" xmlns:xsl="http://www.w3.org/1999/XSL/Transform">
              <xsl:template name="xsl:initial-template"><xsl:call-template name="down"><xsl:with-param name="n" select="1"/></xsl:call-template></xsl:template>
              <xsl:template name="down"><xsl:param name="n"/><xsl:variable name="r"><xsl:if test="$n lt 1000000"><xsl:call-template name="down"><xsl:with-param name="n" select="$n + 1"/></xsl:call-template></xsl:if></xsl:variable><x><xsl:sequence select="$r"/></x></xsl:template>
            </xsl:stylesheet>
            """, new XsltCompileOptions());
        var request = new XsltTransformRequest().SetInitialTemplate(new XdmQName("http://www.w3.org/1999/XSL/Transform", "initial-template"));
        if (callingThread)
            request.SetThreading(XsltThreading.CallingThread).SetMaxDepth(XsltTransformRequest.UnlimitedDepth);
        Exception? error = null;
        var thread = new Thread(
            () =>
            {
                try
                {
                    exe.Transform(request);
                }
                catch (Exception ex)
                {
                    error = ex;
                }
            },
            1024 * 1024);
        thread.Start();
        thread.Join();
        Assert.IsInstanceOfType<Xena.XPath.XPathException>(error);
        Assert.AreEqual("XPDY0130", ((Xena.XPath.XPathException)error).Code);
    }

    /// <summary>An error that no xsl:catch matches passes the xsl:try unchanged; one that matches is caught.</summary>
    [TestMethod]
    public void TryCatchStillCatches()
    {
        var exe = XsltCompiler.Compile("""
            <xsl:stylesheet version="3.0" xmlns:xsl="http://www.w3.org/1999/XSL/Transform" xmlns:err="http://www.w3.org/2005/xqt-errors">
              <xsl:template name="main">
                <xsl:try><xsl:try><xsl:sequence select="error(QName('http://www.w3.org/2005/xqt-errors', 'err:A1'))"/><xsl:catch errors="err:B1" select="'inner'"/></xsl:try>
                  <xsl:catch errors="err:A1" select="'outer ' || $err:code"/></xsl:try>
              </xsl:template>
            </xsl:stylesheet>
            """, new XsltCompileOptions());
        var result = exe.Transform(new XsltTransformRequest().SetInitialTemplate(new XdmQName("", "main")));
        Assert.EndsWith(">outer err:A1", result.PrincipalSerialized);
    }

    /// <summary>A document type declaration after a comment and a processing instruction that hold a '&lt;' is found: its external entity is read.</summary>
    [TestMethod]
    public void DoctypeAfterACommentIsFound()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            File.WriteAllText(Path.Combine(dir.FullName, "e.txt"), "entity text");
            var path = Path.Combine(dir.FullName, "d.xml");
            File.WriteAllText(path, "<?xml version='1.0'?><!-- <a> --><?pi x<y?><!DOCTYPE d [<!ENTITY e SYSTEM 'e.txt'>]><d>&e;</d>");
            var doc = Xena.Xslt.Util.XmlParsing.ParseFile(path, new Uri(path).AbsoluteUri, false, true);
            Assert.AreEqual("entity text", doc.StringValue);
        }
        finally
        {
            dir.Delete(true);
        }
    }
}
