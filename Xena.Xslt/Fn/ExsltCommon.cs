// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using Xena.XPath;
using Xena.XPath.Context;
using Xena.XPath.Fn;
using Xena.XPath.Value;
using Xena.XPath.Xdm;

namespace Xena.Xslt.Fn;

/// <summary>
/// The core functions of EXSLT - Common (namespace
/// <code>http://exslt.org/common</code>, https://exslt.github.io/exsl/):
/// <code>exsl:node-set</code> and <code>exsl:object-type</code>. EXSLT is not
/// part of any W3C specification; XSLT 3.0 section 24.1 allows extension
/// functions. They are provided so that XSLT 1.0 stylesheets that use them
/// (such as DocBook XSL) run unchanged. The unstable element
/// <code>exsl:document</code> is not provided (<code>xsl:result-document</code>
/// replaces it).
/// </summary>
internal sealed class ExsltCommon
{
    /// <summary>The namespace URI of EXSLT - Common.</summary>
    public const string NsExsltCommon = "http://exslt.org/common";

    private static readonly ExsltCommon Instance = new ExsltCommon();

    private ExsltCommon()
    {}

    /// <summary>
    /// <code>exsl:node-set ($object)</code>: in XSLT 1.0 it turned a result tree
    /// fragment into a node-set; since XSLT 2.0 a variable with content already
    /// holds a temporary tree, so nodes are returned as they are. A single atomic
    /// value becomes a parentless text node with its string value (EXSLT: "turn a
    /// string into a text node"); the empty sequence stays empty.
    /// </summary>
    private static XdmSequence NodeSet(DynamicContext ctx, List<XdmSequence> args)
    {
        XdmSequence arg = args.Get(0);
        bool allNodes = true;
        foreach (var item in arg)
            if (!(item is IXdmNode))
            {
                allNodes = false;
                break;
            }
        if (allNodes)
            return arg;
        if (arg.Count == 1 && arg.First is XdmAtomic atomic)
            return XdmSequence.Of(IXdmNode.CreateText(atomic.IsStringLike ? atomic.StringValue : atomic.Lexical));
        throw new XPathException("XPTY0004", "exsl:node-set: the argument must be nodes or a single atomic value");
    }

    /// <summary>
    /// <code>exsl:object-type ($object)</code>: the XSLT 1.0 type of the value,
    /// one of <code>string</code>, <code>number</code>, <code>boolean</code>,
    /// <code>node-set</code> or <code>external</code>. Nodes (also an empty
    /// sequence and a temporary tree, which is a node since XSLT 2.0) are
    /// <code>node-set</code>; <code>RTF</code> is never returned. String-like
    /// atomic values are <code>string</code>, numeric ones <code>number</code>,
    /// <code>xs:boolean</code> is <code>boolean</code>; any other value
    /// (other atomic types, mixed sequences, several atomic values, maps, arrays,
    /// functions) is <code>external</code>.
    /// </summary>
    private static XdmSequence ObjectType(DynamicContext ctx, List<XdmSequence> args)
    {
        XdmSequence arg = args.Get(0);
        string type = "node-set";
        foreach (var item in arg)
            if (!(item is IXdmNode))
            {
                type = "external";
                break;
            }
        if (arg.Count == 1 && arg.First is XdmAtomic atomic)
        {
            if (atomic.IsStringLike)
                type = "string";
            else
                if (atomic.IsNumeric)
                    type = "number";
                else
                    if (atomic.Type == AtomicType.Boolean)
                        type = "boolean";
        }
        return XdmSequence.Of(XdmAtomic.String(type));
    }

    /// <summary>Register <code>exsl:node-set#1</code> and <code>exsl:object-type#1</code>.</summary>
    public static void Register(FunctionLibrary lib)
    {
        lib.Register(NsExsltCommon, "node-set", "(item()*) as item()*", ExsltCommon.NodeSet);
        lib.Register(NsExsltCommon, "object-type", "(item()*) as xs:string", ExsltCommon.ObjectType);
    }
}
