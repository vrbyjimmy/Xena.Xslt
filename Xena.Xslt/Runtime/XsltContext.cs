// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using Xena.XPath.Context;
using Xena.XPath.Value;
using Xena.XPath.Xdm;

namespace Xena.Xslt.Runtime;

/// <summary>
/// The run-time context of an instruction: the XPath dynamic context (focus,
/// current item, variables, run-wide settings) whose host state is the
/// XsltState, plus the Engine of the transformation. Every
/// change creates a derived context. The dynamic context of the last
/// expression evaluated in it is kept
/// (.getDynamicContextFor(StaticContext)), and derived contexts start
/// from it; .getDynamicContext() gives the dynamic context with the
/// static context of the instructions.
/// </summary>
public sealed class XsltContext
{
    private readonly Engine engine;
    // The dynamic context: the one the context was created with, or for a derived context that of
    // its parent's last expression with the change applied
    private readonly DynamicContext dyn;
    // The static context of the instructions (that of the context passed to the public constructor)
    private readonly StaticContext instrStatic;
    // The dynamic context of the last expression evaluated in this context (getDynamicContextFor),
    // null while it is m_aDyn itself; only a cache: a context is used by one thread, and a lost
    // update only costs a new context. Kept apart from m_aDyn, so that the JIT can still remove a
    // context that does not escape
    private DynamicContext? lastExprDyn;
    // m_aDyn with m_aInstrStatic, created on first use when m_aDyn has another static context
    private DynamicContext? instrDyn;

    private XsltContext(Engine engine, DynamicContext dyn, StaticContext instrStatic)
    {
        this.engine = engine;
        this.dyn = dyn;
        this.instrStatic = instrStatic;
    }


    private DynamicContext GetBase()
    {
        DynamicContext? last = this.lastExprDyn;
        return last != null ? last : this.dyn;
    }

    /// <summary>Create an XSLT context for the given engine and dynamic context.</summary>
    public XsltContext(Engine engine, DynamicContext dyn)
        : this(engine, dyn, dyn.StaticContext)
    {
    }

    /// <summary>
    /// Get the XSLT context of an XPath function call made during a
    /// transformation (for XSLT functions such as current-group()).
    /// </summary>
    public static XsltContext? Of(DynamicContext dyn)
    {
        if (dyn.Host is Engine engine)
            return new XsltContext(engine, dyn);
        return null;
    }

    /// <summary>Get the engine of the transformation.</summary>
    public Engine Engine => this.engine;

    /// <summary>Get the dynamic context of the instructions.</summary>
    public DynamicContext DynamicContext
    {
        get
        {
            DynamicContext dyn = this.dyn;
            if (dyn.StaticContext == this.instrStatic)
                return dyn;
            DynamicContext? ret = this.instrDyn;
            if (ret == null)
            {
                // Every dynamic context this one held differs only in the static context, so the view
                // created once stays valid
                ret = dyn.WithStaticContext(this.instrStatic);
                this.instrDyn = ret;
            }
            return ret;
        }
    }

    /// <summary>
    /// Get the dynamic context to evaluate an expression compiled with the given
    /// static context: this context's dynamic context with that static context
    /// (DynamicContext.withStaticContext(StaticContext)). The result is
    /// kept, so the next expression with an equivalent static context at run
    /// time (StaticContext.isRunTimeEquivalent(StaticContext)) reuses it,
    /// and every context derived from this one starts from it.
    /// </summary>
    public DynamicContext GetDynamicContextFor(StaticContext @static)
    {
        DynamicContext? last = this.lastExprDyn;
        // Optimisation: the expressions of a stylesheet mostly have equivalent static contexts, and a
        // derived context (template call, iteration, variable body) starts from the one kept here, so
        // only a change of the static context creates a dynamic context
        if (last != null && last.StaticContext .IsRunTimeEquivalent(@static))
            return last;
        DynamicContext ret = this.dyn.WithStaticContext(@static);
        if (ret != this.dyn)
            this.lastExprDyn = ret;
        return ret;
    }

