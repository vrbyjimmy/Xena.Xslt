// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using System.Globalization;
using System.Text;
using Xena.XPath;
using Xena.XPath.Context;
using Xena.XPath.Xdm;
using Xena.Xslt.Streaming;

namespace Xena.Xslt.Tests.Streaming;

/// <summary>
/// Test class for the streamed execution (StreamedRun): every body
/// shape the dispatcher streams must give the output of the buffered
/// execution, and the test checks which of the two ran. Ported from go-xslt's
/// <code>stream_exec_test.go</code> and <code>stream_exec_spec_test.go</code>.
/// </summary>
[TestClass]
public sealed class StreamedExecutionTest
{
    /// <summary>Records the template rules entered and left.</summary>
    private sealed class RecordingTraceListener(List<string> events) : IXsltTraceListener
    {
        public void OnTemplateRuleEnter(XsltTraceTemplate template, IXdmItem contextItem)
        {
            var streamed = contextItem is IXdmNode node &&
                node.Root is XdmDocumentNode doc &&
                doc.IsStreamed;
            events.Add("+" + template.MatchPattern + (streamed ? " streamed" : ""));
        }

        public void OnTemplateRuleLeave(XsltTraceTemplate template, IXdmItem contextItem)
        {
            events.Add("-" + template.MatchPattern);
        }
    }

    /// <summary>Serves documents from memory, read in full or streamed.</summary>
    internal sealed class MemoryResolver : IResourceResolver
    {
        private readonly Dictionary<string, string> docs = new();

        internal MemoryResolver Add(string uri, string xml)
        {
            this.docs[uri] = xml;
            return this;
        }

        public IXdmNode? ResolveDocument(ResourceUri uri)
        {
            if (!this.docs.TryGetValue(uri.AbsoluteUri, out var xml))
            {
                return null;
            }

            try
            {
                return XdmParser.Parse(xml, false, uri.AbsoluteUri);
            }
            catch (System.Xml.XmlException)
            {
                return null;
            }
        }

        public string? ResolveText(ResourceUri uri, string? encoding)
        {
            return this.docs.GetValueOrDefault(uri.AbsoluteUri);
        }

        public XdmStreamReader? OpenDocumentStream(ResourceUri uri, Func<XdmQName, bool>? stripWhitespace)
        {
            if (!this.docs.TryGetValue(uri.AbsoluteUri, out var xml))
            {
                return null;
            }

            return XdmStreamReader.Open(new MemoryStream(Encoding.UTF8.GetBytes(xml)), uri.AbsoluteUri, stripWhitespace);
        }
    }

    private const string Base = "file:/streamed/";

    private static string Data(int records)
    {
        var sb = new StringBuilder("<?xml version='1.0'?>\n<data id='d'>\n");
        for (int i = 1; i <= records; ++i)
            sb.Append("  <rec id='r")
                  .Append(i)
                  .Append("'><v>")
                  .Append(i % 7)
                  .Append("</v><pad>xxxxxxxx</pad></rec>\n");
        sb.Append("</data>\n");
        return sb.ToString();
    }

    /// <summary>Records with a group attribute (four records each) and a start mark.</summary>
    private static string GroupData(int records)
    {
        var sb = new StringBuilder("<?xml version='1.0'?>\n<data id='d'>\n  <meta n='1'/>\n");
        for (int i = 1; i <= records; ++i)
        {
            sb.Append("  <rec id='r").Append(i).Append("' g='").Append(i / 4).Append("'");
            if (i % 5 == 1)
                sb.Append(" s='1'");
            sb.Append("><v>").Append(i % 7).Append("</v></rec>\n");
        }
        sb.Append("  <meta n='2'/>\n</data>\n");
        return sb.ToString();
    }

    private static string SheetImpl(string decls, string body)
    {
        return XsltTestHelper.Sheet.Replace("<xsl:stylesheet ", "<xsl:stylesheet exclude-result-prefixes='xs' xml:base='" + Base + "' ") +
            "<xsl:output method='xml' omit-xml-declaration='yes'/>" +
            decls +
            "<xsl:template name='xsl:initial-template'><xsl:source-document href='d.xml' streamable='yes'>" +
            body +
            "</xsl:source-document></xsl:template>" +
            XsltTestHelper.End;
    }

