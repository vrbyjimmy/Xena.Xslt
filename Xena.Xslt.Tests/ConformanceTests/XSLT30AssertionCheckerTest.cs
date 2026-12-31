// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using Xena.Xslt.Tests.Conformance.QT3;
using Xena.XPath.Value;
using Xena.XPath.Xdm;
using System.Text;
using Xena.Xslt;

using Xena.Xslt.Tests.Conformance;
using static Xena.Xslt.Tests.Conformance.QT3.JUnitAssert;

namespace Xena.Xslt.Tests.ConformanceTests;

/// <summary>
/// Test class for class XSLT30AssertionChecker, with fake
/// transformation results and the real XPath engine for assertion expressions.
/// </summary>
[TestClass]
public sealed class XSLT30AssertionCheckerTest
{
    private static readonly XsltException Error = new XsltException("XTDE0700", "Required parameter missing", null, 0, 0);

    private string dir = null!;

    [TestInitialize]
    public void SetUp() => this.dir = Directory.CreateTempSubdirectory("xena-xslt30-checker").FullName;

    [TestCleanup]
    public void TearDown() => Directory.Delete(this.dir, true);

    private static XSLT30Assertion A(string kind, string value, params XSLT30Assertion[] children)
    {
        return new XSLT30Assertion(kind, new(), value, new(), new(children));
    }

    private static XSLT30Assertion A(string kind, string value, string attrName, string attrValue, params XSLT30Assertion[] children)
    {
        OrderedDictionary<string, string> attrs = new();
        attrs.Put(attrName, attrValue);
        return new XSLT30Assertion(kind, attrs, value, new(), new(children));
    }

    private static XSLT30Assertion Ns(string kind, string value, string prefix, string uri)
    {
        OrderedDictionary<string, string> ns = new();
        ns.Put(prefix, uri);
        return new XSLT30Assertion(kind, new(), value, ns, []);
    }

    private static IXdmNode Doc(string xml)
    {
        return XdmParser.Parse(xml);
    }

    /// <summary>A template-invoked result: the tree and its serialisation.</summary>
    private static XSLT30Actual Out(string serialized)
    {
        IXdmNode tree;
        try
        {
            tree = Doc(serialized);
        }
        catch (Exception)
        {
            // A text result: a document node with one text node
            tree = IXdmNode.CreateDocument();
            tree.AppendChild(IXdmNode.CreateText(serialized));
            tree.AssignDocumentOrder();
        }
        XsltTransformResult result = new XsltTransformResult(XdmSequence.Of(tree), tree, serialized, new(), []);
        return XSLT30Actual.OfResult(result, false, XSLT30Actual.DefaultResultVar);
    }

    /// <summary>An initial-function result: a raw sequence, no tree.</summary>
    private static XSLT30Actual Raw(XdmSequence raw)
    {
        XsltTransformResult result = new XsltTransformResult(raw, null, "", new(), []);
        return XSLT30Actual.OfResult(result, true, XSLT30Actual.DefaultResultVar);
    }

    private XSLT30AssertionChecker Checker()
    {
        return new XSLT30AssertionChecker(this.dir, DateTimeOffset.Now, false);
    }

    private QT3Outcome CheckImpl(XSLT30Assertion assertion, XSLT30Actual actual)
    {
        return Checker().Check(assertion, actual);
    }

    [TestMethod]
    public void TestError()
    {
        AssertTrue(CheckImpl(A("error", "", "code", "XTDE0700"), XSLT30Actual.OfError(Error)).IsPass);
        // Any error passes by default
        AssertTrue(CheckImpl(A("error", "", "code", "XTSE0010"), XSLT30Actual.OfError(Error)).IsPass);
        AssertEquals("expected-error", CheckImpl(A("error", "", "code", "XTDE0700"), Out("<a/>")).Reason);
        // With strict codes the code must match
        XSLT30AssertionChecker strict = new XSLT30AssertionChecker(this.dir, DateTimeOffset.Now, true);
        AssertTrue(strict.Check(A("error", "", "code", "XTDE0700"), XSLT30Actual.OfError(Error)).IsPass);
        AssertTrue(strict.Check(A("error", "", "code", "*"), XSLT30Actual.OfError(Error)).IsPass);
        AssertTrue(strict.Check(A("error", "", "code", "XTSE0010"), XSLT30Actual.OfError(Error)).IsFail);
        // A wrong code passes with a note
        AssertEquals(QT3Outcome.PassWithNote(QT3Outcome.NoteErrorCode), CheckImpl(A("error", "", "code", "XTSE0010"), XSLT30Actual.OfError(Error)));
        // Any other assertion fails inconclusively after an error
        AssertEquals(QT3Outcome.FailInconclusive("errored:XTDE0700"), CheckImpl(A("assert", "true()"), XSLT30Actual.OfError(Error)));
    }

