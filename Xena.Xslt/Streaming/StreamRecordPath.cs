// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using Xena.XPath.Ast;
using Xena.XPath.Eval;
using Xena.XPath.Streaming;
using Xena.XPath.Xdm;
using Xena.Xslt.Compile;
using Xena.Xslt.Runtime;
using Xena.Xslt.Util;

namespace Xena.Xslt.Streaming;

/// <summary>
/// The expression selecting the records of a streamed document, from the
/// document node: child steps only, each an element name test or
/// <code>*</code>, the last one also <code>node()</code>. A step may have
/// predicates that are motionless and non-positional and whose value is
/// statically boolean or a node sequence, so that whether a node is selected
/// depends on nothing but the node itself and its ancestors: on an inner step
/// it is decided when the start tag is read, on the last one when the record is
/// complete. A port of go-xslt's <code>strbStep</code>, which allows a
/// predicate on the last step only. The grammar is this small because it is
/// the subset for which a record can never contain another record, so that
/// each record is read once, in full, and dropped.
/// </summary>
internal sealed class StreamRecordPath
{
    /// <summary>The built-in functions whose result is a boolean.</summary>
    private static readonly HashSet<string> BooleanFuncs = new() { "not", "exists", "empty", "boolean", "true", "false", "contains", "starts-with", "ends-with", "matches", "lang", "deep-equal", "has-children" };

    private readonly XPathExpr select;
    private readonly List<NodeTest> steps;
    // The compiled predicates per step
    private readonly List<List<AbstractCompiledExpr>> predicates;

    private StreamRecordPath(XPathExpr select, List<NodeTest> steps, List<List<AbstractCompiledExpr>> predicates)
    {
        this.select = select;
        this.steps = steps;
        this.predicates = predicates;
    }

    /// <summary>Get the number of steps of this path.</summary>
    public int Length => this.steps.Count;

    /// <summary>Check whether the node test of a step selects a node.</summary>
    public bool Matches(int index, IXdmNode node)
    {
        NodeTest test = this.steps.Get(index);
        if (test.Kind == NodeTestKind.AnyNode)
            return !node.IsAttribute && !node.IsDocument;
        if (!node.IsElement)
            return false;
        return test.AnyName || test.Name!.Equals(node.Name);
    }

    /// <summary>Check whether a step has predicates.</summary>
    public bool HasPredicates(int index)
    {
        return !this.predicates.Get(index).IsEmpty;
    }

    /// <summary>
    /// Apply the predicates of a step. An inner step is applied when the start
    /// tag of the node is read, the last step when the record is complete; both
    /// give the answer of the complete document, since the predicates are
    /// motionless.
    /// </summary>
    public bool AcceptsPredicates(int index, IXdmNode node, XsltContext ctx)
    {
        List<AbstractCompiledExpr> predicates = this.predicates.Get(index);
        if (predicates.IsEmpty)
            return true;
        XsltContext focus = ctx.WithFocus(node, 1, 1);
        foreach (var predicate in predicates)
            if (!XPathEvaluator.EvaluateEffectiveBooleanValue(predicate, this.select.CreateDynamicContext(focus)))
                return false;
        return true;
    }

    private static bool CanMatchSame(NodeTest a, NodeTest b)
    {
        if (a.Kind == NodeTestKind.AnyNode || b.Kind == NodeTestKind.AnyNode || a.AnyName || b.AnyName)
            return true;
        return a.Name!.Equals(b.Name);
    }

    /// <summary>Check whether the records of this path and of another one can be nested.</summary>
    public bool IsNestedWith(StreamRecordPath other)
    {
        if (Length == other.Length)
            return false;
        int @short = Math.Min(Length, other.Length);
        for (int i = 0; i < @short; ++i)
            if (!CanMatchSame(this.steps.Get(i), other.steps.Get(i)))
                return false;
        return true;
    }

    private static bool IsBooleanOrNodes(IExpr expr)
    {
        return (expr) switch
        {
            IExpr.ComparisonExpr e => true,
                IExpr.QuantifiedExpr e => true,
                IExpr.InstanceOfExpr e => true,
                IExpr.CastExpr e => e.Castable,
                IExpr.BinaryExpr e => e.Op == BinaryOp.And || e.Op == BinaryOp.Or,
                IExpr.FunctionCallExpr e => XdmConstants.NsFn.Equals(e.Name.NamespaceUri) &&
                BooleanFuncs.Contains(e.Name.LocalName),
                IExpr.PathExpr e => !e.Steps.IsEmpty &&
                e.Steps.Get(e.Steps.Count - 1).Axis != null &&
                e.Steps.Get(e.Steps.Count - 1).Test != null &&
                e.Steps.Get(e.Steps.Count - 1).Postfix == null,
                _ => false,
        };
    }

    /// <summary>
    /// A predicate of a record path is accepted if its value is a boolean or a
    /// node sequence whatever the input (<c>IsBooleanOrNodes</c>), it
    /// is non-positional, and its sweep with the node as a striding context item
    /// is motionless (XSLT 3.0 section 19): its effective boolean value then
    /// depends on the node, its attributes and its ancestors only.
    /// </summary>
    private static bool IsAcceptedPredicate(IExpr predicate)
    {
        if (!IsBooleanOrNodes(predicate) || !XPathStreamability.IsNonPositionalPredicate(predicate))
            return false;
        return XPathStreamability.GetStreamability(predicate, new StreamContext(Posture.Striding)).Sweep ==
            Sweep.Motionless;
    }

    /// <summary>Create the record path of a select expression.</summary>
    public static StreamRecordPath? Of(XPathExpr? select)
    {
        if (select == null)
            return null;
        if (!(select.Expression is IExpr.PathExpr path) || path.Start != null)
            return null;
        List<IExpr.StepExpr> steps = path.Steps;
        if (steps.IsEmpty)
            return null;
        List<NodeTest> tests = new();
        List<List<AbstractCompiledExpr>> predicates = new();
        for (int i = 0; i < steps.Count; ++i)
        {
            IExpr.StepExpr step = steps.Get(i);
            if (step.Axis != Axis.Child || step.Postfix != null || step.Fused != null || step.Test == null)
                return null;
            foreach (var predicate in step.Predicates)
                if (!IsAcceptedPredicate(predicate))
                    return null;
            NodeTest test = step.Test;
            bool last = i == steps.Count - 1;
            if (test.Kind == NodeTestKind.AnyNode)
            {
                if (!last)
                    return null;
            }
            else
                if (test.Kind != NodeTestKind.Name ||
                test.AnyNamespace ||
                test.AnyLocalName ||
                (!test.AnyName && test.Name == null))
                    return null;
            tests.Add(test);
            List<AbstractCompiledExpr> compiled = new(step.Predicates.Count);
            foreach (var predicate in step.Predicates)
                compiled.Add(XPathEvaluator.Compile(predicate, select.StaticContext));
            predicates.Add(compiled);
        }
        return new StreamRecordPath(select, tests, predicates);
    }
}
