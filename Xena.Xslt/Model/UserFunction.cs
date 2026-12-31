// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using Xena.XPath;
using Xena.XPath.Ast;
using Xena.XPath.Context;
using Xena.XPath.Eval;
using Xena.XPath.Fn;
using Xena.XPath.Ops;
using Xena.XPath.Value;
using Xena.XPath.Xdm;
using Xena.Xslt;
using Xena.Xslt.Compile;
using Xena.Xslt.Instr;
using Xena.Xslt.Runtime;
using Xena.Xslt.Tree;
using static Xena.Xslt.XsltException;

namespace Xena.Xslt.Model;

/// <summary>
/// A compiled xsl:function. It is registered in the function library of the
/// stylesheet with its parsed signature; the evaluator converts the arguments,
/// this class runs the body with an absent focus and converts the result to the
/// declared type (XTTE0780).
/// </summary>
public sealed class UserFunction : IXPathFunctionTraits
{
    /// <summary>The maximum number of call values a run-independent function keeps for all runs.</summary>
    private const int MaxRunIndependentValues = 256;

    private readonly XslElement element;
    private readonly XdmQName name;
    private readonly List<VariableDef> @params;
    private readonly SeqType @as;
    private readonly string? visibility;
    // Set while compiling: the expressions of the body (null if it is not of the pure kind) and
    // whether the function is pure
    private List<XPathExpr>? bodyExpressions;
    private bool deterministic;
    // The values of the calls of a run-independent function by the memo key of their arguments,
    // shared by all runs of the stylesheet; null unless the function is run-independent
    private System.Collections.Concurrent.ConcurrentDictionary<ArrayKey, RunIndependentValue>? runIndependentValues;
    private SequenceConstructor body = SequenceConstructor.Empty;
    private bool memoize;

    /// <summary>Create a stylesheet function. The body is set afterwards.</summary>
    public UserFunction(XslElement element, XdmQName name, List<VariableDef> @params, SeqType? @as, string? visibility)
    {
        this.element = element;
        this.name = name;
        this.@params = new(@params);
        this.@as = @as!;
        this.visibility = visibility;
    }

    /// <summary>Get the declaring element.</summary>
    public XslElement Element => this.element;

    /// <summary>Get the function name.</summary>
    public XdmQName Name => this.name;

    /// <summary>Get the arity of the function.</summary>
    public int Arity => this.@params.Count;

    /// <summary>Get a copy of the function parameters.</summary>
    public List<VariableDef> Params => this.@params.Clone;

    /// <summary>Get the declared result type.</summary>
    public SeqType? As => this.@as;

    /// <summary>Get the declared visibility of the function.</summary>
    public string? Visibility => this.visibility;

    /// <summary>Set the compiled body of the function.</summary>
    public void SetBody(SequenceConstructor body)
    {
        this.body = body;
    }

    /// <summary>
    /// Set the expressions of the body, as collected while it was compiled, for the decision whether
    /// the function is pure (com.helger.phoxtrot.xslt.compile.FunctionPurity). Only while
    /// compiling.
    /// </summary>
    public void SetBodyExpressions(List<XPathExpr>? exprs)
    {
        this.bodyExpressions = exprs;
    }


    public List<XPathExpr>? BodyExpressions => this.bodyExpressions;

    /// <summary>Set whether the function is pure. Only while compiling, once all functions are known.</summary>
    public void SetDeterministic(bool deterministic)
    {
        this.deterministic = deterministic;
    }

    /// <summary>
    /// A pure stylesheet function (as decided by
    /// com.helger.phoxtrot.xslt.compile.FunctionPurity): its calls may be kept per
    /// transformation by the evaluator. Kept calls are not reported to a trace listener and count no
    /// steps, as with <code>cache="yes"</code>.
    /// </summary>
    public bool IsDeterministic => this.deterministic;

    /// <summary>
    /// Set whether the function is run-independent: pure, and its value depends on nothing of the
    /// transformation (see com.helger.phoxtrot.xslt.compile.FunctionPurity), so that the
    /// values of its calls with atomic arguments are kept for all runs of the stylesheet. Only while
    /// compiling, after .setDeterministic(boolean).
    /// </summary>
    public void SetRunIndependent(bool runIndependent)
    {
        this.runIndependentValues = runIndependent ? new() : null;
    }

