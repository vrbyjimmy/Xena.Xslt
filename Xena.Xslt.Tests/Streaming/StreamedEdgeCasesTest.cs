// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using System.Text;
using Xena.XPath;
using Xena.XPath.Context;
using Xena.XPath.Value;
using Xena.XPath.Xdm;
using Xena.Xslt.Streaming;

namespace Xena.Xslt.Tests.Streaming;

/// <summary>
/// Cases of the streamed execution beyond those of phoxtrot: a supplied initial match selection with a streamed principal
/// source, the stream of the principal source closed when the run fails before reading it, the accumulators of the initial mode
/// when the principal source is read in full, the streaming claim of fn:transform, fn:last in a named template or attribute set
/// used by a streamed merge action, and global variables when the source given by its URI is not streamed.
/// </summary>
[TestClass]
public sealed class StreamedEdgeCasesTest
{
    private const string Base = "file:///edge/";

    private const string Doc = "<data><rec id='r1'/><rec id='r2'/><rec id='r3'/></data>";

    /// <summary>Serves documents from memory; streams them unless told not to, and counts the streams not yet disposed.</summary>
    private sealed class TrackingResolver(bool streams) : IResourceResolver
    {
        private readonly Dictionary<string, string> docs = new();

        public int OpenStreams { get; set; }

        public TrackingResolver Add(string uri, string xml)
        {
            this.docs[uri] = xml;
            return this;
        }

        public IXdmNode? ResolveDocument(ResourceUri uri)
        {
            return this.docs.TryGetValue(uri.AbsoluteUri, out var xml) ? XdmParser.Parse(xml, false, uri.AbsoluteUri) : null;
        }

        public string? ResolveText(ResourceUri uri, string? encoding) => this.docs.GetValueOrDefault(uri.AbsoluteUri);

        public XdmStreamReader? OpenDocumentStream(ResourceUri uri, Func<XdmQName, bool>? stripWhitespace)
        {
            if (!streams || !this.docs.TryGetValue(uri.AbsoluteUri, out var xml))
            {
                return null;
            }

            this.OpenStreams++;
            return XdmStreamReader.Open(new TrackingStream(Encoding.UTF8.GetBytes(xml), this), uri.AbsoluteUri, stripWhitespace);
        }
    }

    private sealed class TrackingStream(byte[] bytes, TrackingResolver owner) : MemoryStream(bytes)
    {
        private bool disposed;

        protected override void Dispose(bool disposing)
        {
            if (!this.disposed)
            {
                this.disposed = true;
                owner.OpenStreams--;
            }

            base.Dispose(disposing);
        }
    }

    private static string ModeSheet(string decls, string rules)
    {
        return XsltTestHelper.Sheet + "<xsl:output method='text'/><xsl:mode streamable='yes'/>" + decls + rules + XsltTestHelper.End;
    }

    /// <summary>A supplied initial match selection is applied as it is, also when the principal source is given by its URI.</summary>
    [TestMethod]
    public void TestInitialMatchSelectionWinsOverStreamedSource()
    {
        var sheet = ModeSheet("", "<xsl:template match='/'><xsl:for-each select='data/rec'><xsl:value-of select='@id'/></xsl:for-each></xsl:template>");
        var resolver = new TrackingResolver(true).Add(Base + "d.xml", Doc);
        var other = XdmParser.Parse("<data><rec id='x'/></data>");
        var before = StreamedRun.StreamedRunCount;
        var result = XsltCompiler.Compile(sheet, new XsltCompileOptions().SetStreamingClaim(true))
            .Transform(new XsltTransformRequest().SetResolver(resolver).SetStreamedSourceUri(Base + "d.xml").SetInitialMatchSelection(XdmSequence.Of(other)))
            .PrincipalSerialized;
        Assert.AreEqual("x", result);
        Assert.AreEqual(0, StreamedRun.StreamedRunCount - before);
        Assert.AreEqual(0, resolver.OpenStreams);
    }

