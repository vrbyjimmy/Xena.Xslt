// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using System.Text;

namespace Xena.Xslt.Tests.Conformance.QT3;

/// <summary>
/// The accepted-failures check, a port of Go's
/// <c>checkAcceptedFailures</c>: every failing case must be named in
/// backticks in the accepted-failures markdown file, together with its reason.
/// Only names in a list position count: a backticked name in a heading line
/// (starting with <c>#</c>), or on a name-list line that holds nothing
/// but backticked names separated by commas or blanks (optionally a leading
/// <c>-</c> or <c>*</c> bullet and a trailing full stop). A
/// backticked word in prose (a case mentioned for comparison, a class name, a
/// system property) never accepts a failure.
/// </summary>
public sealed class QT3AcceptedFailures
{
    private static readonly System.Text.RegularExpressions.Regex Backticked = new System.Text.RegularExpressions.Regex("`([^`\\n]+)`");
    /// <summary>A line that is nothing but a list of backticked names.</summary>
    private static readonly System.Text.RegularExpressions.Regex NameListLine = new System.Text.RegularExpressions.Regex("(?:[-*][ \\t]+)?(?:`[^`\\n]+`[ \\t,]*)+\\.?");

    private static readonly QT3AcceptedFailures Instance = new QT3AcceptedFailures();

    private QT3AcceptedFailures()
    {}

    private static bool IsNamePosition(string line)
    {
        var stripped = global::Xena.XPath.Numerics.JavaText.Strip(line);
        return stripped.StartsWith('#') || NameListLine.Match(stripped) is { Success: true } match && match.Length == stripped.Length && match.Index == 0;
    }

    /// <summary>Extract the case names an accepted-failures markdown text documents.</summary>
    public static HashSet<string> GetDocumentedNames(string markdown)
    {
        var ret = new HashSet<string>();
        foreach (var line in markdown.Split('\n'))
        {
            var text = line.TrimEnd('\r');
            if (IsNamePosition(text))
            {
                foreach (System.Text.RegularExpressions.Match match in Backticked.Matches(text))
                    ret.Add(match.Groups[1].Value);
            }
        }
        return ret;
    }

    /// <summary>Determine the failing cases that are not documented.</summary>
    public static SortedSet<string> GetUndocumented(HashSet<string> documented, ICollection<string> fails)
    {
        var ret = new SortedSet<string>();
        foreach (var fail in fails)
            if (!documented.Contains(fail))
                ret.Add(fail);
        return ret;
    }

    /// <summary>Read an accepted-failures file and determine the failing cases it does not document.</summary>
    public static SortedSet<string> GetUndocumented(string file, List<string> fails)
    {
        return GetUndocumented(GetDocumentedNames(File.ReadAllText(file, System.Text.Encoding.UTF8)), fails);
    }
}
