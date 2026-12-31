// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using System.Runtime.CompilerServices;
using Xena.XPath;
using Xena.XPath.Ast;
using Xena.XPath.Context;
using Xena.XPath.Eval;
using Xena.XPath.Fn;
using Xena.XPath.Value;
using Xena.XPath.Xdm;
using Xena.Xslt;
using Xena.Xslt.Compile;
using Xena.Xslt.Instr;
using Xena.Xslt.Model;
using Xena.Xslt.Pkg;
using Xena.Xslt.Runtime;
using Xena.Xslt.Schema;
using Xena.Xslt.Streaming;
using Xena.Xslt.Tree;

namespace Xena.Xslt.Ext.Accumulator;

/// <summary>
/// Accumulators (XSLT 3.0 chapter 18): the xsl:accumulator declaration and the functions
/// accumulator-before() and accumulator-after(). The values of an accumulator are computed for a
/// whole tree at its first use, in one iterative document-order walk, and kept per run.
/// </summary>
internal sealed class AccumulatorExtension : IXsltExtension
{
    /// <summary>The name of the variable holding the current value in a rule.</summary>
    private static readonly XdmQName VarValue = new XdmQName("value");

    /// <summary>Extension data: the list of all compiled accumulator declarations.</summary>
    private static readonly object KeyDecls = new object();
    /// <summary>Extension data: the effective accumulators by name.</summary>
    private static readonly object KeyByName = new object();
    /// <summary>Extension data: use-accumulators references to check.</summary>
    private static readonly object KeyRefs = new object();
    /// <summary>Extension data: the accumulators applicable per mode.</summary>
    private static readonly object KeyModes = new object();
    /// <summary>Run data: the computed values.</summary>
    private static readonly object KeyRun = new object();

    /// <summary>
    /// One compiled xsl:accumulator-rule: the match pattern, whether it fires at
    /// the end event (phase="end") instead of the start event, and either the
    /// select expression or the contained sequence constructor (exactly one of
    /// the two is non-<code>null</code>), and the slot of $value.
    /// </summary>
    private sealed record Rule(CompiledPattern Match, bool End, XPathExpr? Select, SequenceConstructor? Body, VariableSlot ValueSlot)
    {}

    /// <summary>
    /// One compiled xsl:accumulator declaration (XSLT 3.0 section 18.2.1): its
    /// element (for the import precedence and error locations), the qualified
    /// name, the initial-value expression, the optional declared type
    /// (<code>null</code> means item()*), the streamable attribute and the rules
    /// in document order.
    /// </summary>
    private sealed record Accumulator(XslElement Element, XdmQName Name, XPathExpr Initial, SeqType? As, bool Streamable, List<Rule> Rules)
    {}

    /// <summary>
    /// A use-accumulators attribute seen during compilation: the element that
    /// carries it and the names it lists (a <code>null</code> entry for #all),
    /// checked against the declared accumulators in
    /// ._finish(CompileContext).
    /// </summary>
    private sealed record UseRef(XslElement Element, List<XdmQName> Names)
    {}

    /// <summary>The values of one accumulator over one tree: before and after per node.</summary>
    private sealed class TreeValues
    {
        internal readonly Dictionary<IXdmNode, XdmSequence> before = new(ReferenceEqualityComparer.Instance);
        internal readonly Dictionary<IXdmNode, XdmSequence> after = new(ReferenceEqualityComparer.Instance);
        internal bool done;
        // Computed while the tree is read as a stream, for the live nodes only
        internal bool streamed;
        // The error that stopped the computation while streaming, raised by every
        // lookup of a node that has no value
        internal XPathException? error;
        // While streaming: the live computation and the index of the accumulator
        // in it, to compute the value of the node being read on demand
        internal StreamedValues? live;
        internal int liveIndex;
    }

    /// <summary>
    /// The accumulator values of a node of a streamed document, taken when a copy
    /// of it was made (XSLT 3.0 section 18.2.10): the original is dropped while
    /// the copy may live on. A value not yet known then (the post-descent value
    /// of an open ancestor of a snapshot) is asked from the original, which is
    /// kept for that.
    /// </summary>
    private sealed record FrozenValues(IXdmNode Root, Dictionary<Accumulator, XdmSequence[]> Values, IXdmNode? Live)
    {
        internal XdmSequence? Get(Accumulator acc, bool after)
        {
            XdmSequence[]? pair = Values.Get(acc);
            return pair == null ? null : pair[after ? 1 : 0];
        }
    }

    /// <summary>Restrictions of the accumulators applicable to a tree.</summary>
    private sealed record TreeRestriction(HashSet<XdmQName>? Names, bool Streamed)
    {}

    /// <summary>Per-run state.</summary>
    private sealed class RunData
    {
        internal Dictionary<Accumulator, Dictionary<IXdmNode, TreeValues>> values = new();
        internal Dictionary<IXdmNode, TreeRestriction> restrictions = new();
        // Nodes of copies that keep the accumulator values of their original: the
        // original node, or the values of a streamed one. Weak, so that a copy no
        // longer referenced is forgotten (IXdmNode has identity equality)
        internal readonly ConditionalWeakTable<IXdmNode, object> origins = new();
    }

    /// <summary>Create the extension. Instantiated by reflection when the XsltExtensionRegistry is built.</summary>
    public AccumulatorExtension()
    {}

    private static bool HasContent(XslElement el)
    {
        foreach (var node in el.Children)
            if (node is XslElement || !((XslText)node).IsWhitespaceOnly)
                return true;
        return false;
    }