    private static string Run(string sheet, MemoryResolver resolver, bool streaming)
    {
        var options = new XsltCompileOptions().SetStreamingClaim(streaming);
        return XsltCompiler.Compile(sheet, options)
                                              .Transform(new XsltTransformRequest().SetResolver(resolver))
                                              .PrincipalSerialized;
    }

    private static void AssertCase(string name, string doc, string decls, string body, string? expected, bool streamed, string? streamedKind)
    {
        var resolver = new MemoryResolver().Add(Base + "d.xml", doc);
        var sheet = SheetImpl(decls, body);
        var buffered = Run(sheet, resolver, false);
        var before = StreamedRun.StreamedRunCount;
        var kindBefore = streamedKind == null ? 0 : StreamedRun.GetStreamedCount(streamedKind);
        var streamedText = Run(sheet, resolver, true);
        var runs = StreamedRun.StreamedRunCount - before;
        Assert.AreEqual(buffered, streamedText, name);
        if (expected != null)
            Assert.AreEqual(expected, streamedText, name);
        Assert.AreEqual(streamed ? 1 : 0, runs, name + ": streamed");
        if (streamedKind != null)
            Assert.AreEqual(1, StreamedRun.GetStreamedCount(streamedKind) - kindBefore, name + ": streamed by " + streamedKind);
    }

    private static void AssertCase(string name, string decls, string body, string? expected, bool streamed)
    {
        AssertCase(name, Data(50), decls, body, expected, streamed, null);
    }

    [TestMethod]
    public void TestMatchesBufferedExecution()
    {
        var rules = "<xsl:mode streamable='yes'/>" +
            "<xsl:template match='rec'>(<xsl:value-of select='@id'/>=<xsl:value-of select='v'/>)</xsl:template>" +
            "<xsl:mode name='p' streamable='yes'/>" +
            "<xsl:template match='rec' mode='p'>[<xsl:value-of select='position()'/>]</xsl:template>";
        AssertCase("for-each", "", "<xsl:for-each select='/data/rec'><xsl:value-of select='v'/>,</xsl:for-each>", null, true);
        AssertCase("for-each with position", "", "<xsl:for-each select='/data/rec'><xsl:if test='v = 3'>[<xsl:value-of select='position()'/>:<xsl:value-of select='@id'/>]</xsl:if></xsl:for-each>", null, true);
        AssertCase("wildcard step", "", "<xsl:for-each select='*/rec'><xsl:value-of select='v'/></xsl:for-each>", null, true);
        AssertCase("relative path", "", "<xsl:for-each select='data/rec'><xsl:value-of select='v'/></xsl:for-each>", null, true);
        AssertCase("wrapper", "", "<out><xsl:for-each select='/data/rec'><xsl:value-of select='v'/></xsl:for-each></out>", null, true);
        AssertCase("literal element inside the record", "", "<out><xsl:for-each select='/data/rec'><item id='{@id}' v='{v}'/></xsl:for-each></out>", null, true);
        AssertCase("climbing to the retained ancestor", "", "<xsl:for-each select='/data/rec'><xsl:value-of select='../@id'/>.</xsl:for-each>", null, true);
        AssertCase("top-level copy-of", "", "<xsl:copy-of select='/data/rec'/>", null, true);
        AssertCase("apply-templates", rules, "<xsl:apply-templates select='/data/rec'/>", null, true);
        AssertCase("apply-templates with position", rules, "<xsl:apply-templates select='/data/rec' mode='p'/>", null, true);

        // Not guaranteed streamable, or not a shape the dispatcher runs: buffered
        AssertCase("absolute path in the body", "", "<xsl:for-each select='/data/rec'><xsl:value-of select='count(/data/rec)'/></xsl:for-each>", null, false);
        // Two consuming operands (section 19.8.1)
        AssertCase("copy-of filtered in a record", "", "<xsl:for-each select='/data/rec'><xsl:if test='v = 0'><xsl:copy-of select='.'/></xsl:if></xsl:for-each>", null, false);
        AssertCase("last()", "", "<xsl:for-each select='/data/rec'><xsl:if test='position() = last()'>L<xsl:value-of select='@id'/></xsl:if></xsl:for-each>", null, false);
        AssertCase("preceding-sibling", "", "<xsl:for-each select='/data/rec'><xsl:value-of select='count(preceding-sibling::rec)'/>,</xsl:for-each>", null, false);
        AssertCase("sort", "", "<xsl:for-each select='/data/rec'><xsl:sort select='v'/><xsl:value-of select='v'/></xsl:for-each>", null, false);
        AssertCase("descendant path", "", "<xsl:for-each select='//rec'><xsl:value-of select='v'/></xsl:for-each>", null, false);
        AssertCase("positional predicate", "", "<xsl:for-each select='/data/rec[1]'><xsl:value-of select='@id'/></xsl:for-each>", null, false);
        AssertCase("wrapper attribute reading the document", "", "<out n='{count(*)}'><xsl:for-each select='/data/rec'><xsl:value-of select='v'/></xsl:for-each></out>", null, false);
        AssertCase("two consumers", "", "<xsl:for-each select='/data/rec'><xsl:value-of select='v'/></xsl:for-each><xsl:for-each select='/data/rec'><xsl:value-of select='@id'/></xsl:for-each>", null, false);
        AssertCase("apply-templates with a parameter", "<xsl:mode streamable='yes'/><xsl:template match='rec'><xsl:param name='sep'/><xsl:value-of select='v, $sep' separator=''/></xsl:template>", "<xsl:apply-templates select='data/rec'><xsl:with-param name='sep' select=\"'!'\"/></xsl:apply-templates>", null, false);
    }