    [TestMethod]
    public void TestSerializationError()
    {
        XSLT30Actual serError = XSLT30Actual.OfError(new XsltException("SEPM0016", "Bad parameter", null, 0, 0));
        AssertTrue(CheckImpl(A("assert-serialization-error", "", "code", "SEPM0016"), serError).IsPass);
        // Another serialization error code passes with a note, or fails strictly
        AssertEquals(QT3Outcome.PassWithNote(QT3Outcome.NoteErrorCode), CheckImpl(A("assert-serialization-error", "", "code", "SESU0007"), serError));
        XSLT30AssertionChecker strict = new XSLT30AssertionChecker(this.dir, DateTimeOffset.Now, true);
        AssertTrue(strict.Check(A("assert-serialization-error", "", "code", "SESU0007"), serError).IsFail);
        // An error that is no serialization error (here a dynamic error) fails
        AssertEquals(QT3Outcome.Fail("serialization-error-code"), CheckImpl(A("assert-serialization-error", "", "code", "SEPM0016"), XSLT30Actual.OfError(Error)));
        AssertTrue(CheckImpl(A("assert-serialization-error", ""), Out("<a/>")).IsFail);
    }

    [TestMethod]
    public void TestCombinators()
    {
        XSLT30Actual @out = Out("<a/>");
        AssertTrue(CheckImpl(A("all-of", "", A("assert", "/a"), A("assert", "count(//*) = 1")), @out).IsPass);
        AssertEquals("assert", CheckImpl(A("all-of", "", A("assert", "/a"), A("assert", "/b")), @out).Reason);
        AssertTrue(CheckImpl(A("any-of", "", A("assert", "/b"), A("assert", "/a")), @out).IsPass);
        AssertTrue(CheckImpl(A("any-of", "", A("assert-xml", "<a/>"), A("error", "")), XSLT30Actual.OfError(Error))
                                                                                                                                                                                                                                    .IsPass);
        AssertEquals("any-of", CheckImpl(A("any-of", "", A("assert", "/b")), @out).Reason);
        AssertTrue(CheckImpl(A("not", "", A("assert", "/b")), @out).IsPass);
        AssertTrue(CheckImpl(A("not", "", A("assert", "/a")), @out).IsFail);
        AssertTrue(CheckImpl(A("not", "", A("error", "")), @out).IsPass);
        AssertTrue(CheckImpl(A("assert-warning", ""), @out).IsPass);
    }

    [TestMethod]
    public void TestNot()
    {
        // result-document-0245: not(serialization-matches) must not pass because
        // the transformation raised an error
        XSLT30Assertion notDoctype = A("not", "", A("serialization-matches", "DOCTYPE"));
        AssertTrue(CheckImpl(notDoctype, Out("<html/>")).IsPass);
        AssertTrue(CheckImpl(notDoctype, Out("<!DOCTYPE html><html/>")).IsFail);
        AssertEquals(QT3Outcome.FailInconclusive("not:errored:XTDE0700"), CheckImpl(notDoctype, XSLT30Actual.OfError(Error)));
        // An expression that does not evaluate
        AssertTrue(CheckImpl(A("not", "", A("assert", "/h:html")), Out("<a/>")).IsFail);
        AssertTrue(CheckImpl(A("not", "", A("serialization-matches", "(")), Out("<a/>")).IsFail);
        // A skipped child (no raw result)
        XSLT30Actual noRaw = new XSLT30Actual("<a/>", null, new(), new(), null, "result", null);
        AssertTrue(CheckImpl(A("not", "", A("assert-count", "2")), noRaw).IsFail);
        // not(any-of(error, serialization-matches)): the usual pattern
        XSLT30Assertion notAny = A("not", "", A("any-of", "", A("error", ""), A("serialization-matches", "x")));
        AssertTrue(CheckImpl(notAny, Out("<a/>")).IsPass);
        AssertTrue(CheckImpl(notAny, XSLT30Actual.OfError(Error)).IsFail);
        AssertTrue(CheckImpl(notAny, Out("<x/>")).IsFail);
        AssertEquals(QT3Outcome.FailInconclusive("harness:not-children"), CheckImpl(A("not", ""), Out("<a/>")));
    }

