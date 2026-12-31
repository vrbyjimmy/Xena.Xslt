// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using Xena.XPath;
using Xena.XPath.Value;
using Xena.XPath.Xdm;
using Xena.Xslt.Compile;
using Xena.Xslt.Instr;
using Xena.Xslt.Model;
using Xena.Xslt.Runtime;
using Xena.Xslt.Tree;

namespace Xena.Xslt.Ext.Iterate;

/// <summary>
/// xsl:iterate with its parameters and xsl:on-completion, plus xsl:break and
/// xsl:next-iteration (XSLT 3.0 section 7.2). xsl:break and
/// xsl:next-iteration may only appear in tail position (checked statically by
/// the core), so they leave the current iteration by an exception that the
/// innermost xsl:iterate catches.
/// </summary>
public sealed class IterateInstruction
{
    /// <summary>Thrown by xsl:next-iteration; carries the new parameter values.</summary>
    private sealed class NextIterationSignal : Exception
    {
        // The names are those of the instruction, shared by all its signals
        internal readonly XdmQName[] names;
        internal readonly XdmSequence[] values;

        internal NextIterationSignal(XdmQName[] names, XdmSequence[] values)
            : base("xsl:next-iteration", null, false, false)
        {
            this.names = names;
            this.values = values;
        }
    }

    /// <summary>Thrown by xsl:break after its result was written.</summary>
    private sealed class BreakSignal : Exception
    {
        internal BreakSignal()
            : base("xsl:break", null, false, false)
        {
        }
    }

    private readonly XPathExpr select;
    private readonly List<VariableDef> @params;
    private readonly SequenceConstructor body;
    private readonly XPathExpr completionSelect;
    private readonly SequenceConstructor completionBody;

    private IterateInstruction(XPathExpr select, List<VariableDef> @params, SequenceConstructor body, XPathExpr? completionSelect, SequenceConstructor? completionBody)
    {
        this.select = select;
        this.@params = @params;
        this.body = body;
        this.completionSelect = completionSelect;
        this.completionBody = completionBody;
    }

    /// <summary>
    /// Bind the current values of the iteration parameters, in declaration
    /// order, as variables of a context.
    /// </summary>
    private XsltContext BindParams(XsltContext ctx, XdmSequence[] values)
    {
        XsltContext ret = ctx;
        for (int i = 0; i < values.Length; ++i)
            ret = ret.WithSlotValue(this.@params.Get(i).SlotOrThrow, values[i]);
        return ret;
    }


    private XdmSequence[] InitParams(XsltContext ctx)
    {
        XdmSequence[] ret = new XdmSequence[this.@params.Count];
        XsltContext init = ctx;
        for (int i = 0; i < ret.Length; ++i)
        {
            VariableDef param = this.@params.Get(i);
            if (param.IsRequired)
                throw new XPathException("XTDE0700", "The parameter $" + param.Name .EQName + " of xsl:iterate has no value");
            ret[i] = param.Evaluate(init);
            init = init.WithSlotValue(param.SlotOrThrow, ret[i]);
        }
        return ret;
    }

    /// <summary>Run the body for one item.</summary>
    private bool Iterate(XsltContext iterCtx, XdmSequence[] values, IXsltOutput @out)
    {
        try
        {
            this.body.Execute(iterCtx, @out);
        }
        catch (NextIterationSignal ex)
        {
            for (int n = 0; n < ex.names.Length; ++n)
            {
                XdmQName name = ex.names[n];
                for (int p = 0; p < values.Length; ++p)
                    if (this.@params.Get(p).Name .Equals(name))
                        values[p] = this.@params.Get(p).Convert(ex.values[n], iterCtx);
            }
        }
        catch (BreakSignal ex)
        {
            return true;
        }
        return false;
    }

    /// <summary>Run xsl:on-completion, without a focus.</summary>
    private void CompleteImpl(XsltContext @base, XdmSequence[] values, IXsltOutput @out)
    {
        if (this.completionSelect == null && this.completionBody == null)
            return;
        XsltContext doneCtx = BindParams(@base.WithFocus(null, 0, 0), values);
        if (this.completionSelect != null)
            @out.AppendAll(this.completionSelect.Evaluate(doneCtx));
        else
            this.completionBody.Execute(doneCtx, @out);
    }