    /// <summary>
    /// Compile one xsl:accumulator-rule (XSLT 3.0 section 18.2.1): the match
    /// pattern, the phase (trimmed; absent means start) and the select
    /// expression or, without select, the contained sequence constructor. Both
    /// are compiled with the extra variable <code>$value</code> in scope.
    /// </summary>
    private static Rule CompileRule(CompileContext ctx, XslElement el)
    {
        CompiledPattern match = ctx.Compiler.CompileCheckedPattern(ctx, el, el.GetAttr("match")!);
        bool end = false;
        string? phase = el.GetAttr("phase");
        if (phase != null)
        {
            string s = phase.JavaTrim();
            if ("end".Equals(s))
                end = true;
            else
                if (!"start".Equals(s))
                    throw XsltException.At(el, "XTSE0020", "phase='" + phase + "' must be start or end");
        }
        CompileContext ruleCtx = ctx.WithVariable(VarValue);
        XPathExpr? select = ruleCtx.CompileOptionalExpression(el, "select");
        if (select != null && HasContent(el))
            throw XsltException.At(el, "XTSE0010", "xsl:accumulator-rule has both a select attribute and content");
        SequenceConstructor? body = select == null ? ruleCtx.CompileContent(el) : null;
        return new Rule(match, end, select, body, ruleCtx.GetVariableSlotOrThrow(VarValue));
    }



    private static List<T> GetList<T>(CompiledStylesheet sheet, object key)
    {
        List<T>? ret = (List<T>)sheet.GetExtensionData(key)!;
        if (ret == null)
        {
            ret = new();
            sheet.PutExtensionData(key, ret);
        }
        return ret;
    }

    /// <summary>
    /// The declaration compiler of xsl:accumulator (XSLT 3.0 section 18.2.1):
    /// compiles the name (qualified for its package), initial-value, as,
    /// streamable and the rules, and appends the result to the list of all
    /// declarations of the stylesheet. Which declaration of a name wins is
    /// decided later by ._finish(CompileContext).
    /// </summary>
    private static void CompileAccumulator(CompileContext ctx, XslElement el)
    {
        XdmQName name = PackageModel.Qualify(el, ctx.ResolveQName(el, el.GetAttr("name")!, false));
        XPathExpr initial = ctx.CompileRequiredExpression(el, "initial-value");
        string? asText = el.GetAttr("as");
        SeqType? @as = asText == null ? null : ctx.CompileSequenceType(el, asText);
        bool streamableFlag = false;
        string? streamableText = el.GetAttr("streamable");
        if (streamableText != null)
        {
            if (!XsltNames.IsXsltBooleanLexical(streamableText))
                throw XsltException.At(el, "XTSE0020", "streamable='" + streamableText + "' is not an XSLT boolean");
            streamableFlag = XsltNames.IsXsltTrue(streamableText);
        }
        List<Rule> rules = new();
        foreach (var child in el.GetXslChildren("accumulator-rule"))
            rules.Add(CompileRule(ctx, child));
        if (rules.IsEmpty)
            throw XsltException.At(el, "XTSE0010", "xsl:accumulator requires at least one xsl:accumulator-rule");
        AccumulatorExtension.GetList<Accumulator>(ctx.Stylesheet, KeyDecls)
                                                .Add(new Accumulator(el, name, initial, @as, streamableFlag, rules));
    }


    private static HashSet<XdmQName>? ResolveSet(List<XdmQName> names)
    {
        return names.Contains(null!) ? null : new(names);
    }

    /// <summary>
    /// Compile finisher, run after all declarations are compiled:
    /// <ol>
    /// <li>picks the effective declaration per name, the one with the highest
    /// import precedence (XSLT 3.0 section 18.2.8), and raises XTSE3350 if
    /// another declaration of that name has the same precedence;</li>
    /// <li>registers the use-accumulators attribute of every declared xsl:mode
    /// and raises XTSE3300 for any name in any registered use-accumulators
    /// (modes, xsl:source-document, xsl:merge-source) that names no
    /// accumulator;</li>
    /// <li>stores per mode with a use-accumulators attribute the applicable
    /// names (all effective names for #all). A mode without the attribute gets
    /// no entry, which means no accumulator applies to the initial match
    /// selection in that mode (section 18.2.2).</li>
    /// </ol>
    /// The streamable="yes" requirement of section 18.2.2 for the named
    /// accumulators is not checked: the W3C test suite uses non-streamable
    /// accumulators in use-accumulators of unstreamed modes and documents and
    /// expects them to apply.
    /// </summary>
    private static void Finish(CompileContext ctx)
    {
        CompiledStylesheet sheet = ctx.Stylesheet;
        List<Accumulator> decls = GetList<Accumulator>(sheet, KeyDecls);
        Dictionary<XdmQName, Accumulator> byName = new();
        foreach (var acc in decls)
        {
            Accumulator? prev = byName.Get(acc.Name);
            if (prev == null || prev.Element.Precedence < acc.Element.Precedence)
                byName.Put(acc.Name, acc);
        }
        // XTSE3350: two declarations with the same name and the highest precedence
        foreach (var acc in decls)
        {
            Accumulator? best = byName.Get(acc.Name);
            if (best != acc && best!.Element.Precedence == acc.Element.Precedence)
                throw XsltException.At(best.Element, "XTSE3350", "Duplicate xsl:accumulator " +
                    acc.Name.EQName +
                    " with the same import precedence");
        }
        sheet.PutExtensionData(KeyByName, byName);
        // Modes
        Dictionary<Mode, List<XdmQName>> modeNames = new();
        foreach (var mode in sheet.Modes().Values)
        {
            XslElement? decl = mode.Declaration;
            if (decl != null && decl.HasAttr("use-accumulators"))
                modeNames.Put(mode, RegisterUseAccumulators(ctx, decl));
        }
        foreach (var @ref in AccumulatorExtension.GetList<UseRef>(sheet, KeyRefs))
            foreach (var name in @ref.Names)
                if (name != null && !byName.ContainsKey(name))
                    throw XsltException.At(@ref.Element, "XTSE3300", "use-accumulators names the unknown accumulator " + name.EQName);
        Dictionary<Mode, HashSet<XdmQName>> modes = new();
        foreach (var entry in modeNames.EntrySet())
        {
            HashSet<XdmQName>? set = ResolveSet(entry.Value);
            modes.Put(entry.Key, set == null ? new(byName.KeySet()) : set);
        }
        sheet.PutExtensionData(KeyModes, modes);
    }

