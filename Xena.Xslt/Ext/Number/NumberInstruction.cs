// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Numerics;
using Xena.XPath;
using Xena.XPath.Ast;
using Xena.XPath.Context;
using Xena.XPath.Numerics;
using Xena.XPath.Ops;
using Xena.XPath.Pattern;
using Xena.XPath.Value;
using Xena.XPath.Xdm;
using Xena.Xslt;
using Xena.Xslt.Compile;
using Xena.Xslt.Instr;
using Xena.Xslt.Runtime;
using Xena.Xslt.Tree;
using static Xena.Xslt.Ext.Number.NumberFormatter;

namespace Xena.Xslt.Ext.Number;

/// <summary>
/// xsl:number (XSLT 3.0 section 12): either formats the integers of the value
/// attribute, or numbers a node of the source tree by its position according to
/// level (single, multiple, any) and the count and from patterns, and writes the
/// formatted result as a text node.
/// </summary>
internal sealed class NumberInstruction : AbstractInstruction
{
    /// <summary>The value of the level attribute (XSLT 3.0 section 12.3).</summary>
    private enum Level
    {
        Single,
            Multiple,
            Any
    }

    /// <summary>
    /// A count or from pattern. Unlike template patterns these may refer to the
    /// local variables in scope of the xsl:number element, so they are compiled
    /// with the full static context and matched in the run-time context.
    /// </summary>
    private sealed record NumberPattern(XsltPattern Pattern, StaticContext StaticContext, List<XdmQName>? ElementNames, bool ExactNames)
    {}

    /// <summary>
    /// The match results of a count pattern kept for one run (in the run memo,
    /// per instruction), for a pattern whose result for a node cannot change
    /// within the run (see NumberInstruction.m_bCountMemo): per parent the
    /// number of its children matching count before each child, and per name list
    /// of a document's name index the number of its elements matching count
    /// before each position. Weak by parent and document, so that the temporary
    /// trees of a long run are not kept.
    /// </summary>
    private sealed class CountMemo
    {
        internal readonly ConditionalWeakTable<IXdmNode, int[]> siblingPrefix = new();
        internal readonly ConditionalWeakTable<IXdmNode, Dictionary<IReadOnlyList<IXdmNode>, int[]>> listPrefix = new();
    }

    /// <summary>
    /// The state of one evaluation of a counting xsl:number: the run-time
    /// context, the selected node, one match context per pattern for all
    /// candidate nodes (the dynamic context does not change while counting), the
    /// document of the selected node if it is a document that is not streamed,
    /// and the running count of level="any".
    /// </summary>
    private sealed class Counting
    {
        internal readonly XsltContext ctx;
        internal readonly IXdmNode target;
        internal readonly DynamicContext? countCtx;
        internal readonly DynamicContext? fromCtx;
        internal readonly XdmDocumentNode? doc;
        internal long countCount;

        internal Counting(XsltContext ctx, IXdmNode target, NumberPattern? count, NumberPattern? from)
        {
            this.ctx = ctx;
            this.target = target;
            DynamicContext dyn = ctx.DynamicContext;
            this.countCtx = count == null ? null : dyn.WithStaticContext(count.StaticContext)!;
            this.fromCtx = from == null ? null : dyn.WithStaticContext(from.StaticContext);
            IXdmNode root = target;
            while (root.Parent != null)
                root = root.Parent;
            this.doc = root is XdmDocumentNode d && !d.IsStreamed ? d : null;
        }
    }

    private static readonly string[][] ForbiddenPatternFunctions =
    [
        ["current-group", "XTSE1060"],
        ["current-grouping-key", "XTSE1070"],
        ["current-merge-group", "XTSE3470"],
        ["current-merge-key", "XTSE3500"],
    ];

    /// <summary>The start-at syntax of XSLT 3.0 section 12.1 (XML whitespace).</summary>
    private static readonly Regex StartAt = new("^-?[0-9]+([ \\t\\n\\r]+-?[0-9]+)*\\z", RegexOptions.CultureInvariant);
    /// <summary>The lexical space of xs:integer, for grouping-size.</summary>
    private static readonly Regex Integer = new("^[+-]?[0-9]+\\z", RegexOptions.CultureInvariant);
    /// <summary>
    /// Up to this many children of a parent the preceding siblings are tested one
    /// by one; beyond it they come from the name index where the count pattern
    /// allows it (the index keeps a list per parent and name asked for).
    /// </summary>
    private const int SiblingScanLimit = 32;
    /// <summary>See <c>GetNameIndexCountCount</c>.</summary>
    private static long NameIndexCounts;

