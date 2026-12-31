// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using System.Text;
using Xena.XPath.Value;
using Xena.XPath.Xdm;

namespace Xena.Xslt.Tests.Conformance.QT3;

/// <summary>
/// A small, iterative XML serializer for harness messages only (fail dumps).
/// It is not the engine's serializer and is never used to decide a verdict.
/// </summary>
public sealed class QT3XmlSerializer
{
    private sealed record Frame(IXdmNode Node, bool Closing)
    {}

    private static readonly QT3XmlSerializer Instance = new QT3XmlSerializer();

    private QT3XmlSerializer()
    {}

    /// <summary>
    /// Append text with <c>&amp;</c>, <c>&lt;</c> and
    /// <c>&gt;</c> escaped, and in attribute values also the double quote.
    /// Other characters (including CR, tab and line feed in attributes) are
    /// appended as they are.
    /// </summary>
    private static void Escape(StringBuilder sb, string? s, bool attr)
    {
        if (s == null)
            return;
        for (var i = 0; i < s.Length; ++i)
        {
            var c = s[i];
            switch (c)
            {
                case '&':
                    sb.Append("&amp;");
                    break;
                case '<':
                    sb.Append("&lt;");
                    break;
                case '>':
                    sb.Append("&gt;");
                    break;
                case '"':
                    sb.Append(attr ? "&quot;" : "\"");
                    break;
                default:
                    sb.Append(c);
                    break;
            }
        }
    }

    private static string NameImpl(XdmQName? name)
    {
        return name == null ? "" : name.LexicalName;
    }

    /// <summary>
    /// Append the start tag of an element with its lexical name, the namespace
    /// declarations made on the element itself (not the inherited ones) and its
    /// attributes; an element without children is written as an empty-element
    /// tag.
    /// </summary>
    private static void StartTag(StringBuilder sb, IXdmNode element)
    {
        sb.Append('<').Append(NameImpl(element.Name));
        foreach (var entry in element.DeclaredNamespaces)
        {
            sb.Append(entry.Key.Length == 0 ? " xmlns" : " xmlns:" + entry.Key).Append("=\"");
            Escape(sb, entry.Value, true);
            sb.Append('"');
        }
        foreach (var attr in element.GetAllAttributes())
        {
            sb.Append(' ').Append(NameImpl(attr.Name)).Append("=\"");
            Escape(sb, attr.Value, true);
            sb.Append('"');
        }
        sb.Append(element.ChildCount == 0 ? "/>" : ">");
    }

    /// <summary>Serialise a node as XML.</summary>
    public static string Serialize(IXdmNode node)
    {
        var sb = new StringBuilder();
        var stack = new Stack<Frame>();
        stack.Push(new Frame(node, false));
        while (stack.Count != 0)
        {
            var frame = stack.Pop();
            var cur = frame.Node;
            if (frame.Closing)
            {
                sb.Append("</").Append(NameImpl(cur.Name)).Append('>');
                continue;
            }
            switch (cur.Kind)
            {
                case XdmNodeKind.Document:
                case XdmNodeKind.Element:
                    if (cur.IsElement)
                    {
                        StartTag(sb, cur);
                        if (cur.ChildCount > 0)
                            stack.Push(new Frame(cur, true));
                    }
                    for (var i = cur.ChildCount - 1; i >= 0; --i)
                        stack.Push(new Frame(cur.GetChildAtIndex(i), false));
                    break;
                case XdmNodeKind.Attribute:
                    sb.Append(NameImpl(cur.Name)).Append("=\"");
                    Escape(sb, cur.Value, true);
                    sb.Append('"');
                    break;
                case XdmNodeKind.Text:
                    Escape(sb, cur.Value, false);
                    break;
                case XdmNodeKind.Comment:
                    sb.Append("<!--").Append(cur.Value).Append("-->");
                    break;
                case XdmNodeKind.ProcessingInstruction:
                    sb.Append("<?").Append(NameImpl(cur.Name));
                    if (cur.Value != null && cur.Value.Length != 0)
                        sb.Append(' ').Append(cur.Value);
                    sb.Append("?>");
                    break;
                case XdmNodeKind.Namespace:
                    sb.Append("xmlns:").Append(NameImpl(cur.Name)).Append("=\"");
                    Escape(sb, cur.Value, true);
                    sb.Append('"');
                    break;
                default:
                    break;
            }
        }
        return sb.ToString();
    }

    /// <summary>Describe an item for messages.</summary>
    public static string Describe(IXdmItem item)
    {
        if (item is IXdmNode node)
            return Serialize(node);
        if (item is XdmAtomic atomic)
            return atomic.Type.QualifiedName + "(" + atomic.Value + ")";
        return item.GetType().Name;
    }

    /// <summary>Describe a sequence for messages.</summary>
    public static string Describe(XdmSequence seq, int maxLen)
    {
        var sb = new StringBuilder("(");
        for (var i = 0; i < seq.Count && sb.Length < maxLen; ++i)
        {
            if (i > 0)
                sb.Append(", ");
            sb.Append(Describe(seq[i]));
        }
        sb.Append(')');
        return sb.Length > maxLen ? sb.ToString(0, maxLen) + "..." : sb.ToString();
    }
}