    /// <summary>
    /// Parse a use-accumulators attribute: whitespace-separated EQNames, each
    /// resolved and qualified for the package of the element, or the token
    /// #all. An absent attribute gives an empty list (no accumulator applies).
    /// </summary>
    public static List<XdmQName> ParseUseAccumulators(CompileContext ctx, XslElement el)
    {
        List<XdmQName> ret = new();
        string? s = el.GetAttr("use-accumulators");
        if (s != null)
        {
            string[] tokens = XsltNames.Tokenize(s);
            foreach (var token in tokens)
                if ("#all".Equals(token))
                {
                    if (tokens.Length > 1)
                        throw XsltException.At(el, "XTSE3300", "#all must be used alone in use-accumulators");
                    ret.Add(null!);
                }
                else
                {
                    if (!XsltNames.IsEQName(token))
                        throw XsltException.At(el, "XTSE3300", "'" + token + "' in use-accumulators is not an EQName");
                    XdmQName name = PackageModel.Qualify(el, ctx.ResolveQName(el, token, false));
                    if (ret.Contains(name))
                        throw XsltException.At(el, "XTSE3300", "use-accumulators names the accumulator " + name.EQName + " more than once");
                    ret.Add(name);
                }
        }
        return ret;
    }

    /// <summary>
    /// Parse a use-accumulators attribute and register its names for the static check that they exist
    /// (XTSE3300).
    /// </summary>
    public static List<XdmQName> RegisterUseAccumulators(CompileContext ctx, XslElement el)
    {
        List<XdmQName> ret = ParseUseAccumulators(ctx, el);
        AccumulatorExtension.GetList<UseRef>(ctx.Stylesheet, KeyRefs).Add(new UseRef(el, ret));
        return ret;
    }

    private static RunData GetRunData(Engine engine)
    {
        return engine.GetRunData(KeyRun, () => new RunData());
    }

    /// <summary>
    /// Restrict the accumulators applicable to a tree (use-accumulators of xsl:source-document).
    /// Until Object), accumulator-before()
    /// and accumulator-after() raise XTDE3362 for a node of this tree when the
    /// accumulator is not among the names, or when the tree is streamed and the
    /// accumulator is not declared streamable (XSLT 3.0 section 18.2.2).
    /// </summary>
    public static object? RestrictTree(Engine engine, IXdmNode root, List<XdmQName> names, bool streamed)
    {
        RunData data = GetRunData(engine);
        return data.restrictions.Put(root, new TreeRestriction(ResolveSet(names), streamed));
    }

    /// <summary>
    /// Undo boolean):
    /// reinstate the previous restriction of the tree, or remove the restriction
    /// if there was none.
    /// </summary>
    public static void RestoreTree(Engine engine, IXdmNode root, object? previous)
    {
        RunData data = GetRunData(engine);
        if (previous == null)
            data.restrictions.Remove(root);
        else
            data.restrictions.Put(root, (TreeRestriction)previous);
    }

    /// <summary>
    /// Convert a value of the initial-value expression or of a rule to the type
    /// of the as attribute with the function conversion rules (XSLT 3.0 section
    /// 18.2.1); without as the value is returned unchanged.
    /// </summary>
    private static XdmSequence Coerce(Accumulator acc, XdmSequence value, XsltContext ctx)
    {
        if (acc.As == null)
            return value;
        try
        {
            return SequenceTypeMatcher.Convert(value, acc.As, ctx.DynamicContext, "XPTY0004");
        }
        catch (XPathException ex) when (XsltException.NeedsLocation(ex, acc.Element))
        {
            throw XsltException.Locate(ex, acc.Element);
        }
    }

    /// <summary>
    /// The delta function of the formal model (XSLT 3.0 section 18.2.4) for one
    /// traversal event: among the rules of the given phase whose pattern matches
    /// the node, the last one in document order is evaluated with a singleton
    /// focus on the node and <code>$value</code> bound to the previous value,
    /// and its result converted to the declared type. Without a matching rule
    /// the previous value is returned unchanged.
    /// </summary>
    private static XdmSequence ApplyRule(Accumulator acc, IXdmNode node, XdmSequence value, bool end, XsltContext @base)
    {
        XsltContext focus = @base.WithFocus(node, 1, 1);
        Rule? chosen = null;
        foreach (var rule in acc.Rules)
            if (rule.End == end && rule.Match.Matches(node, focus))
                chosen = rule;
        if (chosen == null)
            return value;
        XsltContext ruleCtx = focus.WithSlotValue(chosen.ValueSlot, value);
        XdmSequence result;
        if (chosen.Select != null)
            result = chosen.Select.Evaluate(ruleCtx);
        else
        {
            SequenceOutput @out = new SequenceOutput();
            chosen.Body!.Execute(ruleCtx, @out);
            result = @out.Sequence;
        }
        return Coerce(acc, result, ruleCtx);
    }

