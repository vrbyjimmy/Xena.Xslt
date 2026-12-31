// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using System.Text;
using Xena.XPath.Value;
using Xena.XPath.Xdm;
using Xena.Xslt.Tests.Conformance;
using static Xena.Xslt.Tests.Conformance.QT3.JUnitAssert;

namespace Xena.Xslt.Tests.ConformanceTests;

/// <summary>Tests of <see cref="XSLT30CaseRunner"/>, with a fake compiler in place of the engine.</summary>
[TestClass]
public sealed class XSLT30CaseRunnerTest
{
    private string dir = null!;

    /// <summary>Fake engine: records what it gets and answers with a fixed function.</summary>
    private sealed class FakeCompiler : IXSLT30Compiler
    {
        private readonly Func<XsltTransformRequest, XsltTransformResult> transform;
        private readonly Func<IXsltExecutable>? compile;

        internal FakeCompiler(Func<XsltTransformRequest, XsltTransformResult> transform, Func<IXsltExecutable>? compile = null)
        {
            this.transform = transform;
            this.compile = compile;
        }

        internal XsltCompileOptions? Options { get; private set; }

        internal string? Text { get; private set; }

        internal IXdmNode? Node { get; private set; }

        internal XsltTransformRequest? Request { get; private set; }

        public IXsltExecutable Compile(string stylesheet, XsltCompileOptions options)
        {
            this.Text = stylesheet;
            this.Options = options;
            return this.compile?.Invoke() ?? new FakeExecutable(this.Transform);
        }

        public IXsltExecutable Compile(IXdmNode stylesheet, XsltCompileOptions options)
        {
            this.Node = stylesheet;
            this.Options = options;
            return this.compile?.Invoke() ?? new FakeExecutable(this.Transform);
        }

        private XsltTransformResult Transform(XsltTransformRequest request)
        {
            this.Request = request;
            return this.transform(request);
        }
    }

    private sealed class FakeExecutable(Func<XsltTransformRequest, XsltTransformResult> transform) : IXsltExecutable
    {
        public XsltTransformResult Transform(XsltTransformRequest request) => transform(request);

        public XsltTransformResult Transform(XsltTransformRequest request, Stream os) => throw new NotSupportedException();

        public XsltTransformResult Transform(XsltTransformRequest request, TextWriter writer) => throw new NotSupportedException();

        public XsltTransformResult Transform(XsltTransformRequest request, System.Xml.XmlWriter writer) => throw new NotSupportedException();
    }

    private static XsltTransformResult Result(string serialized) => new(XdmSequence.Empty, null, serialized, [], []);

    private static void AssertAtomic(AtomicType type, string lexical, XdmSequence? seq)
    {
        Assert.IsNotNull(seq);
        AssertTrue(seq.IsSingleton);
        var atomic = (XdmAtomic)seq.First;
        AssertEquals(type, atomic.Type);
        AssertEquals(lexical, atomic.Lexical);
    }

    private static string FileUri(string path) => new Uri(path).AbsoluteUri;

    [TestInitialize]
    public void SetUp()
    {
        this.dir = Directory.CreateTempSubdirectory("xena-xslt30-runner").FullName;
        File.WriteAllText(Path.Combine(this.dir, "t.xsl"), "<?xml version='1.0' encoding='ISO-8859-1'?><xsl:stylesheet/>", Encoding.Latin1);
        File.WriteAllText(Path.Combine(this.dir, "src.xml"), "<doc><item>1</item><item>2</item></doc>");
        File.WriteAllText(Path.Combine(this.dir, "bad.xml"), "<doc>");
        File.WriteAllText(Path.Combine(this.dir, "embedded.xml"), "<?xml-stylesheet type='text/xsl' href='#style'?><doc><xsl:stylesheet id='style' " +
            "xmlns:xsl='http://www.w3.org/1999/XSL/Transform'/></doc>");
    }

    [TestCleanup]
    public void TearDown() => Directory.Delete(this.dir, true);

    private XSLT30CaseRunner.CaseResult RunImpl(IXSLT30Compiler compiler, string testCases) => this.RunImpl(compiler, testCases, false);

