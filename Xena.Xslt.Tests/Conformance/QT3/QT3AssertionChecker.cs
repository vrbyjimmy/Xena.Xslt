// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using System.Globalization;
using Xena.XPath;
using Xena.XPath.Value;
using Xena.XPath.Xdm;
using System.Text;

namespace Xena.Xslt.Tests.Conformance.QT3;

/// <summary>
/// Evaluates FOTS assertions against a test result, a port of Go's
/// <c>checkAssert</c>. Expressions in assertions are evaluated by the
/// engine under test (through IQT3Evaluator), so an assertion the
/// engine cannot evaluate is a failure, not a skip. An XPathException
/// while evaluating an assertion fails that assertion inconclusively; any
/// other Throwable propagates, and the case runner reports it as a
/// crash.
/// <para/>
/// <c>error</c> passes for any error (FOTS: "an implementation is
/// considered to pass a test if the test expects an error and the
/// implementation raises an error, regardless whether the error codes match");
/// with strict error codes the code must match. A code mismatch is reported
/// as QT3Outcome.NOTE_ERROR_CODE either way. Every other assertion
/// fails inconclusively when the test raised an error.
/// </summary>
public sealed class QT3AssertionChecker
{
    /// <summary>The variable name of the test result in assertion expressions.</summary>
    public static readonly XdmQName ResultVar = new XdmQName("result");

    private const string Errored = "errored";

    private readonly IQT3Evaluator evaluator;
    private readonly string dir;
    private readonly bool strictErrorCodes;

    /// <summary>Constructor without strict error codes.</summary>
    public QT3AssertionChecker(IQT3Evaluator evaluator, string dir)
        : this(evaluator, dir, false)
    {
    }

    /// <summary>Create an assertion checker for one test set.</summary>
    public QT3AssertionChecker(IQT3Evaluator evaluator, string dir, bool strictErrorCodes)
    {
        this.evaluator = evaluator;
        this.dir = dir;
        this.strictErrorCodes = strictErrorCodes;
    }

    /// <summary>Compare an expected error code of the catalogue with a raised error.</summary>
    public static bool IsErrorCodeMatching(string expected, XPathException error)
    {
        var want = global::Xena.XPath.Numerics.JavaText.Strip(expected);
        if (want.Length == 0 || "*".Equals(want))
            return true;
        var got = error.CodeName;
        if (want.StartsWith("Q{", StringComparison.Ordinal))
        {
            var end = want.IndexOf('}');
            return end > 0 &&
                want[2..end].Equals(got.NamespaceUri) &&
                want[(end + 1)..].Equals(got.LocalName);
        }
        return XPathException.ErrorNamespace.Equals(got.NamespaceUri) && want.Equals(got.LocalName);
    }

    /// <summary>Check whether an error is a serialisation error.</summary>
    public static bool IsSerializationError(XPathException error)
    {
        var code = error.CodeName;
        return XPathException.ErrorNamespace.Equals(code.NamespaceUri) && code.LocalName.StartsWith("SE", StringComparison.Ordinal);
    }

    /// <summary>Judge an error raised where an error was expected.</summary>
    public static QT3Outcome CheckErrorCode(string expectedCode, XPathException error, bool strictErrorCodes)
    {
        if (IsErrorCodeMatching(expectedCode, error))
            return QT3Outcome.Pass();
        return strictErrorCodes ? QT3Outcome.Fail(QT3Outcome.NoteErrorCode)
                                                          : QT3Outcome.PassWithNote(QT3Outcome.NoteErrorCode);
    }

    /// <summary>
    /// Combine the outcomes of the children of <c>any-of</c>: the first
    /// pass wins; else a skip if every child was skipped; else a fail that is
    /// conclusive only if every child failed conclusively (a skipped child among
    /// failing ones never turns the result into a skip).
    /// </summary>
    public static QT3Outcome CombineAnyOf(IEnumerable<QT3Outcome> outcomes)
    {
        var allSkipped = true;
        var allConclusive = true;
        string? skip = null;
        QT3Outcome? noted = null;
        foreach (var outcome in outcomes)
        {
            if (outcome.IsPass)
            {
                if (!QT3Outcome.NoteErrorCode.Equals(outcome.Reason))
                    return outcome;
                noted ??= outcome;
                continue;
            }
            if (outcome.IsSkip)
            {
                if (skip == null)
                    skip = outcome.Reason;
                allConclusive = false;
            }
            else
            {
                allSkipped = false;
                if (!outcome.IsConclusiveFail)
                    allConclusive = false;
            }
        }
        if (noted != null)
            return noted;
        if (allSkipped && skip != null)
            return QT3Outcome.Skip(skip);
        return allConclusive ? QT3Outcome.Fail("any-of") : QT3Outcome.FailInconclusive("any-of");
    }