    [TestMethod]
    public void TestStripDecl()
    {
        AssertEquals("<a/>", XSLT30AssertionChecker.StripDecl("<?xml version=\"1.0\"?>\n<a/>"));
        AssertEquals("<a/>", XSLT30AssertionChecker.StripDecl("  <?xml\tversion='1.0' encoding='UTF-8'?><a/>"));
        // A processing instruction is no declaration
        AssertEquals("<?xml-stylesheet href='a.xsl'?><a/>", XSLT30AssertionChecker.StripDecl("<?xml-stylesheet href='a.xsl'?><a/>"));
        // The PI is part of the result: the reparsed document has it
        AssertTrue(CheckImpl(A("assert", "exists(/processing-instruction('xml-stylesheet'))"), Out("<?xml-stylesheet href='a.xsl'?><a/>")).IsPass);
    }

    [TestMethod]
    public void TestFindSecondaryWithoutBaseOutputUri()
    {
        IXdmNode tree = Doc("<r/>");
        XsltTransformResult result = new XsltTransformResult(XdmSequence.Empty, null, "", [new XsltTransformResult.SecondaryResult("out/./a.xml", XdmSequence.Of(tree), tree, "<r/>")], []);
        XSLT30Actual actual = XSLT30Actual.OfResult(result, false, XSLT30Actual.DefaultResultVar);
        // Relative to the test-set directory on both sides
        AssertTrue(Checker().FindSecondary(actual, "out/a.xml") != null);
        AssertTrue(Checker().FindSecondary(actual, "a.xml") == null);
        AssertTrue(Checker().FindSecondary(actual, "x/out/a.xml") == null);
    }

    [TestMethod]
    public void TestStripIndentation()
    {
        AssertEquals("<a><b>x y</b></a>", XSLT30AssertionChecker.StripIndentation("<a>\n  <b>x \n y</b>\n</a>", "html"));
        // The content of the formatted elements is kept
        AssertEquals("<a><pre>x \n  y</pre><b>x y</b></a>", XSLT30AssertionChecker.StripIndentation("<a>\n <pre>x \n  y</pre>\n <b>x  y</b></a>", "html"));
        AssertEquals("<a><TEXTAREA rows='2'>  t </TEXTAREA></a>", XSLT30AssertionChecker.StripIndentation("<a> <TEXTAREA rows='2'>  t </TEXTAREA></a>", "xhtml"));
        // xml: only whitespace-only runs between tags
        AssertEquals("<a><b>x  y</b></a>", XSLT30AssertionChecker.StripIndentation("<a>\n  <b>x  y</b>\n</a>", "xml"));
    }

    [TestMethod]
    public void TestAssertSerialization()
    {
        // Exact by default: surrounding whitespace counts
        AssertTrue(CheckImpl(A("assert-serialization", "<a/>"), Out("<a/>")).IsPass);
        AssertTrue(CheckImpl(A("assert-serialization", "<a/>"), Out("<a/>\n")).IsFail);
        AssertTrue(CheckImpl(A("assert-serialization", "\n<a/>"), Out("<a/>")).IsFail);
        AssertTrue(CheckImpl(A("assert-serialization", " <a>x  y</a> ", "normalize-space", "true"), Out("<a>x y</a>"))
                                                                                                                                                                                                                              .IsPass);
        // An expected file that cannot be read is no empty expectation
        AssertEquals(QT3Outcome.FailInconclusive("expected-file"), CheckImpl(A("assert-serialization", "", "file", "missing.out"), Out("")));
    }

    [TestMethod]
    public void TestAssertXml()
    {
        // Whitespace-only text between elements and prefixes are not significant
        AssertTrue(CheckImpl(A("assert-xml", "<out>\n  <p:x xmlns:p='urn:x' a='1'/>\n</out>"), Out("<?xml version=\"1.0\"?><out><q:x xmlns:q=\"urn:x\" a=\"1\"/></out>")).IsPass);
        AssertTrue(CheckImpl(A("assert-xml", "<out><x a='2'/></out>"), Out("<out><x a=\"1\"/></out>")).IsFail);
        AssertTrue(CheckImpl(A("assert-xml", "<out>a  b</out>"), Out("<out>a b</out>")).IsFail);
        AssertTrue(CheckImpl(A("assert-xml", "<out>a  b</out>", "normalize-space", "true"), Out("<out>a b</out>"))
                                                                                                                                                                                                                                    .IsPass);
        // Fragments with several roots and text
        AssertTrue(CheckImpl(A("assert-xml", "<a/>text<b/>"), Out("<a/>text<b/>")).IsPass);
    }