    private XSLT30CaseRunner.CaseResult RunImpl(IXSLT30Compiler compiler, string testCases, bool streaming)
    {
        var set = XSLT30CatalogReader.ReadTestSet("<test-set xmlns='http://www.w3.org/2012/10/xslt-test-catalog' " +
            "xmlns:xs='http://www.w3.org/2001/XMLSchema' name='t'>" +
            "<environment name='src'><source role='.' file='src.xml'/></environment>" +
            testCases +
            "</test-set>", this.dir);
        var catalog = new XSLT30Catalog(this.dir, [], []);
        var runner = new XSLT30CaseRunner(catalog, compiler, new XSLT30StylesheetCache(), DateTimeOffset.Now, false, false, false, streaming);
        return runner.Run(set, set.TestCases[0], new XSLT30DocumentCache());
    }

    [TestMethod]
    public void TestRequest()
    {
        var fake = new FakeCompiler(_ => Result("<out/>"));
        var result = this.RunImpl(fake, "<test-case name='c'><environment ref='src'/><test>" +
            "<stylesheet file='t.xsl'/>" +
            "<param name='g' select='12'/>" +
            "<param name='s' static='yes' select='111' as='xs:string'/>" +
            "<initial-template xmlns:my='urn:my' name='my:start'>" +
            "<param xmlns:my='urn:my' name='my:t' tunnel='yes' select=\"'v'\"/>" +
            "</initial-template>" +
            "<output file='out/result.xml'/>" +
            "</test><result><assert-xml><![CDATA[<out/>]]></assert-xml></result></test-case>");
        AssertTrue(result.ToString(), result.Outcome.IsPass);

        // Compiled from text (decoded from ISO-8859-1) with the file URI as base
        AssertNotNull(fake.Text);
        AssertEquals(FileUri(Path.Combine(this.dir, "t.xsl")), fake.Options!.BaseUri);
        AssertAtomic(AtomicType.String, "111", fake.Options.StaticParams().GetValueOrDefault(new XdmQName("s")));

        var req = fake.Request!;
        AssertEquals(new XdmQName("urn:my", "start"), req.InitialTemplate);
        AssertAtomic(AtomicType.Integer, "12", req.Params().GetValueOrDefault(new XdmQName("g")));
        AssertNull(req.Params().GetValueOrDefault(new XdmQName("s")));
        AssertEquals(1, req.TemplateParams().Count);
        AssertEquals(new XdmQName("urn:my", "t"), req.TemplateParams()[0].Name);
        AssertTrue(req.TemplateParams()[0].Tunnel);
        var context = (IXdmNode)req.GlobalContextItem!;
        AssertTrue(context.IsDocument);
        AssertEquals(FileUri(Path.Combine(this.dir, "src.xml")), context.DocumentUri);
        AssertEquals(FileUri(Path.Combine(this.dir, "out/result.xml")), req.BaseOutputUri);
        AssertNotNull(req.Resolver);
        AssertNotNull(req.CurrentDateTime);
    }

    [TestMethod]
    public void TestStreamingClaim()
    {
        var testCase = "<test-case name='c'><environment><source role='.' file='src.xml' streaming='true'/></environment>" +
            "<test><stylesheet file='t.xsl'/></test>" +
            "<result><assert-xml><![CDATA[<out/>]]></assert-xml></result></test-case>";

        // Default run: nothing claimed, the source is not declared streamed
        var fake = new FakeCompiler(r => Result("<out/>"));
        AssertTrue(this.RunImpl(fake, testCase).Outcome.IsPass);
        AssertFalse(fake.Options!.IsStreamingClaim);
        AssertFalse(fake.Options.IsEnforceStreamability);
        AssertFalse(fake.Request!.IsSourceStreamed);
        AssertNull(fake.Request.StreamedSourceUri);

        // Streaming run: the source is declared streamed and, being only the initial match selection, passed by its URI
        fake = new FakeCompiler(r => Result("<out/>"));
        AssertTrue(this.RunImpl(fake, testCase, true).Outcome.IsPass);
        AssertTrue(fake.Options!.IsStreamingClaim);
        AssertTrue(fake.Options.IsEnforceStreamability);
        AssertTrue(fake.Request!.IsSourceStreamed);
        AssertEquals(FileUri(Path.Combine(this.dir, "src.xml")), fake.Request.StreamedSourceUri);
        AssertNull(fake.Request.GlobalContextItem);

        // Streaming run, source not declared streamed
        fake = new FakeCompiler(r => Result("<out/>"));
        AssertTrue(this.RunImpl(fake, testCase.Replace(" streaming='true'", ""), true).Outcome.IsPass);
        AssertFalse(fake.Request!.IsSourceStreamed);
        AssertNull(fake.Request.StreamedSourceUri);
    }

