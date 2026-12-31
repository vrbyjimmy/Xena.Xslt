// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using Xena.XPath;
using Xena.XPath.Collation;
using Xena.XPath.Context;
using Xena.XPath.Ops;
using Xena.XPath.Pattern;
using Xena.XPath.Value;
using Xena.XPath.Xdm;
using Xena.Xslt;
using Xena.Xslt.Compile;
using Xena.Xslt.Instr;
using Xena.Xslt.Runtime;
using Xena.Xslt.Streaming;
using Xena.Xslt.Tree;

namespace Xena.Xslt.Ext.Grouping;

/// <summary>
/// xsl:for-each-group (XSLT 3.0 section 14): group-by, group-adjacent,
/// group-starting-with and group-ending-with, composite keys, collations and
/// sorting of the groups.
/// </summary>
internal sealed class ForEachGroupInstruction
{
    /// <summary>The grouping attribute in use (XSLT 3.0 section 14.1).</summary>
    private enum Mode
    {
        By,
            Adjacent,
            StartingWith,
            EndingWith
    }

    /// <summary>One group being formed.</summary>
    private sealed class Group
    {
        internal readonly List<IXdmItem> items = new();
        /// <summary>The key components, <code>null</code> for pattern based grouping.</summary>
        internal readonly XdmAtomic[]? key;

        internal Group(XdmAtomic[]? key)
        {
            this.key = key;
        }
    }

    private readonly XslElement element;
    private readonly XPathExpr select;
    private readonly Mode mode;
    private readonly XPathExpr? keyExpr;
    private readonly XsltPattern? pattern;
    private readonly StaticContext? patternSC;
    private readonly bool composite;
    private readonly Avt? collation;
    private readonly string defaultCollation;
    private readonly List<SortKeyDef> sorts;
    private readonly SequenceConstructor body;

    private ForEachGroupInstruction(XslElement element, XPathExpr select, Mode mode, XPathExpr? keyExpr, XsltPattern? pattern, StaticContext? patternSC, bool composite, Avt? collation, string defaultCollation, List<SortKeyDef> sorts, SequenceConstructor body)
    {
        this.element = element;
        this.select = select;
        this.mode = mode;
        this.keyExpr = keyExpr;
        this.pattern = pattern;
        this.patternSC = patternSC;
        this.composite = composite;
        this.collation = collation;
        this.defaultCollation = defaultCollation;
        this.sorts = sorts;
        this.body = body;
    }

    /// <summary>
    /// Reject the XSLT functions that are not allowed in a pattern: a static call
    /// of fn:current-group (XTSE1060), fn:current-grouping-key (XTSE1070),
    /// fn:current-merge-group (XTSE3470) or fn:current-merge-key (XTSE3500)
    /// anywhere in the group-starting-with or group-ending-with pattern. Patterns
    /// that are no CompiledXsltPattern are not checked.
    /// </summary>
    private static void CheckPatternFunctions(XslElement el, XsltPattern pattern)
    {
        if (!(pattern is CompiledXsltPattern cp))
            return;
        string[][] forbidden =
        [
            ["current-group", "XTSE1060"],
            ["current-grouping-key", "XTSE1070"],
            ["current-merge-group", "XTSE3470"],
            ["current-merge-key", "XTSE3500"],
        ];
        foreach (var entry in forbidden)
        {
            Predicate<XdmQName> filter = n => XdmConstants.NsFn.Equals(n.NamespaceUri) && entry[0].Equals(n.LocalName);
            if (cp.ContainsFunction(filter))
                throw XsltException.At(el, entry[1], entry[0] + "() may not be used in a pattern");
        }
    }

    /// <summary>
    /// Determine the collation for comparing grouping keys: the collation
    /// attribute (an AVT, trimmed and resolved against the static base URI) if
    /// present, otherwise the default collation of the element.
    /// </summary>
    private ICollation? ResolveCollation(XsltContext ctx)
    {
        string uri = this.defaultCollation;
        if (this.collation != null)
            uri = CollationRegistry.ResolveUri(this.collation.Evaluate(ctx).JavaTrim(), this.element.StaticBaseUri);
        if (CollationRegistry.CodepointUri.Equals(uri))
            return null;
        ICollation? ret = CollationRegistry.GetCollation(uri);
        if (ret == null)
            throw new XPathException("XTDE1110", "The collation '" + uri + "' is not supported");
        return ret;
    }

