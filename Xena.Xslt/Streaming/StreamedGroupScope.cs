// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using Xena.XPath.Xdm;
using Xena.Xslt.Compile;
using Xena.Xslt.Ext.Grouping;
using Xena.Xslt.Model;
using Xena.Xslt.Runtime;
using Xena.Xslt.Tree;
using Xena.Xslt.Util;

namespace Xena.Xslt.Streaming;

/// <summary>
/// XSLT 3.0 sections 14.2.1 and 14.2.2: an invocation construct
/// (<code>xsl:apply-templates</code>, <code>xsl:call-template</code>,
/// <code>xsl:apply-imports</code>, <code>xsl:next-match</code>) within a
/// declared-streamable construct sets the current group and the current
/// grouping key to absent in the called template, so that the streamability of
/// <code>xsl:for-each-group</code> can be assessed statically. Applied only by a
/// processor claiming streaming; whether the instruction is inside such a
/// construct is decided once, on first use (the modes are known only at the end
/// of compilation).
/// </summary>
internal sealed class StreamedGroupScope
{
    private readonly XslElement element;
    // Computed on first use; races compute equal values
    private volatile int inStreamable;

    private StreamedGroupScope(XslElement element)
    {
        this.element = element;
    }

    private static bool HasStreamableMode(CompiledStylesheet sheet, XslElement templateEl)
    {
        foreach (var template in sheet.Templates())
            if (template.Element == templateEl && template.Pattern != null)
            {
                if (template.IsAllModes)
                {
                    foreach (var mode in sheet.Modes().Values)
                        if (mode.IsStreamable)
                            return true;
                }
                else
                    foreach (var name in template.Modes)
                    {
                        var mode = sheet.GetMode(name);
                        if (mode != null && mode.IsStreamable)
                            return true;
                    }
            }
        return false;
    }

    /// <summary>
    /// Check whether an instruction is contained in a declared-streamable
    /// construct.
    /// </summary>
    public static bool IsInDeclaredStreamable(CompiledStylesheet sheet, XslElement el)
    {
        for (XslElement? cur = el.Parent; cur != null; cur = cur.Parent)
        {
            if (!cur.IsInXslNamespace)
                continue;
            switch (cur.LocalName)
            {
                case "source-document" or "accumulator" or "attribute-set" or "merge-source":
                    if (XsltNames.IsXsltTrue(cur.GetAttr("streamable")))
                        return true;
                    break;
                case "function":
                {
                    var category = cur.GetAttr("streamability");
                    if (category != null && !"unclassified".Equals(category.Trim()))
                        return true;
                    break;
                }
                case "template":
                    if (cur.HasAttr("match") && HasStreamableMode(sheet, cur))
                        return true;
                    break;
                default:
                    break;
            }
        }
        return false;
    }

    /// <summary>Get the context to invoke the template with.</summary>
    public XsltContext Apply(XsltContext ctx)
    {
        var state = this.inStreamable;
        if (state == 0)
        {
            state = IsInDeclaredStreamable(ctx.Engine.Stylesheet, this.element) ? 2 : 1;
            this.inStreamable = state;
        }
        if (state != 2)
            return ctx;
        return ctx.WithState(ctx.State
           .Without(GroupingExtension.CurrentGroup)
                                                             .Without(GroupingExtension.CurrentGroupingKey));
    }

    /// <summary>Create the scope of an invocation instruction.</summary>
    public static StreamedGroupScope? Create(CompileContext ctx, XslElement el)
    {
        return ctx.Compiler.Options.IsStreamingClaim ? new StreamedGroupScope(el) : null;
    }
}
