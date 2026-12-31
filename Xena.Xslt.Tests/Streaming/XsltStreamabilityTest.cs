// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using Xena.XPath;
using Xena.XPath.Streaming;
using Xena.Xslt.Streaming;
using Xena.Xslt;
using Xena.Xslt.Compile;

namespace Xena.Xslt.Tests.Streaming;

/// <summary>
/// Test class for XsltStreamability: the instruction-level rules of
/// XSLT 3.0 section 19.8.4 driven through a template rule of a streamable mode
/// and a streamable <code>xsl:source-document</code>, stylesheet functions
/// (19.8.5), attribute sets (19.8.6), streamable accumulators (18.2.8) and
/// streamable merge sources (15.4). The cases are those of go-xslt's
/// <code>streamability_test.go</code>, <code>streamability_rules_test.go</code>
/// and <code>streamability_func_test.go</code>. Every stylesheet is compiled
/// with binding streamability declarations; an accepted one is then run (still
/// buffered) and its result compared.
/// </summary>
[TestClass]
public sealed class XsltStreamabilityTest
{
    /// <summary>Three records whose v children sum to 6.</summary>
    private const string Doc = "<data><rec id='r1'><v>1</v></rec><rec id='r2'><v>2</v></rec><rec id='r3'><v>3</v></rec></data>";
    private static readonly string Ns = " xmlns:xsl='http://www.w3.org/1999/XSL/Transform'" +
        " xmlns:xs='http://www.w3.org/2001/XMLSchema'" +
        " xmlns:f='http://example.com/f'";
    private const string RecTemplate = "<xsl:template match='rec'><xsl:value-of select='v'/></xsl:template>";
    private const string GRecTemplate = "<xsl:template match='rec' mode='g'><xsl:value-of select='v'/></xsl:template>";

    private static XsltCompileOptions Strict()
    {
        return new XsltCompileOptions().SetStreamingClaim(true).SetEnforceStreamability(true);
    }

    /// <summary>The body as the "/" rule of the unnamed mode, declared streamable.</summary>
    private static string ModeSheet(string body, string extra)
    {
        return "<xsl:stylesheet version='3.0'" +
            Ns +
            "><xsl:output method='text'/><xsl:mode streamable='yes'/>" +
            extra +
            "<xsl:template match='/'>" +
            body +
            "</xsl:template></xsl:stylesheet>";
    }

    /// <summary>A declaration and a rule for doc in the streamable unnamed mode.</summary>
    private static string DeclSheet(string decl, string body)
    {
        return "<xsl:stylesheet version='3.0'" +
            Ns +
            "><xsl:mode streamable='yes'/>" +
            decl +
            "<xsl:template match='doc'>" +
            body +
            "</xsl:template></xsl:stylesheet>";
    }

    private static string? CompileError(string sheet, XsltCompileOptions options)
    {
        try
        {
            XsltCompiler.Compile(sheet, options);
            return null;
        }
        catch (XPathException ex)
        {
            return ex.Code;
        }
    }

    private static string? CompileError(string sheet)
    {
        return CompileError(sheet, Strict());
    }