    /// <summary>
    /// Judge <c>not</c> from the outcome of its child: it passes only if
    /// the child was evaluated and is false (a conclusive fail). A passing
    /// child fails it conclusively; a skipped child or one that could not be
    /// evaluated (the test raised an error, an expression did not evaluate, a
    /// harness problem) fails it inconclusively.
    /// </summary>
    public static QT3Outcome Negate(QT3Outcome child)
    {
        if (child.IsConclusiveFail)
            return QT3Outcome.Pass();
        if (child.IsPass)
            return QT3Outcome.Fail("not");
        return QT3Outcome.FailInconclusive("not:" + child.Reason);
    }

    /// <summary>Effective boolean value (XPath 3.1 section 2.4.3).</summary>
    public static bool? GetEffectiveBooleanValue(XdmSequence seq)
    {
        if (seq.IsEmpty)
            return false;
        var first = seq.First;
        if (first is IXdmNode)
            return true;
        if (!seq.IsSingleton || !(first is XdmAtomic atomic))
            return null;
        var type = atomic.Type;
        if (type.IsDerivedFrom(AtomicType.Boolean))
            return atomic.BooleanValue;
        if (atomic.IsStringLike)
            return (atomic.StringValue.Length != 0);
        if (atomic.IsNumeric)
        {
            var d = atomic.GetAsDouble();
            return (d != 0 && !double.IsNaN(d));
        }
        return null;
    }


    private static string? GetString(XdmSequence seq)
    {
        if (seq.IsEmpty)
            return "";
        if (seq.IsSingleton && seq.First is XdmAtomic atomic && atomic.IsStringLike)
            return atomic.StringValue;
        return null;
    }

    /// <summary>Collapse runs of XML whitespace, like fn:normalize-space.</summary>
    internal static string NormalizeSpace(string s)
    {
        var trimmed = System.Text.RegularExpressions.Regex.Replace(s, "^[ \\t\\r\\n]+|[ \\t\\r\\n]+$", "");
        return System.Text.RegularExpressions.Regex.Replace(trimmed, "[ \\t\\r\\n]+", " ");
    }


    private Dictionary<XdmQName, XdmSequence> Vars(XdmSequence? result, Dictionary<XdmQName, XdmSequence>? more)
    {
        var ret = new Dictionary<XdmQName, XdmSequence>();
        if (result != null)
            ret[ResultVar] = result;
        if (more != null)
            foreach (var entry in more)
                ret[entry.Key] = entry.Value;
        return ret;
    }

    /// <summary>Evaluate a predicate with <c>$result</c> bound.</summary>
    private bool? EvalBool(string expr, XdmSequence? result)
    {
        try
        {
            return GetEffectiveBooleanValue(this.evaluator.Evaluate(expr, Vars(result, null)));
        }
        catch (XPathException)
        {
            return null;
        }
    }


    private string? Serialize(XdmSequence result, Wrapper<XPathException>? errorOut)
    {
        try
        {
            return GetString(this.evaluator.Evaluate("serialize($result)", Vars(result, null)));
        }
        catch (XPathException ex)
        {
            errorOut?.Set(ex);
            return null;
        }
    }

    /// <summary>
    /// Evaluate an assertion expression with <c>$result</c> bound and
    /// judge it by its effective boolean value.
    /// </summary>
    private QT3Outcome CheckBool(string expr, XdmSequence result, string kind, string evalFailReason)
    {
        var value = EvalBool(expr, result);
        if (value == null)
            return QT3Outcome.FailInconclusive(evalFailReason);
        return QT3Outcome.Of(value.Value, kind);
    }

    private static bool IsSingleBoolean(XdmSequence result, bool expected)
    {
        // Equivalent to "$result eq true()" / "$result eq false()": a single
        // boolean; anything else is a type error or a cardinality error
        return result.IsSingleton &&
            result.First is XdmAtomic atomic &&
            atomic.Type.IsDerivedFrom(AtomicType.Boolean) &&
            atomic.BooleanValue == expected;
    }

