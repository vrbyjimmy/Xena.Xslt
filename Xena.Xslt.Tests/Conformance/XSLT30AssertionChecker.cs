// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using System.Xml;
using System.Globalization;
using System.Text;
using Xena.XPath;
using Xena.Xslt.Tests.Conformance.QT3;
using Xena.XPath.Serialize;
using Xena.XPath.Value;
using Xena.XPath.Xdm;
using Xena.XPath.Xdm.Schema;
using Xena.Xslt;
using Xena.Xslt.Runtime;

namespace Xena.Xslt.Tests.Conformance;

/// <summary>
/// Evaluates xslt30-test assertions against the outcome of a transformation, a
/// port of Go's <code>checkXSLTAssert</code>. Most assertions look at the
/// serialised principal result, reparsed where they need a tree; the ones that
/// inspect a sequence (<code>assert-count</code>, <code>assert-type</code>,
/// ...) and type-annotation questions use the raw result. Expressions are
/// evaluated with the XPath engine, with the namespaces in scope on the
/// assertion in the catalog.
/// <p>
/// Rules: <code>error</code> passes for any error unless strict error codes
/// are requested (catalogue: "an implementation is considered to pass a test
/// if the test expects an error and the implementation raises an error,
/// regardless whether the error codes match"); every other assertion fails
/// inconclusively when the transformation raised an error (except the
/// combinators and <code>assert-serialization-error</code>, which look at
/// their children or the error); <code>not</code> passes only if its child
/// was evaluated and is false (QT3AssertionChecker.negate);
/// <code>assert-warning</code> always passes, as in the W3C reference runner;
/// an assertion on the raw result when there is none is a skip. An
/// XPathException while evaluating an assertion fails it
/// inconclusively; any other Throwable propagates, and the case runner
/// reports it as a crash.
/// </summary>
public sealed class XSLT30AssertionChecker
{
    private static readonly XdmQName VarS = new XdmQName("xslt30-s");
    private static readonly XdmQName VarP = new XdmQName("xslt30-p");
    private static readonly XdmQName VarF = new XdmQName("xslt30-f");
    private static readonly XdmQName VarResult = new XdmQName("xslt30-result");
    private static readonly XdmQName VarExpected = new XdmQName("xslt30-expected");