    [TestMethod]
    public void TestIterate()
    {
        var doc = Data(50);
        AssertCase("iterate with parameters and xsl:on-completion", doc, "", "<xsl:iterate select='data/rec'><xsl:param name='s' select='0'/><xsl:param name='n' select='0'/>" +
            "<xsl:on-completion><t s='{$s}' n='{$n}'/></xsl:on-completion>" +
            "<xsl:value-of select='position()'/>," +
            "<xsl:next-iteration><xsl:with-param name='s' select='$s + xs:integer(v)'/><xsl:with-param name='n' select='$n + 1'/></xsl:next-iteration>" +
            "</xsl:iterate>", null, true, "iterate");
        AssertCase("iterate with xsl:break", doc, "", "<out><xsl:iterate select='data/rec'><xsl:param name='s' select='0'/>" +
            "<xsl:on-completion>never</xsl:on-completion>" +
            "<xsl:choose><xsl:when test='$s gt 30'><xsl:break select='string(@id)'/></xsl:when>" +
            "<xsl:otherwise><xsl:next-iteration><xsl:with-param name='s' select='$s + xs:integer(v)'/></xsl:next-iteration></xsl:otherwise></xsl:choose>" +
            "</xsl:iterate></out>", "<out>r12</out>", true, "iterate");
        AssertCase("iterate without records", doc, "", "<xsl:iterate select='data/none'><xsl:param name='s' select='0'/><xsl:on-completion select='$s'/>x</xsl:iterate>", "0", true, "iterate");
    }

    [TestMethod]
    public void TestGrouping()
    {
        var doc = GroupData(30);
        var body = "<g n='{position()}' ids='{current-group()/@id}'/>";
        AssertCase("group-adjacent", doc, "", "<xsl:for-each-group select='data/rec' group-adjacent='@g'><g k='{current-grouping-key()}' n='{position()}' ids='{current-group()/@id}'/></xsl:for-each-group>", null, true, "for-each-group");
        AssertCase("group-starting-with", doc, "", "<xsl:for-each-group select='data/rec' group-starting-with='rec[@s]'>" + body + "</xsl:for-each-group>", null, true, "for-each-group");
        AssertCase("group-ending-with", doc, "", "<xsl:for-each-group select='data/rec' group-ending-with='*[@s]'>" + body + "</xsl:for-each-group>", null, true, "for-each-group");
        AssertCase("group copied", doc, "", "<out><xsl:for-each-group select='data/rec' group-adjacent='@g'><xsl:copy-of select='current-group()'/></xsl:for-each-group></out>", null, true, "for-each-group");
        AssertCase("group climbing", doc, "", "<xsl:for-each-group select='data/rec' group-adjacent='@g'><xsl:value-of select='../@id'/></xsl:for-each-group>", null, true, "for-each-group");
        AssertCase("group-by inside xsl:fork", doc, "", "<xsl:fork><xsl:for-each-group select='data/rec' group-by='@g mod 3'><g k='{current-grouping-key()}' n='{position()}' ids='{current-group()/@id}'/></xsl:for-each-group></xsl:fork>", null, true, "fork");
        // Not streamed: group-by outside xsl:fork, sorted groups
        AssertCase("group-by", doc, "", "<xsl:for-each-group select='data/rec' group-by='@g'><xsl:value-of select='current-grouping-key()'/></xsl:for-each-group>", null, false, null);
        AssertCase("sorted groups", doc, "", "<xsl:for-each-group select='data/rec' group-adjacent='@g'><xsl:sort select='current-grouping-key()' order='descending'/><xsl:value-of select='current-grouping-key()'/></xsl:for-each-group>", null, false, null);
    }