    private readonly XPathExpr? value;
    private readonly XPathExpr? select;
    private readonly NumberPattern? count;
    private readonly NumberPattern? from;
    private readonly Level level;
    private readonly Avt format;
    private readonly Avt? groupSep;
    private readonly Avt? groupSize;
    private readonly Avt? ordinal;
    private readonly Avt startAt;
    private readonly Avt? lang;
    // The analysed format and the parsed start-at of constant attributes, null
    // if they are computed per evaluation
    private readonly Picture? constPicture;
    private readonly List<BigInteger>? constStartAt;
    // Processed with XSLT 1.0 behaviour (XSLT 3.0 section 12.2)
    private readonly bool xslt10;
    // True if the count pattern needs testing (not exact names) and references no variable, so
    // that its result for a node does not change within a run and is kept (CountMemo)
    private readonly bool countMemo;

    private NumberInstruction(XslElement el, XPathExpr? value, XPathExpr? select, NumberPattern? count, NumberPattern? from, Level level, Avt format, Avt? groupSep, Avt? groupSize, Avt? ordinal, Avt startAt, Avt? lang, Picture? constPicture, List<BigInteger>? constStartAt, bool xslt10)
        : base(el)
    {
        this.value = value;
        this.select = select;
        this.count = count;
        this.from = from;
        this.level = level;
        this.format = format;
        this.groupSep = groupSep;
        this.groupSize = groupSize;
        this.ordinal = ordinal;
        this.startAt = startAt;
        this.lang = lang;
        this.constPicture = constPicture;
        this.constStartAt = constStartAt;
        this.xslt10 = xslt10;
        this.countMemo = count != null &&
            !count.ExactNames &&
            count.Pattern is CompiledXsltPattern cp &&
            ExprWalker.GetAllVariableReferences(cp.PatternExpr).IsEmpty;
    }

    /// <summary>
    /// The default count pattern: same node kind and, for named nodes, the same
    /// expanded name.
    /// </summary>
    private static bool IsSameKindAndName(IXdmNode node, IXdmNode target)
    {
        if (node.Kind != target.Kind)
            return false;
        switch (node.Kind)
        {
            case XdmNodeKind.Element:
            case XdmNodeKind.Attribute:
            case XdmNodeKind.ProcessingInstruction:
            case XdmNodeKind.Namespace:
                return node.Name!.Equals(target.Name);
            default:
                return true;
        }
    }

    /// <summary>
    /// Check whether a node is on no preceding-sibling axis: a parentless node,
    /// an attribute or a namespace node.
    /// </summary>
    private static bool HasNoSiblings(IXdmNode node)
    {
        return node.Parent == null ||
            node.Kind == XdmNodeKind.Attribute ||
            node.Kind == XdmNodeKind.Namespace;
    }

    /// <summary>
    /// Find the index of a child among the children of its parent, by identity
    /// and with a linear scan.
    /// </summary>
    private static int IndexInParent(IXdmNode parent, IXdmNode child)
    {
        int count = parent.ChildCount;
        for (int i = 0; i < count; ++i)
            if (parent.GetChildAtIndex(i) == child)
                return i;
        return -1;
    }

    /// <summary>
    /// <code>matches-count($node)</code> of XSLT 3.0 section 12.3: the count
    /// pattern if present, otherwise the default of the same node kind and
    /// expanded name as the selected node. A count pattern of exact names
    /// decides a node with a parent by its kind and name alone.
    /// </summary>
    private bool MatchesCount(Counting c, IXdmNode node)
    {
        if (this.count == null)
            return IsSameKindAndName(node, c.target);
        // A pattern of exact names decides a node with a parent by its kind and
        // name; a parentless node goes to the pattern
        if (this.count.ExactNames && node.Parent != null)
            return node.Kind == XdmNodeKind.Element && this.count.ElementNames!.Contains(node.Name!);
        return this.count.Pattern.Matches(node, c.countCtx!);
    }

    /// <summary>
    /// The from pattern part of <code>matches-from($node)</code> (XSLT 3.0
    /// section 12.3). The spec also makes every root node match; the callers get
    /// that effect by stopping their upward walk at the root. A from pattern of
    /// exact names decides a node with a parent by its kind and name alone.
    /// </summary>
    private bool MatchesFrom(Counting c, IXdmNode node)
    {
        if (this.from == null)
            return false;
        if (this.from.ExactNames && node.Parent != null)
            return node.Kind == XdmNodeKind.Element && this.from.ElementNames!.Contains(node.Name!);
        return this.from.Pattern.Matches(node, c.fromCtx!);
    }


    private List<XdmQName>? GetCountNames(Counting c)
    {
        if (this.count != null)
            return this.count.ElementNames;
        return c.target.Kind == XdmNodeKind.Element ? [c.target.Name!] : null;
    }

    private bool IsCountExact()
    {
        return this.count == null || this.count.ExactNames;
    }

    /// <summary>The elements of some names from the name index of a document.</summary>
    private static List<IReadOnlyList<IXdmNode>>? GetElementLists(XdmDocumentNode doc, List<XdmQName> names)
    {
        List<IReadOnlyList<IXdmNode>> ret = new();
        foreach (var name in names)
        {
            var nodes = doc.GetElementsByName(name);
            if (nodes == null)
                return null;
            ret.Add(nodes);
        }
        return ret;
    }