    /// <summary>An unclosed HTML void element start tag.</summary>
    private static readonly Regex HtmlVoidTag = new Regex("<(area|base|basefont|br|col|embed|frame|hr|img|input|isindex|link|meta|param|source|track|wbr)(\\s[^<>]*[^<>/]|\\s*)>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>A whitespace-only run between two tags.</summary>
    private static readonly Regex Indentation = new Regex(">[ \\t\\r\\n]+<", RegexOptions.CultureInvariant);
    /// <summary>A run of XML whitespace.</summary>
    private static readonly Regex WhitespaceRun = new Regex("[ \\t\\r\\n]+", RegexOptions.CultureInvariant);
    /// <summary>
    /// An HTML element whose content the html and xhtml serializers must not
    /// change with indent="yes" (Serialization 3.1 sections 6.1.4 and 7.4.3:
    /// <code>pre</code>, <code>script</code>, <code>style</code>,
    /// <code>title</code>, <code>textarea</code>), with its content.
    /// </summary>
    private static readonly Regex FormattedElement = new Regex("<(pre|script|style|title|textarea)(?:[\\s/][^>]*)?>.*?</\\1\\s*>", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant);
    /// <summary>A real XML declaration at the start of a text.</summary>
    private static readonly Regex XmlDecl = new Regex("^<\\?xml[ \\t\\r\\n][^>]*?\\?>", RegexOptions.CultureInvariant);

    /// <summary>Expression fragments only a type-annotated tree can answer.</summary>
    private static readonly string[] PsviMarkers = { "instance of element(",
        "instance of attribute(",
        "instance of document-node(",
        "instance of schema-element(",
        "schema-element(",
        "schema-attribute(",
        "nilled(",
        "xs:untyped" };

    private readonly string dir;
    private readonly DateTimeOffset now;
    private readonly bool strictErrorCodes;
    private readonly IXdmSchemaSet? schemaSet;

    /// <summary>Create an assertion checker for one test set, without schema set.</summary>
    public XSLT30AssertionChecker(string dir, DateTimeOffset now, bool strictErrorCodes)
        : this(dir, now, strictErrorCodes, null)
    {
    }

    /// <summary>Create an assertion checker for one test set, with the in-scope schema definitions of the stylesheet.</summary>
    public XSLT30AssertionChecker(string dir, DateTimeOffset now, bool strictErrorCodes, IXdmSchemaSet? schemaSet)
    {
        ValueEnforcer.NotNull(dir, "Dir");
        ValueEnforcer.NotNull(now, "Now");
        this.dir = dir;
        this.now = now;
        this.strictErrorCodes = strictErrorCodes;
        this.schemaSet = schemaSet;
    }



    internal static string StripDecl(string s)
    {
        string ret = XSLT30XmlCompare.TrimSpace(s);
        var match = XmlDecl.Match(ret);
        if (match.Success)
            return XSLT30XmlCompare.TrimSpace(ret[(match.Index + match.Length)..]);
        return ret;
    }


    private static string WrapFragment(string s)
    {
        return "<_x_>" + StripDecl(s) + "</_x_>";
    }


    private static IXdmNode? TryParse(string xml)
    {
        try
        {
            return XdmParser.Parse(xml);
        }
        catch (XmlException)
        {
            return null;
        }
    }

    /// <summary>
    /// Parse an xsl:message text as a document node: it may have several element
    /// children, or only text, comments or processing instructions.
    /// </summary>
    private static IXdmNode? ParseMessageDocument(string message)
    {
        IXdmNode? wrapped = QT3XmlCompare.ParseFragment(message);
        if (wrapped == null || wrapped.ChildCount != 1)
            return null;
        IXdmNode wrapper = wrapped.GetChildAtIndex(0);
        IXdmNode ret = IXdmNode.CreateDocument();
        foreach (var child in wrapper.GetAllChildren())
            ret.AppendChild(NodeCopier.CopyDeep(child, true));
        ret.AssignDocumentOrder();
        return ret;
    }

    /// <summary>
    /// Remove the whitespace indent="yes" leaves to the serializer from a text
    /// without formatted elements: whitespace-only runs between tags, and for
    /// xhtml and html also the length of every other whitespace run.
    /// </summary>
    private static string StripIndentationPart(string s, bool html)
    {
        string ret = s;
        if (html)
            ret = WhitespaceRun.Replace(ret, " ");
        return Indentation.Replace(ret, "><");
    }

    /// <summary>
    /// Remove the whitespace that indent="yes" leaves to the serializer of the
    /// given method: whitespace-only runs between tags, and for xhtml and html
    /// also the length of every other whitespace run. For xhtml and html the
    /// content of the formatted elements (<code>pre</code>,
    /// <code>script</code>, <code>style</code>, <code>title</code>,
    /// <code>textarea</code>) is kept as it is, since the serializer must not
    /// change whitespace there.
    /// </summary>
    internal static string StripIndentation(string s, string method)
    {
        bool html = SerializationParams.MethodXhtml.Equals(method) ||
            SerializationParams.MethodHtml.Equals(method);
        if (!html)
            return StripIndentationPart(s, false);
        // Each formatted element is replaced by a placeholder tag (private use
        // characters, which a serialization does not contain as markup) and put
        // back afterwards
        List<string> formatted = new();
        StringBuilder sb = new StringBuilder();
        var last = 0;
        for (var match = FormattedElement.Match(s); match.Success; match = match.NextMatch())
        {
            sb.Append(s, last, match.Index - last).Append("<\uE000").Append(formatted.Count).Append("\uE001>");
            formatted.Add(match.Value);
            last = match.Index + match.Length;
        }
        sb.Append(s, last, s.Length - last);
        string ret = StripIndentationPart(sb.ToString(), true);
        for (int i = 0; i < formatted.Count; ++i)
            ret = ret.Replace("<\uE000" + i + "\uE001>", formatted.Get(i));
        return ret;
    }

    /// <summary>
    /// Make an HTML-serialised result parsable as XML: void element start tags
    /// become self-closing and <code>&amp;nbsp;</code> a character reference.
    /// </summary>
    private static string CloseHtmlVoidTags(string s)
    {
        return HtmlVoidTag.Replace(s.Replace("&nbsp;", "&#xa0;"), "<$1$2/>");
    }

    private static bool IsAssertNeedingPsvi(string expr)
    {
        string norm = XSLT30XmlCompare.NormalizeSpace(expr);
        foreach (var marker in PsviMarkers)
            if (norm.Contains(marker))
                return true;
        return false;
    }

    private static bool IsTreeNeedingPsvi(XSLT30Assertion assertion)
    {
        if ("assert".Equals(assertion.Kind) && IsAssertNeedingPsvi(assertion.Value))
            return true;
        foreach (var child in assertion.Children)
            if (IsTreeNeedingPsvi(child))
                return true;
        return false;
    }


    private static IXdmNode? GetRawDocument(XSLT30Actual actual)
    {
        XdmSequence? raw = actual.RawValue;
        if (raw != null && raw.IsSingleton && raw.First is IXdmNode node && node.IsDocument)
            return node;
        return null;
    }

    /// <summary>
    /// Create the XPath evaluator for an assertion expression: the run's current
    /// date/time, the prefixed namespaces in scope on the assertion in the
    /// catalog (except <code>xml</code>), the given context item and the
    /// in-scope schema of the stylesheet, if any. No base URI and no resource
    /// resolver are set.
    /// </summary>
    private QT3EngineEvaluator CreateEvaluator(XSLT30Assertion assertion, IXdmItem? contextItem)
    {
        QT3EngineEvaluator ret = new QT3EngineEvaluator(this.now);
        foreach (var entry in assertion.Namespaces .EntrySet())
            if (!"xml".Equals(entry.Key))
                ret.DeclareNamespace(entry.Key, entry.Value);
        ret.SetContextItem(contextItem);
        ret.SetSchemaSet(this.schemaSet);
        return ret;
    }

    /// <summary>Evaluate a predicate.</summary>
    private bool? EvalBool(XSLT30Assertion assertion, IXdmItem? contextItem, string expr, Dictionary<XdmQName, XdmSequence> vars)
    {
        try
        {
            return QT3AssertionChecker.GetEffectiveBooleanValue(CreateEvaluator(assertion, contextItem).Evaluate(expr, vars));
        }
        catch (XPathException)
        {
            return null;
        }
    }


    private string? GetExpected(XSLT30Assertion assertion)
    {
        string file = assertion.GetAttribute("file");
        if (!file.IsEmpty)
            try
            {
                byte[] bytes = File.ReadAllBytes(PathOps.Resolve(this.dir, file));
                string encoding = assertion.GetAttribute("encoding");
                string? text = QT3ResourceResolver.DecodeText(bytes, null, encoding.IsEmpty ? null : encoding);
                if (text == null)
                    text = Encoding.UTF8.GetString(bytes);
                return text.Replace("\r", "");
            }
            catch (Exception ex) when (ex is IOException || ex is ArgumentException)
            {
                // Never fall back to the (usually empty) inline value
                return null;
            }
        return assertion.Value;
    }


    private static string? ResolveAgainst(string @base, string @ref)
    {
        try
        {
            var ret = new Uri(new Uri(@base), @ref).AbsoluteUri;
            return ret.StartsWith("file:///", StringComparison.Ordinal) ? "file:/" + ret[8..] : ret;
        }
        catch (Exception ex) when (ex is UriFormatException || ex is ArgumentException)
        {
            return null;
        }
    }

    /// <summary>
    /// Find the secondary result an <code>assert-result-document</code> names.
    /// The catalogue's <code>uri</code> is relative to the base output URI, and
    /// so is the <code>href</code> of <code>xsl:result-document</code>: both are
    /// resolved against the base output URI of the transformation (or, if it had
    /// none, the test-set directory, the harness's implementation-defined
    /// choice) and must be equal. If either does not resolve, the texts must be
    /// equal.
    /// </summary>
    internal XsltTransformResult. SecondaryResult? FindSecondary(XSLT30Actual actual, string uri)
    {
        string? @base = actual.BaseOutputUri;
        if (@base == null)
        {
            @base = XSLT30ResourceResolver.GetFileUri(this.dir.FullPath());
            if (!@base.EndsWith("/", StringComparison.Ordinal))
                @base += "/";
        }
        string? want = ResolveAgainst(@base, uri.JavaTrim());
        foreach (var sec in actual.Secondaries)
        {
            string? got = ResolveAgainst(@base, sec.Href);
            if (want != null && got != null ? want.Equals(got) : uri.JavaTrim().Equals(sec.Href))
                return sec;
        }
        return null;
    }


    private string? ResolveHref(string href)
    {
        try
        {
            if (Uri.TryCreate(href, UriKind.Absolute, out var uri) && !href.StartsWith('/'))
                return uri.AbsoluteUri;
        }
        catch (UriFormatException)
        {
            // treat as a file name
        }
        try
        {
            return XSLT30ResourceResolver.GetFileUri(PathOps.Resolve(this.dir, href).FullPath());
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    /// <summary>
    /// Evaluate the expression of an <code>assert</code> with the document as
    /// context item. The raw result is bound to the result variable (empty
    /// sequence if there is none) unless the variable name is empty.
    /// </summary>
    private QT3Outcome EvalAssertOn(XSLT30Assertion assertion, IXdmNode doc, XSLT30Actual actual)
    {
        Dictionary<XdmQName, XdmSequence> vars = new();
        if (!actual.ResultVar .IsEmpty)
        {
            XdmSequence? raw = actual.RawValue;
            vars.Put(new XdmQName(actual.ResultVar), raw != null ? raw : XdmSequence.Empty);
        }
        bool? value = EvalBool(assertion, doc, assertion.Value.JavaTrim(), vars);
        if (value == null)
            return QT3Outcome.FailInconclusive("assert-eval");
        return QT3Outcome.Of(value.Value, "assert");
    }

    /// <summary>
    /// Check an <code>assert</code>: find the document the expression is
    /// evaluated on, then evaluate it. For a message, that is the message parsed
    /// as a document node. Otherwise the raw principal result tree is used if
    /// the expression needs type annotations, or if the output is no markup at
    /// all (a text result). Else the serialised output is reparsed, trying in
    /// turn: as a document; as a document node with several top-level children;
    /// wrapped in <code>&lt;_x_&gt;</code>; with HTML void tags closed (unwrapped,
    /// then wrapped); as XML 1.1 (unwrapped, then wrapped). A reparsed document
    /// gets the base URI of the outcome if it has none. If nothing parses, the
    /// raw tree is the last resort.
    /// </summary>
    private QT3Outcome CheckAssert(XSLT30Assertion assertion, XSLT30Actual actual)
    {
        IXdmNode? rawDoc = GetRawDocument(actual);
        if (actual.Message)
        {
            // The message itself, as a document node
            if (rawDoc == null)
                return QT3Outcome.FailInconclusive("assert-parse");
            return EvalAssertOn(assertion, rawDoc, actual);
        }
        // Serialising discards type annotations: only the raw tree can answer
        if (rawDoc != null && IsAssertNeedingPsvi(assertion.Value))
            return EvalAssertOn(assertion, rawDoc, actual);
        // No markup at all (a text result): the raw tree is that document
        if (rawDoc != null && !StripDecl(actual.Output).StartsWith("<", StringComparison.Ordinal))
            return EvalAssertOn(assertion, rawDoc, actual);

        string output = actual.Output;
        IXdmNode? doc = TryParse(StripDecl(output));
        if (doc == null)
        {
            // Several top-level elements (or top-level text): a document node with
            // these children, as the result tree has
            doc = ParseMessageDocument(StripDecl(output))!;
        }
        if (doc == null)
            doc = TryParse(WrapFragment(output))!;
        if (doc == null)
        {
            // An HTML result: close the void tags, unwrapped first
            doc = TryParse(StripDecl(CloseHtmlVoidTags(output)))!;
            if (doc == null)
                doc = TryParse(WrapFragment(CloseHtmlVoidTags(output)))!;
        }
        if (doc == null)
        {
            // XML 1.1 only content
            doc = TryParse("<?xml version=\"1.1\"?>" + StripDecl(output))!;
            if (doc == null)
                doc = TryParse("<?xml version=\"1.1\"?>" + WrapFragment(output))!;
        }
        if (doc != null)
        {
            if (actual.BaseUri != null && doc.BaseUri == null)
                doc.BaseUri = actual.BaseUri;
        }
        else
            doc = rawDoc!;
        if (doc == null)
            return QT3Outcome.FailInconclusive("assert-parse");
        return EvalAssertOn(assertion, doc, actual);
    }

    /// <summary>
    /// Check an assertion on the raw result sequence:
    /// <ul>
    /// <li><code>assert-empty</code>: the sequence is empty;</li>
    /// <li><code>assert-count</code>: its length equals the (trimmed) integer
    /// text; a text that is no integer is an inconclusive fail;</li>
    /// <li><code>assert-true</code>/<code>assert-false</code>: a single
    /// <code>xs:boolean</code> (or derived) with that value;</li>
    /// <li><code>assert-deep-eq</code>: <code>fn:deep-equal</code> of the result
    /// and the expression;</li>
    /// <li><code>assert-type</code>: <code>$result instance of T</code>;</li>
    /// <li><code>assert-permutation</code>: the same number of items, and every
    /// item of the result occurs equally often (by <code>fn:deep-equal</code>) in
    /// the result and the expected sequence.</li>
    /// </ul>
    /// The expressions are evaluated without a context item, with the result
    /// bound to an internal variable.
    /// </summary>
    private QT3Outcome CheckValueAssert(XSLT30Assertion assertion, XdmSequence raw)
    {
        string kind = assertion.Kind;
        string text = assertion.Value.JavaTrim();
        switch (kind)
        {
            case "assert-empty":
                return QT3Outcome.Of(raw.IsEmpty, kind);
            case "assert-count":
                try
                {
                    return QT3Outcome.Of(raw.Count == int.Parse(text), kind);
                }
                catch (FormatException)
                {
                    return QT3Outcome.FailInconclusive(kind + "-eval");
                }
            case "assert-true":
            case "assert-false":
            {
                bool expected = "assert-true".Equals(kind);
                return QT3Outcome.Of(raw.IsSingleton &&
                    raw.First is XdmAtomic atomic &&
                    atomic.Type .IsDerivedFrom(AtomicType.Boolean) &&
                    atomic.BooleanValue == expected, kind);
            }
            default:
                break;
        }
        string expr;
        switch (kind)
        {
            case "assert-deep-eq":
                expr = "deep-equal($xslt30-result, (" + text + "))";
                break;
            case "assert-type":
                // Like the W3C reference runner: "$result instance of T"
                expr = "$xslt30-result instance of " + text;
                break;
            case "assert-permutation":
                expr = "let $e := (" +
                    text +
                    ") return count($xslt30-result) eq count($e) and " +
                    "(every $r in $xslt30-result satisfies " +
                    "count($xslt30-result[deep-equal(., $r)]) eq count($e[deep-equal(., $r)]))";
                break;
            default:
                return QT3Outcome.FailInconclusive("harness:unknown:" + kind);
        }
        Dictionary<XdmQName, XdmSequence> vars = new();
        vars.Put(VarResult, raw);
        bool? value = EvalBool(assertion, null, expr, vars);
        if (value == null)
            return QT3Outcome.FailInconclusive(kind + "-eval");
        return QT3Outcome.Of(value.Value, kind);
    }

    /// <summary>
    /// Check <code>assert-eq</code> (catalogue: the expected value is an XPath
    /// expression, and the result must be an atomic value that compares equal
    /// to it under the rules of <code>eq</code>; the catalogue names an untyped
    /// atomic value as acceptable, so an untyped value is cast to the type of
    /// the expected one, as in a general comparison). The result is the raw
    /// result: it must be exactly one item, atomised (a result tree gives its
    /// untyped string value), and the expected expression must give exactly one
    /// atomic value. Values whose types cannot be compared (e.g.
    /// <code>xs:string "3"</code> and the integer 3) are not equal.
    /// </summary>
    private QT3Outcome CheckEq(XSLT30Assertion assertion, XSLT30Actual actual)
    {
        XdmSequence? raw = actual.RawValue;
        if (raw == null)
            return QT3Outcome.FailInconclusive("assert-eq-no-result");
        XdmSequence want;
        try
        {
            want = CreateEvaluator(assertion, null).Evaluate(assertion.Value.JavaTrim(), new());
        }
        catch (XPathException)
        {
            return QT3Outcome.FailInconclusive("assert-eq-eval");
        }
        if (!want.IsSingleton || !(want.First is XdmAtomic))
            return QT3Outcome.FailInconclusive("assert-eq-eval");
        if (!raw.IsSingleton)
            return QT3Outcome.Fail("assert-eq");
        Dictionary<XdmQName, XdmSequence> vars = new();
        vars.Put(VarResult, raw);
        vars.Put(VarExpected, want);
        XdmSequence equal;
        try
        {
            // Single items on both sides: "=" is "eq" with an untyped value cast
            // to the type of the other operand; incomparable types raise XPTY0004
            equal = CreateEvaluator(assertion, null).Evaluate("data($xslt30-result) = $xslt30-expected", vars);
        }
        catch (XPathException)
        {
            return QT3Outcome.Fail("assert-eq");
        }
        bool? value = QT3AssertionChecker.GetEffectiveBooleanValue(equal);
        return QT3Outcome.Of(value != null && value.Value, "assert-eq");
    }

    /// <summary>
    /// Check one assertion.
    /// <p>
    /// The combinators and the assertions that look at the error come first:
    /// <code>error</code> passes on any error (see
    /// QT3AssertionChecker.checkErrorCode: with strict error codes the
    /// code must match, unless it is empty or <code>*</code>; otherwise a wrong
    /// code passes with a note); <code>assert-message</code> passes if any
    /// <code>xsl:message</code> text satisfies the nested assertion (which sees
    /// the message text as output; an <code>assert</code> is evaluated on it as
    /// a document node), or without a nested assertion if there is a message at
    /// all; <code>assert-serialization-error</code> needs an error that is a
    /// serialization error (code <code>SE*</code>, catalogue: "the
    /// transformation can be executed without error, but serializing the
    /// result produces a serialization error"), whose code is judged like that
    /// of <code>error</code>; <code>all-of</code> passes if every child passes
    /// (a skipping child fails it); <code>any-of</code> see
    /// QT3AssertionChecker.combineAnyOf; <code>not</code> passes only if
    /// its single child was evaluated and is false (see
    /// QT3AssertionChecker.negate), so a child that fails because the
    /// transformation raised an error, cannot be evaluated or is skipped fails
    /// <code>not</code>.
    /// <p>
    /// Every other assertion fails inconclusively with
    /// <code>errored:&lt;code&gt;</code> after an error. Then:
    /// <ul>
    /// <li><code>assert-xml</code>: the expected XML (inline or from
    /// <code>file</code>) and the output compared by
    /// boolean); failing
    /// that, against the result tree serialised as XML (html and xhtml
    /// output).</li>
    /// <li><code>assert-serialization</code>: the texts must be equal exactly
    /// (catalogue: "in principle, the serialization must match exactly"; a file
    /// is read without CRs), or whitespace normalised with
    /// <code>normalize-space="true"</code>; failing that, after indent="yes"
    /// output, with the whitespace the serializer may add or change removed
    /// from both (see .stripIndentation) and both trimmed.</li>
    /// <li><code>serialization-matches</code>: <code>fn:matches</code> of the
    /// output, the trimmed regex and the <code>flags</code>; an invalid regex
    /// fails inconclusively with <code>bad-regex</code>.</li>
    /// <li><code>assert-string-value</code>: the string value of the output
    /// (reparsed as a fragment if possible, else the text) equals the expected
    /// text, both whitespace normalised unless
    /// <code>normalize-space="false"</code>.</li>
    /// <li><code>assert-result-document</code>: the secondary result named by
    /// <code>uri</code> exists (see .findSecondary), and the nested
    /// assertion holds for its serialisation (or its tree, if the nested
    /// assertion needs type annotations).</li>
    /// <li><code>assert-eq</code>: see ._checkEq.</li>
    /// <li><code>assert</code>: see ._checkAssert.</li>
    /// <li><code>assert-count</code>, <code>assert-deep-eq</code>,
    /// <code>assert-type</code>, <code>assert-empty</code>,
    /// <code>assert-true</code>, <code>assert-false</code>,
    /// <code>assert-permutation</code>: on the raw result (skip if there is
    /// none), see ._checkValueAssert.</li>
    /// </ul>
    /// An expected <code>file</code> that cannot be read fails inconclusively
    /// with <code>expected-file</code>. Any other kind is an inconclusive fail
    /// <code>harness:unknown:&lt;kind&gt;</code>.
    /// </summary>
    public QT3Outcome Check(XSLT30Assertion assertion, XSLT30Actual actual)
    {
        string kind = assertion.Kind;
        XPathException? error = actual.Error;
        switch (kind)
        {
            case "error":
                if (error == null)
                    return QT3Outcome.Fail("expected-error");
                return QT3AssertionChecker.CheckErrorCode(assertion.GetAttribute("code"), error, this.strictErrorCodes);
            case "assert-message":
                if (assertion.Children.IsEmpty)
                    return QT3Outcome.Of(actual.Messages .IsNotEmpty, "no-message");
                foreach (var messageText in actual.Messages)
                {
                    IXdmNode? messageDoc = ParseMessageDocument(messageText);
                    XSLT30Actual message = new XSLT30Actual(messageText, null, actual.Secondaries, actual.Messages, messageDoc == null ? null : XdmSequence.Of(messageDoc), "", actual.BaseUri, null, true, null, actual.BaseOutputUri);
                    if (Check(assertion.Children.FirstOrNull!, message).IsPass)
                        return QT3Outcome.Pass();
                }
                return QT3Outcome.Fail("assert-message");
            case "assert-warning":
                // As in the W3C reference runner: warnings cannot be tested
                return QT3Outcome.Pass();
            case "assert-serialization-error":
                if (error == null)
                    return QT3Outcome.Fail("expected-serialization-error");
                if (!QT3AssertionChecker.IsSerializationError(error))
                    return QT3Outcome.Fail("serialization-error-code");
                return QT3AssertionChecker.CheckErrorCode(assertion.GetAttribute("code"), error, this.strictErrorCodes);
            case "all-of":
                foreach (var child in assertion.Children)
                {
                    QT3Outcome outcome = Check(child, actual);
                    if (!outcome.IsPass)
                        return outcome.IsSkip ? QT3Outcome.FailInconclusive("all-of") : outcome;
                }
                return QT3Outcome.Pass();
            case "any-of":
            {
                List<QT3Outcome> outcomes = new();
                foreach (var child in assertion.Children)
                {
                    QT3Outcome outcome = Check(child, actual);
                    outcomes.Add(outcome);
                    if (outcome.IsPass)
                        break;
                }
                return QT3AssertionChecker.CombineAnyOf(outcomes);
            }
            case "not":
                if (assertion.Children.Count != 1)
                    return QT3Outcome.FailInconclusive("harness:not-children");
                return QT3AssertionChecker.Negate(Check(assertion.Children.FirstOrNull!, actual));
            default:
                break;
        }

        if (error != null)
            return QT3Outcome.FailInconclusive("errored:" + error.Code);

        string output = actual.Output;
        bool normalizeSpace = "true".Equals(assertion.GetAttribute("normalize-space"));
        switch (kind)
        {
            case "assert-xml":
            {
                string? expected = GetExpected(assertion);
                if (expected == null)
                    return QT3Outcome.FailInconclusive("expected-file");
                if (XSLT30XmlCompare.IsXmlEqual(expected, output, normalizeSpace))
                    return QT3Outcome.Pass();
                // The result tree, without what the html/xhtml serializer adds
                return QT3Outcome.Of(actual.TreeXml != null &&
                    XSLT30XmlCompare.IsXmlEqual(expected, actual.TreeXml, normalizeSpace), kind);
            }
            case "assert-serialization":
            {
                string? expected = GetExpected(assertion);
                if (expected == null)
                    return QT3Outcome.FailInconclusive("expected-file");
                if (normalizeSpace ? XSLT30XmlCompare.NormalizeSpace(expected)
                                                                                                    .Equals(XSLT30XmlCompare.NormalizeSpace(output))
                                                        : expected.Equals(output))
                    return QT3Outcome.Pass();
                // With indent="yes" Serialization 3.1 leaves some whitespace to the
                // serializer (also before and after the outermost markup); only that
                // is ignored
                string? indented = actual.IndentedMethod;
                return QT3Outcome.Of(indented != null &&
                    XSLT30XmlCompare.TrimSpace(StripIndentation(expected, indented))
                                                                                            .Equals(XSLT30XmlCompare.TrimSpace(StripIndentation(output, indented))), kind);
            }
            case "serialization-matches":
            {
                Dictionary<XdmQName, XdmSequence> vars = new();
                vars.Put(VarS, XdmSequence.Of(XdmAtomic.String(output)));
                vars.Put(VarP, XdmSequence.Of(XdmAtomic.String(XSLT30XmlCompare.TrimSpace(assertion.Value))));
                vars.Put(VarF, XdmSequence.Of(XdmAtomic.String(assertion.GetAttribute("flags"))));
                bool? match = EvalBool(assertion, null, "matches($xslt30-s, $xslt30-p, $xslt30-f)", vars);
                if (match == null)
                    return QT3Outcome.FailInconclusive("bad-regex");
                return QT3Outcome.Of(match.Value, kind);
            }
            case "assert-string-value":
            {
                string want = assertion.Value;
                string got = output;
                IXdmNode? doc = QT3XmlCompare.ParseFragment(output);
                if (doc != null)
                    got = doc.StringValue;
                // normalize-space defaults to true for this assertion
                if (!"false".Equals(assertion.GetAttribute("normalize-space")))
                {
                    want = XSLT30XmlCompare.NormalizeSpace(want);
                    got = XSLT30XmlCompare.NormalizeSpace(got);
                }
                return QT3Outcome.Of(want.Equals(got), kind);
            }
            case "assert-result-document":
            {
                XsltTransformResult.SecondaryResult? sec = FindSecondary(actual, assertion.GetAttribute("uri"));
                if (sec == null)
                    return QT3Outcome.Fail("result-document-missing");
                if (assertion.Children.IsEmpty)
                    return QT3Outcome.Pass();
                XSLT30Assertion? child = assertion.Children.FirstOrNull;
                XdmSequence? secRaw = null;
                if (sec.Tree != null && sec.Tree .IsDocument && IsTreeNeedingPsvi(child!))
                    secRaw = XdmSequence.Of(sec.Tree);
                return Check(child!, new XSLT30Actual(sec.Serialized, null, actual.Secondaries, actual.Messages, secRaw, "", ResolveHref(sec.Href), null, false, null, actual.BaseOutputUri));
            }
            case "assert-eq":
                return CheckEq(assertion, actual);
            case "assert":
                return CheckAssert(assertion, actual);
            case "assert-count":
            case "assert-deep-eq":
            case "assert-type":
            case "assert-empty":
            case "assert-true":
            case "assert-false":
            case "assert-permutation":
            {
                // These inspect the raw result sequence; the serialised output
                // cannot answer them
                XdmSequence? raw = actual.RawValue;
                if (raw == null)
                    return QT3Outcome.Skip("assert:" + kind);
                return CheckValueAssert(assertion, raw);
            }
            default:
                return QT3Outcome.FailInconclusive("harness:unknown:" + kind);
        }
    }
}