    [TestMethod]
    public void TestInitialModeAndContextItem()
    {
        var fake = new FakeCompiler(_ => Result("<out/>"));
        var result = this.RunImpl(fake, "<test-case name='c'><environment ref='src'/><test>" +
            "<stylesheet file='t.xsl'/>" +
            "<initial-mode name='m' select='//item'/>" +
            "<context-item select='/doc'/>" +
            "</test><result><assert-xml><![CDATA[<out/>]]></assert-xml></result></test-case>");
        AssertTrue(result.Outcome.IsPass);
        var req = fake.Request!;
        AssertEquals(new XdmQName("m"), req.InitialMode);
        AssertEquals(2, req.InitialMatchSelection!.Count);
        AssertEquals("doc", ((IXdmNode)req.GlobalContextItem!).Name!.LocalName);
        AssertNull(req.InitialTemplate);
    }

    [TestMethod]
    public void TestInitialFunction()
    {
        var fake = new FakeCompiler(_ => new XsltTransformResult(XdmSequence.Of(XdmAtomic.Integer(4)), null, "4", [], []));
        var result = this.RunImpl(fake, "<test-case name='c'><test><stylesheet file='t.xsl'/>" +
            "<initial-function xmlns:f='urn:f' name='f:sq'><param select='2'/></initial-function>" +
            "</test><result><all-of><assert-type>xs:integer</assert-type>" +
            "<assert-count>1</assert-count></all-of></result></test-case>");
        AssertTrue(result.ToString(), result.Outcome.IsPass);
        var req = fake.Request!;
        AssertEquals(new XdmQName("urn:f", "sq"), req.InitialFunction);
        AssertAtomic(AtomicType.Integer, "2", req.FunctionArgs()[0]);
        AssertNull(req.GlobalContextItem);
    }

    [TestMethod]
    public void TestDefaultInitialTemplateAndEmbeddedStylesheet()
    {
        var fake = new FakeCompiler(_ => Result("<out/>"));
        var result = this.RunImpl(fake, "<test-case name='c'><environment><source role='.' file='embedded.xml' " +
            "defines-stylesheet='true'/></environment><test><initial-template/></test>" +
            "<result><assert-xml><![CDATA[<out/>]]></assert-xml></result></test-case>");
        AssertTrue(result.ToString(), result.Outcome.IsPass);
        AssertEquals("stylesheet", fake.Node!.Name!.LocalName);
        AssertEquals(new XdmQName(XdmConstants.NsXsl, "initial-template"), fake.Request!.InitialTemplate);
    }

    [TestMethod]
    public void TestErrorsAndCrashes()
    {
        var errorCase = "<test-case name='c'><environment ref='src'/><test><stylesheet file='t.xsl'/></test>" +
            "<result><error code='XTSE0010'/></result></test-case>";
        // A static error from the compiler satisfies an expected error
        var staticError = new FakeCompiler(_ => Result(""), () => throw new XsltException("XTSE0010", "bad", null, 1, 1));
        AssertTrue(this.RunImpl(staticError, errorCase).Outcome.IsPass);

        // Anything else is a crash, even for an expected error
        var stub = new FakeCompiler(_ => Result(""), () => throw new NotSupportedException("Not implemented yet"));
        var crash = this.RunImpl(stub, errorCase);
        AssertEquals("crash:NotSupportedException", crash.Outcome.Reason);
        // The port adds where the crash happened
        AssertTrue(crash.Detail, crash.Detail.StartsWith("Not implemented yet ", StringComparison.Ordinal));

        var runtimeCrash = new FakeCompiler(_ => throw new InvalidOperationException("boom"));
        AssertEquals("crash:InvalidOperationException", this.RunImpl(runtimeCrash, errorCase).Outcome.Reason);

        // A source that is not well-formed is an error the assertions see
        AssertTrue(this.RunImpl(new FakeCompiler(_ => Result("")), "<test-case name='c'><environment><source role='.' file='bad.xml'/></environment>" +
            "<test><stylesheet file='t.xsl'/></test><result><error code='XTDE0000'/></result></test-case>").Outcome.IsPass);
    }