    /// <summary>Get the XSLT state of this context.</summary>
    public XsltState State => this.dyn.HostState is XsltState state ? state : XsltState.Empty;

    /// <summary>Get the context item.</summary>
    public IXdmItem? ContextItem => this.dyn.ContextItem;

    /// <summary>Get the context position.</summary>
    public int Position => this.dyn.Position;

    /// <summary>Get the context size.</summary>
    public int Size => this.dyn.Size;

    /// <summary>
    /// Change the focus; the XSLT current item (fn:current()) follows the
    /// context item.
    /// </summary>
    public XsltContext WithFocus(IXdmItem? item, int position, int size)
    {
        return new XsltContext(this.engine, GetBase().WithFocus(item, position, size).WithCurrentItem(item), this.instrStatic);
    }


    private XsltContext WithFrameFor(VariableSlot slot)
    {
        VariableFrame? frame = this.dyn.Frame;
        if (frame != null && frame.Layout == slot.Layout)
            return this;
        return new XsltContext(this.engine, GetBase().WithFrame(new VariableFrame(slot.Layout)), this.instrStatic);
    }

    /// <summary>
    /// Bind a local variable by its slot (see
    /// com.helger.phoxtrot.xslt.compile.CompileContext.withVariable(XdmQName)).
    /// The frame of the body is changed in place, so the result is this context
    /// unless it is the first binding of the body.
    /// </summary>
    public XsltContext WithSlotValue(VariableSlot slot, XdmSequence value)
    {
        XsltContext ret = WithFrameFor(slot);
        ret.dyn.Frame! .Set(slot, value);
        return ret;
    }

    /// <summary>
    /// Bind a local variable by its slot to a value computed on first use, see
    /// XdmSequence).
    /// </summary>
    public XsltContext WithLazySlotValue(VariableSlot slot, VariableFrame. AbstractLazyValue value)
    {
        XsltContext ret = WithFrameFor(slot);
        ret.dyn.Frame! .SetLazy(slot, value);
        return ret;
    }

    /// <summary>Get a context with the given variable frame.</summary>
    public XsltContext WithFrame(VariableFrame frame)
    {
        return this.dyn.Frame == frame ? this : new XsltContext(this.engine, GetBase().WithFrame(frame), this.instrStatic);
    }

    /// <summary>
    /// Create the context of a template or stylesheet function body in one step: the focus of the
    /// body (its context item also the current item), no local variables (global variables stay
    /// visible), the given state and, if the body binds variables by slot, a new frame for them.
    /// It replaces a chain of .withoutFocusAndVariables(), int),
    /// .withState(XsltState) and the frame created at the first binding.
    /// </summary>
    public XsltContext ForCall(IXdmItem? item, int position, int size, XsltState state, VariableFrameLayout? layout)
    {
        // Optimisation: one dynamic context per call instead of one per changed property, and the
        // frame of the parameters created with it
        return new XsltContext(this.engine, GetBase().ForHostCall(item, position, size, state, layout == null ? null : new VariableFrame(layout)), this.instrStatic);
    }

    /// <summary>Derive a context with another XSLT state.</summary>
    public XsltContext WithState(XsltState state)
    {
        return new XsltContext(this.engine, GetBase().WithHostState(state), this.instrStatic);
    }

    /// <summary>Derive a context without focus and local variables.</summary>
    public XsltContext WithoutFocusAndVariables()
    {
        return new XsltContext(this.engine, GetBase().WithoutFocusAndVariables(), this.instrStatic);
    }

    /// <summary>Get the value of an extension slot of the XSLT state.</summary>
    public T Get<T>(XsltStateKey<T> key)
    {
        return State .Get(key);
    }

    /// <summary>Derive a context whose XSLT state has an extension slot bound to a value.</summary>
    public XsltContext With<T>(XsltStateKey<T> key, T? value)
    {
        return WithState(State .With(key, value));
    }
}