    [TestMethod]
    public void TestFork()
    {
        var doc = GroupData(30);
        AssertCase("fork over one path", doc, "", "<out><xsl:fork><xsl:sequence><xsl:for-each select='data/rec'><xsl:value-of select='@id'/></xsl:for-each></xsl:sequence>" +
            "<xsl:sequence><xsl:iterate select='data/rec'><xsl:param name='s' select='0'/><xsl:on-completion><sum><xsl:value-of select='$s'/></sum></xsl:on-completion>" +
            "<xsl:next-iteration><xsl:with-param name='s' select='$s + xs:integer(v)'/></xsl:next-iteration></xsl:iterate></xsl:sequence></xsl:fork></out>", null, true, "fork");
        AssertCase("fork over two paths", doc, "", "<out><xsl:fork><xsl:sequence><xsl:copy-of select='data/meta'/></xsl:sequence>" +
            "<xsl:sequence><xsl:for-each-group select='data/rec' group-starting-with='rec[@s]'><g ids='{current-group()/@id}'/></xsl:for-each-group></xsl:sequence>" +
            "<xsl:sequence><xsl:iterate select='data/rec'><xsl:if test='@id = \"r3\"'><xsl:break select='string(@id)'/></xsl:if></xsl:iterate></xsl:sequence></xsl:fork></out>", null, true, "fork");
        // Not streamed: a record of one prong contains the records of another
        AssertCase("fork over nested paths", doc, "", "<xsl:fork><xsl:sequence><xsl:copy-of select='data'/></xsl:sequence><xsl:sequence><xsl:for-each select='data/rec'><xsl:value-of select='@id'/></xsl:for-each></xsl:sequence></xsl:fork>", null, false, null);
    }

    [TestMethod]
    public void TestPredicatesAndWrappers()
    {
        var doc = GroupData(30);
        AssertCase("predicate on the record step", doc, "", "<xsl:for-each select=\"data/rec[@s or @id = 'r4']\"><xsl:value-of select='position(), @id' separator=':'/>,</xsl:for-each>", null, true, "for-each");
        AssertCase("predicate on an inner step", doc, "", "<xsl:for-each select=\"*[@id = 'd']/rec[exists(@s)]\"><xsl:value-of select='@id'/></xsl:for-each>", null, true, "for-each");
        AssertCase("predicate rejecting every record", doc, "", "<xsl:for-each select=\"*[@id = 'x']/rec\"><xsl:value-of select='@id'/></xsl:for-each>", "", true, "for-each");
        AssertCase("predicate with a variable", doc, "<xsl:variable name='want' select=\"'r7'\"/><xsl:mode streamable='yes'/><xsl:template match='rec'><xsl:value-of select='@id'/></xsl:template>", "<xsl:apply-templates select='data/rec[@id = $want]'/>", null, true, "apply-templates");
        AssertCase("wrapper with attribute value templates", doc, "<xsl:param name='p' select='3'/>", "<out a='{$p * 2}' b='x{name()}y' c='{local-name(.)}'><xsl:for-each select='data/rec'><xsl:value-of select='@id'/></xsl:for-each></out>", null, true, "for-each");
        // Not streamed: a predicate reading the content, a numeric predicate
        AssertCase("predicate reading the record", doc, "", "<xsl:for-each select='data/rec[v = 3]'><xsl:value-of select='@id'/></xsl:for-each>", null, false, null);
        AssertCase("numeric predicate", doc, "<xsl:variable name='i' select='2'/>", "<xsl:for-each select='data/rec[$i]'><xsl:value-of select='@id'/></xsl:for-each>", null, false, null);
    }