    private CountMemo GetCountMemo(Counting c)
    {
        return (CountMemo)c.ctx.DynamicContext.RunMemo.ComputeIfAbsent(this, k => new CountMemo());
    }

    /// <summary>
    /// The child index of a node: by binary search on the document order where
    /// the tree is numbered (checked by the result), otherwise by a scan.
    /// </summary>
    private static int IndexInNumberedParent(IXdmNode parent, IXdmNode child)
    {
        int order = child.Order;
        int low = 0;
        int high = parent.ChildCount - 1;
        while (low <= high)
        {
            int mid = (low + high) >>> 1;
            int midOrder = parent.GetChildAtIndex(mid).Order;
            if (midOrder < order)
                low = mid + 1;
            else
                if (midOrder > order)
                    high = mid - 1;
                else
                    return parent.GetChildAtIndex(mid) == child ? mid : IndexInParent(parent, child);
        }
        return IndexInParent(parent, child);
    }

    /// <summary>
    /// The kept sibling counts of a parent (see CountMemo): element
    /// <code>i</code> is the number of children before child <code>i</code> that
    /// match count, the last one that of all children. Each child is tested once
    /// per run; counted again if the parent has another number of children.
    /// </summary>
    private int[] GetSiblingPrefix(Counting c, IXdmNode parent)
    {
        CountMemo memo = GetCountMemo(c);
        int count = parent.ChildCount;
        memo.siblingPrefix.TryGetValue(parent, out var ret);
        if (ret == null || ret.Length != count + 1)
        {
            ret = new int[count + 1];
            for (int i = 0; i < count; ++i)
            {
                c.ctx.DynamicContext.CheckInterrupt();
                ret[i + 1] = ret[i] + (MatchesCount(c, parent.GetChildAtIndex(i)) ? 1 : 0);
            }
            memo.siblingPrefix.AddOrUpdate(parent, ret);
        }
        return ret;
    }

    /// <summary>
    /// The kept counts over a name list of the document's index (see
    /// CountMemo): element <code>i</code> is the number of the first
    /// <code>i</code> elements of the list that match count. The list belongs to
    /// the current numbering of the document, so it is kept by identity.
    /// </summary>
    private int[] GetListPrefix(Counting c, IReadOnlyList<IXdmNode> nodes)
    {
        Dictionary<IReadOnlyList<IXdmNode>, int[]> lists = GetCountMemo(c).listPrefix.GetValue(c.doc!, k => new(ReferenceEqualityComparer.Instance));
        int[]? ret = lists.Get(nodes);
        if (ret == null)
        {
            int count = nodes.Count;
            ret = new int[count + 1];
            for (int i = 0; i < count; ++i)
            {
                c.ctx.DynamicContext.CheckInterrupt();
                ret[i + 1] = ret[i] + (MatchesCount(c, nodes.Get(i)) ? 1 : 0);
            }
            lists.Put(nodes, ret);
        }
        return ret;
    }

    /// <summary>
    /// The number of preceding siblings of an element that match count, from the
    /// name index of the document: the children of the parent with one of the
    /// count names (kept by the index per parent and name) before the element in
    /// document order, found by binary search. With exact names they are counted
    /// without testing them, otherwise each one is tested against the count
    /// pattern. A sibling of another name cannot match.
    /// </summary>
    private long CountPrecedingSiblingsByName(Counting c, IXdmNode node)
    {
        List<XdmQName>? names = GetCountNames(c);
        if (names == null)
            return -1;
        IXdmNode? parent = node.Parent;
        List<IReadOnlyList<IXdmNode>> lists = new();
        foreach (var name in names)
        {
            var siblings = c.doc!.GetChildElementsByName(parent!, name);
            if (siblings == null)
                return -1;
            lists.Add(siblings);
        }
        Interlocked.Increment(ref NameIndexCounts);
        bool exact = IsCountExact();
        int order = node.Order;
        long ret = 0;
        foreach (var siblings in lists)
        {
            int end = XdmDocumentNode.GetLowerBound(siblings, 0, order);
            if (exact)
                ret += end;
            else
                for (int i = 0; i < end; ++i)
                {
                    c.ctx.DynamicContext.CheckInterrupt();
                    if (MatchesCount(c, siblings.Get(i)))
                        ret++;
                }
        }
        return ret;
    }

