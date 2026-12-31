// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using Xena.XPath;
using Xena.XPath.Ast;
using Xena.XPath.Context;
using Xena.XPath.Eval;
using Xena.XPath.Value;
using Xena.Xslt.Compile;
using Xena.Xslt.Model;
using Xena.Xslt.Runtime;
using Xena.Xslt.Tree;

namespace Xena.Xslt.Instr;

/// <summary>
/// A local xsl:variable: binds its value for the following siblings. The value
/// is evaluated on first use, in the context of the declaration, and only then
/// (as by Saxon; XPath 3.1 section 2.3.4 leaves the order of evaluation open):
/// a variable no path uses raises no error. The required type ("as") is checked
/// at that point as well, and an error is located at the xsl:variable element
/// unless it has a location of its own.
/// </summary>
internal sealed class LocalVariable : IBindingInstruction
{
    /// <summary>
    /// The value of one binding, evaluated on first use in the context of the
    /// declaration with the frame it is read from.
    /// </summary>
    private sealed class LazyValue : VariableFrame.AbstractLazyValue
    {
        private readonly LocalVariable owner;
        // The context of the declaration; set right after binding, released after
        // the evaluation
        internal XsltContext? ctx;

        internal LazyValue(LocalVariable owner)
        {
            this.owner = owner;
        }


        protected override XdmSequence Compute(VariableFrame holder)
        {
            XsltContext? ctx = this.ctx!.WithFrame(holder);
            try
            {
                if (this.owner.invariant)
                {
                    // Optimisation: the same value everywhere in the transformation, evaluated once per run;
                    // an error is not kept
                    InvariantValue kept = ctx.Engine.GetRunData(this.owner, () => new InvariantValue());
                    if (kept.value == null)
                    {
                        // A run with a trace listener reports every evaluation, independent of earlier runs
                        if (this.owner.runIndependent && ctx.Engine.TraceListener == null)
                            kept.value = this.owner.GetRunIndependentValue(ctx);
                        else
                            kept.value = this.owner.def.Evaluate(ctx);
                    }
                    return kept.value;
                }
                return this.owner.def.Evaluate(ctx);
            }
            catch (XPathException ex) when (LazyVariableException.NeedsWrap(ex, this.owner.def.Element, ctx.Get(TryScope.Key)))
            {
                throw LazyVariableException.Of(ex, this.owner.def.Element, ctx.Get(TryScope.Key));
            }
        }

        protected override void OnComputed()
        {
            this.ctx = null;
        }
    }

    /// <summary>The value of an invariant variable in one run (run data of the engine).</summary>
    private sealed class InvariantValue
    {
        internal XdmSequence? value;
    }

    private readonly VariableDef def;
    private readonly VariableSlot slot;
    // Set while compiling: the expressions of the value (null if the value is not of the kind that
    // can be invariant) and whether the value is the same everywhere in a transformation
    private List<XPathExpr>? valueExpressions;
    private bool invariant;
    // Set while compiling: whether the value depends on nothing of the transformation
    private bool runIndependent;
    // The value of a run-independent variable, shared by all runs of the stylesheet (an immutable
    // value, written by whichever run computes it first); null before
    private volatile RunIndependentValue? runIndependentValue;
    // The value of a variable whose select is a literal (no "as", or one the literal matches without
    // conversion, and no content), the same object for every binding; null otherwise
    private readonly XdmSequence? constant;


    private static XdmSequence? GetConstant(VariableDef def)
    {
        if (def.Select == null || (def.Body != null && !def.Body.IsEmpty))
            return null;
        if (!(def.Select.Expression is IExpr.LiteralExpr literal))
            return null;
        // A literal that matches the declared type is not converted (as="xs:string" select="'fatal'",
        // as SchXslt2 writes it), so its value is the literal itself as well; one that does not match
        // raises its type error when the variable is read
        if (def.As != null && !SequenceTypeMatcher.Matches(literal.Sequence, def.As))
            return null;
        return literal.Sequence;
    }

    /// <summary>Create a local variable instruction.</summary>
    public LocalVariable(VariableDef def, VariableSlot slot)
    {
        this.def = def;
        this.slot = slot;
        this.constant = GetConstant(def);
    }

    /// <summary>
    /// Get the value of a run-independent variable for a run without a trace listener that has not
    /// evaluated it yet: the value kept for all runs of the stylesheet if it was computed with the
    /// same implicit timezone and default language, otherwise the evaluated value, which is then kept
    /// if it can be shared.
    /// </summary>
    private XdmSequence GetRunIndependentValue(XsltContext ctx)
    {
        // Optimisation: a value that depends on nothing of the transformation is kept for all runs of
        // the stylesheet (SchXslt2 builds the same severity map in every rule, often only once per
        // transformation); the run-wide settings are read from the pattern context, which is never
        // created anew
        DynamicContext runCtx = ctx.Engine.PatternContext;
        RunIndependentValue? kept = this.runIndependentValue;
        if (kept != null && kept.IsValidFor(runCtx))
            return kept.Value;
        XdmSequence ret = this.def.Evaluate(ctx);
        RunIndependentValue? @new = RunIndependentValue.CreateIfShareable(ret, runCtx);
        if (@new != null)
            this.runIndependentValue = @new;
        return ret;
    }

    /// <summary>
    /// Set the expressions of the value, as collected while it was compiled, for the decision whether
    /// the value is the same within a transformation. Only while compiling.
    /// </summary>
    public void SetValueExpressions(List<XPathExpr>? exprs)
    {
        this.valueExpressions = exprs!;
    }


    public List<XPathExpr>? ValueExpressions => this.valueExpressions;

    public bool IsConstant => this.constant != null;

    /// <summary>
    /// Set whether the value of the variable is the same everywhere within a transformation, so that
    /// it is evaluated once per run (still on first use, never if it is not used). Only while
    /// compiling, once all functions and variables are known.
    /// </summary>
    public void SetInvariant(bool invariant)
    {
        this.invariant = invariant;
    }

    public bool IsInvariant => this.invariant;

    /// <summary>
    /// Set whether the value of an invariant variable depends on nothing of the transformation, so
    /// that a value made of atomic values, maps and arrays is kept for all runs of the stylesheet
    /// (see RunIndependentValue). Only while compiling, together with
    /// <c>SetInvariant</c>.
    /// </summary>
    public void SetRunIndependent(bool runIndependent)
    {
        this.runIndependent = runIndependent;
    }

    public bool IsRunIndependent => this.runIndependent;


    public VariableSlot Slot => this.slot;

    /// <summary>Get the definition of the variable.</summary>
    public VariableDef Definition => this.def;

    /// <summary>
    /// Bind the variable lazily in its slot: the value is evaluated in the
    /// context of the declaration (with the variables bound before it, not at the
    /// first use) when it is first needed. The innermost xsl:try scope of the
    /// declaration context is used when the evaluation fails later, so that the
    /// dynamic error is wrapped in a LazyVariableException that carries
    /// this scope and is located at the xsl:variable element if it has no
    /// location of its own.
    /// </summary>
    public XsltContext Bind(XsltContext ctx)
    {
        // Optimisation: a variable bound to a literal gets the value of the literal itself, which
        // needs no evaluation and is the same object for every binding, so the memo of calls that
        // use it (f:ns($severity)) finds it again
        if (this.constant != null)
            return ctx.WithSlotValue(this.slot, this.constant);
        LazyValue value = new LazyValue(this);
        XsltContext ret = ctx.WithLazySlotValue(this.slot, value);
        value.ctx = ret;
        return ret;
    }

    public AbstractXslNode? Location => this.def.Element;
}