    /// <summary>The stream of the principal source is closed when the run fails before it reads it.</summary>
    [TestMethod]
    public void TestStreamClosedWhenTheRunFailsEarly()
    {
        var sheet = ModeSheet("", "<xsl:template match='/'><xsl:for-each select='data/rec'><xsl:value-of select='@id'/></xsl:for-each></xsl:template>");
        var resolver = new TrackingResolver(true).Add(Base + "d.xml", Doc);
        var exec = XsltCompiler.Compile(sheet, new XsltCompileOptions().SetStreamingClaim(true));

        // A target that cannot be written to fails the run before the templates are applied
        using var readOnly = new MemoryStream(new byte[16], false);
        Assert.ThrowsExactly<ArgumentException>(() => exec.Transform(new XsltTransformRequest().SetResolver(resolver).SetStreamedSourceUri(Base + "d.xml"), readOnly));
        Assert.AreEqual(0, resolver.OpenStreams);

        // And a run that succeeds closes it too
        Assert.AreEqual("r1r2r3", exec.Transform(new XsltTransformRequest().SetResolver(resolver).SetStreamedSourceUri(Base + "d.xml")).PrincipalSerialized);
        Assert.AreEqual(0, resolver.OpenStreams);
    }

    /// <summary>
    /// The accumulators of the initial mode limit those of the principal source given by its URI, also when the resolver does
    /// not stream it and it is read in full (XSLT 3.0 section 18.2.2: XTDE3362).
    /// </summary>
    [TestMethod]
    public void TestAccumulatorsOfTheInitialModeWhenReadInFull()
    {
        var sheet = ModeSheet(
            "<xsl:accumulator name='a' initial-value='0' streamable='yes'><xsl:accumulator-rule match='rec' select='$value + 1'/></xsl:accumulator>",
            "<xsl:template match='/'><xsl:value-of select=\"accumulator-before('a')\"/></xsl:template>");
        var exec = XsltCompiler.Compile(sheet, new XsltCompileOptions().SetStreamingClaim(true));
        foreach (var streams in new[] { true, false })
        {
            var resolver = new TrackingResolver(streams).Add(Base + "d.xml", Doc);
            var ex = Assert.Throws<XPathException>(() => exec.Transform(new XsltTransformRequest().SetResolver(resolver).SetStreamedSourceUri(Base + "d.xml")));
            Assert.AreEqual("XTDE3362", ex.Code, "streams: " + streams);
            Assert.AreEqual(0, resolver.OpenStreams);
        }
    }

    /// <summary>fn:transform runs the nested stylesheet with the streaming claim of the caller.</summary>
    [TestMethod]
    public void TestTransformKeepsTheStreamingClaim()
    {
        var nested = "<xsl:stylesheet version='3.0' xmlns:xsl='http://www.w3.org/1999/XSL/Transform'>" +
            "<xsl:output method='text'/><xsl:template name='xsl:initial-template'><xsl:value-of select=\"system-property('xsl:supports-streaming')\"/></xsl:template>" +
            "</xsl:stylesheet>";
        var sheet = XsltTestHelper.Sheet + "<xsl:output method='text'/>" +
            "<xsl:param name='nested' as='xs:string'/>" +
            "<xsl:template name='xsl:initial-template'>" +
            "<xsl:value-of select=\"transform(map{'stylesheet-text': $nested, 'initial-template': QName('http://www.w3.org/1999/XSL/Transform', 'initial-template'), 'delivery-format': 'serialized'})?output\"/>" +
            "</xsl:template>" + XsltTestHelper.End;
        foreach (var claim in new[] { true, false })
        {
            var request = new XsltTransformRequest();
            request.Params()[new XdmQName("nested")] = XdmSequence.Of(XdmAtomic.String(nested));
            var result = XsltCompiler.Compile(sheet, new XsltCompileOptions().SetStreamingClaim(claim)).Transform(request).PrincipalSerialized;
            Assert.AreEqual(claim ? "yes" : "no", result, "claim: " + claim + ", got [" + result + "]");
        }
    }