    public bool IsRunIndependentFunction => this.runIndependentValues != null;

    /// <summary>
    /// A run-independent function (see .isRunIndependent()) is run-independent in every
    /// evaluation of a transformation without a trace listener: a call site with literal arguments
    /// then keeps the value of the call for all runs of the stylesheet. A run with a trace listener
    /// reports every call it makes, independent of earlier runs.
    /// </summary>
    public bool IsRunIndependent(DynamicContext ctx)
    {
        return this.runIndependentValues != null &&
            ctx.Host is Engine engine &&
            engine.TraceListener == null;
    }

    /// <summary>A stylesheet function (<code>xsl:function</code>) is named as such in an explanation.</summary>
    public string ExplainKind => "stylesheet";

    /// <summary>Set whether the results of the function are cached.</summary>
    public void SetMemoize(bool memoize)
    {
        this.memoize = memoize;
    }

    /// <summary>
    /// Identity of a node as part of a memo key: equal only to a key for the
    /// same node object, hashed by identity.
    /// </summary>
    private sealed class NodeKey(IXdmNode node)
    {
        public IXdmNode Node => node;

        public override bool Equals(object? o)
        {
            return o is NodeKey other && ReferenceEquals(other.Node, node);
        }

        public override int GetHashCode()
        {
            return System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(node);
        }
    }

    /// <summary>
    /// Build the memo key of a call: one list per argument, holding for each
    /// atomic value its type name plus its map key (so values of different
    /// types never share an entry) and for each node its identity. Two calls
    /// with equal keys get the cached result.
    /// </summary>
    private static ArrayKey? GetMemoKey(List<XdmSequence> args, bool atomicOnly)
    {
        List<object> ret = new();
        foreach (var arg in args)
        {
            List<object> items = new();
            foreach (var item in arg)
                if (item is XdmAtomic atomic)
                {
                    // A value of a schema type is not told apart from its primitive type by the key
                    if (atomicOnly && atomic.SchemaType != null)
                        return null;
                    items.Add(new ArrayKey([atomic.Type.QualifiedName, AtomicComparator.GetMapKey(atomic)]));
                }
                else
                    if (!atomicOnly && item is IXdmNode node)
                        items.Add(new NodeKey(node));
                    else
                        return null;
            ret.Add(new ArrayKey(items.ToArray()));
        }
        return new ArrayKey(ret.ToArray());
    }

    /// <summary>
    /// Run the body enclosed in the function enter and leave calls of the trace
    /// listener; the leave call also happens when the body raises an error.
    /// </summary>
    private void ExecuteTraced(XsltContext ctx, SequenceOutput @out, IXsltTraceListener trace)
    {
        XsltTraceFunction info = new XsltTraceFunction(this.name, this.@params.Count, this.element.Module .Uri, this.element.Line, this.element.Column);
        trace.OnFunctionEnter(info);
        try
        {
            this.body.Execute(ctx, @out);
        }
        finally
        {
            trace.OnFunctionLeave(info);
        }
    }


    private XsltException.FunctionFrameInfo GetFunctionFrame()
    {
        return new XsltException.FunctionFrameInfo(this.name, Arity, this.element.Module .Uri, this.element.Line, this.element.Column);
    }

    /// <summary>
    /// Run the body: in a context without focus and without local variables
    /// (global variables stay visible), with the state reduced for a function
    /// body (no current template rule or mode, no tunnel parameters, no regex
    /// groups), each parameter bound to its argument by position. The call
    /// counts towards the nesting depth limit. With a trace listener the body is
    /// enclosed in its function enter and leave calls (the leave call also on an
    /// error of the body). The result is converted to the declared type, if
    /// any.
    /// </summary>
    private XdmSequence InvokeImpl(XsltContext caller, List<XdmSequence> args)
    {
        // Optimisation: the context of the body is created once, with the frame of the parameters
        // (they share the layout of the body), so binding them changes the frame in place
        XsltContext ctx = caller.ForCall(null, 0, 0, caller.State .ForFunctionCall(), this.@params.IsEmpty ? null : this.@params[0].SlotOrThrow .Layout);
        for (int i = 0; i < this.@params.Count; ++i)
            ctx = ctx.WithSlotValue(this.@params.Get(i).SlotOrThrow, args.Get(i));
        SequenceOutput @out = new SequenceOutput();
        IXsltTraceListener? trace = ctx.Engine .TraceListener;
        ctx.Engine .EnterDepth();
        try
        {
            if (trace == null)
                this.body.Execute(ctx, @out);
            else
                ExecuteTraced(ctx, @out, trace);
        }
        catch (XPathException ex)
        {
            throw XsltException.WithFunctionFrame(ex, GetFunctionFrame());
        }
        finally
        {
            ctx.Engine .LeaveDepth();
        }
        XdmSequence result = @out.Sequence;
        if (this.@as == null)
            return result;
        try
        {
            return SequenceTypeMatcher.Convert(result, this.@as, ctx.DynamicContext, "XTTE0780");
        }
        catch (XPathException ex)
        {
            throw XsltException.Locate(ex, this.element);
        }
    }