    private static string MergeSheet(string sources, string action)
    {
        return XsltTestHelper.Sheet.Replace("<xsl:stylesheet ", "<xsl:stylesheet exclude-result-prefixes='xs' xml:base='" + Base + "' ") +
            "<xsl:output method='xml' omit-xml-declaration='yes'/>" +
            "<xsl:template name='xsl:initial-template'><out><xsl:merge>" +
            sources +
            "<xsl:merge-action>" +
            action +
            "</xsl:merge-action></xsl:merge></out></xsl:template>" +
            XsltTestHelper.End;
    }

    [TestMethod]
    public void TestMerge()
    {
        var resolver = new MemoryResolver().Add(Base + "a.xml", "<log><e t='1' v='a1'/><e t='3' v='a3'/><e t='3' v='a3b'/><e t='7' v='a7'/></log>")
                                                                                                                    .Add(Base + "b.xml", "<log><e t='2' v='b2'/><e t='3' v='b3'/><x/><e t='9' v='b9'/></log>")
                                                                                                                    .Add(Base + "c.xml", "<log><e t='0' v='c0'/><e t='7' v='c7'/></log>");
        var action = "<g k='{current-merge-key()}' n='{position()}' v='{current-merge-group()!@v}' a='{count(current-merge-group(\"A\"))}'/>";
        string[][] cases = [ [ "two streamed sources",
            "<xsl:merge-source name='A' for-each-source=\"'a.xml'\" streamable='yes' select='log/e'><xsl:merge-key select='xs:integer(@t)'/></xsl:merge-source>" +
            "<xsl:merge-source name='B' for-each-source=\"'b.xml', 'c.xml'\" streamable='yes' select='log/e'><xsl:merge-key select='xs:integer(@t)'/></xsl:merge-source>",
            "1" ],
                                                                    [ "a streamed and a buffered source",
                                                                        "<xsl:merge-source name='A' for-each-source=\"'a.xml'\" streamable='yes' select='log/e'><xsl:merge-key select='xs:integer(@t)'/></xsl:merge-source>" +
                                                                        "<xsl:merge-source name='B' for-each-item=\"doc('b.xml')\" select='log/e'><xsl:merge-key select='xs:integer(@t)'/></xsl:merge-source>",
                                                                        "1" ],
                                                                    [ "a streamed source with a predicate",
                                                                        "<xsl:merge-source name='A' for-each-source=\"'a.xml', 'c.xml'\" streamable='yes' select=\"log/e[@v != 'a3b']\"><xsl:merge-key select='xs:integer(@t)' order='ascending'/></xsl:merge-source>",
                                                                        "1" ] ];
        foreach (var @case in cases)
        {
            var sheet = MergeSheet(@case[1], action);
            var buffered = Run(sheet, resolver, false);
            var caseBefore = StreamedRun.GetStreamedCount("merge");
            Assert.AreEqual(buffered, Run(sheet, resolver, true), @case[0]);
            Assert.AreEqual(long.Parse(@case[2]), StreamedRun.GetStreamedCount("merge") - caseBefore, @case[0]);
        }
        // Not sorted: XTDE2220 while reading
        var unsorted = MergeSheet("<xsl:merge-source for-each-source=\"'b.xml'\" streamable='yes' select='log/e'><xsl:merge-key select='string(@v)' order='descending'/></xsl:merge-source>", "<xsl:value-of select='current-merge-key()'/>");
        try
        {
            Run(unsorted, resolver, true);
            Assert.Fail();
        }
        catch (XPathException ex)
        {
            Assert.AreEqual("XTDE2220", ex.Code);
        }
        // fn:last in the merge action: buffered
        var last = MergeSheet("<xsl:merge-source for-each-source=\"'a.xml'\" streamable='yes' select='log/e'><xsl:merge-key select='xs:integer(@t)'/></xsl:merge-source>", "<xsl:value-of select='position(), last()' separator='/'/>,");
        var before = StreamedRun.GetStreamedCount("merge");
        Assert.AreEqual("<out>1/3,2/3,3/3,</out>", Run(last, resolver, true));
        Assert.AreEqual(0, StreamedRun.GetStreamedCount("merge") - before);
    }

