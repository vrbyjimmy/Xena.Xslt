// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using Xena.XPath;
using Xena.XPath.Ops;
using Xena.XPath.Value;
using Xena.XPath.Xdm;
using Xena.Xslt;
using Xena.Xslt.Compile;
using Xena.Xslt.Instr;
using Xena.Xslt.Runtime;
using Xena.Xslt.Tree;

namespace Xena.Xslt.Ext.Map;

/// <summary>
/// The map construction instructions xsl:map and xsl:map-entry (XSLT 3.0
/// section 21.3).
/// </summary>
internal sealed class MapExtension : IXsltExtension
{
    /// <summary>Create the extension. Instantiated by reflection when the XsltExtensionRegistry is built.</summary>
    public MapExtension()
    {}

    /// <summary>
    /// Check whether an element has content in the sense of the XTSE3280 rule
    /// of xsl:map-entry: any element child other than xsl:fallback or any text
    /// child that is not whitespace only counts.
    /// </summary>
    private static bool HasContent(XslElement el)
    {
        foreach (var node in el.Children)
            if (node is XslElement child)
            {
                if (!child.IsXsl("fallback"))
                    return true;
            }
            else
                if (!((XslText)node).IsWhitespaceOnly)
                    return true;
        return false;
    }

    /// <summary>
    /// Run a sequence constructor into a fresh SequenceOutput and return
    /// the raw sequence it produced, without building a document node or
    /// merging adjacent text.
    /// </summary>
    private static XdmSequence EvaluateContent(SequenceConstructor body, XsltContext ctx)
    {
        SequenceOutput @out = new SequenceOutput();
        body.Execute(ctx, @out);
        return @out.Sequence;
    }

    /// <summary>
    /// The output of the content of xsl:map: the entries of every map appended to it are merged in
    /// order into one builder, like <code>map:merge($maps, map{"duplicates":"reject"})</code> (a key
    /// that is already present by the op:same-key rule raises XTDE3365), and an xsl:map-entry puts its
    /// entry into it directly. Any item other than a map is the type error XTTE3375.
    /// </summary>
    private sealed class MapContentOutput : IXsltOutput
    {
        private readonly XdmMap.Builder builder = new XdmMap.Builder();

        internal void PutEntry(XdmAtomic key, XdmSequence value)
        {
            if (!this.builder.PutIfAbsent(key, value))
                throw new XPathException("XTDE3365", "xsl:map: duplicate key '" + key.Lexical + "'");
        }

        public void Append(IXdmItem item)
        {
            if (!(item is XdmMap map))
                throw new XPathException("XTTE3375", "The content of xsl:map must be a sequence of maps");
            foreach (var entry in map.Entries())
                PutEntry(entry.Key, entry.Value);
        }

        public void AppendNew(IXdmNode node)
        {
            throw new XPathException("XTTE3375", "The content of xsl:map must be a sequence of maps");
        }

        internal XdmMap Build()
        {
            return this.builder.Build();
        }
    }

    /// <summary>
    /// Compile xsl:map (XSLT 3.0 section 21.3). At run time the content is
    /// evaluated and every item must be a map, otherwise the type error XTTE3375
    /// is raised. The entries of all maps are merged in order into one new map,
    /// like <code>map:merge($maps, map{"duplicates":"reject"})</code>: a key
    /// that is already present by the op:same-key rule raises XTDE3365. An empty
    /// content gives the empty map.
    /// </summary>
    private static IInstruction CompileMap(CompileContext ctx, XslElement el)
    {
        SequenceConstructor body = ctx.CompileContent(el);
        return new CompiledInstruction(el, (rtCtx, rtOut) => {
            // Optimisation: the entries go straight into one builder, an xsl:map-entry child creates no
            // map of its own
            MapContentOutput @out = new MapContentOutput();
            body.Execute(rtCtx, @out);
            rtOut.Append(@out.Build());
        });
    }

    /// <summary>
    /// Compile xsl:map-entry (XSLT 3.0 section 21.3). The key attribute is
    /// required; a select attribute together with content other than
    /// xsl:fallback (see ._hasContent) is the static error XTSE3280. At
    /// run time the key is atomized and must be exactly one atomic value,
    /// otherwise XPTY0004 is raised; an <code>xs:untypedAtomic</code> key is cast
    /// to <code>xs:string</code>, any other atomic value is used as it is. The
    /// value is the result of
    /// select, or of the content, without any conversion. The result is a
    /// singleton map.
    /// </summary>
    private static IInstruction CompileMapEntry(CompileContext ctx, XslElement el)
    {
        XPathExpr key = ctx.CompileRequiredExpression(el, "key");
        XPathExpr? select = ctx.CompileOptionalExpression(el, "select");
        if (select != null && HasContent(el))
            throw XsltException.At(el, "XTSE3280", "xsl:map-entry has both a select attribute and content");
        SequenceConstructor? body = select == null ? ctx.CompileContent(el) : null;
        return new CompiledInstruction(el, (rtCtx, rtOut) => {
            XdmSequence keys = Atomizer.Atomize(key.Evaluate(rtCtx));
            if (keys.Count != 1)
                throw new XPathException("XPTY0004", "The key of xsl:map-entry must be a single atomic value, but " + keys.Count + " were supplied");
            XdmSequence value = select != null ? select.Evaluate(rtCtx) : EvaluateContent(body!, rtCtx);
            XdmAtomic keyAtom = (XdmAtomic)keys.Get(0);
            if (keyAtom.Type == AtomicType.UntypedAtomic)
                keyAtom = XdmAtomic.String(keyAtom.StringValue);
            if (rtOut is MapContentOutput mapOut)
                mapOut.PutEntry(keyAtom, value);
            else
                rtOut.Append(XdmMap.Of(keyAtom, value));
        });
    }

    public void Register(XsltExtensionRegistry registry)
    {
        registry.RegisterInstruction("map", MapExtension.CompileMap);
        registry.RegisterInstruction("map-entry", MapExtension.CompileMapEntry);
    }
}
