// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using Xena.XPath.Xdm;

using Xena.XPath.Ops;

namespace Xena.Xslt.Tree;

/// <summary>Lexical checks for names and XSLT attribute values.</summary>
internal sealed class XsltNames
{
    /// <summary>The XSLT namespace URI.</summary>
    public static readonly string NsXsl = XdmConstants.NsXsl;

    private static readonly XsltNames Instance = new XsltNames();

    private XsltNames()
    {}

    /// <summary>Check whether a string is a valid NCName.</summary>
    public static bool IsNCName(string? s)
    {
        return XmlNames.IsNCName(s);
    }

    /// <summary>Check whether a string is a lexical QName.</summary>
    public static bool IsLexicalQName(string? s)
    {
        if (s == null)
            return false;
        int n = s.IndexOf(':');
        if (n < 0)
            return IsNCName(s);
        return IsNCName(s[0..n]) && IsNCName(s[(n + 1)..]);
    }

    /// <summary>Check whether a string is an EQName (a lexical QName or a URIQualifiedName).</summary>
    public static bool IsEQName(string? s)
    {
        if (s == null)
            return false;
        if (s.StartsWith("Q{", StringComparison.Ordinal))
        {
            int n = s.IndexOf('}');
            return n > 0 && s.IndexOf('{', 2) < 0 && IsNCName(s[(n + 1)..]);
        }
        return IsLexicalQName(s);
    }

    /// <summary>Check whether a string is a valid value of an XSLT boolean attribute.</summary>
    public static bool IsXsltBooleanLexical(string? s)
    {
        if (s == null)
            return false;
        return (s.JavaTrim()) switch
        {
            "yes" or "no" or "true" or "false" or "1" or "0" => true,
                _ => false,
        };
    }

    /// <summary>Check whether the value of an XSLT boolean attribute means true.</summary>
    public static bool IsXsltTrue(string? s)
    {
        if (s == null)
            return false;
        return (s.JavaTrim()) switch
        {
            "yes" or "true" or "1" => true,
                _ => false,
        };
    }

    /// <summary>Check whether a string is a valid xs:decimal lexical form.</summary>
    public static bool IsDecimalLexical(string? s)
    {
        if (s == null || s.IsEmpty)
            return false;
        int i = 0;
        if (s[0] == '+' || s[0] == '-')
            i++;
        bool digits = false;
        bool dot = false;
        for (; i < s.Length; ++i)
        {
            char c = s[i];
            if (c >= '0' && c <= '9')
                digits = true;
            else
                if (c == '.' && !dot)
                    dot = true;
                else
                    return false;
        }
        return digits;
    }

    private static readonly HashSet<string> ReservedNamespaces =
    [
        NsXsl,
        XdmConstants.NsXs,
        XdmConstants.NsXsi,
        XdmConstants.NsFn,
        "http://www.w3.org/2005/xpath-functions/math",
        "http://www.w3.org/2005/xpath-functions/map",
        "http://www.w3.org/2005/xpath-functions/array",
        XdmConstants.NsXml,
        "http://www.w3.org/2005/xqt-errors",
    ];

    /// <summary>Check whether a namespace URI is reserved by XSLT.</summary>
    public static bool IsReservedNamespace(string uri)
    {
        return ReservedNamespaces.Contains(uri);
    }

    /// <summary>Check whether a string consists of XML whitespace only.</summary>
    public static bool IsWhitespaceOnly(string? s)
    {
        // Unlike XmlWhitespace.isAllXmlWhitespace, null and the empty string count as whitespace only
        return s == null || s.IsEmpty || XsdLexical.IsAllXmlWhitespace(s);
    }

    /// <summary>The XML whitespace characters.</summary>
    internal static readonly char[] XmlWhitespaceChars = [' ', '\t', '\r', '\n'];

    /// <summary>Remove XML whitespace at both ends of a string.</summary>
    public static string TrimXmlWhitespace(string s)
    {
        return XsdLexical.TrimWhitespace(s);
    }

    /// <summary>Split a string into tokens separated by XML whitespace.</summary>
    public static string[] Tokenize(string s)
    {
        string trimmed = TrimXmlWhitespace(s);
        if (trimmed.IsEmpty)
            return new string[0];
        return trimmed.Split(XmlWhitespaceChars, StringSplitOptions.RemoveEmptyEntries);
    }
}
