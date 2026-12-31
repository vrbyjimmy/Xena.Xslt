// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using Xena.XPath.Xdm;
using System.Xml;

namespace Xena.Xslt.Tests.Conformance.QT3;

/// <summary>
/// The comparison behind <c>assert-xml</c>, a port of Go's
/// <c>qt3XMLEqual</c>: the expected fragment and the serialised result
/// are both parsed inside a wrapper element (they may be fragments) and
/// compared node by node: names by namespace URI and, unless prefixes are
/// ignored, prefix; attributes as a set; every child including
/// whitespace-only text, comments and processing instructions. Namespace
/// declarations are not compared, only the names they bind. Iterative, so deep
/// trees cannot overflow the stack.
/// </summary>
public sealed class QT3XmlCompare
{
    private const string Wrapper = "_x_";

    private sealed record Pair(IXdmNode Left, IXdmNode Right)
    {}

    private static readonly QT3XmlCompare Instance = new QT3XmlCompare();

    private QT3XmlCompare()
    {}


    private static string StripDecl(string s)
    {
        var ret = global::Xena.XPath.Numerics.JavaText.Strip(s);
        if (ret.StartsWith("<?xml", StringComparison.Ordinal))
        {
            var i = ret.IndexOf("?>", StringComparison.Ordinal);
            if (i >= 0)
                return global::Xena.XPath.Numerics.JavaText.Strip(ret[(i + 2)..]);
        }
        return ret;
    }

    private static bool IsSameName(XdmQName? left, XdmQName? right, bool ignorePrefixes)
    {
        if (left == null || right == null)
            return left == right;
        return left.LocalName.Equals(right.LocalName) &&
            left.NamespaceUri.Equals(right.NamespaceUri) &&
            (ignorePrefixes || left.Prefix.Equals(right.Prefix));
    }

    /// <summary>
    /// Compare the attributes of two elements as unordered sets: the counts
    /// must match and every attribute of the left element must have one on the
    /// right with the same name (see <c>_isSameName</c>) and exactly the
    /// same string value.
    /// </summary>
    private static bool IsSameAttributes(IXdmNode left, IXdmNode right, bool ignorePrefixes)
    {
        if (left.AttributeCount != right.AttributeCount)
            return false;
        foreach (var la in left.GetAllAttributes())
        {
            var found = false;
            foreach (var ra in right.GetAllAttributes())
                if (IsSameName(la.Name, ra.Name, ignorePrefixes) &&
                    Equals(la.Value, ra.Value))
                {
                    found = true;
                    break;
                }
            if (!found)
                return false;
        }
        return true;
    }

    /// <summary>Parse an expected or actual XML fragment inside a wrapper element.</summary>
    public static IXdmNode? ParseFragment(string xml)
    {
        var wrapped = "<" + Wrapper + ">" + StripDecl(xml) + "</" + Wrapper + ">";
        try
        {
            return XdmParser.Parse(wrapped);
        }
        catch (XmlException)
        {
            try
            {
                return XdmParser.Parse("<?xml version=\"1.1\"?>" + wrapped);
            }
            catch (XmlException)
            {
                return null;
            }
        }
    }

    /// <summary>
    /// Structural comparison of two trees, iterative with an explicit stack:
    /// nodes must have the same kind; elements the same name and attributes
    /// and, like document nodes, the same number of children, which are
    /// compared pairwise in order; processing instructions the same target
    /// (local name) and value; text, comment, attribute and namespace nodes the
    /// same string value, without any whitespace normalisation.
    /// </summary>
    public static bool IsNodeEqual(IXdmNode left, IXdmNode right, bool ignorePrefixes)
    {
        var stack = new Stack<Pair>();
        stack.Push(new Pair(left, right));
        while (stack.Count != 0)
        {
            var pair = stack.Pop();
            var a = pair.Left;
            var b = pair.Right;
            if (a.Kind != b.Kind)
                return false;
            switch (a.Kind)
            {
                case XdmNodeKind.Element:
                case XdmNodeKind.Document:
                    if (a.IsElement &&
                        (!IsSameName(a.Name, b.Name, ignorePrefixes) ||
                        !IsSameAttributes(a, b, ignorePrefixes)))
                        return false;
                    if (a.ChildCount != b.ChildCount)
                        return false;
                    for (var i = 0; i < a.ChildCount; ++i)
                        stack.Push(new Pair(a.GetChildAtIndex(i), b.GetChildAtIndex(i)));
                    break;
                case XdmNodeKind.ProcessingInstruction:
                    if (!a.Name!.LocalName.Equals(b.Name!.LocalName) ||
                        !Equals(a.Value, b.Value))
                        return false;
                    break;
                default:
                    // text, comment, attribute, namespace
                    if (!Equals(a.Value, b.Value))
                        return false;
                    break;
            }
        }
        return true;
    }

    /// <summary>Compare an expected and an actual XML text structurally.</summary>
    public static bool IsXmlEqual(string expectedText, string actualText, bool ignorePrefixes)
    {
        var expected = ParseFragment(expectedText);
        var actual = ParseFragment(actualText);
        if (expected == null || actual == null)
            return false;
        return IsNodeEqual(expected, actual, ignorePrefixes);
    }
}