    /// <summary>
    /// Evaluate the group-by or group-adjacent expression for one item and
    /// atomize the result. No cardinality check is made here.
    /// </summary>
    private XdmAtomic[] ComputeKey(XsltContext itemCtx)
    {
        XdmSequence atoms = Atomizer.Atomize(this.keyExpr!.Evaluate(itemCtx));
        XdmAtomic[] ret = new XdmAtomic[atoms.Count];
        for (int i = 0; i < ret.Length; ++i)
            ret[i] = (XdmAtomic)atoms.Get(i);
        return ret;
    }

    /// <summary>
    /// Compare two grouping keys (single or composite) for equality: equal length
    /// and every pair of values equal by the rules of fn:distinct-values (so NaN
    /// equals NaN and values of incomparable types are just unequal), with the
    /// given collation for strings.
    /// </summary>
    private static bool SameKey(XdmAtomic[] a, XdmAtomic[] b, ICollation? collation, DynamicContext dyn)
    {
        if (a.Length != b.Length)
            return false;
        for (int i = 0; i < a.Length; ++i)
            if (!AtomicComparator.IsEqualForDistinct(a[i], b[i], collation, dyn))
                return false;
        return true;
    }

    /// <summary>
    /// Files the groups of group-by by the bucket key of their grouping key. A
    /// bucket holds its groups in creation order and every group that can match a
    /// value is in the bucket of that value, so the first match is the one a scan
    /// over all groups would find.
    /// </summary>
    private sealed class GroupIndex
    {
        private readonly ICollation collation;
        private Dictionary<object, List<Group>> buckets = new();
        // The groups of a key type without bucket key
        private readonly List<Group> other = new();
        internal bool narrow = false;

        // True for composite keys: a group is filed under the bucket keys of all its key values
        private readonly bool composite;

        internal GroupIndex(ICollation? collation, bool composite)
        {
            this.collation = collation!;
            this.composite = composite;
        }


        private object? GetCompositeBucketKey(XdmAtomic[] key)
        {
            object?[] ret = new object?[key.Length];
            for (int i = 0; i < key.Length; ++i)
            {
                ret[i] = AtomicComparator.GetDistinctBucketKey(key[i], this.collation, this.narrow);
                if (ret[i] == null)
                    return null;
            }
            return new ArrayKey(ret);
        }

        /// <summary>
        /// Find the first group (in creation order) whose composite key equals the
        /// given one, comparing only the groups of its bucket.
        /// </summary>
        internal Group? FindComposite(XdmAtomic[] key, DynamicContext dyn)
        {
            object? bucketKey = GetCompositeBucketKey(key);
            List<Group>? candidates = bucketKey == null ? other : this.buckets.Get(bucketKey);
            if (candidates != null)
                foreach (var group in candidates)
                    if (SameKey(key, group.key!, this.collation, dyn))
                        return group;
            return null;
        }

        /// <summary>
        /// Find the first group (in creation order) whose single key value equals
        /// the given value by the rules of fn:distinct-values. Only the groups of
        /// the value's bucket are compared; values without a bucket key are
        /// compared with the groups that have none either.
        /// </summary>
        internal Group? Find(XdmAtomic value, DynamicContext dyn)
        {
            object? bucketKey = AtomicComparator.GetDistinctBucketKey(value, this.collation, this.narrow);
            List<Group>? candidates = bucketKey == null ? other : this.buckets.Get(bucketKey);
            if (candidates != null)
                foreach (var group in candidates)
                    if (AtomicComparator.IsEqualForDistinct(value, group.key![0], this.collation, dyn))
                        return group;
            return null;
        }

        /// <summary>
        /// File a group (with a single key value) under the bucket key of that
        /// value, or in the list of groups without bucket key.
        /// </summary>
        internal void AddImpl(Group group)
        {
            object? bucketKey = this.composite ? GetCompositeBucketKey(group.key!)
                                                                                          : AtomicComparator.GetDistinctBucketKey(group.key![0], this.collation, this.narrow);
            if (bucketKey == null)
                this.other.Add(group);
            else
                this.buckets.ComputeIfAbsent(bucketKey, k => new(1)).Add(group);
        }