    /// <summary>
    /// Compute the values of an accumulator for a whole tree: an iterative document-order walk;
    /// attributes and namespaces are not visited.
    /// </summary>
    private static void ComputeTree(Accumulator acc, IXdmNode root, TreeValues values, XsltContext caller)
    {
        Engine engine = caller.Engine;
        // Rules run in temporary output state: no xsl:result-document (XTDE1480)
        XsltContext @base = Engine.WithTemporaryOutputState(engine.CreateRootContext()
                                                                                                                                            .WithState(XsltState.Empty));
        XdmSequence value;
        try
        {
            value = Coerce(acc, acc.Initial.Evaluate(@base.WithFocus(root, 1, 1)), @base);
        }
        catch (XPathException ex) when (XsltException.NeedsLocation(ex, acc.Element))
        {
            throw XsltException.Locate(ex, acc.Element);
        }
        // Stack entries: the node and whether its children were already pushed
        Stack<object[]> stack = new();
        stack.Push(new object[] { root, false });
        while (!stack.IsEmpty)
        {
            object[] top = stack.Peek();
            IXdmNode node = (IXdmNode)top[0];
            if (!((bool?) top[1]).Value)
            {
                engine.Step();
                value = ApplyRule(acc, node, value, false, @base);
                values.before.Put(node, value);
                top[1] = true;
                for (int i = node.ChildCount - 1; i >= 0; --i)
                    stack.Push(new object[] { node.GetChildAtIndex(i), false });
            }
            else
            {
                stack.Pop();
                value = ApplyRule(acc, node, value, true, @base);
                values.after.Put(node, value);
            }
        }
    }

    /// <summary>
    /// The values of the applicable accumulators of a streamed document, computed
    /// as it is read (a port of go-xslt's <code>strbAccSet</code>,
    /// <code>stream_acc.go</code>): the rule application of ComputeTree, at
    /// the moment each node is live.
    /// </summary>
    private sealed class StreamedValues : IStreamAccumulators
    {
        private readonly Engine engine;
        private readonly List<Accumulator> accumulators;
        private readonly List<TreeValues> values = new();
        private readonly XdmSequence[] current;
        private readonly XsltContext @base;
        // The node whose rules are being applied, the phase, and per accumulator
        // whether its rule for it is pending (0), running (1) or applied (2)
        private IXdmNode? node;
        private bool end;
        private readonly int[] state;

        /// <summary>
        /// Set up the live computation: per accumulator a TreeValues
        /// marked done and streamed, registered in the run data for the document
        /// node so that lookups find it, and the current value set to the
        /// initial value. An error of the initial-value expression is kept and
        /// raised by the lookups (XSLT 3.0 section 18.2.5). Finally the start
        /// event of the document node is applied.
        /// </summary>
        internal StreamedValues(XsltContext caller, IXdmNode root, List<Accumulator> accumulators)
        {
            this.engine = caller.Engine;
            this.accumulators = accumulators;
            this.current = new XdmSequence[accumulators.Count];
            this.state = new int[accumulators.Count];
            // Rules run in temporary output state: no xsl:result-document (XTDE1480)
            this.@base = Engine.WithTemporaryOutputState(this.engine.CreateRootContext().WithState(XsltState.Empty));
            var data = GetRunData(this.engine);
            for (var i = 0; i < accumulators.Count; ++i)
            {
                var acc = accumulators[i];
                var treeValues = new TreeValues { done = true, streamed = true, live = this, liveIndex = i };
                try
                {
                    this.current[i] = Coerce(acc, acc.Initial.Evaluate(this.@base.WithFocus(root, 1, 1)), this.@base);
                }
                catch (XPathException ex)
                {
                    // Raised when a value is asked for, as in the buffered computation
                    treeValues.error = XsltException.NeedsLocation(ex, acc.Element) ? XsltException.Locate(ex, acc.Element) : ex;
                    this.current[i] = XdmSequence.Empty;
                }
                data.values.ComputeIfAbsent(acc, k => new(ReferenceEqualityComparer.Instance)).Put(root, treeValues);
                this.values.Add(treeValues);
            }
            // The document node is entered before anything is read
            Enter(root);
        }

        /// <summary>
        /// Apply the rules of one accumulator to the current node and phase, once:
        /// an accumulator already applied is skipped, and one reached again while
        /// its own rule runs (through accumulator-before/after on the same node)
        /// is a cycle (XTDE3400). An accumulator that has failed before stays failed; a new
        /// failure is stored and from then on raised by every lookup (XSLT 3.0
        /// section 18.2.5) instead of being thrown here. On success the value is
        /// recorded as the pre- or post-descent value of the node.
        /// </summary>
        private void ApplyOne(int index)
        {
            if (this.state[index] == 2)
                return;
            if (this.state[index] == 1)
                throw new XPathException("XTDE3400", "The accumulator " + this.accumulators[index].Name.EQName + " depends on its own value");
            var treeValues = this.values[index];
            this.state[index] = 1;
            try
            {
                if (treeValues.error != null)
                    return;
                this.engine.Step();
                try
                {
                    this.current[index] = ApplyRule(this.accumulators[index], this.node!, this.current[index], this.end, this.@base);
                }
                catch (XPathException ex)
                {
                    // From here on every lookup raises it
                    treeValues.error = ex;
                    return;
                }
                (this.end ? treeValues.after : treeValues.before).Put(this.node!, this.current[index]);
            }
            finally
            {
                this.state[index] = 2;
            }
        }