    /// <summary>
    /// 1 + the number of preceding siblings matching count; 1 for a node without
    /// siblings (a parentless node, an attribute or a namespace node). For an
    /// element in a document whose parent has more than
    /// .SIBLING_SCAN_LIMIT children the siblings come from the name index
    /// if the count pattern allows it
    /// (IXdmNode)); otherwise the
    /// preceding siblings are tested one by one.
    /// </summary>
    private long SiblingIndex(Counting c, IXdmNode node)
    {
        if (HasNoSiblings(node))
            return 1;
        IXdmNode? parent = node.Parent;
        int count = parent!.ChildCount;
        if (this.countMemo && count > SiblingScanLimit)
        {
            // Optimisation: the children of the parent are tested once per run, not again for every
            // node numbered (quadratic in the number of siblings)
            int index = c.doc != null ? IndexInNumberedParent(parent, node) : IndexInParent(parent, node);
            if (index >= 0)
                return GetSiblingPrefix(c, parent)[index] + 1L;
        }
        if (c.doc != null && node.Kind == XdmNodeKind.Element && count > SiblingScanLimit)
        {
            long preceding = CountPrecedingSiblingsByName(c, node);
            if (preceding >= 0)
                return preceding + 1;
        }
        long ret = 1;
        for (int i = 0; i < count; ++i)
        {
            IXdmNode sibling = parent.GetChildAtIndex(i);
            if (sibling == node)
                break;
            if (MatchesCount(c, sibling))
                ret++;
        }
        return ret;
    }

    /// <summary>
    /// level="single" (XSLT 3.0 section 12.3): walk up the ancestor-or-self axis
    /// to the innermost node matching count; if a node matching from (but not
    /// count) is reached first, nothing is numbered. The number is the sibling
    /// index of the counted node.
    /// </summary>
    private long CountSingle(Counting c)
    {
        // count is tested before from: a node matching both is still numbered
        IXdmNode? cur = c.target;
        while (cur != null)
        {
            if (MatchesCount(c, cur))
                return SiblingIndex(c, cur);
            if (MatchesFrom(c, cur))
                return 0;
            cur = cur.Parent;
        }
        return 0;
    }

    /// <summary>
    /// level="multiple" (XSLT 3.0 section 12.3): the ancestor-or-self nodes
    /// matching count, up to and including the innermost node matching from (or
    /// the root), each numbered by its sibling index, outermost first.
    /// </summary>
    private List<BigInteger?> CountMultiple(Counting c)
    {
        List<IXdmNode> chain = new();
        for (IXdmNode? cur = c.target; cur != null; cur = cur.Parent)
        {
            if (MatchesCount(c, cur))
                chain.Add(cur);
            if (MatchesFrom(c, cur))
                break;
        }
        List<BigInteger?> ret = new();
        for (int i = chain.Count - 1; i >= 0; --i)
            ret.Add(new BigInteger(SiblingIndex(c, chain.Get(i))));
        return ret;
    }

    /// <summary>One node of the level="any" walk: count it if it matches count.</summary>
    private bool VisitAny(Counting c, IXdmNode node)
    {
        c.ctx.DynamicContext.CheckInterrupt();
        if (MatchesCount(c, node))
            c.countCount++;
        return MatchesFrom(c, node);
    }

    /// <summary>
    /// The last node in document order before a position that matches the from
    /// pattern, among the elements of the from names: the lists are merged
    /// backwards by document order, so the candidates are tested in reverse
    /// document order like the walk of the whole tree does, and the first
    /// matching one is the result. With exact names the first candidate is the
    /// result without testing it.
    /// </summary>
    private IXdmNode? FindLastFrom(Counting c, List<IReadOnlyList<IXdmNode>> lists, int before)
    {
        int listsCount = lists.Count;
        int[] pos = new int[listsCount];
        for (int i = 0; i < listsCount; ++i)
            pos[i] = XdmDocumentNode.GetLowerBound(lists.Get(i), 0, before) - 1;
        while (true)
        {
            int best = -1;
            int bestOrder = 0;
            for (int i = 0; i < listsCount; ++i)
                if (pos[i] >= 0)
                {
                    int order = lists.Get(i).Get(pos[i]).Order;
                    if (best < 0 || order > bestOrder)
                    {
                        best = i;
                        bestOrder = order;
                    }
                }
            if (best < 0)
                return null;
            IXdmNode node = lists.Get(best).Get(pos[best]);
            if (this.from!.ExactNames)
                return node;
            c.ctx.DynamicContext.CheckInterrupt();
            if (MatchesFrom(c, node))
                return node;
            pos[best]--;
        }
    }