    /// <summary>
    /// Compile strictly and expect XTSE3430 (<code>bReject</code>), or run it on
    /// .DOC and compare the text output.
    /// </summary>
    private static void Check(string sheet, bool reject, string? want)
    {
        var dir = XsltTestHelper.NewTempDir();
        try
        {
            File.WriteAllText(Path.Combine(dir, "d.xml"), Doc);
            var options = Strict().SetBaseUri(XsltTestHelper.FileUri(Path.Combine(dir, "sheet.xsl")));
            if (reject)
            {
                Assert.AreEqual("XTSE3430", CompileError(sheet, options), sheet);
                return;
            }

            IXsltExecutable exec;
            try
            {
                exec = XsltCompiler.Compile(sheet, options);
            }
            catch (XPathException ex)
            {
                Assert.Fail("Compile failed: " + ex.Message + "\n" + sheet);
                return;
            }

            var request = new XsltTransformRequest().SetGlobalContextItem(XsltTestHelper.Parse(Doc)).SetResolver(new FileResourceResolver(false));
            Assert.AreEqual(want, exec.Transform(request).PrincipalSerialized.Trim(), sheet);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    private static void Accept(string body, string extra, string want)
    {
        Check(ModeSheet(body, extra), false, want);
    }

    private static void Reject(string body, string extra)
    {
        Check(ModeSheet(body, extra), true, null);
    }

    [TestMethod]
    public void TestForEach()
    {
        // Section 19.8.4.18
        Accept("<xsl:for-each select='data/rec'><xsl:value-of select='v'/></xsl:for-each>", "", "123");
        Reject("<xsl:for-each select='data/rec'><xsl:sort select='v'/><xsl:value-of select='v'/></xsl:for-each>", "");
        Accept("<xsl:for-each select='(3, 1, 2)'><xsl:sort select='.' order='descending'/><xsl:value-of select='.'/></xsl:for-each>", "", "321");
        Reject("<xsl:for-each select='data/rec'><xsl:value-of select='v'/><xsl:value-of select='v'/></xsl:for-each>", "");
        Reject("<xsl:for-each select='//rec'><xsl:value-of select='v'/></xsl:for-each>", "");
    }

    [TestMethod]
    public void TestForEachGroup()
    {
        // Section 19.8.4.19
        Accept("<xsl:for-each-group select='data/rec' group-adjacent='@id'><xsl:value-of select='current-grouping-key()'/></xsl:for-each-group>", "", "r1r2r3");
        Reject("<xsl:for-each-group select='data/rec' group-by='@id'><xsl:value-of select='current-grouping-key()'/></xsl:for-each-group>", "");
        Reject("<xsl:for-each-group select='data/rec' group-adjacent='string(v)'><xsl:value-of select='current-grouping-key()'/></xsl:for-each-group>", "");
        Accept("<xsl:fork><xsl:for-each-group select='data/rec' group-by='@id'><xsl:value-of select='current-grouping-key()'/></xsl:for-each-group></xsl:fork>", "", "r1r2r3");
        // Only the direct child of xsl:fork may use group-by (a deviation from
        // go-xslt, which lets nested ones pass too)
        Reject("<xsl:fork><xsl:for-each-group select='data' group-adjacent='name()'>" +
            "<xsl:for-each-group select='rec' group-by='@id'><xsl:value-of select='current-grouping-key()'/></xsl:for-each-group>" +
            "</xsl:for-each-group></xsl:fork>", "");
        Accept("<xsl:for-each-group select='1 to 4' group-by='. mod 2'><xsl:sort select='current-grouping-key()'/>" +
            "<xsl:value-of select='current-grouping-key(), sum(current-group())'/>;</xsl:for-each-group>", "", "0 6;1 4;");
        Accept("<xsl:for-each-group select='data/rec' group-starting-with=\"rec[@id = 'r2']\"><xsl:value-of select='count(current-group())'/></xsl:for-each-group>", "", "12");
        Reject("<xsl:for-each-group select='data/rec' group-adjacent='@id'><xsl:sort select='current-grouping-key()'/>" +
            "<xsl:value-of select='current-grouping-key()'/></xsl:for-each-group>", "");
        Reject("<xsl:for-each-group select='//rec' group-adjacent='@id'><xsl:value-of select='v'/></xsl:for-each-group>", "");
        // Section 19.8.10: p[b] is not motionless
        Reject("<xsl:for-each-group select='data/rec' group-starting-with='rec[v]'><xsl:value-of select='count(current-group())'/></xsl:for-each-group>", "");
    }

    [TestMethod]
    public void TestCurrentGroup()
    {
        // Section 19.8.9.4: a grounded population never moves the stream
        Accept("<xsl:for-each-group select='copy-of(data/rec)' group-starting-with='rec[@id]'>" +
            "<a><xsl:value-of select='current-group()[1]/@id'/></a><b><xsl:value-of select='current-group()[1]/v'/></b>" +
            "</xsl:for-each-group>", "", "r11r22r33");
        // Over a streamed population the two reads compete
        Reject("<xsl:for-each-group select='data/rec' group-starting-with='rec[@id]'>" +
            "<a><xsl:value-of select='current-group()[1]/v'/></a><b><xsl:value-of select='current-group()[1]/v'/></b>" +
            "</xsl:for-each-group>", "");
    }

    [TestMethod]
    public void TestIterate()
    {
        // Section 19.8.4.22
        Accept("<xsl:iterate select='data/rec'><xsl:param name='n' select='0'/>" +
            "<xsl:on-completion><xsl:value-of select='$n'/></xsl:on-completion>" +
            "<xsl:next-iteration><xsl:with-param name='n' select='$n + v'/></xsl:next-iteration></xsl:iterate>", "", "6");
        Reject("<xsl:iterate select='data/rec'><xsl:param name='n' select='string(data)'/><xsl:value-of select='v'/></xsl:iterate>", "");
        Reject("<xsl:iterate select='data/rec'><xsl:on-completion><xsl:value-of select='name(.)'/></xsl:on-completion>" +
            "<xsl:value-of select='v'/></xsl:iterate>", "");
        Reject("<xsl:iterate select='//rec'><xsl:value-of select='v'/></xsl:iterate>", "");
        Accept("<xsl:iterate select='1 to 3'><xsl:param name='s' select='0'/>" +
            "<xsl:on-completion><xsl:value-of select='$s'/></xsl:on-completion>" +
            "<xsl:next-iteration><xsl:with-param name='s' select='$s + .'/></xsl:next-iteration></xsl:iterate>", "", "6");
    }

    [TestMethod]
    public void TestFork()
    {
        // Section 19.8.4.20
        Accept("<xsl:fork><xsl:sequence select='count(data/rec)'/><xsl:sequence select='sum(data/rec/v)'/></xsl:fork>", "", "3 6");
        Reject("<xsl:fork><xsl:sequence select='data/rec'/><xsl:sequence select='data'/></xsl:fork>", "");
        Accept("<xsl:fork/>[<xsl:value-of select='count(data/rec)'/>]", "", "[3]");
    }

    [TestMethod]
    public void TestMap()
    {
        // Sections 19.8.4.23 and 19.8.4.24
        Accept("<xsl:variable name='m' as='map(*)'><xsl:map>" +
            "<xsl:map-entry key=\"'a'\" select='count(data/rec)'/>" +
            "<xsl:map-entry key=\"'b'\" select='sum(data/rec/v)'/></xsl:map></xsl:variable>" +
            "<xsl:value-of select='$m?a, $m?b'/>", "", "3 6");
        Reject("<xsl:variable name='m' as='map(*)'><xsl:map><xsl:map-entry key=\"'a'\" select='data/rec'/></xsl:map></xsl:variable>" +
            "<xsl:value-of select='map:size($m)' xmlns:map='http://www.w3.org/2005/xpath-functions/map'/>", "");
        Accept("<xsl:variable name='m' as='map(*)'><xsl:map><xsl:sequence select=\"map{'k': count(data/rec)}\"/></xsl:map></xsl:variable>" +
            "<xsl:value-of select='$m?k'/>", "", "3");
    }

    [TestMethod]
    public void TestMerge()
    {
        // Section 19.8.4.25
        Accept("<xsl:merge>" +
            "<xsl:merge-source name='g' select='$g/a'><xsl:merge-key select='xs:integer(@k)'/></xsl:merge-source>" +
            "<xsl:merge-source name='h' select='$h/a'><xsl:merge-key select='xs:integer(@k)'/></xsl:merge-source>" +
            "<xsl:merge-action><xsl:value-of select='current-merge-key()'/></xsl:merge-action></xsl:merge>", "<xsl:variable name='g'><a k='1'/><a k='3'/></xsl:variable><xsl:variable name='h'><a k='2'/></xsl:variable>", "123");
        Reject("<xsl:merge><xsl:merge-source select='data/rec'><xsl:merge-key select='string(@id)'/></xsl:merge-source>" +
            "<xsl:merge-action><xsl:value-of select='current-merge-key()'/></xsl:merge-action></xsl:merge>", "");
    }

    [TestMethod]
    public void TestNestedSourceDocument()
    {
        // Section 19.8.4.35
        Accept("<xsl:source-document href='d.xml'><xsl:value-of select='count(//rec)'/></xsl:source-document>", "", "3");
        Reject("<xsl:for-each-group select='data/rec' group-adjacent='@id'><xsl:source-document href='d.xml'>" +
            "<xsl:value-of select='count(current-group())'/></xsl:source-document></xsl:for-each-group>", "");
    }

    [TestMethod]
    public void TestApplyTemplates()
    {
        // Section 19.8.4.5
        Accept("<xsl:apply-templates select='data/rec'/>", RecTemplate, "123");
        Accept("<xsl:apply-templates select='data/rec' mode='#current'/>", RecTemplate, "123");
        Reject("<xsl:apply-templates select='data/rec' mode='g'/>", GRecTemplate);
        Reject("<xsl:apply-templates select='data/rec'><xsl:sort select='v'/></xsl:apply-templates>", RecTemplate);
        Reject("<xsl:apply-templates select='//rec'/>", RecTemplate);
        Accept("<xsl:apply-templates select='copy-of(data/rec)' mode='g'><xsl:sort select='v' order='descending'/></xsl:apply-templates>", GRecTemplate, "321");
    }

    [TestMethod]
    public void TestGeneralRules()
    {
        // Section 19.8.4.31: perform-sort of streamed nodes navigates
        Reject("<xsl:perform-sort select='data/rec'><xsl:sort select='v'/></xsl:perform-sort>", "");
        // Section 19.8.4.30
        Reject("<xsl:number/>", "");
        Accept("<xsl:number value='3' format='i'/>", "", "iii");
        Accept("<xsl:analyze-string select=\"'a1b'\" regex='[0-9]'><xsl:matching-substring>[<xsl:value-of select='.'/>]</xsl:matching-substring>" +
            "<xsl:non-matching-substring><xsl:value-of select='.'/></xsl:non-matching-substring></xsl:analyze-string>", "", "a[1]b");
        // Section 19.8.4.37: the try body and the catch bodies form a choice group
        Accept("<xsl:try><xsl:value-of select='sum(data/rec/v)'/><xsl:catch><xsl:value-of select=\"'failed'\"/></xsl:catch></xsl:try>", "", "6");
        Reject("<xsl:try><xsl:value-of select='sum(data/rec/v)'/><xsl:catch><xsl:value-of select='count(data/rec)'/></xsl:catch></xsl:try>", "");
        Accept("<xsl:try><xsl:value-of select=\"'t'\"/>" +
            "<xsl:catch errors='err:XTDE0000' xmlns:err='http://www.w3.org/2005/xqt-errors'><xsl:value-of select='count(data/rec)'/></xsl:catch>" +
            "<xsl:catch><xsl:value-of select='sum(data/rec/v)'/></xsl:catch></xsl:try>", "", "t");
        Accept("<xsl:copy-of select='data/rec/v'/>", "", "123");
        Reject("<xsl:value-of select='data/rec/v'/><xsl:value-of select='count(data/rec)'/>", "");
        // Section 19.8.4.41
        Reject("<xsl:variable name='d' as='element()' select='data'/><xsl:value-of select='name($d)'/>", "");
        Accept("<xsl:variable name='d' as='xs:string' select='string(data)'/><xsl:value-of select='$d'/>", "", "123");
        Accept("<xsl:variable name='m' as='map(xs:string, xs:integer)' select=\"map{'n': count(data/rec)}\"/><xsl:value-of select=\"$m('n')\"/>", "", "3");
    }

    [TestMethod]
    public void TestCallTemplate()
    {
        // Section 19.8.4.9: the context item is an implicit operand with the usage of item()* or of the
        // declared xsl:context-item/@as, none for use="absent" (go-xslt e68138c)
        Reject("<xsl:call-template name='t'/>", "<xsl:template name='t'>x</xsl:template>");
        Reject("<xsl:call-template name='t'/>", "<xsl:template name='t'><xsl:context-item as='document-node()' use='required'/>x</xsl:template>");
        Accept("<xsl:call-template name='t'/>", "<xsl:template name='t'><xsl:context-item use='absent'/>x</xsl:template>", "x");
        Accept("<xsl:call-template name='t'><xsl:with-param name='n' select='sum(data/rec/v)'/></xsl:call-template>", "<xsl:template name='t'><xsl:context-item use='absent'/><xsl:param name='n'/><xsl:value-of select='$n'/></xsl:template>", "6");
    }

    [TestMethod]
    public void TestDirect()
    {
        // go-xslt TestClassifyStreamableDirect
        Accept("", "", "");
        Accept("hello", "", "hello");
        Accept("<xsl:value-of select='data/rec'/>", "", "1 2 3");
        Accept("<xsl:for-each select='data/rec'><xsl:value-of select='@id'/></xsl:for-each>", "", "r1r2r3");
        Accept("<xsl:copy-of select='data'/>", "", "123");
        Reject("<xsl:value-of select='data'/><xsl:value-of select='data/rec'/>", "");
        Reject("<xsl:value-of select='../a/b'/>", "");
        Reject("<xsl:value-of select='preceding::a'/>", "");
        Reject("<xsl:variable name='v' select='data'/><xsl:value-of select='$v'/>", "");
        Reject("<xsl:value-of select='data/rec[last()]'/>", "");
        Accept("<xsl:value-of select='data/rec[1]'/>", "", "1");
        Accept("<xsl:fork><xsl:sequence select='copy-of(data/rec[1])'/><xsl:sequence select='copy-of(data)'/></xsl:fork>", "", "1123");
        Accept("<xsl:choose><xsl:when test='@x'><xsl:value-of select='data'/></xsl:when>" +
            "<xsl:otherwise><xsl:value-of select='data/rec'/></xsl:otherwise></xsl:choose>", "", "1 2 3");
        Accept("<xsl:for-each select=\"data/rec[@id='r2']\"><xsl:value-of select='@id'/></xsl:for-each>", "", "r2");
        Reject("<xsl:value-of select='data[rec]/rec'/>", "");
        // Section 19.8.8.7: a scanning expression may start at "."
        Accept("<xsl:copy-of select='outermost(.//v)'/>", "", "123");
        Accept("<xsl:copy-of select='outermost(data//v)'/>", "", "123");
        Reject("<xsl:copy-of select='.//v/../v'/>", "");
    }

    [TestMethod]
    public void TestTemplateResultPosture()
    {
        // Section 6.7.1: a template rule cannot return streamed nodes
        var sheetStart = "<xsl:stylesheet version='3.0'" +
            Ns +
            "><xsl:output method='text'/><xsl:mode streamable='yes'/><xsl:template match='/'";
        var sheetEnd = "</xsl:template></xsl:stylesheet>";
        Check(sheetStart + "><xsl:sequence select='data/rec'/>" + sheetEnd, true, null);
        Check(sheetStart + " as='xs:string'><xsl:sequence select='string(data)'/>" + sheetEnd, false, "123");
        Check(sheetStart + " as='xs:string*'><xsl:sequence select='data/rec/@id'/>" + sheetEnd, false, "r1 r2 r3");
    }

    [TestMethod]
    public void TestMatchPatterns()
    {
        // Section 19.8.10
        var sheetStart = "<xsl:stylesheet version='3.0'" +
            Ns +
            "><xsl:output method='text'/><xsl:mode streamable='yes'/><xsl:template match=\"";
        var sheetEnd = "\"><xsl:value-of select='@id'/></xsl:template><xsl:template match='text()'/></xsl:stylesheet>";
        Check(sheetStart + "rec" + sheetEnd, false, "r1r2r3");
        Check(sheetStart + "rec[@id != 'r2']" + sheetEnd, false, "r1r3");
        Check(sheetStart + "rec[v]" + sheetEnd, true, null);
    }

    [TestMethod]
    public void TestSourceDocument()
    {
        // Section 18.1
        var start = "<xsl:stylesheet version='3.0'" + Ns + "><xsl:output method='text'/><xsl:template match='/'>";
        var end = "</xsl:template></xsl:stylesheet>";
        Check(start +
            "<xsl:source-document href='d.xml' streamable='yes'><xsl:for-each select='data/rec'><xsl:value-of select='v'/></xsl:for-each></xsl:source-document>" +
            end, false, "123");
        Check(start + "<xsl:source-document href='d.xml' streamable='true'><xsl:value-of select='count(data/rec)'/></xsl:source-document>" + end, false, "3");
        // A striding body returns streamed nodes
        Check(start + "<xsl:source-document href='d.xml' streamable='yes'><xsl:sequence select='data/rec/v'/></xsl:source-document>" + end, true, null);
        // A verdict the Recommendation states unconditionally
        Check(start +
            "<xsl:source-document href='d.xml' streamable='yes'><xsl:for-each-group select='data/rec' group-by='@id'>" +
            "<xsl:value-of select='current-grouping-key()'/></xsl:for-each-group></xsl:source-document>" +
            end, true, null);
        // Not declared streamable: not analysed
        Check(start + "<xsl:source-document href='d.xml'><xsl:sequence select='data/rec/v'/></xsl:source-document>" + end, false, "123");
        Check(start + "<xsl:source-document href='d.xml' streamable='no'><xsl:sequence select='data/rec/v'/></xsl:source-document>" + end, false, "123");
        // Inside xsl:for-each-group the group may be reached
        Check(start +
            "<xsl:for-each-group select='1 to 2' group-by='.'><xsl:value-of select='current-grouping-key()'/>" +
            "<xsl:source-document href='d.xml' streamable='yes'><xsl:value-of select='count(data/rec) + count(current-group())'/></xsl:source-document>" +
            "</xsl:for-each-group>" +
            end, false, "1424");
    }

    [TestMethod]
    public void TestMergeSource()
    {
        // Section 15.4
        var start = "<xsl:stylesheet version='3.0'" +
            Ns +
            "><xsl:output method='text'/><xsl:template match='/'><xsl:merge><xsl:merge-source ";
        var end = "><xsl:merge-key select='string(@id)'/></xsl:merge-source>" +
            "<xsl:merge-action><xsl:value-of select='current-merge-key()'/></xsl:merge-action></xsl:merge></xsl:template></xsl:stylesheet>";
        Check(start + "for-each-source=\"'d.xml'\" streamable='yes' select='data/rec'" + end, false, "r1r2r3");
        Check(start + "streamable='yes' select='data/rec'" + end, true, null);
        Check(start + "for-each-source=\"'d.xml'\" streamable='yes' sort-before-merge='yes' select='data/rec'" + end, true, null);
        // //rec is crawling
        Check(start + "for-each-source=\"'d.xml'\" streamable='yes' select='//rec'" + end, true, null);
        Check(start + "for-each-source=\"'d.xml'\" select='//rec'" + end, false, "r1r2r3");
    }

    [TestMethod]
    public void TestEnforcementOff()
    {
        // Without binding declarations a mode the analysis cannot prove runs
        // without streaming, as XTSE3430 permits
        var sheet = ModeSheet("<xsl:value-of select='data/rec/v'/><xsl:value-of select='count(data/rec)'/>", "");
        Assert.AreEqual("XTSE3430", CompileError(sheet));
        Assert.IsNull(CompileError(sheet, new XsltCompileOptions().SetStreamingClaim(true)));
        Assert.AreEqual("1 2 33", XsltTestHelper.Transform(sheet, Doc, null));

        // A rule of a named streamable mode
        var named = "<xsl:stylesheet version='3.0'" +
            Ns +
            "><xsl:mode name='s' streamable='yes'/><xsl:template match='MATCH' mode='s'>BODY</xsl:template></xsl:stylesheet>";
        Assert.IsNull(CompileError(named.Replace("MATCH", "r").Replace("BODY", "<xsl:value-of select='a/b'/>")));
        Assert.AreEqual("XTSE3430", CompileError(named.Replace("MATCH", "r")
                                                                              .Replace("BODY", "<xsl:value-of select='a'/><xsl:value-of select='b'/>")));
        Assert.AreEqual("XTSE3430", CompileError(named.Replace("MATCH", "r[b]").Replace("BODY", "x")));
        // A rule of a mode that is not declared streamable is not analysed
        Assert.IsNull(CompileError("<xsl:stylesheet version='3.0'" +
            Ns +
            "><xsl:template match='r' mode='s'><xsl:value-of select='a'/><xsl:value-of select='b'/></xsl:template></xsl:stylesheet>"));
    }

    [TestMethod]
    public void TestFunctionCategory()
    {
        Assert.AreEqual(StreamFunctionCategory.Unclassified, XsltStreamability.GetFunctionCategory(null));
        Assert.AreEqual(StreamFunctionCategory.Unclassified, XsltStreamability.GetFunctionCategory("unclassified"));
        Assert.AreEqual(StreamFunctionCategory.Absorbing, XsltStreamability.GetFunctionCategory("absorbing"));
        Assert.AreEqual(StreamFunctionCategory.Inspection, XsltStreamability.GetFunctionCategory("inspection"));
        Assert.AreEqual(StreamFunctionCategory.Filter, XsltStreamability.GetFunctionCategory(" filter "));
        Assert.AreEqual(StreamFunctionCategory.ShallowDescent, XsltStreamability.GetFunctionCategory("shallow-descent"));
        Assert.AreEqual(StreamFunctionCategory.DeepDescent, XsltStreamability.GetFunctionCategory("deep-descent"));
        Assert.AreEqual(StreamFunctionCategory.Ascent, XsltStreamability.GetFunctionCategory("ascent"));
        // A category in an implementation-defined namespace that this processor
        // does not recognise is analysed as unclassified
        Assert.AreEqual(StreamFunctionCategory.Unclassified, XsltStreamability.GetFunctionCategory("ext:capture"));
        Assert.AreEqual(StreamFunctionCategory.Unclassified, XsltStreamability.GetFunctionCategory("nonsense"));
    }

    [TestMethod]
    public void TestFunctionCalls()
    {
        // Section 19.8.5: a call is classified from the declared category
        var absorbing = "<xsl:function name='f:g' as='xs:string' streamability='absorbing'><xsl:param name='n' as='node()'/>" +
            "<xsl:sequence select='string($n)'/></xsl:function>";
        var ascent = "<xsl:function name='f:g' as='node()*' streamability='ascent'><xsl:param name='n' as='node()'/>" +
            "<xsl:sequence select='$n/ancestor::x'/></xsl:function>";
        var unclassified = "<xsl:function name='f:g' streamability='unclassified'><xsl:param name='n'/><xsl:sequence select='$n'/></xsl:function>";
        Assert.IsNull(CompileError(DeclSheet(unclassified, "<xsl:copy-of select='f:g(copy-of(.))'/>")));
        Assert.AreEqual("XTSE3430", CompileError(DeclSheet(unclassified, "<xsl:copy-of select='f:g(a)'/>")));
        Assert.IsNull(CompileError(DeclSheet("<xsl:function name='f:g' as='xs:string'><xsl:param name='n' as='xs:string'/>" +
            "<xsl:sequence select='$n'/></xsl:function>", "<xsl:value-of select='f:g(a)'/>")));
        Assert.IsNull(CompileError(DeclSheet(absorbing, "<xsl:value-of select='f:g(a)'/>")));
        // Section 19.8.5.2: absorption may not be applied to a crawling sequence
        Assert.AreEqual("XTSE3430", CompileError(DeclSheet(absorbing, "<xsl:value-of select='f:g(.//a)'/>")));
        // An argument after the first has its own type-determined usage
        Assert.AreEqual("XTSE3430", CompileError(DeclSheet("<xsl:function name='f:g' as='xs:string' streamability='absorbing'><xsl:param name='n' as='node()'/>" +
            "<xsl:param name='o'/><xsl:sequence select='string($n)'/></xsl:function>", "<xsl:value-of select='f:g(a, b)'/>")));
        Assert.IsNull(CompileError(DeclSheet("<xsl:function name='f:g' as='xs:string' streamability='inspection'><xsl:param name='n' as='node()'/>" +
            "<xsl:sequence select='name($n)'/></xsl:function>", "<xsl:value-of select='f:g(a)'/>")));
        Assert.IsNull(CompileError(DeclSheet("<xsl:function name='f:g' as='node()*' streamability='filter'><xsl:param name='n' as='node()'/>" +
            "<xsl:sequence select='$n[@x]'/></xsl:function>", "<xsl:value-of select='f:g(a)/@y'/>")));
        Assert.IsNull(CompileError(DeclSheet("<xsl:function name='f:g' as='node()*' streamability='shallow-descent'><xsl:param name='n' as='element()'/>" +
            "<xsl:sequence select='$n/node()'/></xsl:function>", "<xsl:copy-of select='f:g(a)'/>")));
        Assert.IsNull(CompileError(DeclSheet("<xsl:function name='f:g' as='node()*' streamability='deep-descent'><xsl:param name='n' as='element()'/>" +
            "<xsl:sequence select='$n//comment()'/></xsl:function>", "<xsl:copy-of select='f:g(a)'/>")));
        // Section 19.8.5.7: the argument of an ascent call may not consume
        Assert.IsNull(CompileError(DeclSheet(ascent, "<xsl:value-of select='f:g(@a)/@y'/>")));
        Assert.AreEqual("XTSE3430", CompileError(DeclSheet(ascent, "<xsl:value-of select='f:g(a)/@y'/>")));
        // A call to a zero-arity function is grounded and motionless
        Assert.IsNull(CompileError(DeclSheet("<xsl:function name='f:g' as='xs:integer'><xsl:sequence select='42'/></xsl:function>", "<xsl:value-of select='a'/><xsl:value-of select='f:g()'/>")));
    }

    private static string Function(string @as, string category, string param, string body)
    {
        return "<xsl:function name='f:g'" +
            (@as.IsEmpty ? "" : " as='" + @as + "'") +
            " streamability='" +
            category +
            "'>" +
            param +
            "<xsl:sequence select=\"" +
            body +
            "\"/></xsl:function>";
    }

    private static string? FunctionError(string decl)
    {
        return CompileError(DeclSheet(decl, "x"));
    }

    [TestMethod]
    public void TestFunctionBodies()
    {
        // Section 19.8.5: the constraints on the body of each category
        var node = "<xsl:param name='n' as='node()'/>";
        var nodes = "<xsl:param name='n' as='node()*'/>";
        Assert.AreEqual("XTSE3430", FunctionError(Function("", "absorbing", node, "$n")));
        Assert.IsNull(FunctionError(Function("xs:string", "absorbing", node, "string($n)")));
        Assert.AreEqual("XTSE3430", FunctionError(Function("xs:boolean", "absorbing", nodes, "deep-equal($n[1], $n[2])")));
        Assert.AreEqual("XTSE3430", FunctionError(Function("xs:string", "inspection", node, "string($n)")));
        Assert.IsNull(FunctionError(Function("xs:string", "inspection", node, "name($n)")));
        Assert.AreEqual("XTSE3430", FunctionError(Function("node()*", "filter", node, "$n/x")));
        Assert.IsNull(FunctionError(Function("node()*", "filter", node, "$n[@x]")));
        // Every category but absorbing needs a streaming parameter of at most
        // one node
        Assert.AreEqual("XTSE3430", FunctionError(Function("node()*", "filter", nodes, "$n[@x]")));
        Assert.AreEqual("XTSE3430", FunctionError(Function("xs:string", "inspection", "<xsl:param name='n'/>", "name($n)")));
        Assert.IsNull(FunctionError(Function("xs:integer", "absorbing", nodes, "count($n//*)")));
        Assert.AreEqual("XTSE3430", FunctionError(Function("xs:integer", "absorbing", nodes, "count($n/a) + count($n/b)")));
        Assert.AreEqual("XTSE3430", FunctionError(Function("node()*", "shallow-descent", node, "$n//x")));
        Assert.IsNull(FunctionError(Function("node()*", "deep-descent", node, "$n//x")));
        Assert.AreEqual("XTSE3430", FunctionError(Function("xs:string*", "absorbing", nodes, "for $i in 1 to 3 return name($n[$i])")));
        Assert.IsNull(FunctionError(Function("", "unclassified", "<xsl:param name='n'/>", "$n/x/preceding-sibling::y")));
        // Only unclassified is permitted for a zero-arity function
        Assert.AreEqual("XTSE3155", FunctionError(Function("", "shallow-descent", "", "23")));
        Assert.AreEqual("XTSE3155", FunctionError(Function("", "absorbing", "", "1")));
    }

    [TestMethod]
    public void TestAttributeSets()
    {
        // Section 19.8.6
        var start = "<xsl:stylesheet version='3.0'" + Ns + "><xsl:mode streamable='yes'/><xsl:attribute-set name='s' ";
        var yes = "streamable='yes'";
        var constant = "<xsl:attribute name='a' select=\"'x'\"/>";
        var consuming = "<xsl:attribute name='a' select='b'/>";
        var elementBody = "<xsl:element name='e' use-attribute-sets='s'><xsl:value-of select='a'/></xsl:element>";
        var elementEmpty = "<xsl:element name='e' use-attribute-sets='s'/>";
        Assert.IsNull(CompileError(start + yes + ">" + constant + "</xsl:attribute-set><xsl:template match='doc'>" + elementBody + "</xsl:template></xsl:stylesheet>"));
        // A consuming set competes with a consuming element body
        Assert.AreEqual("XTSE3430", CompileError(start + yes + ">" + consuming + "</xsl:attribute-set><xsl:template match='doc'>" + elementBody + "</xsl:template></xsl:stylesheet>"));
        Assert.IsNull(CompileError(start + yes + ">" + consuming + "</xsl:attribute-set><xsl:template match='doc'>" + elementEmpty + "</xsl:template></xsl:stylesheet>"));
        // The declaration is what a reference reads (section 10.2.3)
        foreach (var decl in new string[] { "", "streamable='no'" })
            Assert.AreEqual("XTSE3430", CompileError(start + decl + ">" + constant + "</xsl:attribute-set><xsl:template match='doc'>" + elementEmpty + "</xsl:template></xsl:stylesheet>"));
    }

    private static string AccumulatorSheet(string accumulator)
    {
        return "<xsl:stylesheet version='3.0'" +
            Ns +
            "><xsl:mode streamable='yes'/>" +
            accumulator +
            "<xsl:template match='doc'><xsl:value-of select='a'/></xsl:template></xsl:stylesheet>";
    }

    [TestMethod]
    public void TestAccumulators()
    {
        // Section 18.2.8
        Assert.IsNull(CompileError(AccumulatorSheet("<xsl:accumulator name='c' as='xs:integer' initial-value='0' streamable='yes'>" +
            "<xsl:accumulator-rule match='fig' select='$value + 1'/></xsl:accumulator>")));
        // The declared type atomizes the attribute
        Assert.IsNull(CompileError(AccumulatorSheet("<xsl:accumulator name='c' as='xs:double' initial-value='0' streamable='yes'>" +
            "<xsl:accumulator-rule match='t' select='if (@amount lt $value) then @amount else $value'/></xsl:accumulator>")));
        Assert.AreEqual("XTSE3430", CompileError(AccumulatorSheet("<xsl:accumulator name='c' as='xs:string' initial-value=\"''\" streamable='yes'>" +
            "<xsl:accumulator-rule match='fig' select='string(.)'/></xsl:accumulator>")));
        // A text node's value is available without reading further input
        Assert.IsNull(CompileError(AccumulatorSheet("<xsl:accumulator name='c' as='xs:string' initial-value=\"''\" streamable='yes'>" +
            "<xsl:accumulator-rule match='fig/text()' select='string(.)'/></xsl:accumulator>")));
        Assert.AreEqual("XTSE3430", CompileError(AccumulatorSheet("<xsl:accumulator name='c' as='xs:integer' initial-value='0' streamable='yes'>" +
            "<xsl:accumulator-rule match='fig[x]' select='$value + 1'/></xsl:accumulator>")));
        Assert.AreEqual("XTSE3430", CompileError(AccumulatorSheet("<xsl:accumulator name='c' as='xs:integer' initial-value='count(//x)' streamable='yes'>" +
            "<xsl:accumulator-rule match='fig' select='$value + 1'/></xsl:accumulator>")));
        // Not declared streamable: unconstrained
        Assert.IsNull(CompileError(AccumulatorSheet("<xsl:accumulator name='c' as='xs:string' initial-value=\"''\">" +
            "<xsl:accumulator-rule match='fig' select='string(.)'/></xsl:accumulator>")));
    }

    [TestMethod]
    public void TestAccumulatorFunctions()
    {
        // Sections 19.8.9.1 and 19.8.9.2
        var start = "<xsl:stylesheet version='3.0'" +
            Ns +
            "><xsl:mode streamable='yes'/>" +
            "<xsl:accumulator name='c' as='xs:integer' initial-value='0' streamable='yes'>" +
            "<xsl:accumulator-rule match='fig' select='$value + 1'/></xsl:accumulator>" +
            "<xsl:template match='doc'>";
        var end = "</xsl:template></xsl:stylesheet>";
        Assert.IsNull(CompileError(start + "<xsl:value-of select=\"accumulator-before('c')\"/><xsl:apply-templates/>" + end));
        Assert.IsNull(CompileError(start + "<xsl:apply-templates/><xsl:value-of select=\"accumulator-after('c')\"/>" + end));
        Assert.AreEqual("XTSE3430", CompileError(start + "<xsl:value-of select=\"accumulator-after('c')\"/><xsl:apply-templates/>" + end));
    }

    [TestMethod]
    public void TestForkContentModel()
    {
        // Section 16.1: a content model violation is XTSE0010, not XTSE3430. Not
        // yet checked by the compiler: xsl:sequence mixed with xsl:for-each-group
        var start = "<xsl:stylesheet version='3.0'" + Ns + "><xsl:template match='/'>";
        var end = "</xsl:template></xsl:stylesheet>";
        foreach (var bad in new string[] { "<xsl:fork><xsl:value-of select='a'/></xsl:fork>", "<xsl:fork><foo/></xsl:fork>" })
            Assert.AreEqual("XTSE0010", CompileError(start + bad + end), bad);
        foreach (var good in new string[] { "<xsl:fork/>", "<xsl:fork><xsl:sequence select='1'/></xsl:fork>", "<xsl:fork><xsl:sequence select='1'/><xsl:sequence select='2'/></xsl:fork>", "<xsl:fork><xsl:for-each-group select='a' group-by='@k'><xsl:sequence select='.'/></xsl:for-each-group></xsl:fork>" })
            Assert.IsNull(CompileError(start + good + end), good);
    }

    [TestMethod]
    public void TestTypeHelpers()
    {
        Assert.IsTrue(XsltStreamability.IsWritingDescendantStep("//ITEM/TITLE"));
        Assert.IsTrue(XsltStreamability.IsWritingDescendantStep("a/descendant::b"));
        Assert.IsFalse(XsltStreamability.IsWritingDescendantStep("(a//b | c)"));
        Assert.IsFalse(XsltStreamability.IsWritingDescendantStep("a | b//c"));
        Assert.IsFalse(XsltStreamability.IsWritingDescendantStep("a[.//b]"));
        Assert.IsFalse(XsltStreamability.IsWritingDescendantStep("'//'"));
        Assert.IsFalse(XsltStreamability.IsWritingDescendantStep(null));
        Assert.IsTrue(XsltStreamability.IsPermittingNodes(null));
        Assert.IsTrue(XsltStreamability.IsPermittingManyNodes(null));
        Assert.IsNotNull(XsltStreamability.GetAdjustUsage(null));
    }
}