        /// <summary>
        /// Apply one traversal event to all accumulators, in declaration order,
        /// with the node and phase as the current ones while the rules run.
        /// </summary>
        private void ApplyAll(IXdmNode eventNode, bool endEvent)
        {
            this.node = eventNode;
            this.end = endEvent;
            Array.Fill(this.state, 0);
            try
            {
                // In declaration order; a rule reading the value of another
                // accumulator at the same node computes that one first
                for (var i = 0; i < this.accumulators.Count; ++i)
                    ApplyOne(i);
            }
            finally
            {
                this.node = null;
            }
        }

        /// <summary>
        /// The value of an accumulator at the node whose rules are being
        /// applied, computed now if it was not yet, or <c>null</c> if
        /// the node and phase are not the current ones.
        /// </summary>
        internal XdmSequence? ComputeNow(int index, IXdmNode at, bool after)
        {
            if (at != this.node || after != this.end)
                return null;
            ApplyOne(index);
            var treeValues = this.values[index];
            return (after ? treeValues.after : treeValues.before).Get(at);
        }

        public void Enter(IXdmNode eventNode)
        {
            ApplyAll(eventNode, false);
        }

        public void Exit(IXdmNode eventNode)
        {
            ApplyAll(eventNode, true);
        }

        /// <summary>
        /// Remove the pre- and post-descent values of the node and of every node
        /// of its subtree, for all accumulators (iterative walk).
        /// </summary>
        public void Forget(IXdmNode subtree)
        {
            var stack = new Stack<IXdmNode>();
            stack.Push(subtree);
            while (stack.Count > 0)
            {
                var cur = stack.Pop();
                foreach (var treeValues in this.values)
                {
                    treeValues.before.Remove(cur);
                    treeValues.after.Remove(cur);
                }
                for (var i = 0; i < cur.ChildCount; ++i)
                    stack.Push(cur.GetChildAtIndex(i));
            }
        }
    }

    private static List<Accumulator> GetApplicable(CompiledStylesheet sheet, HashSet<XdmQName>? names)
    {
        List<Accumulator> ret = new();
        Dictionary<XdmQName, Accumulator>? byName = (Dictionary<XdmQName, Accumulator>)sheet.GetExtensionData(KeyByName)!;
        if (byName != null)
            foreach (var acc in AccumulatorExtension.GetList<Accumulator>(sheet, KeyDecls))
                if (byName.Get(acc.Name) == acc && (names == null || names.Contains(acc.Name)))
                    ret.Add(acc);
        return ret;
    }



    private static HashSet<XdmQName> GetModeAccumulators(CompiledStylesheet sheet, Mode mode)
    {
        Dictionary<Mode, HashSet<XdmQName>>? modes = (Dictionary<Mode, HashSet<XdmQName>>)sheet.GetExtensionData(KeyModes)!;
        HashSet<XdmQName>? ret = modes == null ? null : modes.Get(mode);
        return ret == null ? new() : ret;
    }

    /// <summary>
    /// Decide whether a document with the given applicable accumulators can be
    /// read as a stream: never without streamability verdicts (streaming not
    /// claimed); always if no accumulator applies; never for a multi-package
    /// stylesheet that has applicable accumulators (their names are qualified
    /// per package scope); otherwise only if every applicable accumulator is
    /// declared streamable and proven streamable by the analysis.
    /// </summary>
    private static bool IsStreamableImpl(CompiledStylesheet sheet, HashSet<XdmQName>? names)
    {
        var verdicts = sheet.StreamVerdicts;
        if (verdicts == null)
            return false;
        var accs = GetApplicable(sheet, names);
        if (accs.IsEmpty)
            return true;
        // The names of a package are qualified per scope
        if (sheet.IsMultiPackage)
            return false;
        foreach (var acc in accs)
            if (!acc.Streamable || !verdicts.IsAccumulatorStreamable(acc.Name))
                return false;
        return true;
    }

    /// <summary>
    /// Check whether the accumulators applied by an xsl:source-document (its use-accumulators, a
    /// <c>null</c> entry for #all) can be computed over a streamed document.
    /// </summary>
    public static bool IsStreamable(CompiledStylesheet sheet, List<XdmQName> useAccumulators)
    {
        return IsStreamableImpl(sheet, ResolveSet(useAccumulators));
    }

    /// <summary>
    /// Check whether the accumulators applicable to the initial match selection in a mode can be
    /// computed over a streamed document.
    /// </summary>
    public static bool IsStreamable(CompiledStylesheet sheet, Mode mode)
    {
        return IsStreamableImpl(sheet, GetModeAccumulators(sheet, mode));
    }

    /// <summary>
    /// Start computing the applicable accumulators of a document read as a
    /// stream. Call only after <c>IsStreamable(CompiledStylesheet, List)</c> said yes.
    /// Returns <c>null</c> if no accumulator applies.
    /// </summary>
    public static IStreamAccumulators? StartStreamed(XsltContext caller, IXdmNode root, List<XdmQName> useAccumulators)
    {
        var accs = GetApplicable(caller.Engine.Stylesheet, ResolveSet(useAccumulators));
        return accs.IsEmpty ? null : new StreamedValues(caller, root, accs);
    }

    /// <summary>
    /// Start computing the accumulators of the initial mode over the initial
    /// match selection read as a stream. Call only after
    /// <c>IsStreamable(CompiledStylesheet, Mode)</c> said yes.
    /// Returns <c>null</c> if no accumulator applies.
    /// </summary>
    public static IStreamAccumulators? StartStreamed(XsltContext caller, IXdmNode root, Mode mode)
    {
        var sheet = caller.Engine.Stylesheet;
        var accs = GetApplicable(sheet, GetModeAccumulators(sheet, mode));
        return accs.IsEmpty ? null : new StreamedValues(caller, root, accs);
    }