        /// <summary>The first xs:float: it compares in float space, so the buckets get coarser.</summary>
        internal void Narrow(List<Group> groups)
        {
            this.narrow = true;
            this.buckets.Clear();
            this.other.Clear();
            foreach (var group in groups)
                AddImpl(group);
        }
    }

    /// <summary>
    /// Form the groups of group-by (XSLT 3.0 section 14.1). The key is evaluated
    /// for every item of the population with that item as focus. Without
    /// composite, the item is added to one group per distinct key value (once
    /// even if two of its values fall into the same group), and an item with an
    /// empty key joins no group; groups are looked up through a
    /// GroupIndex, which is rebuilt with coarser buckets when the first
    /// xs:float value is seen. With composite, the whole key sequence is the key
    /// and the item joins exactly one group, found through the same index with
    /// the bucket keys of all key values (an empty key is a key like any other). Groups are returned in the
    /// order of first appearance.
    /// </summary>
    private List<Group> FormByGroups(XdmSequence pop, XsltContext ctx, ICollation? collation)
    {
        DynamicContext dyn = ctx.DynamicContext;
        List<Group> ret = new();
        GroupIndex index = new GroupIndex(collation, this.composite);
        int size = pop.Count;
        for (int i = 0; i < size; ++i)
        {
            IXdmItem item = pop.Get(i);
            XdmAtomic[] key = ComputeKey(ctx.WithFocus(item, i + 1, size));
            if (this.composite)
            {
                // One composite key per item: the item joins exactly one group, found through the bucket
                // of its key (before, a scan over all groups made this quadratic in the number of groups)
                if (!index.narrow)
                    foreach (var value in key)
                        if (value.Type == AtomicType.Float)
                        {
                            index.Narrow(ret);
                            break;
                        }
                Group? target = index.FindComposite(key, dyn);
                if (target == null)
                {
                    target = new Group(key);
                    index.AddImpl(target);
                    ret.Add(target);
                }
                target.items.Add(item);
                ctx.DynamicContext.CheckInterrupt();
                continue;
            }
            // Each distinct key value: the item joins one group per value
            List<Group> joined = new();
            foreach (var value in key)
            {
                if (value.Type == AtomicType.Float && !index.narrow)
                    index.Narrow(ret);
                Group? target = index.Find(value, dyn);
                if (target == null)
                {
                    target = new Group(new XdmAtomic[] { value });
                    index.AddImpl(target);
                    ret.Add(target);
                }
                Group finalTarget = target;
                if (!joined.ContainsAny(x => x == finalTarget))
                {
                    joined.Add(finalTarget);
                    finalTarget.items.Add(item);
                }
            }
            ctx.DynamicContext.CheckInterrupt();
        }
        return ret;
    }

    /// <summary>
    /// Form the groups of group-adjacent (XSLT 3.0 section 14.1): a new group
    /// starts whenever an item's key differs from the key of the group before it
    /// (compared with DynamicContext)).
    /// </summary>
    private List<Group> FormAdjacentGroups(XdmSequence pop, XsltContext ctx, ICollation? collation)
    {
        DynamicContext dyn = ctx.DynamicContext;
        List<Group> ret = new();
        Group? cur = null;
        int size = pop.Count;
        for (int i = 0; i < size; ++i)
        {
            IXdmItem item = pop.Get(i);
            XdmAtomic[] key = ComputeKey(ctx.WithFocus(item, i + 1, size));
            if (!this.composite && key.Length != 1)
                throw new XPathException("XTTE1100", "The group-adjacent key of an item must be a single atomic value, but has " + key.Length + " items");
            if (cur == null || !SameKey(key, cur.key!, collation, dyn))
            {
                cur = new Group(key);
                ret.Add(cur);
            }
            cur.items.Add(item);
        }
        return ret;
    }

    /// <summary>
    /// Match the group-starting-with or group-ending-with pattern against an
    /// item, with the item as current item (for <code>current()</code> in the
    /// pattern).
    /// </summary>
    private bool MatchesImpl(IXdmItem item, DynamicContext patternDyn)
    {
        return this.pattern!.Matches(item, patternDyn.WithCurrentItem(item));
    }

