// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using System.Text;
using Xena.XPath;
using Xena.Xslt.Streaming;

namespace Xena.Xslt.Tests.Streaming;

/// <summary>
/// Test class for accumulators over a streamed document: the values computed
/// while the document is read must equal those of the buffered computation.
/// Ported from go-xslt's <code>stream_acc_test.go</code>.
/// </summary>
[TestClass]
public sealed class StreamedAccumulatorTest
{
    private const string Base = "file:/streamed/";
    private static readonly string Sum = "<xsl:accumulator name='total' initial-value='0' streamable='yes'>" +
        "<xsl:accumulator-rule match='v/text()' select='$value + number(.)'/>" +
        "</xsl:accumulator>";
    private static readonly string Depth = "<xsl:accumulator name='depth' initial-value='0' streamable='yes'>" +
        "<xsl:accumulator-rule match='rec' phase='start' select='$value + 1'/>" +
        "<xsl:accumulator-rule match='rec' phase='end' select='$value - 1'/>" +
        "</xsl:accumulator>";
    private static readonly string Rules = "<xsl:mode streamable='yes'/>" +
        "<xsl:template match='rec'>(<xsl:value-of select=\"accumulator-after('total')\"/>)</xsl:template>";

    private static string Data(int records)
    {
        var sb = new StringBuilder("<data>\n");
        for (int i = 1; i <= records; ++i)
            sb.Append("  <rec id='r").Append(i).Append("'><v>").Append(i % 7).Append("</v></rec>\n");
        return sb.Append("</data>").ToString();
    }

    private static string SheetImpl(string decls, string body, string streamable, string use)
    {
        return XsltTestHelper.Sheet.Replace("<xsl:stylesheet ", "<xsl:stylesheet xml:base='" + Base + "' ") +
            "<xsl:output method='text'/>" +
            decls +
            "<xsl:template name='xsl:initial-template'><xsl:source-document href='d.xml' streamable='" +
            streamable +
            "' use-accumulators='" +
            use +
            "'>" +
            body +
            "</xsl:source-document></xsl:template>" +
            XsltTestHelper.End;
    }

    private static string Run(string sheet, string doc)
    {
        StreamedExecutionTest.MemoryResolver resolver = new StreamedExecutionTest.MemoryResolver().Add(Base + "d.xml", doc);
        return XsltCompiler.Compile(sheet, new XsltCompileOptions().SetStreamingClaim(true))
                                              .Transform(new XsltTransformRequest().SetResolver(resolver))
                                              .PrincipalSerialized;
    }

    private static void AssertCase(string name, string decls, string body, string use)
    {
        var doc = Data(30);
        var before = StreamedRun.StreamedRunCount;
        var streamed = Run(SheetImpl(decls + Rules, body, "yes", use), doc);
        Assert.AreEqual(1, StreamedRun.StreamedRunCount - before, name);
        var buffered = Run(SheetImpl(decls + Rules, body, "no", use), doc);
        Assert.AreEqual(1, StreamedRun.StreamedRunCount - before, name);
        Assert.AreEqual(buffered, streamed, name);
        Assert.IsFalse(streamed.Replace(",", "").Replace(";", "").IsEmpty, name);
    }

    [TestMethod]
    public void TestMatchesBufferedExecution()
    {
        AssertCase("accumulator-after per record", Sum, "<xsl:for-each select='/data/rec'><xsl:value-of select=\"accumulator-after('total')\"/>,</xsl:for-each>", "total");
        AssertCase("accumulator-before per record", Sum, "<xsl:for-each select='/data/rec'><xsl:value-of select=\"accumulator-before('total')\"/>,</xsl:for-each>", "total");
        AssertCase("start and end phase", Depth, "<xsl:for-each select='/data/rec'><xsl:value-of select=\"accumulator-after('depth')\"/>;</xsl:for-each>", "depth");
        AssertCase("inside an apply-templates rule", Sum, "<xsl:apply-templates select='/data/rec'/>", "total");
        // All applicable accumulators are computed, so a computed name is no
        // obstacle (go-xslt reads only the names it sees and falls back)
        AssertCase("computed accumulator name", Sum, "<xsl:for-each select='/data/rec'><xsl:value-of select=\"accumulator-after(concat('to', 'tal'))\"/>,</xsl:for-each>", "total");
        AssertCase("declared but unread", Sum, "<xsl:for-each select='/data/rec'><xsl:value-of select='v'/>,</xsl:for-each>", "total");
    }