    /// <summary>
    /// fn:last in a named template called by the action of a streamed merge: the number of groups is not known while streaming,
    /// so the merge runs buffered and gives the right size.
    /// </summary>
    [TestMethod]
    public void TestLastInATemplateCalledByAStreamedMerge()
    {
        var sheet = XsltTestHelper.Sheet.Replace("<xsl:stylesheet ", "<xsl:stylesheet exclude-result-prefixes='xs' xml:base='" + Base + "' ") +
            "<xsl:output method='text'/>" +
            "<xsl:template name='size'><xsl:value-of select='position(), last()' separator='/'/>,</xsl:template>" +
            "<xsl:template name='xsl:initial-template'><xsl:merge>" +
            "<xsl:merge-source for-each-source=\"'a.xml'\" streamable='yes' select='log/e'><xsl:merge-key select='xs:integer(@t)'/></xsl:merge-source>" +
            "<xsl:merge-action><xsl:call-template name='size'/></xsl:merge-action>" +
            "</xsl:merge></xsl:template>" + XsltTestHelper.End;
        var resolver = new TrackingResolver(true).Add(Base + "a.xml", "<log><e t='1'/><e t='3'/><e t='7'/></log>");
        var before = StreamedRun.GetStreamedCount("merge");
        var result = XsltCompiler.Compile(sheet, new XsltCompileOptions().SetStreamingClaim(true)).Transform(new XsltTransformRequest().SetResolver(resolver)).PrincipalSerialized;
        Assert.AreEqual("1/3,2/3,3/3,", result);
        Assert.AreEqual(0, StreamedRun.GetStreamedCount("merge") - before);
    }

    /// <summary>A requested xsl:supports-streaming of fn:transform configures the claim of the nested stylesheet either way.</summary>
    [TestMethod]
    public void TestTransformRequestedStreaming()
    {
        var nested = "<xsl:stylesheet version='3.0' xmlns:xsl='http://www.w3.org/1999/XSL/Transform'>" +
            "<xsl:output method='text'/><xsl:template name='xsl:initial-template'><xsl:value-of select=\"system-property('xsl:supports-streaming')\"/></xsl:template>" +
            "</xsl:stylesheet>";
        foreach (var requested in new[] { true, false })
        {
            var sheet = XsltTestHelper.Sheet + "<xsl:output method='text'/>" +
                "<xsl:param name='nested' as='xs:string'/>" +
                "<xsl:template name='xsl:initial-template'>" +
                "<xsl:value-of select=\"transform(map{'stylesheet-text': $nested, 'initial-template': QName('http://www.w3.org/1999/XSL/Transform', 'initial-template'), " +
                "'requested-properties': map{QName('http://www.w3.org/1999/XSL/Transform', 'supports-streaming'): " + (requested ? "true()" : "false()") + "}, 'delivery-format': 'serialized'})?output\"/>" +
                "</xsl:template>" + XsltTestHelper.End;
            var request = new XsltTransformRequest();
            request.Params()[new XdmQName("nested")] = XdmSequence.Of(XdmAtomic.String(nested));
            var result = XsltCompiler.Compile(sheet, new XsltCompileOptions().SetStreamingClaim(!requested).SetEnforceStreamability(!requested)).Transform(request).PrincipalSerialized;
            Assert.AreEqual(requested ? "yes" : "no", result, "requested: " + requested);
        }
    }