    /// <summary>
    /// level="any" from the name index of the document, for the nodes before the
    /// start node (the selected node, or the parent of a selected attribute or
    /// namespace node, both already visited). If the count pattern and the from
    /// pattern (if any) can match only elements of known names, the only nodes
    /// that can matter are the elements of these names before the start node:
    /// the last one matching from is found first (the root if there is none),
    /// then the elements of the count names from that node on to the start node
    /// are counted, found by binary search on the document order and, unless the
    /// count names are exact, each tested against the count pattern.
    /// </summary>
    private bool CountAnyByNames(Counting c, IXdmNode start)
    {
        if (c.doc == null)
            return false;
        List<XdmQName>? countNames = GetCountNames(c);
        if (countNames == null || (this.from != null && this.from.ElementNames == null))
            return false;
        List<IReadOnlyList<IXdmNode>>? countLists = GetElementLists(c.doc, countNames);
        if (countLists == null)
            return false;
        List<IReadOnlyList<IXdmNode>>? fromLists = null;
        if (this.from != null)
        {
            fromLists = GetElementLists(c.doc, this.from.ElementNames!)!;
            if (fromLists == null)
                return false;
        }
        Interlocked.Increment(ref NameIndexCounts);
        int startCount = start.Order;
        // Without a matching from node the root is the one matching from
        int from = c.doc.Order;
        if (fromLists != null)
        {
            IXdmNode? fromNode = FindLastFrom(c, fromLists, startCount);
            if (fromNode != null)
                from = fromNode.Order;
        }
        bool exact = IsCountExact();
        foreach (var nodes in countLists)
        {
            int low = XdmDocumentNode.GetLowerBound(nodes, 0, from);
            int high = XdmDocumentNode.GetLowerBound(nodes, low, startCount);
            if (exact)
                c.countCount += high - low;
            else
                if (this.countMemo)
                {
                    // Optimisation: the elements of the list are tested once per run, not again for every
                    // node numbered (quadratic in the number of elements)
                    int[] prefix = GetListPrefix(c, nodes);
                    c.countCount += prefix[high] - prefix[low];
                }
                else
                    for (int i = low; i < high; ++i)
                    {
                        c.ctx.DynamicContext.CheckInterrupt();
                        if (MatchesCount(c, nodes.Get(i)))
                            c.countCount++;
                    }
        }
        return true;
    }

    /// <summary>
    /// level="any" by walking the tree, for the nodes before the start node (the
    /// selected node, or the parent of a selected attribute or namespace node,
    /// both already visited): the preceding siblings of the start node and of
    /// each of its ancestors with their subtrees, then the ancestor itself, all
    /// in reverse document order and iteratively with one stack, until a node
    /// matching from.
    /// </summary>
    private void CountAnyByWalk(Counting c, IXdmNode start)
    {
        // The nodes from the subtree root down to the current one, and for each
        // the index of its next child to visit (counting down)
        List<IXdmNode> stack = new();
        int[] next = new int[16];
        IXdmNode cur = start;
        while (true)
        {
            IXdmNode? parent = cur.Parent;
            if (parent == null)
                return;
            int index = IndexInParent(parent, cur);
            for (int i = index - 1; i >= 0; --i)
            {
                IXdmNode root = parent.GetChildAtIndex(i);
                stack.Add(root);
                next[0] = root.ChildCount - 1;
                while (stack.IsNotEmpty)
                {
                    int top = stack.Count - 1;
                    IXdmNode node = stack.Get(top);
                    int childCount = next[top];
                    if (childCount >= 0)
                    {
                        // Descend into the last child not yet visited
                        next[top] = childCount - 1;
                        IXdmNode child = node.GetChildAtIndex(childCount);
                        if (top + 1 == next.Length)
                            next = Arith.CopyOf(next, next.Length * 2);
                        next[top + 1] = child.ChildCount - 1;
                        stack.Add(child);
                    }
                    else
                    {
                        // All children are visited: the node itself comes before them
                        stack.RemoveLast();
                        if (VisitAny(c, node))
                            return;
                    }
                }
            }
            if (VisitAny(c, parent))
                return;
            cur = parent;
        }
    }

    /// <summary>
    /// level="any": the nodes on the preceding and ancestor-or-self axes that
    /// match count, not before the last of them matching from (XSLT 3.0 section
    /// 12.3). The selected node and, for an attribute or namespace node, its
    /// parent are tested first (other attributes of the parent are on neither
    /// axis); the nodes before them come from the name index of the document
    /// where the patterns allow it
    /// (IXdmNode)), otherwise from a walk in
    /// reverse document order that stops at the from node
    /// (IXdmNode)).
    /// </summary>
    private long CountAny(Counting c)
    {
        IXdmNode target = c.target;
        if (VisitAny(c, target))
            return c.countCount;
        IXdmNode? start = target;
        if (target.Kind == XdmNodeKind.Attribute || target.Kind == XdmNodeKind.Namespace)
        {
            start = target.Parent;
            if (start == null)
                return c.countCount;
            if (VisitAny(c, start))
                return c.countCount;
        }
        if (!CountAnyByNames(c, start))
            CountAnyByWalk(c, start);
        return c.countCount;
    }

    /// <summary>
    /// Round a number like fn:round: to the nearest integer, a half rounded
    /// towards positive infinity (so -0.5 gives 0).
    /// </summary>
    private static BigInteger Round(BigDecimal value)
    {
        return value.Add(BigDecimal.ValueOf(5, 1)).SetScale(0, RoundingMode.Floor).ToBigInteger();
    }