    [TestMethod]
    public void TestAccumulatorReadsAnother()
    {
        // Declared first, reads the value of the later one at the same node
        var decls = "<xsl:accumulator name='dbl' initial-value='0' streamable='yes'>" +
            "<xsl:accumulator-rule match='rec' select=\"accumulator-before('cnt') * 2\"/>" +
            "</xsl:accumulator>" +
            "<xsl:accumulator name='cnt' initial-value='0' streamable='yes'>" +
            "<xsl:accumulator-rule match='rec' select='$value + 1'/>" +
            "</xsl:accumulator>";
        AssertCase("rule reading another accumulator", decls, "<xsl:for-each select='/data/rec'><xsl:value-of select=\"accumulator-before('dbl')\"/>,</xsl:for-each>", "dbl cnt");
        Assert.AreEqual("2,4,6,", Run(SheetImpl(decls, "<xsl:for-each select='/data/rec'><xsl:value-of select=\"accumulator-before('dbl')\"/>,</xsl:for-each>", "yes", "dbl cnt"), Data(3)));
    }

    [TestMethod]
    public void TestSnapshotKeepsValuesOfDroppedNode()
    {
        var before = StreamedRun.GetStreamedCount("iterate");
        AssertCase("snapshot carried to the next record", Sum, "<xsl:iterate select='/data/rec'><xsl:param name='prev' select='()'/>" +
            "<xsl:value-of select=\"$prev/accumulator-after('total')\"/>," +
            "<xsl:next-iteration><xsl:with-param name='prev' select='snapshot(.)'/></xsl:next-iteration></xsl:iterate>", "total");
        Assert.AreEqual(1, StreamedRun.GetStreamedCount("iterate") - before);
    }

    [TestMethod]
    public void TestNonStreamableAccumulatorRefused()
    {
        var decls = "<xsl:accumulator name='total' initial-value='0'>" +
            "<xsl:accumulator-rule match='v/text()' select='$value + number(.)'/>" +
            "</xsl:accumulator>";
        var body = "<xsl:for-each select='/data/rec'><xsl:value-of select=\"accumulator-after('total')\"/>,</xsl:for-each>";
        var before = StreamedRun.StreamedRunCount;
        try
        {
            Run(SheetImpl(decls, body, "yes", "total"), Data(5));
            Assert.Fail();
        }
        catch (XPathException ex)
        {
            Assert.AreEqual("XTDE3362", ex.Code, ex.Message);
        }
        Assert.AreEqual(0, StreamedRun.StreamedRunCount - before);
    }

    [TestMethod]
    public void TestAccumulatorSeesSkippedSubtrees()
    {
        var doc = "<data>\n  <meta><tag/><tag/><tag/></meta>\n  <rec id='r1'><v>1</v></rec>\n" +
            "  <other><tag/><tag/></other>\n  <rec id='r2'><v>2</v></rec>\n</data>";
        var decls = "<xsl:accumulator name='tags' initial-value='0' streamable='yes'>" +
            "<xsl:accumulator-rule match='tag' select='$value + 1'/>" +
            "</xsl:accumulator>";
        var body = "<xsl:for-each select='/data/rec'><xsl:value-of select='@id'/>=<xsl:value-of select=\"accumulator-before('tags')\"/>;</xsl:for-each>";
        var before = StreamedRun.StreamedRunCount;
        Assert.AreEqual("r1=3;r2=5;", Run(SheetImpl(decls, body, "yes", "tags"), doc));
        Assert.AreEqual(1, StreamedRun.StreamedRunCount - before);
        Assert.AreEqual("r1=3;r2=5;", Run(SheetImpl(decls, body, "no", "tags"), doc));
    }
}