    [TestMethod]
    public void TestSpecBodies()
    {
        var doc = "<data><rec id='r1'><v>1</v></rec><rec id='r2'><v>2</v></rec><rec id='r3'><v>3</v></rec></data>";
        var resolver = new MemoryResolver().Add(Base + "d.xml", doc);
        string[][] cases = [ [ "<xsl:for-each select='data/rec'><e><xsl:attribute name='id' select='@id'/><xsl:comment select='@id'/><xsl:processing-instruction name='p' select='@id'/><xsl:value-of select='v'/></e></xsl:for-each>",
            "<e id=\"r1\"><!--r1--><?p r1?>1</e><e id=\"r2\"><!--r2--><?p r2?>2</e><e id=\"r3\"><!--r3--><?p r3?>3</e>" ],
                                                                    [ "<xsl:for-each select='data/rec'><xsl:element name=\"{'x' || @id}\"><xsl:copy><xsl:value-of select='v'/></xsl:copy></xsl:element></xsl:for-each>",
                                                                        "<xr1><rec>1</rec></xr1><xr2><rec>2</rec></xr2><xr3><rec>3</rec></xr3>" ],
                                                                    [ "<xsl:for-each select='data/rec'><xsl:variable name='id' select='string(@id)'/><xsl:choose><xsl:when test=\"$id = 'r2'\"><xsl:sequence select='string(v)'/></xsl:when><xsl:otherwise>-</xsl:otherwise></xsl:choose></xsl:for-each>",
                                                                        "-2-" ],
                                                                    [ "<xsl:copy-of select='data/rec/v'/>", "<v>1</v><v>2</v><v>3</v>" ] ];
        foreach (var @case in cases)
        {
            var before = StreamedRun.StreamedRunCount;
            Assert.AreEqual(@case[1], Run(SheetImpl("", @case[0]), resolver, true), @case[0]);
            Assert.AreEqual(1, StreamedRun.StreamedRunCount - before, @case[0]);
        }
    }

    [TestMethod]
    public void TestRecordsAreStripped()
    {
        var resolver = new MemoryResolver().Add(Base + "s.xml", "<data>\n <rec> <v>1</v> </rec>\n <rec> <v>2</v> </rec>\n</data>")
                                                                                                                    .Add(Base + "p.xml", "<data xml:space=\"preserve\">\n <rec> <v>1</v> </rec>\n <rec> <v>2</v> </rec>\n</data>");
        foreach (var @case in new[] { new[] { "s.xml", "11" }, new[] { "p.xml", "33" } })
        {
            var sheet = XsltTestHelper.Sheet.Replace("<xsl:stylesheet ", "<xsl:stylesheet exclude-result-prefixes='xs' xml:base='" + Base + "' ") +
                "<xsl:output method='text'/><xsl:strip-space elements='*'/>" +
                "<xsl:template name='xsl:initial-template'><xsl:source-document href='" +
                @case[0] +
                                                        "' streamable='yes'><xsl:for-each select='data/rec'><xsl:value-of select='count(node())'/></xsl:for-each></xsl:source-document></xsl:template>" +
                                                            XsltTestHelper.End;
            var before = StreamedRun.StreamedRunCount;
            Assert.AreEqual(@case[1], Run(sheet, resolver, true));
            Assert.AreEqual(1, StreamedRun.StreamedRunCount - before);
        }
    }

    private static string RunInitialMode(string sheet, MemoryResolver resolver, bool streaming)
    {
        var options = new XsltCompileOptions().SetStreamingClaim(streaming);
        return XsltCompiler.Compile(sheet, options)
                                              .Transform(new XsltTransformRequest().SetResolver(resolver).SetStreamedSourceUri(Base + "d.xml"))
                                              .PrincipalSerialized;
    }