    /// <summary>
    /// Patterns see the local variables, but no current group, captured
    /// substrings or other XSLT state.
    /// </summary>
    private DynamicContext GetPatternContext(XsltContext ctx)
    {
        return ctx.DynamicContext.WithStaticContext(this.patternSC!).WithHostState(ctx.State.ForFunctionCall());
    }

    /// <summary>
    /// Form the groups of group-starting-with or group-ending-with (XSLT 3.0
    /// section 14.1). With group-starting-with, a new group starts at the first
    /// item and at every item that matches the pattern. With group-ending-with,
    /// every item that matches the pattern closes its group, and the next item
    /// starts a new one. The groups have no grouping key.
    /// </summary>
    private List<Group> FormPatternGroups(XdmSequence pop, XsltContext ctx)
    {
        DynamicContext patternDyn = GetPatternContext(ctx);
        List<Group> ret = new();
        Group? cur = null;
        foreach (var item in pop)
            if (this.mode == Mode.StartingWith)
            {
                if (cur == null || MatchesImpl(item, patternDyn))
                {
                    cur = new Group(null);
                    ret.Add(cur);
                }
                cur.items.Add(item);
            }
            else
            {
                if (cur == null)
                {
                    cur = new Group(null);
                    ret.Add(cur);
                }
                cur.items.Add(item);
                if (MatchesImpl(item, patternDyn))
                    cur = null;
            }
        return ret;
    }

    private XdmSequence? KeyValue(Group group)
    {
        return group.key == null ? null : XdmSequence.Of((IXdmItem[])group.key);
    }

    /// <summary>
    /// Build the context in which the body (or a group sort key) runs for one
    /// group: the current group is the group's items, the current grouping key
    /// its key (absent for pattern based grouping), and the focus is the first
    /// item of the group at the given position and size.
    /// </summary>
    private XsltContext GroupContext(XsltContext @base, Group group, int position, int size)
    {
        return @base.With(GroupingExtension.CurrentGroup, XdmSequence.Of(group.items))
                                .With(GroupingExtension.CurrentGroupingKey, KeyValue(group))
                                .WithFocus(group.items.FirstOrNull, position, size);
    }

    /// <summary>
    /// Put the groups into the processing order defined by the xsl:sort children
    /// (XSLT 3.0 section 14.3). The sort key attributes are evaluated once in the
    /// instruction context; the key values of each group are computed in its
    /// group context (current group set, first item as focus, position in the
    /// order of first appearance). The sort is stable, so groups with equal sort
    /// keys keep the order of first appearance.
    /// </summary>
    private List<Group> SortGroups(List<Group> groups, XsltContext ctx, XsltContext @base)
    {
        SortKeyDef.Evaluated keys = SortKeyDef.Evaluate(this.sorts, ctx);
        int size = groups.Count;
        XdmAtomic[] [] values = new XdmAtomic[size] [];
        for (int i = 0; i < size; ++i)
            values[i] = keys.ComputeKeys(GroupContext(@base, groups.Get(i), i + 1, size));
        // The JDK sort (stable TimSort) on boxed positions: it detects runs in the input and needs far
        // fewer calls of the expensive key comparison than CollectionSort.getSortedIndices on sorted,
        // reversed or nearly sorted input
        List<int> order = new(size);
        for (int i = 0; i < size; ++i)
            order.Add((i));
        Arith.StableSort(order, (x, y) => keys.Compare(values[x], values[y]));
        List<Group> ret = new(size);
        foreach (var idx in order)
            ret.Add(groups.Get(idx));
        return ret;
    }

    /// <summary>
    /// The streamed execution (XSLT 3.0 section 19.8.4.19): the records arrive
    /// one at a time. With group-adjacent, group-starting-with and
    /// group-ending-with a group is complete when the record that opens the next
    /// one arrives (or ends it), so only the open group is retained: the current
    /// group is consumed once, but as a sequence of nodes the body may read, it
    /// is kept until the body ran. With group-by (only as the child of
    /// xsl:fork) the first and the last record can belong to one group, so every
    /// record is retained and the groups are formed at the end of the document,
    /// exactly as the buffered execution forms them.
    /// </summary>
    private sealed class StreamedGrouping : IStreamRecordHandler
    {
        private readonly ForEachGroupInstruction instr;
        private readonly XsltContext ctx;
        private readonly XsltContext @base;
        private readonly IXsltOutput @out;
        private readonly StreamedRun run;
        private readonly ICollation? streamCollation;
        private readonly DynamicContext? patternDyn;
        private readonly List<IXdmItem> population = new();
        private Group? open;
        private int groups;

