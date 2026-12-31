// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using Xena.XPath;
using Xena.XPath.Context;
using Xena.XPath.Ops;
using Xena.XPath.Value;
using Xena.XPath.Xdm;
using Xena.Xslt.Compile;
using Xena.Xslt.Runtime;

namespace Xena.Xslt.Ext.Merge;

/// <summary>
/// The merge family (XSLT 3.0 section 15): xsl:merge, fn:current-merge-group()
/// and fn:current-merge-key().
/// </summary>
internal sealed class MergeExtension : IXsltExtension
{
    /// <summary>
    /// The current merge group; not set means absent. Cleared in template and
    /// function calls.
    /// </summary>
    public static readonly XsltStateKey<MergeGroup> CurrentMergeGroup = new("current-merge-group", XsltStateScope.ClearedInCalls);

    /// <summary>
    /// The current merge key; not set means absent. Cleared in template and
    /// function calls.
    /// </summary>
    public static readonly XsltStateKey<XdmSequence> CurrentMergeKey = new("current-merge-key", XsltStateScope.ClearedInCalls);

    /// <summary>Create the extension. Instantiated by reflection when the XsltExtensionRegistry is built.</summary>
    public MergeExtension()
    {}

    /// <summary>Read the current merge group from the XSLT state of the dynamic context.</summary>
    private static MergeGroup GetGroup(DynamicContext ctx)
    {
        XsltContext? xCtx = XsltContext.Of(ctx);
        MergeGroup? ret = xCtx == null ? null : xCtx.Get(CurrentMergeGroup);
        if (ret == null)
            throw new XPathException("XTDE3480", "current-merge-group() is called when there is no current merge group");
        return ret;
    }

    /// <summary>
    /// <code>fn:current-merge-group()</code> and
    /// <code>fn:current-merge-group($source as xs:string)</code> (XSLT 3.0
    /// section 15.6.1). Without an argument it returns all items of the current
    /// merge group, in merge source order; with an argument only the items
    /// contributed by the merge source of that name. The argument is used as its
    /// string value without trimming; a named source that contributed nothing to
    /// this group yields the empty sequence.
    /// </summary>
    private static XdmSequence CurrentMergeGroupImpl(DynamicContext ctx, List<XdmSequence> args)
    {
        MergeGroup group = GetGroup(ctx);
        if (args.IsEmpty)
            return group.Items;
        string name = Atomizer.GetStringValue(args.Get(0).Get(0));
        XdmSequence? ret = group.BySource.GetValueOrDefault(name);
        if (ret == null)
            throw new XPathException("XTDE3490", "current-merge-group('" + name + "'): there is no merge source with this name");
        return ret;
    }

    /// <summary>
    /// <code>fn:current-merge-key()</code> (XSLT 3.0 section 15.6.2): the merge
    /// key values shared by the items of the current merge group, one per
    /// xsl:merge-key whose value is not empty.
    /// </summary>
    private static XdmSequence CurrentMergeKeyImpl(DynamicContext ctx, List<XdmSequence> args)
    {
        XsltContext? xCtx = XsltContext.Of(ctx);
        XdmSequence? ret = xCtx == null ? null : xCtx.Get(CurrentMergeKey);
        if (ret == null)
            throw new XPathException("XTDE3510", "current-merge-key() is called when there is no current merge key");
        return ret;
    }

    /// <summary>
    /// Register the xsl:merge instruction compiler and the functions
    /// <code>current-merge-group#0</code>, <code>current-merge-group#1</code>
    /// and <code>current-merge-key#0</code> in the fn namespace.
    /// </summary>
    public void Register(XsltExtensionRegistry registry)
    {
        registry.RegisterInstruction("merge", MergeInstruction.Compile);
        registry.RegisterFunctions(lib => {
            lib.Register(XdmConstants.NsFn, "current-merge-group", "() as item()*", MergeExtension.CurrentMergeGroupImpl);
            lib.Register(XdmConstants.NsFn, "current-merge-group", "(xs:string) as item()*", MergeExtension.CurrentMergeGroupImpl);
            lib.Register(XdmConstants.NsFn, "current-merge-key", "() as xs:anyAtomicType*", MergeExtension.CurrentMergeKeyImpl);
        });
    }
}