    [TestMethod]
    public void TestStreamableInitialMode()
    {
        var resolver = new MemoryResolver().Add(Base + "d.xml", Data(20));
        string[][] cases = [ [ "<xsl:template match='/'><out><xsl:for-each select='data/rec'><xsl:value-of select='v'/></xsl:for-each></out></xsl:template>",
            "1" ],
                                                                    [ "<xsl:template match='/'><xsl:apply-templates select='data/rec'/></xsl:template>" +
                                                                        "<xsl:template match='rec'>[<xsl:value-of select='position(), @id' separator=':'/>]</xsl:template>",
                                                                        "1" ],
                                                                    [ "<xsl:template match='/'><xsl:apply-templates/></xsl:template>" +
                                                                        "<xsl:template match='data'><xsl:value-of select='count(rec)'/></xsl:template>",
                                                                        "1" ],
                                                                    // Two consumers: the source is read in full
                                                                    [ "<xsl:template match='/'><xsl:value-of select='count(data/rec)'/>|<xsl:value-of select='data/@id'/></xsl:template>",
                                                                        "0" ],
                                                                    // No template rule for the document node
                                                                    [ "<xsl:template match='rec'><xsl:value-of select='v'/></xsl:template>", "0" ] ];
        foreach (var @case in cases)
        {
            var sheet = XsltTestHelper.Sheet.Replace("<xsl:stylesheet ", "<xsl:stylesheet exclude-result-prefixes='xs' ") +
                "<xsl:output method='xml' omit-xml-declaration='yes'/><xsl:mode streamable='yes'/>" +
                @case[0] +
                                                        XsltTestHelper.End;
            var buffered = RunInitialMode(sheet, resolver, false);
            var before = StreamedRun.StreamedRunCount;
            Assert.AreEqual(buffered, RunInitialMode(sheet, resolver, true), @case[0]);
            Assert.AreEqual(long.Parse(@case[1]), StreamedRun.StreamedRunCount - before, @case[0]);
        }
    }

    [TestMethod]
    public void TestTraceListener()
    {
        var resolver = new MemoryResolver().Add(Base + "d.xml", Data(3));
        var sheet = XsltTestHelper.Sheet.Replace("<xsl:stylesheet ", "<xsl:stylesheet exclude-result-prefixes='xs' ") +
            "<xsl:output method='text'/><xsl:mode streamable='yes'/>" +
            "<xsl:template match='/'><xsl:apply-templates select='data/rec'/></xsl:template>" +
            "<xsl:template match='rec'>[<xsl:value-of select='@id'/>]</xsl:template>" +
            XsltTestHelper.End;
        var events = new List<string>();
        var trace = new RecordingTraceListener(events);
        var before = StreamedRun.StreamedRunCount;
        var result = XsltCompiler.Compile(sheet, new XsltCompileOptions().SetStreamingClaim(true))
                                                                              .Transform(new XsltTransformRequest().SetResolver(resolver)
                                                                                                                                                            .SetStreamedSourceUri(Base + "d.xml")
                                                                                                                                                            .SetTraceListener(trace))
                                                                              .PrincipalSerialized;
        Assert.AreEqual("[r1][r2][r3]", result);
        Assert.AreEqual(1, StreamedRun.StreamedRunCount - before);
        // The templates applied to the streamed records are reported like others
        Assert.AreEqual("[+/ streamed, +rec streamed, -rec, +rec streamed, -rec, +rec streamed, -rec, -/]", "[" + string.Join(", ", events) + "]");
    }

    [TestMethod]
    public void TestKeyIsRefused()
    {
        var resolver = new MemoryResolver().Add(Base + "d.xml", Data(5));
        // The key is reached through a stylesheet function, which the analysis
        // does not look into
        var sheet = SheetImpl("<xsl:key name='k' match='rec' use='@id'/>" +
            "<xsl:function name='f:k' xmlns:f='urn:f'><xsl:param name='n' as='node()'/><xsl:sequence select=\"count(key('k', 'r1', root($n)))\"/></xsl:function>", "<xsl:for-each select='data/rec' xmlns:f='urn:f'><xsl:value-of select='f:k(.)'/></xsl:for-each>");
        try
        {
            Run(sheet, resolver, true);
            // Not streamed at all is acceptable too
        }
        catch (XPathException ex)
        {
            Assert.AreEqual("XTSE3430", ex.Code, ex.Message);
        }
    }

