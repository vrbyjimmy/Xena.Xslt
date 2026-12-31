// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using Xena.XPath;
using Xena.XPath.Context;
using Xena.XPath.Value;
using Xena.XPath.Xdm;
using Xena.Xslt.Model;

namespace Xena.Xslt.Runtime;

/// <summary>
/// A supplied xsl:with-param: its value, or for a parameter passed lazily (see
/// XsltContext)) the source that evaluates it on the first read.
/// </summary>
internal sealed record ParamValue(XdmQName Name, XdmSequence? SuppliedValue, bool Tunnel, ParamValue.LazySource? Lazy)
{
    /// <summary>
    /// The value of a lazily passed xsl:with-param: evaluated in the context of the calling
    /// instruction, with the variables as they were at the call (a snapshot of the frame, so that an
    /// inline function that keeps the parameter beyond the call still sees them), when it is first
    /// read, and only then; computed once, also for several templates (xsl:apply-templates), and a
    /// failure is raised again on every later read. A failure carries the xsl:try scope of the call,
    /// as a lazily evaluated local variable does.
    /// </summary>
    public sealed class LazySource
    {
        private readonly VariableDef def;
        // The context of the call, with the snapshot of its frame; released after the evaluation
        private XsltContext? ctx;
        private XdmSequence? value;
        private Exception? failure;

        internal LazySource(VariableDef def, XsltContext ctx)
        {
            this.def = def;
            this.ctx = ctx;
        }


        public XdmSequence Get()
        {
            if (this.value != null)
                return this.value;
            if (this.failure != null)
                throw this.failure;
            XsltContext? ctx = this.ctx;
            try
            {
                this.value = this.def.Evaluate(ctx!);
                return this.value;
            }
            catch (XPathException ex) when (ex is not LazyVariableException)
            {
                this.failure = LazyVariableException.Of(ex, this.def.Element, ctx!.Get(TryScope.Key));
                throw this.failure;
            }
            catch (Exception ex) when (this.Remember(ex))
            {
                throw;
            }
            finally
            {
                this.ctx = null;
            }
        }

        /// <summary>
        /// Keep the failure; an error of a lazily evaluated variable (it keeps the scope of its declaration) passes
        /// without being caught and thrown again, so that a deep recursion does not overflow the stack.
        /// </summary>
        private bool Remember(Exception ex)
        {
            this.failure = ex;
            return ex is not LazyVariableException;
        }
    }

    /// <summary>Create an evaluated parameter.</summary>
    public ParamValue(XdmQName name, XdmSequence value, bool tunnel)
        : this(name, value, tunnel, null)
    {
    }


    public XdmSequence? Value()
    {
        return Lazy != null ? Lazy.Get() : SuppliedValue;
    }

    /// <summary>
    /// Evaluate xsl:with-param definitions in the context of the calling
    /// instruction.
    /// </summary>
    public static List<ParamValue> Evaluate(List<VariableDef> defs, XsltContext ctx)
    {
        List<ParamValue> ret = new(defs.Count);
        foreach (var def in defs)
            ret.Add(new ParamValue(def.Name, def.Evaluate(ctx), def.IsTunnel));
        return ret;
    }

    /// <summary>
    /// Evaluate the xsl:with-param definitions of a template invocation (xsl:call-template,
    /// xsl:apply-templates, xsl:next-match, xsl:apply-imports) in the context of the calling
    /// instruction, as XsltContext) does, except that a non-tunnel parameter
    /// whose value is only a reference to a local variable that is not evaluated yet
    /// (<code>select="$v"</code>) is passed lazily: the template evaluates it when it reads the
    /// parameter, and a template that does not read it never does (XPath 3.1 section 2.3.4 leaves
    /// the order of evaluation open; Saxon passes such a variable unevaluated as well).
    /// </summary>
    public static List<ParamValue> EvaluateForTemplate(List<VariableDef> defs, XsltContext ctx)
    {
        List<ParamValue> ret = new(defs.Count);
        VariableFrame? snapshot = null;
        foreach (var def in defs)
        {
            VariableSlot? slot = def.IsTunnel ? null : def.SelectFrameSlot;
            VariableFrame? frame = slot == null ? null : ctx.DynamicContext.Frame;
            if (frame != null &&
                frame.Layout == slot!.Layout &&
                frame.GetToken(slot.Index) is VariableFrame.AbstractLazyValue)
            {
                // Optimisation: a variable that is only passed on is evaluated when the template reads it
                if (snapshot == null)
                    snapshot = frame.Snapshot;
                ret.Add(new ParamValue(def.Name, null, false, new LazySource(def, ctx.WithFrame(snapshot))));
            }
            else
                ret.Add(new ParamValue(def.Name, def.Evaluate(ctx), def.IsTunnel));
        }
        return ret;
    }
}
