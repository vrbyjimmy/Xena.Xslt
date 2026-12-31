// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using System.Text;
using Xena.XPath;

namespace Xena.Xslt.Compile;

/// <summary>
/// Splits an attribute value template into fixed text and expression text
/// (a port of go-xslt's avt.go). Braces inside string literals and XPath
/// comments do not end an expression, nested braces (map constructors) are
/// balanced. An expression consisting of whitespace and comments only
/// contributes nothing.
/// </summary>
internal sealed class AvtParser
{
    /// <summary>Marker for the text of an expression part.</summary>
    public sealed record ExprPart(string Text)
    {}

    private static readonly AvtParser Instance = new AvtParser();

    private AvtParser()
    {}

    /// <summary>Skip an XPath comment, which may nest (XPath 3.1 section A.2.4).</summary>
    private static int SkipComment(string s, int start)
    {
        int depth = 0;
        int i = start;
        while (i < s.Length)
        {
            if (s.StartsWithAt("(:", i))
            {
                depth++;
                i += 2;
            }
            else
                if (s.StartsWithAt(":)", i))
                {
                    depth--;
                    i += 2;
                    if (depth == 0)
                        return i;
                }
                else
                    i++;
        }
        throw new XPathException("XTSE0350", "Unterminated XPath comment in attribute value template '" + s + "'");
    }

    private static bool IsBlank(string s)
    {
        int i = 0;
        while (i < s.Length)
        {
            char c = s[i];
            if (c == ' ' || c == '\t' || c == '\n' || c == '\r')
                i++;
            else
                if (s.StartsWithAt("(:", i))
                    i = SkipComment(s, i);
                else
                    return false;
        }
        return true;
    }

    /// <summary>
    /// Split a value template (XSLT 3.0 section 5.6) into its fixed and
    /// variable parts. In fixed text <code>{{</code> and <code>}}</code> stand
    /// for a single bracket. A variable part extends from <code>{</code> to the
    /// matching <code>}</code>, skipping string literals and (nested) comments
    /// and counting nested brackets. Variable parts without an expression are
    /// dropped, and fixed text on both sides of one is merged; the expression
    /// text itself is not parsed here.
    /// </summary>
    public static List<object> Split(string s)
    {
        List<object> ret = new();
        StringBuilder lit = new StringBuilder();
        int i = 0;
        int len = s.Length;
        while (i < len)
        {
            char c = s[i];
            if (c == '{')
            {
                if (i + 1 < len && s[i + 1] == '{')
                {
                    lit.Append('{');
                    i += 2;
                    continue;
                }
                // Scan the expression
                int j = i + 1;
                int depth = 1;
                int end = -1;
                while (j < len)
                {
                    char d = s[j];
                    if (d == '\'' || d == '"')
                    {
                        j++;
                        while (j < len && s[j] != d)
                            j++;
                        if (j >= len)
                            throw new XPathException("XTSE0350", "Unterminated string literal in attribute value template '" + s + "'");
                        j++;
                    }
                    else
                        if (d == '(' && j + 1 < len && s[j + 1] == ':')
                            j = SkipComment(s, j);
                        else
                            if (d == '{')
                            {
                                depth++;
                                j++;
                            }
                            else
                                if (d == '}')
                                {
                                    depth--;
                                    if (depth == 0)
                                    {
                                        end = j;
                                        break;
                                    }
                                    j++;
                                }
                                else
                                    j++;
                }
                if (end < 0)
                    throw new XPathException("XTSE0350", "Unbalanced '{' in attribute value template '" + s + "'");
                string expr = s[(i + 1)..end];
                if (!IsBlank(expr))
                {
                    if (lit.Length > 0)
                    {
                        ret.Add(lit.ToString());
                        lit.Length = 0;
                    }
                    ret.Add(new ExprPart(expr));
                }
                i = end + 1;
                continue;
            }
            if (c == '}')
            {
                if (i + 1 < len && s[i + 1] == '}')
                {
                    lit.Append('}');
                    i += 2;
                    continue;
                }
                throw new XPathException("XTSE0370", "Unescaped '}' in attribute value template '" + s + "'");
            }
            lit.Append(c);
            i++;
        }
        if (lit.Length > 0)
            ret.Add(lit.ToString());
        return ret;
    }
}
