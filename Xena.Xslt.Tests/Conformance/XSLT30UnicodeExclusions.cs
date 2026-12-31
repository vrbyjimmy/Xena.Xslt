// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
namespace Xena.Xslt.Tests.Conformance;

/// <summary>
/// The cases of the two Unicode-version test sets that are excluded one by one,
/// a port of Go's <code>unicodeExclusion</code>. <code>unicode-90</code> is
/// written for Unicode 9.0 and <code>regex-classes</code> for 3.1 to 6.0; both
/// sets run, except:
/// <ul>
/// <li><code>unicode-version</code>: the expected result is the character data
/// of an old Unicode version, and the Unicode version is
/// implementation-defined (F&amp;O 3.1, Conformance).</li>
/// <li><code>suite-defect</code>: no implementation can pass the case as
/// written.</li>
/// </ul>
/// The analysis behind each entry is in go-xslt's
/// <code>docs/accepted-failures/xslt30.md</code>.
/// </summary>
public sealed class XSLT30UnicodeExclusions
{
    /// <summary>
    /// General categories tested against the characters of Unicode 3.1, 5.2 or
    /// 6.0. The block cases of the set run.
    /// </summary>
    private static readonly HashSet<string> RegexClassesVersionCases = new(StringComparer.Ordinal) { "regex-classes-001", "regex-classes-003", "regex-classes-004", "regex-classes-006", "regex-classes-007", "regex-classes-008", "regex-classes-009", "regex-classes-011", "regex-classes-012", "regex-classes-013", "regex-classes-014", "regex-classes-015", "regex-classes-016", "regex-classes-017", "regex-classes-018", "regex-classes-019", "regex-classes-020", "regex-classes-022", "regex-classes-023", "regex-classes-024", "regex-classes-026", "regex-classes-027", "regex-classes-028", "regex-classes-029", "regex-classes-030", "regex-classes-031", "regex-classes-032", "regex-classes-033", "regex-classes-036" };

    /// <summary>
    /// Modes of the generated unicode-90 cases that do not depend on the tested
    /// category. Every other mode tests the category named by the stylesheet
    /// parameter <code>charclass</code>, which the catalog never passes: it
    /// defaults to Ll, so only the Ll cases test what they mean to.
    /// </summary>
    private static readonly HashSet<string> Unicode90ClassFreeModes = new(StringComparer.Ordinal) { "fn-matches9", "fn-matches10", "fn-matches12", "fn-string-length1", "fn-string-length2", "fn-translate1", "fn-translate2", "fn-translate3", "fn-translate4", "fn-replace4" };

    /// <summary>
    /// Ll cases that run over every code point outside the 9.0 Ll data (or count
    /// all of them): 170 code points became Ll after Unicode 9.0.
    /// </summary>
    private static readonly HashSet<string> Unicode90LlVersionCases = new(StringComparer.Ordinal) { "unicode90-Ll-005", "unicode90-Ll-006", "unicode90-Ll-007", "unicode90-Ll-008", "unicode90-Ll-014", "unicode90-Ll-015", "unicode90-Ll-017", "unicode90-Ll-018", "unicode90-Ll-020", "unicode90-Ll-022", "unicode90-Ll-024", "unicode90-Ll-032", "unicode90-Ll-036", "unicode90-Ll-037", "unicode90-Ll-038" };

    private static readonly XSLT30UnicodeExclusions Instance = new XSLT30UnicodeExclusions();

    private XSLT30UnicodeExclusions()
    {}

    /// <summary>
    /// The exclusion rules of the <code>unicode-90</code> test set, in this
    /// order: the listed cases that no implementation can pass (counts over all
    /// planes against BMP totals, empty <code>&lt;c&gt;</code> elements, the
    /// non-characters U+FFFE/U+FFFF) are <code>suite-defect</code>; the Ll cases
    /// of .UNICODE90_LL_VERSION_CASES are <code>unicode-version</code>;
    /// every other generated <code>unicode90-</code> case (not Ll) that has an
    /// initial mode outside .UNICODE90_CLASS_FREE_MODES is
    /// <code>suite-defect</code>, because the catalog never passes the
    /// <code>charclass</code> parameter and the case therefore tests Ll instead
    /// of its own category. Everything else runs.
    /// </summary>
    private static string? GetUnicode90Reason(XSLT30TestCase @case)
    {
        string name = @case.Name;
        switch (name)
        {
            case "unicode90-001":
            case "unicode90-002":
            case "unicode90-003":
            case "unicode90-004":
            case "unicode90-005":
            case "unicode90-006":
            case "unicode90-007":
            case "unicode90-008":
                // Counts over all planes, but the expected counts are BMP totals
                return "suite-defect";
            case "unicode90-Ll-033":
            case "unicode90-Ll-035":
                // Compare with string-join(*/c, ''), but the <c> elements are empty
                return "suite-defect";
            case "unicode90-C-025":
            case "unicode90-Cn-025":
                // U+FFFE and U+FFFF cannot occur in XML, so the data has c=""
                return "suite-defect";
            default:
                break;
        }
        if (Unicode90LlVersionCases.Contains(name))
            return "unicode-version";
        XSLT30Invocation.Entry? mode = @case.Test.InitialMode;
        if (name.StartsWith("unicode90-Ll-", StringComparison.Ordinal) || !name.StartsWith("unicode90-", StringComparison.Ordinal) || mode == null)
            return null;
        if (!Unicode90ClassFreeModes.Contains(mode.LexicalName))
        {
            // charclass not passed: tests Ll, not its category
            return "suite-defect";
        }
        return null;
    }

    /// <summary>Determine why a test case is excluded.</summary>
    public static string? GetExclusionReason(string setName, XSLT30TestCase @case)
    {
        switch (setName)
        {
            case "regex-classes":
                return RegexClassesVersionCases.Contains(@case.Name) ? "unicode-version" : null;
            case "unicode-90":
                return GetUnicode90Reason(@case);
            default:
                return null;
        }
    }
}