    private static bool HasAccumulators(CompiledStylesheet sheet)
    {
        object? decls = sheet.GetExtensionData(KeyDecls);
        return decls is System.Collections.ICollection { Count: > 0 };
    }


    /// <summary>
    /// What a copy of the node keeps: the node itself, or for a node of a
    /// streamed document its accumulator values, since the node is
    /// dropped while the copy may live on.
    /// </summary>
    private static object GetOriginEntry(RunData data, IXdmNode original)
    {
        var root = original.Root;
        if (root is not XdmDocumentNode doc || !doc.IsStreamed)
            return original;
        var frozen = new Dictionary<Accumulator, XdmSequence[]>(ReferenceEqualityComparer.Instance);
        var incomplete = false;
        foreach (var entry in data.values)
        {
            var tree = entry.Value.Get(root);
            if (tree == null)
                continue;
            var before = tree.before.Get(original);
            var after = tree.after.Get(original);
            if (before == null || after == null)
                incomplete = true;
            frozen[entry.Key] = [before!, after!];
        }
        return new FrozenValues(root, frozen, incomplete ? original : null);
    }

    /// <summary>
    /// Remember that a copy keeps the accumulator values of its original (XSLT 3.0 section 18.2.10):
    /// the subtree pairwise, and the ancestors of a snapshot.
    /// </summary>
    private static void RecordCopy(Engine engine, IXdmNode copy, IXdmNode original)
    {
        RunData data = GetRunData(engine);
        var origins = data.origins;
        Stack<IXdmNode[]> stack = new();
        stack.Push(new IXdmNode[] { copy, original });
        while (!stack.IsEmpty)
        {
            IXdmNode[] pair = stack.Pop();
            IXdmNode c = pair[0];
            IXdmNode o = pair[1];
            if (c == o || c.Kind != o.Kind)
                continue;
            origins.AddOrUpdate(c, GetOriginEntry(data, o));
            if (c.ChildCount == o.ChildCount)
                for (int i = 0; i < c.ChildCount; ++i)
                    stack.Push(new IXdmNode[] { c.GetChildAtIndex(i), o.GetChildAtIndex(i) });
        }
        // Ancestors (fn:snapshot copies them too)
        IXdmNode? ca = copy.Parent;
        IXdmNode? oa = original.Parent;
        while (ca != null && oa != null && ca.Kind == oa.Kind)
        {
            origins.AddOrUpdate(ca, GetOriginEntry(data, oa));
            ca = ca.Parent!;
            oa = oa.Parent!;
        }
    }


    private static object OriginOf(RunData data, IXdmNode node)
    {
        object ret = node;
        // Bounded: a copy of a copy of a copy ...
        for (int i = 0; i < 64 && ret is IXdmNode cur; ++i)
        {
            if (!data.origins.TryGetValue(cur, out var origin))
                break;
            ret = origin;
        }
        return ret;
    }

    /// <summary>Record the copies made by fn:copy-of or fn:snapshot.</summary>
    private static void RecordCopies(DynamicContext dyn, XdmSequence input, XdmSequence result)
    {
        XsltContext? ctx = XsltContext.Of(dyn);
        if (ctx == null || !HasAccumulators(ctx.Engine.Stylesheet) || input.Count != result.Count)
            return;
        for (int i = 0; i < input.Count; ++i)
            if (input.Get(i) is IXdmNode original && result.Get(i) is IXdmNode copy)
                RecordCopy(ctx.Engine, copy, original);
    }

    /// <summary>
    /// Replace a built-in fn:copy-of or fn:snapshot of the given arity in the
    /// library by a wrapper that calls the original and then records the
    /// resulting copies (the context item as input for arity 0), so that the
    /// copies keep the accumulator values of their originals (XSLT 3.0 section
    /// 18.2.10). Does nothing if the function is not in the library.
    /// </summary>
    private static void WrapCopyFunction(FunctionLibrary lib, string localName, int arity)
    {
        FunctionLibrary.FunctionDef? def = lib.GetFunction(new XdmQName(XdmConstants.NsFn, localName), arity);
        if (def == null)
            return;
        XPathFunction impl = def.Impl;
        lib.RegisterParsed(def.Name, def.ParamTypes, def.ReturnType, (dyn, args) => {
            XdmSequence ret = impl(dyn, args);
            XdmSequence input = arity == 0 ? dyn.ContextItem == null ? XdmSequence.Empty
                : XdmSequence.Of(dyn.ContextItem)
                                                                                          : args.Get(0);
            RecordCopies(dyn, input, ret);
            return ret;
        }, def.IsFocusDependent);
    }