        /// <summary>
        /// Prepare a streamed grouping: clear the current template rule for the
        /// body, resolve the collation (group-by and group-adjacent only) and the
        /// pattern context (pattern based grouping only) once.
        /// </summary>
        internal StreamedGrouping(ForEachGroupInstruction instr, XsltContext ctx, IXsltOutput @out, StreamedRun run)
        {
            this.instr = instr;
            this.ctx = ctx;
            this.@base = ctx.WithState(ctx.State.WithCurrentRule(null, ctx.State.CurrentMode));
            this.@out = @out;
            this.run = run;
            this.streamCollation = instr.mode == Mode.By || instr.mode == Mode.Adjacent ? instr.ResolveCollation(ctx) : null;
            this.patternDyn = instr.pattern != null ? instr.GetPatternContext(ctx) : null;
        }

        private void Release(List<IXdmItem> items)
        {
            foreach (var item in items)
                this.run.Release((IXdmNode)item);
        }

        /// <summary>Run the body for the open group and let go of its records.</summary>
        private void Close()
        {
            var group = this.open;
            if (group == null)
                return;
            this.open = null;
            ++this.groups;
            // The number of groups is not known while streaming; fn:last is not
            // streamable in the body (section 19.8.9.14)
            this.instr.body.Execute(this.instr.GroupContext(this.@base, group, this.groups, this.groups), this.@out);
            Release(group.items);
        }

        /// <summary>
        /// Take one record. With group-by it is only collected. With
        /// group-adjacent, its key (computed with the record as focus, the size
        /// being unknown and set to the position) closes the open group if it
        /// differs (XTTE1100 for a key that is not one value without composite).
        /// With group-starting-with, a matching record closes the open group; with
        /// group-ending-with, a matching record closes the group it was added to.
        /// Closing a group runs the body for it at once.
        /// </summary>
        public void Handle(IXdmNode record, int position)
        {
            switch (this.instr.mode)
            {
                case Mode.By:
                    this.population.Add(record);
                    break;
                case Mode.Adjacent:
                {
                    var key = this.instr.ComputeKey(this.ctx.WithFocus(record, position, position));
                    if (!this.instr.composite && key.Length != 1)
                        throw new XPathException("XTTE1100", "The group-adjacent key of an item must be a single atomic value, but has " + key.Length + " items");
                    if (this.open != null && !SameKey(key, this.open.key!, this.streamCollation, this.ctx.DynamicContext))
                        Close();
                    this.open ??= new Group(key);
                    this.open.items.Add(record);
                    break;
                }
                case Mode.StartingWith:
                    if (this.open != null && this.instr.MatchesImpl(record, this.patternDyn!))
                        Close();
                    this.open ??= new Group(null);
                    this.open.items.Add(record);
                    break;
                default:
                    this.open ??= new Group(null);
                    this.open.items.Add(record);
                    if (this.instr.MatchesImpl(record, this.patternDyn!))
                        Close();
                    break;
            }
            this.ctx.DynamicContext.CheckInterrupt();
        }

        public bool IsRetaining => true;

        /// <summary>
        /// End of the records: close the last open group, or with group-by form
        /// the groups of all collected records as the buffered execution does,
        /// run the body for each (with the real number of groups as size) and
        /// release the records.
        /// </summary>
        public void Complete()
        {
            if (this.instr.mode != Mode.By)
            {
                Close();
                return;
            }
            var all = this.instr.FormByGroups(XdmSequence.Of(this.population), this.ctx, this.streamCollation);
            var size = all.Count;
            for (var i = 0; i < size; ++i)
                this.instr.body.Execute(this.instr.GroupContext(this.@base, all[i], i + 1, size), this.@out);
            Release(this.population);
        }
    }

