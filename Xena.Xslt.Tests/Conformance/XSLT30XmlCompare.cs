// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using System.Globalization;
using Xena.Xslt.Tests.Conformance.QT3;
using Xena.XPath.Xdm;

namespace Xena.Xslt.Tests.Conformance;

/// <summary>
/// The comparison behind the XSLT <code>assert-xml</code>, a port of Go's
/// <code>xmlTreeEqual</code>/<code>xsltNodeEqual</code>. It differs from the
/// QT3 one: whitespace-only text children (indentation of hand-formatted
/// expected results) are ignored on both sides, prefixes are not compared, and
/// <code>normalize-space="true"</code> collapses whitespace inside text,
/// comments and processing instructions. If either side is not well-formed,
/// the texts are compared with whitespace normalised. Iterative, so deep trees
/// cannot overflow the stack.
/// </summary>
public sealed class XSLT30XmlCompare
{
    // Unicode White_Space, like Go's unicode.IsSpace behind strings.Fields
    private static readonly Regex Whitespace = new Regex("\\s+", RegexOptions.CultureInvariant);
    private static readonly Regex EdgeWhitespace = new Regex("^\\s+|\\s+$", RegexOptions.CultureInvariant);

    private sealed record Pair(IXdmNode Left, IXdmNode Right)
    {}

    private static readonly XSLT30XmlCompare Instance = new XSLT30XmlCompare();

    private XSLT30XmlCompare()
    {}

    private static bool IsBlankText(IXdmNode node)
    {
        return node.Kind == XdmNodeKind.Text && TrimSpace(node.Value!).IsEmpty;
    }


    private static List<IXdmNode> SignificantChildren(IXdmNode node)
    {
        List<IXdmNode> ret = new();
        foreach (var child in node.GetAllChildren())
            if (!IsBlankText(child))
                ret.Add(child);
        return ret;
    }

    private static bool IsSameName(XdmQName left, XdmQName right)
    {
        return left.LocalName .Equals(right.LocalName) && left.NamespaceUri .Equals(right.NamespaceUri);
    }

    /// <summary>
    /// Attributes are compared as a set: the same number on both sides, and for
    /// every attribute on the left one with the same expanded name and exactly
    /// the same value on the right. Order and prefixes do not matter; attribute
    /// values are never whitespace normalised, not even with
    /// <code>normalize-space</code>.
    /// </summary>
    private static bool IsSameAttributes(IXdmNode left, IXdmNode right)
    {
        if (left.AttributeCount != right.AttributeCount)
            return false;
        foreach (var la in left.GetAllAttributes())
        {
            IXdmNode? ra = right.GetAttribute(la.Name! .NamespaceUri, la.Name .LocalName);
            if (ra == null || !Equals(la.Value, ra.Value))
                return false;
        }
        return true;
    }


    private static string ValueImpl(IXdmNode node, bool normalizeSpace)
    {
        string s = node.Value ?? string.Empty;
        return normalizeSpace ? NormalizeSpace(s) : s;
    }

    /// <summary>
    /// Remove leading and trailing whitespace, like Go's
    /// <code>strings.TrimSpace</code>.
    /// </summary>
    public static string TrimSpace(string s)
    {
        return EdgeWhitespace.Replace(s, "");
    }

    /// <summary>
    /// Collapse runs of whitespace and trim, like Go's
    /// <code>strings.Join(strings.Fields(s), " ")</code>.
    /// </summary>
    public static string NormalizeSpace(string s)
    {
        return TrimSpace(Whitespace.Replace(s, " "));
    }

    /// <summary>
    /// Structural comparison of two trees.
    /// <p>
    /// The node kinds must be equal. Elements need the same expanded name and
    /// the same attributes (as a set, values compared exactly); elements and
    /// document nodes need the same children after dropping whitespace-only
    /// text nodes on both sides, compared pairwise. Processing instructions
    /// compare target and value, all other nodes (text, comment, attribute)
    /// their value. Namespace nodes, prefixes and type annotations are not
    /// compared.
    /// </summary>
    public static bool IsNodeEqual(IXdmNode left, IXdmNode right, bool normalizeSpace)
    {
        Stack<Pair> stack = new();
        stack.Push(new Pair(left, right));
        while (!stack.IsEmpty)
        {
            Pair pair = stack.Pop();
            IXdmNode a = pair.Left;
            IXdmNode b = pair.Right;
            if (a.Kind != b.Kind)
                return false;
            switch (a.Kind)
            {
                case XdmNodeKind.Element:
                case XdmNodeKind.Document:
                {
                    if (a.IsElement && (!IsSameName(a.Name!, b.Name!) || !IsSameAttributes(a, b)))
                        return false;
                    List<IXdmNode> lc = SignificantChildren(a);
                    List<IXdmNode> rc = SignificantChildren(b);
                    if (lc.Count != rc.Count)
                        return false;
                    for (int i = 0; i < lc.Count; ++i)
                        stack.Push(new Pair(lc.Get(i), rc.Get(i)));
                    break;
                }
                case XdmNodeKind.ProcessingInstruction:
                    if (!a.Name! .LocalName .Equals(b.Name! .LocalName) ||
                        !ValueImpl(a, normalizeSpace).Equals(ValueImpl(b, normalizeSpace)))
                        return false;
                    break;
                default:
                    if (!ValueImpl(a, normalizeSpace).Equals(ValueImpl(b, normalizeSpace)))
                        return false;
                    break;
            }
        }
        return true;
    }

    /// <summary>Plain text comparison: whitespace normalised, or just trimmed.</summary>
    public static bool IsSerialEqual(string expected, string actual, bool normalizeSpace)
    {
        if (normalizeSpace)
            return NormalizeSpace(expected).Equals(NormalizeSpace(actual));
        return TrimSpace(expected).Equals(TrimSpace(actual));
    }

    /// <summary>Compare an expected and an actual XML text.</summary>
    public static bool IsXmlEqual(string expectedText, string actualText, bool normalizeSpace)
    {
        IXdmNode? expected = QT3XmlCompare.ParseFragment(expectedText);
        IXdmNode? actual = QT3XmlCompare.ParseFragment(actualText);
        if (expected == null || actual == null)
            return IsSerialEqual(expectedText, actualText, true);
        return IsNodeEqual(expected, actual, normalizeSpace);
    }
}