    /// <summary>
    /// The replacement compiler of xsl:copy-of. Without
    /// copy-accumulators="yes" the core compiler is used unchanged. With it the
    /// instruction is compiled here: each selected node is deep-copied (with
    /// copy-namespaces and the validation of the core xsl:copy-of, including
    /// the XTTE0950 check of validation="preserve"), a copied element
    /// without base URI gets the static base URI of the instruction, and the
    /// copy is recorded to keep the accumulator values of its original (XSLT
    /// 3.0 section 18.2.10). Atomic and function items are appended unchanged.
    /// </summary>
    private static IInstruction CompileCopyOf(InstructionCompiler core, CompileContext ctx, XslElement el)
    {
        string? copyAccumulators = el.GetAttr("copy-accumulators");
        if (copyAccumulators == null || !XsltNames.IsXsltTrue(copyAccumulators))
            return core(ctx, el)!;
        XPathExpr select = ctx.CompileRequiredExpression(el, "select");
        bool copyNamespaces = !el.HasAttr("copy-namespaces") ||
            XsltNames.IsXsltTrue(el.GetAttr("copy-namespaces"));
        string? staticBase = el.StaticBaseUri;
        // Schema-aware: validation as in the core xsl:copy-of
        ValidationRequest? validation = ValidationRequest.Compile(ctx, el, ValidationRequest.Kind.CopyOf);
        bool keepAnnotations = validation != null && !validation.IsStrip;
        return new CompiledInstruction(el, (rtCtx, rtOut) => {
            foreach (var item in select.Evaluate(rtCtx))
                if (item is IXdmNode node)
                {
                    if (keepAnnotations && validation!.IsPreserve)
                        ValidationRequest.CheckPreserveCopy(node, copyNamespaces);
                    IXdmNode copy = NodeCopier.CopyDeep(node, copyNamespaces, keepAnnotations);
                    if (copy.IsElement && copy.BaseUri == null)
                        copy.BaseUri = staticBase;
                    if (keepAnnotations)
                        validation!.Apply(copy);
                    RecordCopy(rtCtx.Engine, copy, node);
                    rtOut.AppendNew(copy);
                }
                else
                    rtOut.Append(item);
        });
    }

    /// <summary>
    /// Resolve the name argument of accumulator-before()/accumulator-after()
    /// (XSLT 3.0 section 18.2.6): after trimming XML whitespace, a URI-qualified
    /// name <code>Q{uri}local</code>, an unprefixed name (no namespace), or a
    /// prefixed name resolved against the static namespaces of the call.
    /// </summary>
    private static XdmQName ResolveName(DynamicContext dyn, string name)
    {
        string s = XsltNames.TrimXmlWhitespace(name);
        if (s.StartsWith("Q{", StringComparison.Ordinal) && XsltNames.IsEQName(s))
        {
            int end = s.IndexOf('}');
            return new XdmQName(s[2..end], s[(end + 1)..]);
        }
        if (!XsltNames.IsLexicalQName(s))
            throw new XPathException("XTDE3340", "'" + name + "' is not a valid accumulator name");
        int colon = s.IndexOf(':');
        if (colon < 0)
            return new XdmQName(s);
        string prefix = s[0..colon];
        string? uri = dyn.StaticContext.GetNamespaceUri(prefix);
        if (uri == null)
            throw new XPathException("XTDE3340", "The prefix of the accumulator name '" + name + "' is not bound");
        return new XdmQName(uri, s[(colon + 1)..], prefix);
    }


    private static Mode? GetInitialMode(Engine engine)
    {
        CompiledStylesheet sheet = engine.Stylesheet;
        XdmQName? name = engine.Request.InitialMode;
        if (name == null || (!name.HasNamespace && "#default".Equals(name.LocalName)))
            return sheet.GetMode(sheet.DefaultModeName);
        if (!name.HasNamespace && "#unnamed".Equals(name.LocalName))
            return sheet.GetMode(Mode.Unnamed);
        return sheet.GetMode(name);
    }

    private static bool IsInitialMatchTree(Engine engine, IXdmNode root)
    {
        XsltTransformRequest request = engine.Request;
        if (request.InitialTemplate != null)
            return false;
        XdmSequence? selection = request.InitialMatchSelection;
        if (selection != null)
        {
            foreach (var item in selection)
                if (item is IXdmNode node && node.Root == root)
                    return true;
            return false;
        }
        if (engine.StreamedPrincipalSource is { } source && source.Root == root)
            return true;
        return engine.GlobalContextItem is IXdmNode global && global.Root == root;
    }