    /// <summary>fn:last in an attribute set used in the action of a streamed merge: the merge runs buffered.</summary>
    [TestMethod]
    public void TestLastInAnAttributeSetOfAStreamedMerge()
    {
        var sheet = XsltTestHelper.Sheet.Replace("<xsl:stylesheet ", "<xsl:stylesheet exclude-result-prefixes='xs' xml:base='" + Base + "' ") +
            "<xsl:output method='xml' omit-xml-declaration='yes'/>" +
            "<xsl:attribute-set name='size'><xsl:attribute name='n' select='last()'/></xsl:attribute-set>" +
            "<xsl:template name='xsl:initial-template'><out><xsl:merge>" +
            "<xsl:merge-source for-each-source=\"'a.xml'\" streamable='yes' select='log/e'><xsl:merge-key select='xs:integer(@t)'/></xsl:merge-source>" +
            "<xsl:merge-action><g xsl:use-attribute-sets='size'/></xsl:merge-action>" +
            "</xsl:merge></out></xsl:template>" + XsltTestHelper.End;
        var resolver = new TrackingResolver(true).Add(Base + "a.xml", "<log><e t='1'/><e t='3'/></log>");
        var before = StreamedRun.GetStreamedCount("merge");
        var result = XsltCompiler.Compile(sheet, new XsltCompileOptions().SetStreamingClaim(true)).Transform(new XsltTransformRequest().SetResolver(resolver)).PrincipalSerialized;
        Assert.AreEqual("<out><g n=\"2\"/><g n=\"2\"/></out>", result);
        Assert.AreEqual(0, StreamedRun.GetStreamedCount("merge") - before);
    }

    /// <summary>
    /// A source given by its URI in a run that starts at a function, with another global context item, is no initial match
    /// tree: the accumulators of the initial mode do not limit it.
    /// </summary>
    [TestMethod]
    public void TestStreamedSourceOfAFunctionRun()
    {
        var sheet = XsltTestHelper.Sheet.Replace("<xsl:stylesheet ", "<xsl:stylesheet xmlns:f='urn:f' xml:base='" + Base + "' ") + "<xsl:output method='text'/>" +
            "<xsl:accumulator name='a' initial-value='0'><xsl:accumulator-rule match='rec' select='$value + 1'/></xsl:accumulator>" +
            "<xsl:mode use-accumulators=''/>" +
            "<xsl:function name='f:start' visibility='public'><xsl:sequence select=\"doc('d.xml')/data/rec[2]/accumulator-after('a')\"/></xsl:function>" +
            XsltTestHelper.End;
        var resolver = new TrackingResolver(true).Add(Base + "d.xml", Doc);
        var result = XsltCompiler.Compile(sheet, new XsltCompileOptions().SetStreamingClaim(true))
            .Transform(new XsltTransformRequest().SetResolver(resolver).SetStreamedSourceUri(Base + "d.xml").SetGlobalContextItem(XdmParser.Parse("<other/>")).SetInitialFunction(new XdmQName("urn:f", "start")))
            .PrincipalSerialized;
        Assert.AreEqual("2", result);
    }

    /// <summary>
    /// A source given by its URI that is read in full because an initial match selection is supplied gives global variables
    /// their focus.
    /// </summary>
    [TestMethod]
    public void TestGlobalVariablesKeepTheirFocusWhenTheSourceIsNotStreamed()
    {
        var sheet = ModeSheet("<xsl:variable name='v' select='string(/data/rec[1]/@id)'/>", "<xsl:template match='rec'><xsl:value-of select='$v, @id' separator=':'/></xsl:template>");
        var resolver = new TrackingResolver(true).Add(Base + "d.xml", Doc);
        var other = XdmParser.Parse("<data><rec id='x'/></data>");
        var result = XsltCompiler.Compile(sheet, new XsltCompileOptions().SetStreamingClaim(true))
            .Transform(new XsltTransformRequest().SetResolver(resolver).SetStreamedSourceUri(Base + "d.xml").SetInitialMatchSelection(XdmSequence.Of(other.GetChildAtIndex(0).GetChildAtIndex(0))))
            .PrincipalSerialized;
        Assert.AreEqual("r1:x", result);
    }
}