    /// <summary>Call the function, with the cache of the run if memoisation is on.</summary>
    private XdmSequence InvokeMemoized(XsltContext caller, List<XdmSequence> args)
    {
        if (this.memoize)
        {
            ArrayKey? key = GetMemoKey(args, false);
            if (key != null)
            {
                Dictionary<ArrayKey, XdmSequence> memo = caller.Engine
                    .GetRunData(this, () => new Dictionary<ArrayKey, XdmSequence>());
                XdmSequence? cached = memo.Get(key);
                if (cached != null)
                    return cached;
                XdmSequence ret = InvokeImpl(caller, args);
                memo.Put(key, ret);
                return ret;
            }
        }
        return InvokeImpl(caller, args);
    }

    /// <summary>
    /// Call the function with arguments that were already converted to the
    /// parameter types. An abstract function that was not overridden raises
    /// XTDE3052. With memoisation on, results are cached per transformation run
    /// (the run data of the engine) under the key built from the arguments;
    /// arguments that cannot form a key are evaluated without the cache.
    /// The calls of a run-independent function with atomic arguments are kept
    /// for all runs of the stylesheet (see .setRunIndependent(boolean)).
    /// </summary>
    public XdmSequence Invoke(XsltContext caller, List<XdmSequence> args)
    {
        if ("abstract".Equals(this.visibility))
            throw new XPathException("XTDE3052", "The abstract function " + this.name.EQName + "#" + Arity + " was not overridden");
        System.Collections.Concurrent.ConcurrentDictionary<ArrayKey, RunIndependentValue>? keptValues = this.runIndependentValues;
        // A run with a trace listener reports every call it makes, independent of earlier runs
        if (keptValues != null && caller.Engine .TraceListener == null)
        {
            // Optimisation: a call of a run-independent function with atomic arguments has the same
            // value in every run of the stylesheet with the same implicit timezone and default language
            // (SchXslt2 calls schxslt:numeric-severity ('info') at hundreds of call sites, each reached
            // about once per transformation); an error is not kept
            ArrayKey? key = GetMemoKey(args, true);
            if (key != null)
            {
                // The run-wide settings, from the pattern context, which is never created anew
                DynamicContext dyn = caller.Engine .PatternContext;
                RunIndependentValue? kept = keptValues.Get(key);
                if (kept != null && kept.IsValidFor(dyn))
                    return kept.Value;
                XdmSequence ret = InvokeMemoized(caller, args);
                // Bounded, as the arguments can come from the input of the runs
                if (keptValues.Count < MaxRunIndependentValues)
                {
                    RunIndependentValue? @new = RunIndependentValue.CreateIfShareable(ret, dyn);
                    if (@new != null)
                        keptValues.Put(key, @new);
                }
                return ret;
            }
        }
        return InvokeMemoized(caller, args);
    }

    /// <summary>
    /// The entry point of the function library: find the XSLT context of the
    /// dynamic context and List).
    /// </summary>
    public XdmSequence Call(DynamicContext ctx, List<XdmSequence> args)
    {
        XsltContext? xCtx = XsltContext.Of(ctx);
        if (xCtx == null)
            throw new XPathException("XPST0017", "The stylesheet function " + this.name.EQName + " is not available here");
        return Invoke(xCtx, args);
    }

    public override string ToString()
    {
        return "function " + this.name.EQName + "#" + this.@params.Count;
    }
}