    /// <summary>
    /// The integers of the value attribute (XSLT 3.0 section 12.2): each atomized
    /// value is converted like <code>xs:integer(round(number($V)))</code>
    /// (integers are kept exactly, decimals are rounded without going through
    /// xs:double) and XTDE0980 is raised if that is not possible (NaN or
    /// infinity) or if the rounded integer is negative. So -0.3 gives 0. With
    /// XSLT 1.0 behaviour only the first atomized item counts, an empty value is
    /// taken as NaN, and a value that cannot be converted to an integer gives a
    /// <code>null</code> entry, which is formatted as the string NaN instead of
    /// raising XTDE0980; a negative integer is still XTDE0980.
    /// </summary>
    private List<BigInteger?> ComputeValue(XsltContext ctx)
    {
        XdmSequence atomized = Atomizer.Atomize(this.value!.Evaluate(ctx));
        List<BigInteger?> ret = new();
        if (this.xslt10)
            atomized = atomized.IsEmpty ? XdmSequence.Of(XdmAtomic.Double(double.NaN)) : XdmSequence.Of(atomized.First);
        foreach (var item in atomized)
        {
            XdmAtomic atomic = (XdmAtomic)item;
            AtomicType type = atomic.Type;
            if (type.IsIntegerFamily)
            {
                BigInteger @int = atomic.BigIntegerValue;
                if (@int.Signum < 0)
                    throw new XPathException("XTDE0980", "The value " + @int + " of xsl:number is negative");
                ret.Add(@int);
                continue;
            }
            if (type.IsDerivedFrom(AtomicType.Decimal))
            {
                BigDecimal dec = atomic.BigDecimalValue;
                BigInteger decRounded = Round(dec);
                if (decRounded.Signum < 0)
                    throw new XPathException("XTDE0980", "The value " + dec.ToPlainString() + " of xsl:number is negative");
                ret.Add(decRounded);
                continue;
            }
            double d = AtomicComparator.ToNumber(atomic);
            if ((double.IsNaN(d) || double.IsInfinity(d)) && this.xslt10)
            {
                ret.Add(null);
                continue;
            }
            if (double.IsNaN(d) || double.IsInfinity(d))
                throw new XPathException("XTDE0980", "The value '" + atomic.Lexical + "' of xsl:number is not convertible to an integer");
            BigInteger rounded = Round(BigDecimal.FromDouble(d));
            if (rounded.Signum < 0)
                throw new XPathException("XTDE0980", "The value " + atomic.Lexical + " of xsl:number is negative");
            ret.Add(rounded);
        }
        return ret;
    }

    /// <summary>The numbers to format: from the value attribute or by counting nodes.</summary>
    private List<BigInteger?> Compute(XsltContext ctx)
    {
        if (this.value != null)
            return ComputeValue(ctx);

        IXdmNode target;
        if (this.select != null)
        {
            XdmSequence sel = this.select.Evaluate(ctx);
            if (sel.Count != 1)
                throw new XPathException("XTTE1000", "The select attribute of xsl:number must select exactly one node, not " + sel.Count + " items");
            if (!(sel.Get(0) is IXdmNode node))
                throw new XPathException("XTTE1000", "The select attribute of xsl:number did not select a node");
            target = node;
        }
        else
        {
            if (!(ctx.ContextItem is IXdmNode node))
                throw new XPathException("XTTE0990", "The context item of xsl:number is absent or not a node");
            target = node;
        }

        Counting c = new Counting(ctx, target, this.count, this.from);
        List<BigInteger?> ret = new();
        switch (this.level)
        {
            case Level.Multiple:
                return CountMultiple(c);
            case Level.Any:
            {
                long n = CountAny(c);
                if (n > 0)
                    ret.Add(new BigInteger(n));
                return ret;
            }
            default:
            {
                long n = CountSingle(c);
                if (n > 0)
                    ret.Add(new BigInteger(n));
                return ret;
            }
        }
    }

    /// <summary>
    /// A coarse BCP 47 shape check: subtags of 1 to 8 ASCII letters or digits,
    /// the first starting with a letter.
    /// </summary>
    private static bool IsLanguageTag(string s)
    {
        string[] parts = s.Split('-');
        for (int i = 0; i < parts.Length; ++i)
        {
            string part = parts[i];
            if (part.IsEmpty || part.Length > 8)
                return false;
            for (int j = 0; j < part.Length; ++j)
            {
                char c = part[j];
                bool letter = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z');
                bool digit = c >= '0' && c <= '9';
                if (!letter && !(digit && (i > 0 || j > 0)))
                    return false;
            }
        }
        return true;
    }