    [TestMethod]
    public void TestExpectedFromFile()
    {
        // CRs are removed and a byte order mark is dropped, as in the reference runner
        File.WriteAllBytes(Path.Combine(this.dir, "exp.out"), [0xef, 0xbb, 0xbf, .. Encoding.UTF8.GetBytes("line1\r\nline2")]);
        AssertTrue(CheckImpl(A("assert-serialization", "", "file", "exp.out"), Out("line1\nline2")).IsPass);
        AssertTrue(CheckImpl(A("assert-serialization", "", "file", "exp.out"), Out("line1 line2")).IsFail);
    }

    [TestMethod]
    public void TestAssert()
    {
        AssertTrue(CheckImpl(A("assert", "/out/x = 'v'"), Out("<out><x>v</x></out>")).IsPass);
        AssertTrue(CheckImpl(A("assert", "/out/x = 'w'"), Out("<out><x>v</x></out>")).IsFail);
        AssertTrue(CheckImpl(Ns("assert", "/h:html", "h", "urn:h"), Out("<html xmlns='urn:h'/>")).IsPass);
        // Unbound prefix: the expression does not compile
        AssertEquals("assert-eval", CheckImpl(A("assert", "/h:html"), Out("<html/>")).Reason);
        // $result is the raw result, here the result tree
        AssertTrue(CheckImpl(A("assert", "$result instance of document-node()"), Out("<a/>")).IsPass);
        // Several roots are the children of one document node, as in the result
        // tree
        AssertTrue(CheckImpl(A("assert", "count(/*) = 2"), Out("<a/><b/>")).IsPass);
        // An HTML result with unclosed void elements
        AssertTrue(CheckImpl(A("assert", "/html/body/br"), Out("<html><body><br>&nbsp;</body></html>")).IsPass);
    }

    [TestMethod]
    public void TestStringValueAndEq()
    {
        AssertTrue(CheckImpl(A("assert-string-value", " a  b "), Out("<x>a <y>b</y></x>")).IsPass);
        AssertTrue(CheckImpl(A("assert-string-value", "a  b", "normalize-space", "false"), Out("<x>a b</x>")).IsFail);
        AssertTrue(CheckImpl(A("assert-eq", "'42'"), Out("<x>42</x>")).IsPass);
        // An untyped result tree compares as the type of the expected value
        AssertTrue(CheckImpl(A("assert-eq", "40 + 2"), Out("42")).IsPass);
        AssertTrue(CheckImpl(A("assert-eq", "43"), Out("42")).IsFail);
    }

    [TestMethod]
    public void TestAssertEqTyped()
    {
        // A typed string is not equal to an integer, even with the same text
        AssertEquals(QT3Outcome.Fail("assert-eq"), CheckImpl(A("assert-eq", "3"), Raw(XdmSequence.Of(XdmAtomic.String("3")))));
        AssertTrue(CheckImpl(A("assert-eq", "3"), Raw(XdmSequence.Of(XdmAtomic.Integer(3)))).IsPass);
        AssertTrue(CheckImpl(A("assert-eq", "3"), Raw(XdmSequence.Of(XdmAtomic.Double(3.0)))).IsPass);
        AssertTrue(CheckImpl(A("assert-eq", "'3'"), Raw(XdmSequence.Of(XdmAtomic.String("3")))).IsPass);
        // Exactly one item
        AssertTrue(CheckImpl(A("assert-eq", "3"), Raw(XdmSequence.Of(XdmAtomic.Integer(3), XdmAtomic.Integer(3))))
                                                                                                                                                                                                                                  .IsFail);
        AssertTrue(CheckImpl(A("assert-eq", "3"), Raw(XdmSequence.Empty)).IsFail);
        // The expected expression must be one atomic value
        AssertEquals(QT3Outcome.FailInconclusive("assert-eq-eval"), CheckImpl(A("assert-eq", "1, 2"), Raw(XdmSequence.Of(XdmAtomic.Integer(1)))));
        AssertEquals(QT3Outcome.FailInconclusive("assert-eq-eval"), CheckImpl(A("assert-eq", "1 +"), Raw(XdmSequence.Of(XdmAtomic.Integer(1)))));
    }

    [TestMethod]
    public void TestSerializationMatches()
    {
        AssertTrue(CheckImpl(A("serialization-matches", "<x>\\d+</x>"), Out("<x>42</x>")).IsPass);
        AssertTrue(CheckImpl(A("serialization-matches", "^<X>", "flags", "i"), Out("<x>42</x>")).IsPass);
        AssertTrue(CheckImpl(A("serialization-matches", "<y>"), Out("<x>42</x>")).IsFail);
        AssertEquals("bad-regex", CheckImpl(A("serialization-matches", "("), Out("<x/>")).Reason);
    }