    /// <summary>
    /// The implementation of accumulator-before() and accumulator-after() (XSLT
    /// 3.0 sections 18.2.6 and 18.2.7): the pre- or post-descent value of the
    /// named accumulator at the context node.
    /// <ol>
    /// <li>The name is resolved (qualified for the package scope in a
    /// multi-package stylesheet) and must name an effective accumulator.</li>
    /// <li>A node made by copying (copy-of, snapshot, xsl:copy-of with
    /// copy-accumulators) stands for its original (section 18.2.10); for a
    /// copy of a streamed node the values frozen at copy time are used.</li>
    /// <li>Applicability (section 18.2.2): a tree restricted by
    /// boolean) allows
    /// only its names, and only streamable accumulators when streamed; an
    /// unrestricted tree of the initial match selection allows the
    /// use-accumulators of the initial mode (none without one); any other tree
    /// allows all.</li>
    /// <li>For an unstreamed tree all values of the accumulator are computed
    /// on first use with
    /// <c>ComputeAll</c>
    /// and kept for the run; a failed computation is discarded and the error
    /// propagated. For a streamed tree only the values computed while reading
    /// exist; the value of the node whose rules are running is computed on
    /// demand.</li>
    /// </ol>
    /// </summary>
    private static XdmSequence Lookup(DynamicContext dyn, string nameText, bool after)
    {
        XsltContext? ctx = XsltContext.Of(dyn);
        if (ctx == null)
            throw new XPathException("XTDE3340", "There is no accumulator named '" + nameText + "'");
        CompiledStylesheet sheet = ctx.Engine.Stylesheet;
        XdmQName name = ResolveName(dyn, nameText);
        // Accumulators are local to a package
        if (sheet.IsMultiPackage)
            name = sheet.Packages!.QualifyForScope(dyn.StaticContext.FunctionLibrary, name);
        Dictionary<XdmQName, Accumulator>? byName = (Dictionary<XdmQName, Accumulator>)sheet.GetExtensionData(KeyByName)!;
        Accumulator? acc = byName == null ? null : byName.Get(name);
        if (acc == null)
            throw new XPathException("XTDE3340", "There is no accumulator named '" + nameText + "'");
        IXdmItem? item = ctx.ContextItem;
        // XSLT 3.0 section 18.2.4; also the case of a focus saved in a function
        // item over a streamed node, which is saved absent (section 10.3.6)
        if (item == null)
            throw new XPathException("XTDE3350", "accumulator-" + (after ? "after" : "before") + "() requires a context item");
        if (!(item is IXdmNode node) ||
            node.Kind == XdmNodeKind.Attribute ||
            node.Kind == XdmNodeKind.Namespace)
            throw new XPathException("XTTE3360", "accumulator-" +
                (after ? "after" : "before") +
                "() requires a context node other than an attribute or namespace node");
        Dictionary<Mode, HashSet<XdmQName>>? modes = (Dictionary<Mode, HashSet<XdmQName>>)sheet.GetExtensionData(KeyModes)!;
        RunData data = GetRunData(ctx.Engine);
        object originEntry = OriginOf(data, node);
        FrozenValues? frozen = originEntry is FrozenValues fv ? fv : null;
        // null: only the values frozen in a copy are known
        IXdmNode? origin = frozen != null ? frozen.Live : (IXdmNode)originEntry;
        IXdmNode root = frozen != null ? frozen.Root : origin!.Root;
        TreeRestriction? restriction = data.restrictions.Get(root);
        if (restriction != null)
        {
            if (restriction.Names != null && !restriction.Names.Contains(name))
                throw new XPathException("XTDE3362", "The accumulator " + name.EQName + " is not applicable to this document");
            if (restriction.Streamed && !acc.Streamable)
                throw new XPathException("XTDE3362", "The accumulator " +
                    name.EQName +
                    " is not streamable but the document is streamed");
        }
        else
            if (modes != null)
            {
                // The tree of the initial match selection: the use-accumulators of the
                // initial mode apply (XSLT 3.0 section 18.2.2), none if it does not say
                if (IsInitialMatchTree(ctx.Engine, root))
                {
                    HashSet<XdmQName>? allowed = modes.Get(GetInitialMode(ctx.Engine)!);
                    if (allowed == null || !allowed.Contains(name))
                        throw new XPathException("XTDE3362", "The accumulator " +
                            name.EQName +
                            " is not applicable to the principal source document");
                }
            }
        if (frozen != null)
        {
            XdmSequence? frozenValue = frozen.Get(acc, after);
            if (frozenValue != null)
                return frozenValue;
        }
        Dictionary<IXdmNode, TreeValues> trees = data.values.ComputeIfAbsent(acc, k => new());
        TreeValues? values = trees.Get(root);
        if (values == null)
        {
            // A document read as a stream holds only a part of itself: only the
            // accumulators computed while it is read have values
            if (root is XdmDocumentNode streamedDoc && streamedDoc.IsStreamed)
                throw new XPathException("XTDE3362", "The accumulator " + name.EQName + " is not computed for the streamed document");
            values = new TreeValues();
            trees.Put(root, values);
            try
            {
                ComputeTree(acc, root, values, ctx);
                values.done = true;
            }
            catch (Exception)
            {
                trees.Remove(root);
                throw;
            }
        }
        XdmSequence? ret = origin == null ? null : (after ? values.after : values.before).Get(origin);
        // A rule reading another accumulator at the node being read
        if (ret == null && origin != null && values.live != null)
            ret = values.live.ComputeNow(values.liveIndex, origin, after);
        if (ret == null && values.error != null)
            throw values.error;
        if (ret == null && values.streamed)
            throw new XPathException("XTSE3430", "The " + (after ? "post" : "pre") + "-descent value of the accumulator " + name.EQName + " is not available for this node of the streamed document");
        if (ret == null)
        {
            if (!values.done)
                throw new XPathException("XTDE3400", "The accumulator " + name.EQName + " depends on its own value");
            return XdmSequence.Empty;
        }
        return ret;
    }

    /// <summary>
    /// Register xsl:accumulator, the functions accumulator-before() and
    /// accumulator-after(), the wrappers of fn:copy-of and fn:snapshot (both
    /// arities) that record copies, the replacement of the core xsl:copy-of
    /// compiler for copy-accumulators="yes", and the compile finisher.
    /// </summary>
    public void Register(XsltExtensionRegistry registry)
    {
        registry.RegisterDeclaration("accumulator", AccumulatorExtension.CompileAccumulator);
        registry.RegisterFunctions(lib => {
            lib.Register(XdmConstants.NsFn, "accumulator-before", "(xs:string) as item()*", (ctx, args) => Lookup(ctx, ((XdmAtomic)args.Get(0).Get(0)).StringValue, false), true);
            lib.Register(XdmConstants.NsFn, "accumulator-after", "(xs:string) as item()*", (ctx, args) => Lookup(ctx, ((XdmAtomic)args.Get(0).Get(0)).StringValue, true), true);
        });
        registry.RegisterFunctions(lib => {
            WrapCopyFunction(lib, "copy-of", 0);
            WrapCopyFunction(lib, "copy-of", 1);
            WrapCopyFunction(lib, "snapshot", 0);
            WrapCopyFunction(lib, "snapshot", 1);
        });
        InstructionCompiler? coreCopyOf = registry.GetInstructionCompiler("copy-of");
        if (coreCopyOf != null)
            registry.ReplaceInstruction("copy-of", (ctx, el) => CompileCopyOf(coreCopyOf, ctx, el));
        registry.RegisterCompileFinisher(AccumulatorExtension.Finish);
    }
}