    /// <summary>
    /// Parse the effective value of start-at (XSLT 3.0 section 12.1) into its
    /// whitespace-separated integers. After trimming leading and trailing XML
    /// whitespace the value must match <code>-?[0-9]+(\s+-?[0-9]+)*</code>: no
    /// plus sign, no empty value.
    /// </summary>
    private static List<BigInteger>? ParseStartAt(string s)
    {
        string trimmed = XsltNames.TrimXmlWhitespace(s);
        if (!StartAt.IsMatch(trimmed))
            return null;
        List<BigInteger> ret = new();
        foreach (var part in trimmed.Split(XsltNames.XmlWhitespaceChars, StringSplitOptions.RemoveEmptyEntries))
            ret.Add(BigInteger.Parse(part, CultureInfo.InvariantCulture));
        return ret;
    }

    /// <summary>
    /// Parse the effective value of grouping-size (XSLT 3.0 section 12.4): after
    /// trimming leading and trailing XML whitespace it must be in the lexical
    /// space of xs:integer. Zero or a negative value means no grouping; a value
    /// beyond the int range is capped to int.MaxValue.
    /// </summary>
    private static int ParseGroupingSize(string s)
    {
        string trimmed = XsltNames.TrimXmlWhitespace(s);
        if (!Integer.IsMatch(trimmed))
            return -1;
        BigInteger size = BigInteger.Parse(trimmed, CultureInfo.InvariantCulture);
        if (size.Signum <= 0)
            return 0;
        return size.GetBitLength() < 32 ? size.IntValue() : int.MaxValue;
    }

    /// <summary>Get the number of counts made from the name index of the document.</summary>
    public static long NameIndexCountCount => Interlocked.Read(ref NameIndexCounts);

    /// <summary>
    /// Run xsl:number (XSLT 3.0 section 12): compute the place marker, re-base it
    /// by start-at (only evaluated for a non-empty place marker; the last
    /// start-at value applies to the surplus numbers), evaluate the conversion
    /// attributes of section 12.4 and format with NumberFormatter. A
    /// grouping-size of zero or less disables grouping. The result is written
    /// as one text node, nothing for an empty string.
    /// </summary>
    public override void Execute(XsltContext ctx, IXsltOutput @out)
    {
        List<BigInteger?> nums = Compute(ctx);
        if (nums.IsNotEmpty)
        {
            // Each number is shifted by its start-at value minus one; the last
            // start-at value is repeated for surplus numbers
            List<BigInteger>? starts = this.constStartAt;
            if (starts == null)
            {
                string startAt = this.startAt.Evaluate(ctx);
                starts = ParseStartAt(startAt);
                if (starts == null)
                    throw new XPathException("XTDE0030", "The start-at value '" + startAt + "' of xsl:number is not a list of integers");
            }
            for (int i = 0; i < nums.Count; ++i)
            {
                BigInteger delta = starts.Get(Math.Min(i, starts.Count - 1)).Subtract(BigInteger.One);
                // NaN of XSLT 1.0 behaviour stays NaN
                if (delta.Signum != 0 && nums.Get(i) != null)
                    nums.Set(i, nums.Get(i)!.Value.Add(delta));
            }
        }
        Picture picture = this.constPicture != null ? constPicture
            : NumberFormatter.ParsePicture(this.format.Evaluate(ctx));
        string groupSep = this.groupSep != null ? this.groupSep.Evaluate(ctx) : "";
        int groupSizeCount = 0;
        if (this.groupSize != null)
        {
            string groupSizeText = this.groupSize.Evaluate(ctx);
            groupSizeCount = ParseGroupingSize(groupSizeText);
            if (groupSizeCount < 0)
                throw new XPathException("XTDE0030", "The grouping-size value '" + groupSizeText + "' of xsl:number is not an integer");
        }
        string? lang = null;
        if (this.lang != null)
        {
            lang = this.lang.Evaluate(ctx);
            if (!lang.IsEmpty && !IsLanguageTag(lang))
                throw new XPathException("XTDE0030", "The lang value '" + lang + "' of xsl:number is not a valid language code");
        }
        string ordinal = this.ordinal != null ? this.ordinal.Evaluate(ctx) : "";
        string text = NumberFormatter.Format(nums, picture, groupSep, groupSizeCount, lang, ordinal);
        if (!text.IsEmpty)
            @out.AppendNew(IXdmNode.CreateText(text));
    }

    /// <summary>
    /// The names of a pattern that matches exactly the elements of these names
    /// that have a parent: every top-level alternative is a relative path of a
    /// single <code>child::</code> step (written or defaulted) with an exact name
    /// test, without predicates.
    /// </summary>
    private static List<XdmQName>? GetExactNames(XsltPattern pattern)
    {
        List<XdmQName> ret = new();
        foreach (var alternative in pattern.Alternatives)
        {
            if (!(alternative is CompiledXsltPattern cp) ||
                !(cp.PatternExpr is IExpr.PathExpr path) ||
                path.Start != null ||
                path.Absolute ||
                path.Steps.Count != 1)
                return null;
            IExpr.StepExpr step = path.Steps[0];
            if (step.Axis != Axis.Child ||
                step.Postfix != null ||
                step.Fused != null ||
                !step.Predicates.IsEmpty)
                return null;
            NodeTest? test = step.Test;
            if (test == null ||
                test.Kind != NodeTestKind.Name ||
                test.AnyName ||
                test.AnyNamespace ||
                test.AnyLocalName ||
                test.Name == null)
                return null;
            if (!ret.Contains(test.Name))
                ret.Add(test.Name);
        }
        return ret;
    }