    [TestMethod]
    public void TestValueAssertions()
    {
        XSLT30Actual two = Raw(XdmSequence.Of(XdmAtomic.Integer(1), XdmAtomic.String("a")));
        AssertTrue(CheckImpl(A("assert-count", "2"), two).IsPass);
        AssertTrue(CheckImpl(A("assert-count", "1"), two).IsFail);
        AssertTrue(CheckImpl(A("assert-deep-eq", "1, 'a'"), two).IsPass);
        AssertTrue(CheckImpl(A("assert-deep-eq", "'a', 1"), two).IsFail);
        AssertTrue(CheckImpl(A("assert-permutation", "'a', 1"), two).IsPass);
        AssertTrue(CheckImpl(A("assert-type", "item()+"), two).IsPass);
        AssertTrue(CheckImpl(A("assert-type", "xs:integer+"), two).IsFail);
        AssertTrue(CheckImpl(A("assert-empty", ""), Raw(XdmSequence.Empty)).IsPass);
        AssertTrue(CheckImpl(A("assert-empty", ""), two).IsFail);
        AssertTrue(CheckImpl(A("assert-true", ""), Raw(XdmSequence.Of(XdmAtomic.True))).IsPass);
        AssertTrue(CheckImpl(A("assert-false", ""), Raw(XdmSequence.Of(XdmAtomic.True))).IsFail);
        // A template result: the raw value is the result tree
        AssertTrue(CheckImpl(A("assert-type", "document-node(element(a))"), Out("<a/>")).IsPass);
        AssertTrue(CheckImpl(A("assert-count", "1"), Out("<a/><b/>")).IsPass);
        // No raw value at all: skipped
        XSLT30Actual noRaw = new XSLT30Actual("<a/>", null, new(), new(), null, "result", null);
        AssertTrue(CheckImpl(A("assert-count", "1"), noRaw).IsSkip);
        // An unknown kind is a harness failure
        AssertEquals(QT3Outcome.FailInconclusive("harness:unknown:assert-unknown"), CheckImpl(A("assert-unknown", ""), noRaw));
    }

    [TestMethod]
    public void TestResultDocumentAndMessages()
    {
        IXdmNode secTree = Doc("<second/>");
        XsltTransformResult result = new XsltTransformResult(XdmSequence.Empty, null, "", [new XsltTransformResult.SecondaryResult("file:///tmp/out/second.xml", XdmSequence.Of(secTree), secTree, "<second/>")], ["<m>hello</m>", "plain"]);
        XSLT30Actual actual = XSLT30Actual.OfResult(result, false, XSLT30Actual.DefaultResultVar, true, "file:///tmp/");
        XSLT30Assertion doc = A("assert-result-document", "", "uri", "out/second.xml", A("assert", "/second"));
        AssertTrue(CheckImpl(doc, actual).IsPass);
        XSLT30Assertion missing = A("assert-result-document", "", "uri", "third.xml");
        AssertEquals("result-document-missing", CheckImpl(missing, actual).Reason);
        // Only the last path segment equal is not the same result
        AssertEquals("result-document-missing", CheckImpl(A("assert-result-document", "", "uri", "second.xml"), actual).Reason);
        AssertEquals("result-document-missing", CheckImpl(A("assert-result-document", "", "uri", "other/second.xml"), actual).Reason);

        AssertTrue(CheckImpl(A("assert-message", "", A("assert", "/m = 'hello'")), actual).IsPass);
        AssertTrue(CheckImpl(A("assert-message", "", A("assert", "/m = 'bye'")), actual).IsFail);
        AssertTrue(CheckImpl(A("assert-message", ""), actual).IsPass);
        AssertTrue(CheckImpl(A("assert-message", ""), Out("<a/>")).IsFail);
    }

    [TestMethod]
    public void TestXmlCompare()
    {
        AssertTrue(XSLT30XmlCompare.IsXmlEqual("<a><!--c--><?p d?></a>", "<a><!--c--><?p d?></a>", false));
        AssertFalse(XSLT30XmlCompare.IsXmlEqual("<a><?p d?></a>", "<a><?q d?></a>", false));
        // Not well-formed: compared as text with whitespace normalised
        AssertTrue(XSLT30XmlCompare.IsXmlEqual("<a>  <b>", "<a> <b>", false));
        AssertEquals("a b", XSLT30XmlCompare.NormalizeSpace("  a \t\n b "));
        AssertEquals("a", XSLT30XmlCompare.TrimSpace(" a "));
    }
}