    /// <summary>
    /// The buffered execution: evaluate the population, form the groups by the
    /// grouping mode, sort them if there are xsl:sort children and run the body
    /// once per group in processing order, with the current template rule
    /// cleared (XSLT 3.0 section 14.1).
    /// </summary>
    private void ExecuteImpl(XsltContext ctx, IXsltOutput @out)
    {
        XdmSequence pop = this.select.Evaluate(ctx);
        List<Group> groups;
        switch (this.mode)
        {
            case Mode.By:
                groups = FormByGroups(pop, ctx, ResolveCollation(ctx));
                break;
            case Mode.Adjacent:
                groups = FormAdjacentGroups(pop, ctx, ResolveCollation(ctx));
                break;
            default:
                groups = FormPatternGroups(pop, ctx);
                break;
        }
        XsltContext @base = ctx.WithState(ctx.State.WithCurrentRule(null, ctx.State.CurrentMode));
        if (this.sorts.IsNotEmpty && groups.Count > 0)
            groups = SortGroups(groups, ctx, @base);
        int size = groups.Count;
        for (int i = 0; i < size; ++i)
            this.body.Execute(GroupContext(@base, groups.Get(i), i + 1, size), @out);
    }

    /// <summary>Compile an xsl:for-each-group element.</summary>
    public static IInstruction Compile(CompileContext ctx, XslElement el)
    {
        XPathExpr select = ctx.CompileRequiredExpression(el, "select");
        Mode? mode = null;
        XPathExpr? keyExpr = null;
        XsltPattern? pattern = null;
        StaticContext? patternSC = null;
        if (el.HasAttr("group-by"))
        {
            mode = Mode.By;
            keyExpr = ctx.CompileRequiredExpression(el, "group-by");
        }
        else
            if (el.HasAttr("group-adjacent"))
            {
                mode = Mode.Adjacent;
                keyExpr = ctx.CompileRequiredExpression(el, "group-adjacent");
            }
            else
            {
                string attr = el.HasAttr("group-starting-with") ? "group-starting-with" : "group-ending-with";
                string? patternText = el.GetAttr(attr);
                if (patternText == null)
                    throw XsltException.At(el, "XTSE1080", "xsl:for-each-group requires exactly one grouping attribute");
                mode = el.HasAttr("group-starting-with") ? Mode.StartingWith : Mode.EndingWith;
                patternSC = ctx.CreateStaticContext(el);
                try
                {
                    pattern = XsltPatternParser.Parse(patternText, patternSC);
                }
                catch (XPathException ex) when (XsltException.NeedsLocation(ex, el))
                {
                    throw XsltException.Locate(ex, el);
                }
                CheckPatternFunctions(el, pattern);
                ctx.Compiler.StreamabilityIndex?.AddPattern(el, patternText, pattern);
            }
        string? compositeText = el.GetAttr("composite");
        bool compositeFlag = compositeText != null && XsltNames.IsXsltTrue(compositeText);
        Avt? collation = ctx.CompileOptionalAvt(el, "collation");
        if (collation != null && mode != Mode.By && mode != Mode.Adjacent)
            throw XsltException.At(el, "XTSE1090", "The collation attribute requires group-by or group-adjacent");
        if (compositeFlag && mode != Mode.By && mode != Mode.Adjacent)
            throw XsltException.At(el, "XTSE1090", "The composite attribute requires group-by or group-adjacent");
        List<SortKeyDef> sorts = ctx.CompileSortKeys(el);
        SequenceConstructor body = ctx.CompileContent(el);
        ForEachGroupInstruction instr = new ForEachGroupInstruction(el, select, mode.Value, keyExpr, pattern, patternSC, compositeFlag, collation, StaticContexts.GetDefaultCollation(el), sorts, body);
        // Over the records of a streamed document, if it is the consumer:
        // without sort keys, and with group-by only as the child of xsl:fork
        // (section 19.8.4.19)
        XslElement? parent = el.Parent;
        bool streamable = sorts.IsEmpty && (mode != Mode.By || (parent != null && parent.IsXsl("fork")));
        StreamConsumer? streamed = streamable ? StreamConsumer.Create(ctx, el, select, (rtCtx, rtOut, run) => new StreamedGrouping(instr, rtCtx, rtOut, run)) : null;
        if (streamed == null)
            return new CompiledInstruction(el, instr.ExecuteImpl);
        return new CompiledInstruction(el, (rtCtx, rtOut) => {
            if (!streamed.Drive(rtCtx, rtOut))
                instr.ExecuteImpl(rtCtx, rtOut);
        });
    }
}