    /// <summary>
    /// Compile the count or from attribute as a pattern with the full static
    /// context of the element (so it may use local variables), register it with
    /// the streamability index if there is one, determine the element names it
    /// can match (for the name index of the document), and reject static calls of
    /// fn:current-group (XTSE1060), fn:current-grouping-key (XTSE1070),
    /// fn:current-merge-group (XTSE3470) and fn:current-merge-key (XTSE3500).
    /// </summary>
    private static NumberPattern? CompilePattern(CompileContext ctx, XslElement el, string attr)
    {
        string? patternText = el.GetAttr(attr);
        if (patternText == null)
            return null;
        StaticContext sc = ctx.CreateStaticContext(el);
        XsltPattern pattern;
        try
        {
            pattern = XsltPatternParser.Parse(patternText, sc);
        }
        catch (XPathException ex) when (XsltException.NeedsLocation(ex, el))
        {
            throw XsltException.Locate(ex, el);
        }
        ctx.Compiler.StreamabilityIndex?.AddPattern(el, patternText, pattern);
        if (pattern is CompiledXsltPattern cp)
            foreach (var entry in ForbiddenPatternFunctions)
            {
                Predicate<XdmQName> filter = n => XdmConstants.NsFn.Equals(n.NamespaceUri) &&
                    entry[0].Equals(n.LocalName);
                if (cp.ContainsFunction(filter))
                    throw XsltException.At(el, entry[1], entry[0] + "() may not be used in a pattern");
            }
        List<XdmQName>? exact = GetExactNames(pattern);
        if (exact != null)
            return new NumberPattern(pattern, sc, exact, true);
        PatternFinalNames? final = pattern.FinalNames;
        return new NumberPattern(pattern, sc, final == null ? null : final.ElementNames, false);
    }

    /// <summary>Compile an xsl:number element.</summary>
    public static IInstruction Compile(CompileContext ctx, XslElement el)
    {
        XPathExpr? value = ctx.CompileOptionalExpression(el, "value");
        XPathExpr? select = ctx.CompileOptionalExpression(el, "select");
        NumberPattern? count = CompilePattern(ctx, el, "count");
        NumberPattern? from = CompilePattern(ctx, el, "from");
        Level levelType = Level.Single;
        string? levelText = el.GetAttr("level");
        if (levelText != null)
            switch (JavaText.Strip(levelText))
            {
                case "single" : levelType = Level.Single;
break;
                case "multiple" : levelType = Level.Multiple;
break;
                case "any" : levelType = Level.Any;
break;
                default : throw XsltException.At(el, "XTSE0020", "The level attribute of xsl:number must be single, multiple or any, not '" +
                                                                                                              levelText +
                                                                                                                  "'");
            }
        string? formatText = el.GetAttr("format");
        Avt format = ctx.CompileAvt(el, "format", formatText == null ? "1" : formatText);
        Avt? groupSep = ctx.CompileOptionalAvt(el, "grouping-separator");
        Avt? groupSize = ctx.CompileOptionalAvt(el, "grouping-size");
        if (groupSize != null && groupSize.IsConstant && ParseGroupingSize(groupSize.ConstantValue!) < 0)
            throw XsltException.At(el, "XTSE0020", "The grouping-size value '" + groupSize.ConstantValue + "' of xsl:number is not an integer");
        Avt? ordinal = ctx.CompileOptionalAvt(el, "ordinal");
        string? startAtText = el.GetAttr("start-at");
        Avt startAt = ctx.CompileAvt(el, "start-at", startAtText == null ? "1" : startAtText);
        List<BigInteger>? constStartAt = startAt.IsConstant ? ParseStartAt(startAt.ConstantValue!) : null;
        if (startAt.IsConstant && constStartAt == null)
            throw XsltException.At(el, "XTSE0020", "The start-at value '" + startAt.ConstantValue + "' of xsl:number is not a list of integers");
        Avt? lang = ctx.CompileOptionalAvt(el, "lang");
        // letter-value is accepted; traditional numbering falls back to alphabetic
        ctx.CompileOptionalAvt(el, "letter-value");
        return new NumberInstruction(el, value, select, count, from, levelType, format, groupSep, groupSize, ordinal, startAt, lang, format.IsConstant ? NumberFormatter.ParsePicture(format.ConstantValue!) : null, constStartAt, ctx.IsXslt10Behaviour(el));
    }
}