    [TestMethod]
    public void TestCurrentGroupAbsentInCalledTemplate()
    {
        var resolver = new MemoryResolver().Add(Base + "d.xml", Data(6));
        var sheet = SheetImpl("<xsl:template name='cgk'><xsl:try><xsl:value-of select='current-grouping-key()'/>" +
            "<xsl:catch errors='*:XTDE1071'>#absent#</xsl:catch></xsl:try>,</xsl:template>", "<xsl:fork><xsl:for-each-group select='data/rec' group-by='v mod 2'><xsl:call-template name='cgk'/></xsl:for-each-group></xsl:fork>");
        // XSLT 3.0 section 14.2.2: absent inside a declared-streamable construct
        Assert.AreEqual("#absent#,#absent#,", Run(sheet, resolver, true));
        // A processor without the streaming claim keeps the dynamic scope
        Assert.AreEqual("1,0,", Run(sheet, resolver, false));
    }

    [TestMethod]
    public void TestGlobalVariablesWithoutFocus()
    {
        var sheet = XsltTestHelper.Sheet +
            "<xsl:output method='text'/><xsl:mode streamable='yes'/>" +
            "<xsl:variable name='v' select='exists(.)'/>" +
            "<xsl:template match='/'><xsl:value-of select='$v'/></xsl:template>" +
            XsltTestHelper.End;
        var request = new XsltTransformRequest().SetGlobalContextItem(XsltTestHelper.Parse("<a/>"))
                                                                                                                                          .SetSourceStreamed(true);
        try
        {
            XsltCompiler.Compile(sheet, new XsltCompileOptions().SetStreamingClaim(true)).Transform(request);
            Assert.Fail();
        }
        catch (XPathException ex)
        {
            Assert.AreEqual("XPDY0002", ex.Code);
        }
        // Without the streaming claim the variable has the global context item
        Assert.AreEqual("true", XsltCompiler.Compile(sheet, new XsltCompileOptions()).Transform(request).PrincipalSerialized);
    }

    /// <summary>
    /// What stands after the document element of a streamed document is read too: only comments,
    /// processing instructions and white space may (XML 1.0 production 1 and 27), so a second element,
    /// a CDATA section or a character reference there make the document not well-formed, for
    /// xsl:source-document and for the principal source. Ported from go-xslt (TestNotWellFormed).
    /// </summary>
    [TestMethod]
    public void TestStreamedDocumentEndsWellFormed()
    {
        var body = "<xsl:for-each select='a'><xsl:value-of select='name()'/></xsl:for-each>";
        var modeSheet = XsltTestHelper.Sheet +
            "<xsl:output method='text'/><xsl:mode streamable='yes'/><xsl:template match='/'>" +
            body +
            "</xsl:template>" +
            XsltTestHelper.End;
        // The well-formed neighbour is streamed
        var good = new MemoryResolver().Add(Base + "d.xml", "<a/><!--b--><?c?> ");
        var before = StreamedRun.StreamedRunCount;
        Assert.AreEqual("a", Run(SheetImpl("", body), good, true));
        Assert.AreEqual("a", RunInitialMode(modeSheet, good, true));
        Assert.AreEqual(2, StreamedRun.StreamedRunCount - before);
        foreach (var xml in new string[] { "<a/><b/>", "<a/><![CDATA[]]>", "<a/> &#32;" })
        {
            var resolver = new MemoryResolver().Add(Base + "d.xml", xml);
            try
            {
                Run(SheetImpl("", body), resolver, true);
                Assert.Fail(xml);
            }
            catch (XPathException ex)
            {
                Assert.AreEqual("FODC0002", ex.Code, xml);
            }
            try
            {
                RunInitialMode(modeSheet, resolver, true);
                Assert.Fail(xml);
            }
            catch (XPathException ex)
            {
                Assert.AreEqual("FODC0002", ex.Code, xml);
            }
        }
    }
}
