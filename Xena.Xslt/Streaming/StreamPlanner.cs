// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using Xena.XPath.Xdm;
using Xena.Xslt.Tree;
using Xena.Xslt.Util;

namespace Xena.Xslt.Streaming;

/// <summary>
/// Finds the shape of a sequence constructor that streamed execution can run:
/// a chain of literal result elements around exactly one consuming instruction
/// (<code>xsl:for-each</code> without sort keys,
/// <code>xsl:apply-templates</code> without sort keys and parameters,
/// <code>xsl:copy-of</code> without <code>copy-accumulators</code>,
/// <code>validation</code> and <code>type</code>,
/// <code>xsl:iterate</code>, <code>xsl:for-each-group</code> without sort
/// keys, <code>xsl:fork</code>). A port of go-xslt's
/// <code>strbFindConsumer</code>.
/// <para/>
/// The wrappers run with the live document node as context item before any
/// record is read, so they must not read it: a wrapper with
/// <code>xsl:use-attribute-sets</code> is not accepted, and one with attribute
/// value templates only if the streamability analysis proved every expression
/// in them motionless with the document node as context item
/// (<c>StreamVerdicts.IsMotionlessWrapper</c>); no other sibling
/// of the consumer than whitespace is accepted. Whether the consumer's select
/// expression is a record path is decided by the consumer itself
/// (StreamConsumer). Anything else runs buffered.
/// </summary>
internal sealed class StreamPlanner
{
    /// <summary>The deepest wrapper chain followed.</summary>
    public const int MaxWrappers = 1000;

    private static readonly StreamPlanner Instance = new StreamPlanner();

    private StreamPlanner()
    {}

    /// <summary>Check whether a literal result element has attribute value templates.</summary>
    public static bool HasAvt(XslElement el)
    {
        foreach (var entry in el.AllAttributes.EntrySet())
            if (!XsltNames.NsXsl.Equals(entry.Key.NamespaceUri) && entry.Value.IndexOf('{') >= 0)
                return true;
        return false;
    }

    private static bool IsSafeWrapper(XslElement el, StreamVerdicts? verdicts)
    {
        foreach (var entry in el.AllAttributes.EntrySet())
            if (entry.Key.IsSameName(XsltNames.NsXsl, "use-attribute-sets"))
                return false;
        return !HasAvt(el) || (verdicts != null && verdicts.IsMotionlessWrapper(el));
    }

    private static bool IsConsumer(XslElement el)
    {
        if (!el.IsInXslNamespace)
            return false;
        switch (el.LocalName)
        {
            case "for-each":
                return el.GetXslChildren("sort").IsEmpty;
            case "apply-templates":
                return el.GetXslChildren("sort").IsEmpty && el.GetXslChildren("with-param").IsEmpty;
            case "copy-of":
                return !XsltNames.IsXsltTrue(el.GetAttr("copy-accumulators")) &&
                    !el.HasAttr("validation") &&
                    !el.HasAttr("type");
            case "iterate" or "fork":
                return true;
            case "for-each-group":
                return el.GetXslChildren("sort").IsEmpty;
            default:
                return false;
        }
    }


    private static XslElement? GetOnlyChild(XslElement parent, bool template)
    {
        XslElement? ret = null;
        foreach (var node in parent.Children)
        {
            if (node is XslText text)
            {
                if (text.IsWhitespaceOnly && !text.IsXmlSpacePreserve)
                    continue;
                return null;
            }
            if (node is XslElement child)
            {
                if (template && child.IsXsl("context-item"))
                    continue;
                if (ret != null)
                    return null;
                ret = child;
            }
        }
        return ret;
    }

    /// <summary>Get the literal result elements that may wrap the consuming instruction.</summary>
    public static List<XslElement> GetWrapperCandidates(XslElement host)
    {
        List<XslElement> ret = new();
        var cur = GetOnlyChild(host, host.IsXsl("template"));
        for (int i = 0; cur != null && !cur.IsInXslNamespace && i < MaxWrappers; ++i)
        {
            ret.Add(cur);
            cur = GetOnlyChild(cur, false);
        }
        return ret;
    }

    /// <summary>Find the instruction that consumes the records of a streamed document.</summary>
    public static XslElement? FindConsumer(XslElement host, StreamVerdicts? verdicts)
    {
        bool template = host.IsXsl("template");
        var cur = GetOnlyChild(host, template);
        for (int i = 0; cur != null && i < MaxWrappers; ++i)
        {
            if (cur.IsInXslNamespace)
                return IsConsumer(cur) ? cur : null;
            if (!IsSafeWrapper(cur, verdicts))
                return null;
            cur = GetOnlyChild(cur, false);
        }
        return null;
    }
}