    [TestMethod]
    public void TestSkips()
    {
        var fake = new FakeCompiler(_ => Result(""));
        AssertEquals("feat:streaming", this.RunImpl(fake, "<test-case name='c'><dependencies><feature value='streaming'/></dependencies>" +
            "<test><stylesheet file='t.xsl'/></test><result><error/></result></test-case>").Outcome.Reason);
        AssertEquals("no-stylesheet", this.RunImpl(fake, "<test-case name='c'><test/><result><error/></result></test-case>").Outcome.Reason);
        AssertEquals("no-assertion", this.RunImpl(fake, "<test-case name='c'><test><stylesheet file='t.xsl'/></test><result/></test-case>").Outcome.Reason);
        AssertEquals("harness", this.RunImpl(fake, "<test-case name='c'><test><stylesheet file='t.xsl'/><initial-template name='u:x'/></test>" +
            "<result><error/></result></test-case>").Outcome.Reason);
    }

    [TestMethod]
    public void TestMissingPrincipalSource()
    {
        // A missing source file must not leave the case without source, where an expected error would then pass
        var result = this.RunImpl(new FakeCompiler(_ => Result("")), "<test-case name='c'><environment><source role='.' file='missing.xml'/>" +
            "</environment><test><stylesheet file='t.xsl'/></test>" +
            "<result><error code='*'/></result></test-case>");
        AssertEquals("harness", result.Outcome.Reason);
        AssertTrue(result.Detail.Contains("missing.xml", StringComparison.Ordinal));
    }

    [TestMethod]
    public void TestResultDocumentAgainstBaseOutputUri()
    {
        var tree = IXdmNode.CreateDocument();
        var fake = new FakeCompiler(_ => new XsltTransformResult(XdmSequence.Empty, null, "", [new XsltTransformResult.SecondaryResult("sub/r.xml", XdmSequence.Empty, tree, "<r/>")], []));
        static string Case(string uri) => "<test-case name='c'><test><stylesheet file='t.xsl'/><output file='out/result.xml'/></test>" +
            "<result><assert-result-document uri='" + uri + "'><assert-xml><![CDATA[<r/>]]></assert-xml>" +
            "</assert-result-document></result></test-case>";
        AssertTrue(this.RunImpl(fake, Case("sub/r.xml")).Outcome.IsPass);
        // Same last path segment, other URI
        AssertEquals("result-document-missing", this.RunImpl(fake, Case("r.xml")).Outcome.Reason);
    }

    [TestMethod]
    public void TestStaticParamKey()
    {
        var ns1 = new OrderedDictionary<string, string> { ["p"] = "urn:one" };
        var ns2 = new OrderedDictionary<string, string> { ["p"] = "urn:two" };
        var param1 = new XSLT30Param(new XdmQName("s"), "s", "p:f()", "", true, false, ns1);
        var param2 = new XSLT30Param(new XdmQName("s"), "s", "p:f()", "", true, false, ns2);
        var paramNs = new XSLT30Param(new XdmQName("urn:x", "s"), "x:s", "p:f()", "", true, false, ns1);
        AssertEquals("", XSLT30CaseRunner.GetStaticParamKey([], null));
        // The same select with another prefix binding, or another parameter namespace, is another compilation
        var key1 = XSLT30CaseRunner.GetStaticParamKey([param1], null);
        AssertFalse(key1.Equals(XSLT30CaseRunner.GetStaticParamKey([param2], null), StringComparison.Ordinal));
        AssertFalse(key1.Equals(XSLT30CaseRunner.GetStaticParamKey([paramNs], null), StringComparison.Ordinal));
        // ... and so is the same parameter in another environment
        var envA = new XSLT30Environment("a", "", this.dir, false, [], [], [], [], [], [], []);
        var envB = new XSLT30Environment("b", "", this.dir, false, [], [], [], [], [], [], []);
        AssertFalse(XSLT30CaseRunner.GetStaticParamKey([param1], envA).Equals(XSLT30CaseRunner.GetStaticParamKey([param1], envB), StringComparison.Ordinal));
        AssertEquals(XSLT30CaseRunner.GetStaticParamKey([param1], envA), XSLT30CaseRunner.GetStaticParamKey([param1], envA));
    }

    [TestMethod]
    public void TestReadXmlText()
    {
        var file = Path.Combine(this.dir, "latin1.xsl");
        File.WriteAllBytes(file, Encoding.Latin1.GetBytes("<?xml version='1.0' encoding='ISO-8859-1'?><a>ä</a>"));
        AssertTrue(XSLT30CaseRunner.ReadXmlText(file).EndsWith("<a>ä</a>", StringComparison.Ordinal));
        File.WriteAllBytes(file, [0xef, 0xbb, 0xbf, .. Encoding.UTF8.GetBytes("<a>ä</a>")]);
        AssertEquals("<a>ä</a>", XSLT30CaseRunner.ReadXmlText(file));
    }
}
