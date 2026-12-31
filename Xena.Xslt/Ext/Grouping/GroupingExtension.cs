// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using Xena.XPath;
using Xena.XPath.Context;
using Xena.XPath.Value;
using Xena.XPath.Xdm;
using Xena.Xslt.Compile;
using Xena.Xslt.Runtime;

namespace Xena.Xslt.Ext.Grouping;

/// <summary>
/// The grouping family (XSLT 3.0 section 14): xsl:for-each-group,
/// fn:current-group() and fn:current-grouping-key().
/// </summary>
internal sealed class GroupingExtension : IXsltExtension
{
    /// <summary>
    /// The current group. Not set (or set to <code>null</code>) means absent.
    /// Cleared in stylesheet functions, global variables and patterns.
    /// </summary>
    public static readonly XsltStateKey<XdmSequence> CurrentGroup = new("current-group", XsltStateScope.ClearedInFunctions);

    /// <summary>
    /// The current grouping key. Not set (or set to <code>null</code>) means
    /// absent, e.g. within group-starting-with.
    /// </summary>
    public static readonly XsltStateKey<XdmSequence> CurrentGroupingKey = new("current-grouping-key", XsltStateScope.ClearedInFunctions);

    /// <summary>Create the extension. Instantiated by reflection when the XsltExtensionRegistry is built.</summary>
    public GroupingExtension()
    {}

    /// <summary>
    /// <code>fn:current-group()</code> (XSLT 3.0 section 14.2.1): the items of
    /// the group currently processed by xsl:for-each-group. The value is kept in
    /// templates called from the body, but not in stylesheet functions.
    /// </summary>
    private static XdmSequence CurrentGroupImpl(DynamicContext ctx, List<XdmSequence> args)
    {
        XsltContext? xCtx = XsltContext.Of(ctx);
        XdmSequence? ret = xCtx == null ? null : xCtx.Get(CurrentGroup);
        if (ret == null)
            throw new XPathException("XTDE1061", "current-group() is called when there is no current group");
        return ret;
    }

    /// <summary>
    /// <code>fn:current-grouping-key()</code> (XSLT 3.0 section 14.2.2): the
    /// grouping key of the current group, a sequence of atomic values for a
    /// composite key. It is absent with group-starting-with and
    /// group-ending-with.
    /// </summary>
    private static XdmSequence CurrentGroupingKeyImpl(DynamicContext ctx, List<XdmSequence> args)
    {
        XsltContext? xCtx = XsltContext.Of(ctx);
        XdmSequence? ret = xCtx == null ? null : xCtx.Get(CurrentGroupingKey);
        if (ret == null)
            throw new XPathException("XTDE1071", "current-grouping-key() is called when there is no current grouping key");
        return ret;
    }

    /// <summary>
    /// Register the xsl:for-each-group instruction compiler and the functions
    /// <code>current-group#0</code> and <code>current-grouping-key#0</code> in
    /// the fn namespace. A static call reads the current group or key; a dynamic
    /// call (e.g. through <code>current-group#0</code>) always raises XTDE1061 or
    /// XTDE1071, because the current group is not part of a function item's
    /// closure.
    /// </summary>
    public void Register(XsltExtensionRegistry registry)
    {
        registry.RegisterInstruction("for-each-group", ForEachGroupInstruction.Compile);
        registry.RegisterFunctions(lib => {
            // A dynamic call (current-group#0) never sees a current group
            lib.Register(XdmConstants.NsFn, "current-group", "() as item()*", GroupingExtension.CurrentGroupImpl, false, (ctx, args) => {
                throw new XPathException("XTDE1061", "current-group() is not available in a dynamic function call");
            });
            lib.Register(XdmConstants.NsFn, "current-grouping-key", "() as xs:anyAtomicType*", GroupingExtension.CurrentGroupingKeyImpl, false, (ctx, args) => {
                                              throw new XPathException("XTDE1071", "current-grouping-key() is not available in a dynamic function call");
                                          });
        });
    }
}