    /// <summary>
    /// Check one assertion (FOTS catalogue schema). <c>all-of</c> passes
    /// if every child passes and otherwise returns the first non-pass;
    /// <c>any-of</c> see .combineAnyOf; <c>not</c> see
    /// .negate (another number of children than one is a harness
    /// fail); <c>error</c> passes for any error, see
    /// .checkErrorCode. With an error, every other known assertion fails
    /// inconclusively with <c>errored:CODE</c>. Otherwise:
    /// <ul>
    /// <li><c>assert-true</c>/<c>assert-false</c>: exactly one
    /// boolean with that value.</li>
    /// <li><c>assert-empty</c>, <c>assert-count</c> (the trimmed
    /// text as integer): the item count.</li>
    /// <li><c>assert-type</c>: <c>$result instance of T</c>.</li>
    /// <li><c>assert-eq</c>: <c>$result eq (V)</c>;
    /// <c>assert-deep-eq</c>: <c>deep-equal($result, (V))</c>;
    /// <c>assert</c>: the EBV of the expression;
    /// <c>assert-permutation</c>: the same items as <c>(V)</c> by
    /// <c>deep-equal</c> with the same multiplicities, in any order.</li>
    /// <li><c>assert-string-value</c>: the string values joined with a
    /// space must equal the text exactly, or after normalising whitespace on
    /// both sides with <c>normalize-space="true"</c>.</li>
    /// <li><c>assert-xml</c> (and its old name
    /// <c>assert-serialization</c>): <c>serialize($result)</c>
    /// compared with the text or the <c>file</c> by
    /// QT3XmlCompare.isXmlEqual.</li>
    /// <li><c>serialization-matches</c>: <c>fn:matches</c> of the
    /// serialisation with the pattern and <c>flags</c> (unanchored).</li>
    /// <li><c>assert-serialization-error</c>: serialising the result
    /// raises a serialization error (a code <c>SE*</c>); its code is
    /// judged like that of <c>error</c>.</li>
    /// </ul>
    /// The serialisation always uses the default parameters of
    /// <c>fn:serialize</c>. An expression that does not evaluate fails
    /// inconclusively. An unknown assertion kind is an inconclusive fail
    /// <c>harness:unknown:kind</c>.
    /// </summary>
    public QT3Outcome Check(QT3Assertion assertion, XdmSequence? result, XPathException? error)
    {
        var kind = assertion.Kind;
        switch (kind)
        {
            case "all-of":
                foreach (var child in assertion.Children)
                {
                    var outcome = Check(child, result, error);
                    if (!outcome.IsPass)
                        return outcome;
                }
                return QT3Outcome.Pass();
            case "any-of":
            {
                var outcomes = new List<QT3Outcome>();
                foreach (var child in assertion.Children)
                {
                    var outcome = Check(child, result, error);
                    outcomes.Add(outcome);
                    // An error of another code passes too (FOTS), but an alternative of the right code is looked for first
                    if (outcome.IsPass && !QT3Outcome.NoteErrorCode.Equals(outcome.Reason))
                        break;
                }
                return CombineAnyOf(outcomes);
            }
            case "not":
                if (assertion.Children.Count == 1)
                    return Negate(Check(assertion.Children.FirstOrDefault()!, result, error));
                return QT3Outcome.FailInconclusive("harness:not-children");
            case "error":
                if (error == null)
                    return QT3Outcome.Fail(kind);
                return CheckErrorCode(assertion.GetAttribute("code"), error, this.strictErrorCodes);
            default:
                break;
        }

        if (error != null || result == null)
        {
            // Every remaining assertion needs a result
            switch (kind)
            {
                case "assert-true":
                case "assert-false":
                case "assert-empty":
                case "assert-count":
                case "assert-type":
                case "assert-eq":
                case "assert-deep-eq":
                case "assert-string-value":
                case "assert":
                case "assert-xml":
                case "assert-serialization":
                case "serialization-matches":
                case "assert-serialization-error":
                case "assert-permutation":
                    return QT3Outcome.FailInconclusive(error != null ? Errored + ":" + error.Code : Errored);
                default:
                    return QT3Outcome.FailInconclusive("harness:unknown:" + kind);
            }
        }

        switch (kind)
        {
            case "assert-true":
                return QT3Outcome.Of(IsSingleBoolean(result, true), kind);
            case "assert-false":
                return QT3Outcome.Of(IsSingleBoolean(result, false), kind);
            case "assert-empty":
                return QT3Outcome.Of(result.IsEmpty, kind);
            case "assert-count":
            {
                int expected;
                try
                {
                    expected = int.Parse(global::Xena.XPath.Numerics.JavaText.Strip(assertion.Value), CultureInfo.InvariantCulture);
                }
                catch (FormatException)
                {
                    return QT3Outcome.FailInconclusive("count-eval");
                }
                return QT3Outcome.Of(result.Count == expected, kind);
            }
            case "assert-type":
                return CheckBool("$result instance of " + global::Xena.XPath.Numerics.JavaText.Strip(assertion.Value), result, kind, "type-parse");
            case "assert-eq":
                return CheckBool("$result eq (" + assertion.Value + ")", result, kind, "eq-eval");
            case "assert-deep-eq":
                return CheckBool("deep-equal($result, (" + assertion.Value + "))", result, kind, "deepeq-eval");
            case "assert":
                return CheckBool(assertion.Value, result, kind, "assert-eval");
            case "assert-permutation":
                // Some reordering of $result is deep-equal to the expected sequence
                return CheckBool("let $e := (" +
                    assertion.Value +
                    ") return count($result) eq count($e) and " +
                    "(every $r in $result satisfies " +
                    "count($result[deep-equal(., $r)]) eq count($e[deep-equal(., $r)]))", result, kind, "permutation-eval");
            case "assert-string-value":
            {
                string? got;
                try
                {
                    got = GetString(this.evaluator.Evaluate("string-join(for $r in $result return string($r), ' ')", Vars(result, null)));
                }
                catch (XPathException)
                {
                    got = null;
                }
                if (got == null)
                    return QT3Outcome.FailInconclusive("strval");
                var want = assertion.Value;
                if ("true".Equals(assertion.GetAttribute("normalize-space")))
                {
                    got = NormalizeSpace(got);
                    want = NormalizeSpace(want);
                }
                return QT3Outcome.Of(got.Equals(want), kind);
            }
            case "assert-xml":
            case "assert-serialization":
            {
                // assert-serialization is the old name of assert-xml
                var want = assertion.Value;
                var file = assertion.GetAttribute("file");
                if (file.Length != 0)
                {
                    try
                    {
                        want = File.ReadAllText(Path.Combine(this.dir, file), Encoding.UTF8);
                    }
                    catch (IOException)
                    {
                        return QT3Outcome.FailInconclusive("xml-file");
                    }
                }
                var got = Serialize(result, null);
                if (got == null)
                    return QT3Outcome.FailInconclusive("serialize");
                return QT3Outcome.Of(QT3XmlCompare.IsXmlEqual(want, got, "true".Equals(assertion.GetAttribute("ignore-prefixes"))), kind);
            }
            case "serialization-matches":
            {
                var got = Serialize(result, null);
                if (got == null)
                    return QT3Outcome.FailInconclusive("serialize");
                // The regex is the engine's (XSD/XPath flavour), via fn:matches
                var more = new Dictionary<XdmQName, XdmSequence>();
                more[new XdmQName("qt3-s")] = XdmSequence.Of(XdmAtomic.String(got));
                more[new XdmQName("qt3-p")] = XdmSequence.Of(XdmAtomic.String(assertion.Value));
                more[new XdmQName("qt3-f")] = XdmSequence.Of(XdmAtomic.String(assertion.GetAttribute("flags")));
                bool? match;
                try
                {
                    match = GetEffectiveBooleanValue(this.evaluator.Evaluate("matches($qt3-s, $qt3-p, $qt3-f)", Vars(null, more)));
                }
                catch (XPathException)
                {
                    return QT3Outcome.FailInconclusive("regex");
                }
                if (match == null)
                    return QT3Outcome.FailInconclusive("regex");
                return QT3Outcome.Of(match.Value, kind);
            }
            case "assert-serialization-error":
            {
                // The test must run without error; only serialising its result fails
                var serError = new Wrapper<XPathException>();
                if (Serialize(result, serError) != null || serError.IsNotSet)
                    return QT3Outcome.Fail(kind);
                if (!IsSerializationError(serError.Get()!))
                    return QT3Outcome.Fail("serialization-error-code");
                return CheckErrorCode(assertion.GetAttribute("code"), serError.Get()!, this.strictErrorCodes);
            }
            default:
                return QT3Outcome.FailInconclusive("harness:unknown:" + kind);
        }
    }
}