    /// <summary>
    /// The buffered execution of xsl:iterate (XSLT 3.0 section 7.2). The select
    /// expression is evaluated in full, the initial parameter values are
    /// computed, and the current template rule is cleared. The body then runs
    /// for each item in turn with that item as context item (position i, size
    /// of the whole sequence) and the current parameter values bound; values
    /// passed by xsl:next-iteration replace those of the named parameters for
    /// the following items. An xsl:break ends the iteration immediately,
    /// without xsl:on-completion; otherwise xsl:on-completion runs after the
    /// last item (also for an empty sequence). Checks for an interrupt after
    /// every item.
    /// </summary>
    private void ExecuteImpl(XsltContext ctx, IXsltOutput @out)
    {
        XdmSequence items = this.select.Evaluate(ctx);
        XdmSequence[] values = InitParams(ctx);
        // Optimisation: binding the parameters once creates the frame of their slots (if the context
        // has none for their layout yet), which every item then keeps: an item only writes the slots
        // in place instead of creating a new frame and context, as a loop does once its body has a
        // frame (a slot is written again only when its previous binding is out of scope)
        XsltContext @base = BindParams(ctx.WithState(ctx.State
            .WithCurrentRule(null, ctx.State .CurrentMode)), values);
        int size = items.Count;
        for (int i = 0; i < size; ++i)
        {
            if (Iterate(BindParams(@base.WithFocus(items.Get(i), i + 1, size), values), values, @out))
                return;
            ctx.DynamicContext .CheckInterrupt();
        }
        CompleteImpl(@base, values, @out);
    }

    /// <summary>Compile xsl:iterate.</summary>
    public static IInstruction CompileIterate(CompileContext ctx, XslElement el)
    {
        XPathExpr select = ctx.CompileRequiredExpression(el, "select");
        List<VariableDef> @params = new();
        CompileContext scope = ctx;
        XslElement completion = null;
        List<AbstractXslNode> bodyNodes = new();
        foreach (var node in el.Children)
        {
            if (node is XslElement child && child.IsXsl("param"))
            {
                VariableDef param = scope.CompileVariable(child, VariableKind.OtherParam);
                @params.Add(param);
                scope = scope.WithVariable(param.Name);
                param.SetSlot(scope.GetVariableSlotOrThrow(param.Name));
                continue;
            }
            if (node is XslElement child && child.IsXsl("on-completion"))
            {
                completion = child;
                continue;
            }
            bodyNodes.Add(node);
        }
        SequenceConstructor body = scope.CompileSequenceConstructor(el, bodyNodes);
        XPathExpr completionSelect = null;
        SequenceConstructor completionBody = null;
        if (completion != null)
        {
            completionSelect = scope.CompileOptionalExpression(completion, "select");
            if (completionSelect == null)
                completionBody = scope.CompileContent(completion);
        }
        IterateInstruction instr = new IterateInstruction(select, @params, body, completionSelect, completionBody);
        return new CompiledInstruction(el, instr.ExecuteImpl);
    }

    /// <summary>Compile xsl:break.</summary>
    public static IInstruction CompileBreak(CompileContext ctx, XslElement el)
    {
        XPathExpr select = ctx.CompileOptionalExpression(el, "select");
        SequenceConstructor body = select == null ? ctx.CompileContent(el) : null;
        return new CompiledInstruction(el, (rtCtx, rtOut) => {
            if (select != null)
                rtOut.AppendAll(select.Evaluate(rtCtx));
            else
                body.Execute(rtCtx, rtOut);
            throw new BreakSignal();
        });
    }

    /// <summary>Compile xsl:next-iteration.</summary>
    public static IInstruction CompileNextIteration(CompileContext ctx, XslElement el)
    {
        List<VariableDef> @params = ctx.CompileWithParams(el);
        int paramsCount = @params.Count;
        XdmQName[] names = new XdmQName[paramsCount];
        for (int i = 0; i < paramsCount; ++i)
            names[i] = @params.Get(i).Name;
        return new CompiledInstruction(el, (rtCtx, rtOut) => {
            XdmSequence[] values = new XdmSequence[paramsCount];
            for (int i = 0; i < paramsCount; ++i)
                values[i] = @params.Get(i).Evaluate(rtCtx);
            throw new NextIterationSignal(names, values);
        });
    }
}
