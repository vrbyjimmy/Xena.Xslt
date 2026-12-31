// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using System.Text;
using Xena.XPath;
using Xena.XPath.Ast;
using Xena.XPath.Context;
using Xena.XPath.Eval;
using Xena.XPath.Ops;
using Xena.XPath.Value;
using Xena.XPath.Xdm;
using Xena.Xslt;
using Xena.Xslt.Runtime;
using Xena.Xslt.Tree;

namespace Xena.Xslt.Compile;

/// <summary>
/// An XPath expression written in a stylesheet, compiled with the static
/// context of its element (namespaces, xpath-default-namespace, variables in
/// scope, ...). Immutable: its only lazily set field holds a value that never
/// changes.
/// </summary>
public sealed class XPathExpr
{
    private readonly string source;
    private readonly IExpr expr;
    private readonly AbstractCompiledExpr compiled;
    private readonly StaticContext staticContext;
    private readonly XslElement element;
    private readonly XdmQName? attributeName;
    // The description for the trace listener, created when first traced
    private volatile XsltTraceExpression? traceExpression;

    /// <summary>Create an expression and compile it for evaluation with its static context.</summary>
    public XPathExpr(string source, IExpr expr, StaticContext staticContext, XslElement element, XdmQName? attributeName)
    {
        this.source = source;
        this.expr = expr;
        this.compiled = XPathEvaluator.Compile(expr, staticContext);
        this.staticContext = staticContext;
        this.element = element;
        this.attributeName = attributeName;
    }

    /// <summary>Get the source text of the expression.</summary>
    public string Source => this.source;

    /// <summary>Get the parsed expression.</summary>
    public IExpr Expression => this.expr;

    /// <summary>Get the static context of the expression.</summary>
    public StaticContext StaticContext => this.staticContext;

    /// <summary>Get the stylesheet element of the expression.</summary>
    public XslElement Element => this.element;

    /// <summary>Get the name of the attribute of the expression.</summary>
    public XdmQName? AttributeName => this.attributeName;

    /// <summary>
    /// Get the description of this expression for the trace listener, created on first use and kept
    /// (the same value for every call, as all its components are fixed at compile time).
    /// </summary>
    private XsltTraceExpression GetTraceExpression()
    {
        XsltTraceExpression? ret = this.traceExpression;
        if (ret == null)
        {
            ret = new XsltTraceExpression(this.element.Name, this.attributeName, this.source, this.element.Module .Uri, this.element.Line, this.element.Column);
            this.traceExpression = ret;
        }
        return ret;
    }

    /// <summary>Get the XPath dynamic context for evaluating this expression.</summary>
    public DynamicContext CreateDynamicContext(XsltContext ctx)
    {
        return ctx.GetDynamicContextFor(this.staticContext);
    }

    /// <summary>
    /// Evaluate the expression like .evaluate(XsltContext), enclosed in the expression enter
    /// and leave calls of the trace listener; the leave call also happens when the evaluation ends
    /// with an error.
    /// </summary>
    private XdmSequence EvaluateTraced(XsltContext ctx, IXsltTraceListener trace)
    {
        Engine engine = ctx.Engine;
        XsltTraceExpression info = GetTraceExpression();
        trace.OnExpressionEnter(info);
        long start = engine.TraceStepCount;
        try
        {
            return XPathEvaluator.Evaluate(this.compiled, ctx.GetDynamicContextFor(this.staticContext));
        }
        finally
        {
            trace.OnExpressionLeave(info, engine.TraceStepCount - start);
        }
    }

    /// <summary>
    /// Evaluate the expression against the dynamic context of the run (focus,
    /// local variables), using the static context it was compiled with. With an
    /// expression trace listener the evaluation is enclosed in its expression
    /// enter and leave calls.
    /// </summary>
    public XdmSequence Evaluate(XsltContext ctx)
    {
        IXsltTraceListener? trace = ctx.Engine .ExpressionTraceListener;
        if (trace != null)
            return EvaluateTraced(ctx, trace);
        return XPathEvaluator.Evaluate(this.compiled, ctx.GetDynamicContextFor(this.staticContext));
    }

    /// <summary>
    /// Evaluate the expression like .evaluateBoolean(XsltContext), enclosed in the expression
    /// enter and leave calls of the trace listener; the leave call also happens when the evaluation
    /// ends with an error.
    /// </summary>
    private bool EvaluateBooleanTraced(XsltContext ctx, IXsltTraceListener trace)
    {
        Engine engine = ctx.Engine;
        XsltTraceExpression info = GetTraceExpression();
        trace.OnExpressionEnter(info);
        long start = engine.TraceStepCount;
        try
        {
            return XPathEvaluator.EvaluateEffectiveBooleanValue(this.compiled, ctx.GetDynamicContextFor(this.staticContext));
        }
        finally
        {
            trace.OnExpressionLeave(info, engine.TraceStepCount - start);
        }
    }

    /// <summary>
    /// Evaluate the expression to its effective boolean value. With an expression trace listener the
    /// evaluation is enclosed in its expression enter and leave calls.
    /// </summary>
    public bool EvaluateBoolean(XsltContext ctx)
    {
        IXsltTraceListener? trace = ctx.Engine .ExpressionTraceListener;
        if (trace != null)
            return EvaluateBooleanTraced(ctx, trace);
        return XPathEvaluator.EvaluateEffectiveBooleanValue(this.compiled, ctx.GetDynamicContextFor(this.staticContext));
    }

    /// <summary>
    /// Evaluate, atomise the result and join the string values of the atomic
    /// items with the separator. Unlike the rules for simple content, text nodes
    /// are not merged first.
    /// </summary>
    public string EvaluateString(XsltContext ctx, string separator)
    {
        XdmSequence atomized = Atomizer.Atomize(Evaluate(ctx));
        if (atomized.IsEmpty)
            return "";
        if (atomized.IsSingleton)
            return Atomizer.GetStringValue(atomized.Get(0));
        StringBuilder sb = new StringBuilder();
        bool first = true;
        foreach (var item in atomized)
        {
            if (!first)
                sb.Append(separator);
            sb.Append(Atomizer.GetStringValue(item));
            first = false;
        }
        return sb.ToString();
    }

    /// <summary>
    /// Explain how the expression was compiled (see
    /// ExplainNode)): an
    /// <code>xpath</code> node with the source text and the explanation of the compiled expression as
    /// its child.
    /// </summary>
    public ExplainNode Explain(ExplainNode parent)
    {
        ExplainNode ret = parent.AddChild("xpath");
        ret.SetAttribute("source", this.source);
        XPathEvaluator.Explain(this.compiled, this.staticContext, ret);
        return ret;
    }

    public override string ToString()
    {
        return this.source;
    }
}
