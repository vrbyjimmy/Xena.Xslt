// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using Xena.XPath;
using Xena.XPath.Collation;
using Xena.XPath.Context;
using Xena.XPath.Fn;
using Xena.XPath.Value;
using Xena.XPath.Xdm;
using Xena.Xslt;
using Xena.Xslt.Compile;
using Xena.Xslt.Ext.Accumulator;
using Xena.Xslt.Instr;
using Xena.Xslt.Runtime;
using Xena.Xslt.Schema;
using Xena.Xslt.Streaming;
using Xena.Xslt.Tree;

namespace Xena.Xslt.Ext.Merge;

/// <summary>
/// xsl:merge (XSLT 3.0 section 15): every input sequence is evaluated, checked to be sorted (or
/// sorted with sort-before-merge), and all of them are merged into groups of items with equal merge
/// keys. With the streaming claim, the documents of a streamable merge source are read as streams
/// instead, one record at a time as the merge needs it (section 15.4).
/// </summary>
internal sealed class MergeInstruction
{
    private static readonly XdmQName Snapshot = new XdmQName(XdmConstants.NsFn, "snapshot");

    /// <summary>A compiled xsl:merge-source.</summary>
    private sealed record Source(XslElement Element, string? Name, XPathExpr Select, XPathExpr? ForEachItem, XPathExpr? ForEachSource, bool SortBeforeMerge, ValidationRequest? Validation, List<SortKeyDef> Keys, List<XdmQName> Accumulators, bool Snapshot, StreamRecordPath? RecordPath)
    {}

    /// <summary>One item of an input sequence with its merge key values.</summary>
    private sealed record KeyValuePair(IXdmItem Item, int Source, XdmAtomic[] Keys)
    {}

    /// <summary>
    /// One input sequence of the merge: the entries of a source evaluated in
    /// full, or the records of a document read as a stream, one at a time.
    /// </summary>
    private sealed class Input(Source source, int sourceIndex, SortKeyDef.Evaluated keys, XsltContext anchor, List<KeyValuePair>? entries, StreamedRun? run)
    {
        internal readonly Source source = source;
        internal readonly int sourceIndex = sourceIndex;
        internal readonly SortKeyDef.Evaluated keys = keys;
        internal readonly XsltContext anchor = anchor;
        internal readonly List<KeyValuePair>? entries = entries;
        internal readonly StreamedRun? run = run;
        internal int next;
        internal KeyValuePair? head;
    }

    private readonly XslElement element;
    private readonly List<Source> sources;
    private readonly SequenceConstructor action;

    private MergeInstruction(XslElement element, List<Source> sources, SequenceConstructor action)
    {
        this.element = element;
        this.sources = sources;
        this.action = action;
    }

    /// <summary>
    /// Compute the merge key values of one item. A key that evaluates to more
    /// than one item is reported as XTTE2230 instead of the XTTE1020 the sort key
    /// evaluation raises; every other error passes unchanged.
    /// </summary>
    private static XdmAtomic[] ComputeKeysImpl(SortKeyDef. Evaluated keys, XsltContext itemCtx)
    {
        try
        {
            return keys.ComputeKeys(itemCtx);
        }
        catch (XPathException ex)
        {
            if ("XTTE1020".Equals(ex.Code))
                throw new XPathException("XTTE2230", "A merge key evaluates to more than one item");
            throw;
        }
    }

    /// <summary>
    /// Compare two merge key tuples with the settings of the given keys. Values
    /// that are not comparable (XTDE1030 of the sort key comparison) are reported
    /// as XTTE2230.
    /// </summary>
    private static int CompareImpl(SortKeyDef. Evaluated keys, XdmAtomic[] a, XdmAtomic[] b)
    {
        try
        {
            return keys.Compare(a, b);
        }
        catch (XPathException ex)
        {
            if ("XTDE1030".Equals(ex.Code))
                throw new XPathException("XTTE2230", "Merge key values are not comparable: " + ex.Description);
            throw;
        }
    }


    private static List<ResourceUri> GetSourceUris(Source source, XsltContext ctx)
    {
        List<ResourceUri> ret = new();
        string? @base = source.Element.StaticBaseUri;
        foreach (var item in source.ForEachSource!.Evaluate(ctx))
        {
            string @ref;
            if (item is IXdmNode node)
                @ref = node.StringValue;
            else
                if (item is XdmAtomic atomic && atomic.IsStringLike)
                    @ref = atomic.StringValue;
                else
                    throw new XPathException("XPTY0004", "The for-each-source attribute of xsl:merge-source must deliver strings");
            string trimmed = FnUri.IriToUri(@ref.JavaTrim());
            try
            {
                ret.Add(ResourceUri.Of(@base != null && FnUri.IsAbsoluteUri(@base) ? FnUri.ResolveUri(trimmed, @base) : trimmed, trimmed, @base));
            }
            catch (XPathException)
            {
                throw new XPathException("FODC0005", "Invalid URI '" + trimmed + "' in xsl:merge-source");
            }
        }
        return ret;
    }


    private static List<XsltContext> GetAnchors(Source source, XsltContext ctx)
    {
        List<XsltContext> ret = new();
        if (source.ForEachItem != null)
        {
            XdmSequence items = source.ForEachItem.Evaluate(ctx);
            int size = items.Count;
            for (int i = 0; i < size; ++i)
                ret.Add(ctx.WithFocus(items.Get(i), i + 1, size));
        }
        else
            if (source.ForEachSource != null)
            {
                List<ResourceUri> uris = GetSourceUris(source, ctx);
                int size = uris.Count;
                for (int i = 0; i < size; ++i)
                {
                    string uri = uris.Get(i).AbsoluteUri;
                    IXdmNode? doc = ctx.Engine.GetDocument(ctx, uris.Get(i));
                    if (doc == null)
                        throw new XPathException("FODC0002", "Cannot retrieve the document '" + uri + "'");
                    // Validate a copy, the document itself is shared by all retrievals
                    // of its URI
                    ValidationRequest? validation = source.Validation;
                    if (validation != null && !validation.IsPreserve)
                    {
                        IXdmNode copy = NodeCopier.CopyDeep(doc.Root, true, !validation.IsStrip);
                        copy.DocumentUri = doc.Root.DocumentUri;
                        validation.Apply(copy);
                        doc = copy;
                    }
                    // Only the accumulators named in use-accumulators apply to the document
                    AccumulatorExtension.RestrictTree(ctx.Engine, doc.Root, source.Accumulators, false);
                    ret.Add(ctx.WithFocus(doc, i + 1, size));
                }
            }
            else
                ret.Add(ctx);
        return ret;
    }

    /// <summary>
    /// The attributes of the merge keys are evaluated in the context of xsl:merge; corresponding keys
    /// must agree.
    /// </summary>
    private SortKeyDef. Evaluated[] EvaluateKeys(XsltContext ctx)
    {
        int sources = this.sources.Count;
        SortKeyDef.Evaluated[] ret = new SortKeyDef.Evaluated[sources];
        for (int s = 0; s < sources; ++s)
        {
            ret[s] = SortKeyDef.Evaluate(this.sources.Get(s).Keys, ctx);
            for (int k = 0; k < ret[s].KeyCount; ++k)
                if (!ret[s].HasSameSettings(k, ret[0]))
                    throw XsltException.Locate(new XPathException("XTDE2210", "Corresponding xsl:merge-key elements have different effective attributes"), this.sources.Get(s).Keys.Get(k).Element);
        }
        return ret;
    }

    /// <summary>
    /// A streamable merge source delivers snapshots of the selected nodes (XSLT 3.0 section 15.4);
    /// fn:snapshot keeps their accumulator values.
    /// </summary>
    private static XdmSequence SnapshotImpl(XdmSequence input, XsltContext anchor)
    {
        List<XdmSequence> args = new();
        args.Add(input);
        return anchor!.Engine
            .Stylesheet
            .FunctionLibrary
            .GetFunction(Snapshot, 1)!
                                    .Impl
                                        (anchor.DynamicContext, args);
    }

    /// <summary>
    /// Create the dynamic error XTDE2220 for an input sequence that is not in the
    /// order of its merge keys, located at the xsl:merge-source.
    /// </summary>
    private static XPathException NotSorted(Source source)
    {
        return XsltException.Locate(new XPathException("XTDE2220", "The input sequence of xsl:merge-source is not sorted by its merge keys"), source.Element);
    }


    private static List<KeyValuePair> CollectEntries(Source source, int sourceCount, SortKeyDef. Evaluated keys, XsltContext anchor)
    {
        XdmSequence input = source.Select.Evaluate(anchor);
        if (source.Snapshot)
            input = SnapshotImpl(input, anchor);
        List<KeyValuePair> ret = new(input.Count);
        foreach (var item in input)
        {
            // Merge keys are evaluated with a singleton focus
            ret.Add(new KeyValuePair(item, sourceCount, ComputeKeysImpl(keys, anchor.WithFocus(item, 1, 1))));
        }
        if (source.SortBeforeMerge)
            Arith.StableSort(ret, (a, b) => CompareImpl(keys, a.Keys, b.Keys));
        else
            for (int i = 1; i < ret.Count; ++i)
                if (CompareImpl(keys, ret.Get(i - 1).Keys, ret.Get(i).Keys) > 0)
                    throw NotSorted(source);
        return ret;
    }

    /// <summary>Run the merge action for one merge group.</summary>
    private void ExecuteGroup(XsltContext @base, List<KeyValuePair> group, int position, int size, IXsltOutput @out)
    {
        int sources = this.sources.Count;
        XdmSequence.Builder items = new XdmSequence.Builder();
        List<XdmSequence.Builder> perSource = new(sources);
        for (int s = 0; s < sources; ++s)
            perSource.Add(new XdmSequence.Builder());
        foreach (var entry in group)
        {
            items.Add(entry.Item);
            perSource.Get(entry.Source).Add(entry.Item);
        }
        OrderedDictionary<string, XdmSequence> bySource = new();
        for (int s = 0; s < sources; ++s)
            if (this.sources.Get(s).Name != null)
                bySource.Put(this.sources.Get(s).Name!, perSource.Get(s).Build());
        XdmSequence.Builder keyValues = new XdmSequence.Builder();
        foreach (var key in group[0].Keys)
            if (key != null)
                keyValues.Add(key);
        XsltContext groupCtx = @base.With(MergeExtension.CurrentMergeGroup, new MergeGroup(items.Build(), bySource))
                                                                              .With(MergeExtension.CurrentMergeKey, keyValues.Build())
                                                                              .WithFocus(group[0].Item, position, size);
        this.action.Execute(groupCtx, @out);
    }

    /// <summary>
    /// Move an input to its next entry: for a stream, the snapshot of the next record, whose
    /// original is released at once.
    /// </summary>
    private static void Advance(Input input)
    {
        if (input.run == null)
        {
            input.head = input.next < input.entries!.Count ? input.entries[input.next++] : null;
            return;
        }
        var record = input.run.NextRecord();
        if (record == null)
        {
            input.head = null;
            return;
        }
        IXdmItem snapshot;
        try
        {
            snapshot = SnapshotImpl(XdmSequence.Of(record), input.anchor).Get(0);
        }
        finally
        {
            input.run.Release(record);
        }
        var entry = new KeyValuePair(snapshot, input.sourceIndex, ComputeKeysImpl(input.keys, input.anchor.WithFocus(snapshot, 1, 1)));
        if (input.head != null && CompareImpl(input.keys, input.head.Keys, entry.Keys) > 0)
            throw NotSorted(input.source);
        input.head = entry;
    }

    /// <summary>
    /// Whether the source is read as a stream: it has a record path (declared
    /// streamable under the streaming claim, with for-each-source and without
    /// sort-before-merge, see CompileSource), is not
    /// validated and only streamable accumulators apply to it.
    /// </summary>
    private static bool IsStreamed(Source source, XsltContext ctx)
    {
        return source.RecordPath != null &&
            (source.Validation == null || !source.Validation.IsValidating) &&
            AccumulatorExtension.IsStreamable(ctx.Engine.Stylesheet, source.Accumulators);
    }

    /// <summary>Read all inputs together, one entry at a time, and run the action per group.</summary>
    private void MergeInputs(List<Input> inputs, SortKeyDef.Evaluated keys, XsltContext ctx, IXsltOutput @out)
    {
        foreach (var input in inputs)
            Advance(input);
        var @base = ctx.WithState(ctx.State.WithCurrentRule(null, ctx.State.CurrentMode));
        var groups = 0;
        while (true)
        {
            KeyValuePair? min = null;
            foreach (var input in inputs)
                if (input.head != null && (min == null || CompareImpl(keys, input.head.Keys, min.Keys) < 0))
                    min = input.head;
            if (min == null)
                return;
            // The order of the stable sort: merge source, input sequence, input
            // order
            var groupKeys = min.Keys;
            List<KeyValuePair> group = new();
            foreach (var input in inputs)
                while (input.head != null && CompareImpl(keys, input.head.Keys, groupKeys) == 0)
                {
                    group.Add(input.head);
                    Advance(input);
                }
            ++groups;
            // The number of groups is not known while the inputs are read; the
            // merge action does not ask for it (StreamVerdicts.IsStreamedMerge)
            ExecuteGroup(@base, group, groups, groups, @out);
            ctx.DynamicContext.CheckInterrupt();
        }
    }

    /// <summary>
    /// The merge with its streamable merge sources read as streams (XSLT 3.0 section 15.4): every
    /// input is read one record at a time, as the merge needs the next one, so that memory holds one
    /// merge group, not the inputs. Returns <c>false</c> if a document cannot be read as a stream,
    /// before anything was executed.
    /// </summary>
    private bool ExecuteStreamed(XsltContext ctx, IXsltOutput @out)
    {
        var engine = ctx.Engine;
        var evaluated = EvaluateKeys(ctx);
        List<XdmStreamReader> readers = new();
        try
        {
            // Open every stream first: one that cannot be streamed makes the whole
            // merge run buffered
            List<List<ResourceUri>?> uris = new();
            foreach (var source in this.sources)
            {
                if (!IsStreamed(source, ctx))
                {
                    uris.Add(null);
                    continue;
                }
                var sourceUris = GetSourceUris(source, ctx);
                foreach (var uri in sourceUris)
                {
                    var reader = engine.OpenStreamedDocument(uri);
                    if (reader == null)
                        return false;
                    readers.Add(reader);
                }
                uris.Add(sourceUris);
            }
            List<Input> inputs = new();
            var readerIndex = 0;
            for (var s = 0; s < this.sources.Count; ++s)
            {
                var source = this.sources[s];
                var sourceUris = uris[s];
                if (sourceUris == null)
                {
                    foreach (var anchor in GetAnchors(source, ctx))
                        inputs.Add(new Input(source, s, evaluated[s], anchor, CollectEntries(source, s, evaluated[s], anchor), null));
                    continue;
                }
                var docs = sourceUris.Count;
                for (var i = 0; i < docs; ++i)
                {
                    var reader = readers[readerIndex++];
                    var root = reader.Document;
                    var anchor = ctx.WithFocus(root, i + 1, docs);
                    var run = new StreamedRun(reader, null);
                    // Only the accumulators named in use-accumulators apply to the
                    // document
                    AccumulatorExtension.RestrictTree(engine, root, source.Accumulators, true);
                    run.SetAccumulators(AccumulatorExtension.StartStreamed(ctx, root, source.Accumulators));
                    run.StartPull(source.RecordPath!, anchor);
                    inputs.Add(new Input(source, s, evaluated[s], anchor, null, run));
                }
            }
            StreamedRun.CountStreamedExecution("merge");
            MergeInputs(inputs, evaluated[0], ctx, @out);
            return true;
        }
        finally
        {
            foreach (var reader in readers)
                reader.Dispose();
        }
    }

    /// <summary>
    /// Run xsl:merge (XSLT 3.0 section 15). If the stream analysis classified this
    /// xsl:merge as a streamed merge and a source has a record path, the streamed
    /// run is tried first; it falls back to the buffered run only when a document
    /// cannot be opened as a stream. The buffered run evaluates the merge keys
    /// (XTDE2210 if corresponding keys differ), collects the entries of every
    /// input sequence of every merge source (sorted with sort-before-merge,
    /// otherwise checked: XTDE2220), sorts all of them stably by the keys of the
    /// first source (so equal keys keep merge source, input sequence and input
    /// order), splits them into groups of equal keys and runs the merge action
    /// once per group, with the group's first item as context item, the group
    /// number as position and the number of groups as size. The current template
    /// rule is cleared for the action.
    /// </summary>
    private void ExecuteImpl(XsltContext ctx, IXsltOutput @out)
    {
        // With the streaming claim: the streamable merge sources as streams
        var verdicts = ctx.Engine.Stylesheet.StreamVerdicts;
        if (this.sources.Exists(x => x.RecordPath != null) &&
            verdicts != null &&
            verdicts.IsStreamedMerge(this.element) &&
            ExecuteStreamed(ctx, @out))
            return;

        int sources = this.sources.Count;
        SortKeyDef.Evaluated[] evaluated = EvaluateKeys(ctx);
        List<KeyValuePair> all = new();
        for (int s = 0; s < sources; ++s)
        {
            Source source = this.sources.Get(s);
            foreach (var anchor in GetAnchors(source, ctx))
                all.AddAll(CollectEntries(source, s, evaluated[s], anchor));
            ctx.DynamicContext.CheckInterrupt();
        }

        // Stable: items with equal keys stay in merge source and input order
        SortKeyDef.Evaluated keys = evaluated[0];
        Arith.StableSort(all, (a, b) => CompareImpl(keys, a.Keys, b.Keys));

        List<List<KeyValuePair>> groups = new();
        List<KeyValuePair>? cur = null;
        foreach (var entry in all)
        {
            if (cur == null || CompareImpl(keys, cur[0].Keys, entry.Keys) != 0)
            {
                cur = new();
                groups.Add(cur);
            }
            cur.Add(entry);
        }

        XsltContext @base = ctx.WithState(ctx.State.WithCurrentRule(null, ctx.State.CurrentMode));
        int groupsCount = groups.Count;
        for (int g = 0; g < groupsCount; ++g)
            ExecuteGroup(@base, groups.Get(g), g + 1, groupsCount, @out);
    }

    /// <summary>
    /// Compile one xsl:merge-source (XSLT 3.0 section 15.3) with its
    /// xsl:merge-key children (section 15.5). The streamable flag is only taken
    /// when the streaming claim is on; a record path for reading as a stream is
    /// derived from the select expression only for a streamable source with
    /// for-each-source and without sort-before-merge.
    /// </summary>
    private static Source CompileSource(CompileContext ctx, XslElement el)
    {
        if (el.HasAttr("for-each-item") && el.HasAttr("for-each-source"))
            throw XsltException.At(el, "XTSE3195", "xsl:merge-source must not have both for-each-item and for-each-source");
        string? name = el.GetAttr("name");
        if (name != null && !XsltNames.IsNCName(name.JavaTrim()))
            throw XsltException.At(el, "XTSE0020", "The name '" + name + "' of xsl:merge-source is not an NCName");
        foreach (var attr in new string[] { "sort-before-merge", "streamable" })
        {
            string? s = el.GetAttr(attr);
            if (s != null && !XsltNames.IsXsltBooleanLexical(s))
                throw XsltException.At(el, "XTSE0020", attr + "='" + s + "' is not a valid boolean");
        }
        string? validationText = el.GetAttr("validation");
        bool schemaAware = ctx.Stylesheet.IsSchemaAware;
        if (validationText != null)
        {
            string s = validationText.JavaTrim();
            if (("strict".Equals(s) || "lax".Equals(s)) && !schemaAware)
                throw XsltException.At(el, "XTSE1660", "validation='" + s + "' requires a schema-aware processor");
            if (!"preserve".Equals(s) && !"strip".Equals(s) && !"strict".Equals(s) && !"lax".Equals(s))
                throw XsltException.At(el, "XTSE0020", "validation='" + validationText + "' is not a valid value");
        }
        if (el.HasAttr("type") && !schemaAware)
            throw XsltException.At(el, "XTSE1660", "The type attribute requires a schema-aware processor");
        ValidationRequest? validation = ValidationRequest.Compile(ctx, el, ValidationRequest.Kind.SourceDocument);
        List<SortKeyDef> keys = new();
        foreach (var child in el.ElementChildren)
        {
            if (!child.IsXsl("merge-key"))
                throw XsltException.At(child, "XTSE0010", "xsl:merge-source may only contain xsl:merge-key elements");
            keys.Add(SortKeyDef.Compile(ctx, child));
        }
        if (keys.IsEmpty)
            throw XsltException.At(el, "XTSE0010", "xsl:merge-source requires at least one xsl:merge-key");
        string? sortBeforeText = el.GetAttr("sort-before-merge");
        bool sortBeforeFlag = sortBeforeText != null && XsltNames.IsXsltTrue(sortBeforeText);
        XPathExpr select = ctx.CompileRequiredExpression(el, "select");
        XPathExpr? forEachSource = ctx.CompileOptionalExpression(el, "for-each-source");
        bool streamableFlag = XsltNames.IsXsltTrue(el.GetAttr("streamable")) && ctx.Compiler.Options.IsStreamingClaim;
        // Read as a stream: the records of the documents of for-each-source
        StreamRecordPath? recordPath = streamableFlag && forEachSource != null && !sortBeforeFlag ? StreamRecordPath.Of(select) : null;
        return new Source(el, name == null ? null : name.JavaTrim(), select, ctx.CompileOptionalExpression(el, "for-each-item"), forEachSource, sortBeforeFlag, validation, keys, AccumulatorExtension.RegisterUseAccumulators(ctx, el), streamableFlag, recordPath);
    }

    /// <summary>
    /// The static part of XTDE2210: corresponding merge keys must agree in the presence of lang,
    /// order, collation, case-order and data-type, and in the values of those written without
    /// attribute value templates.
    /// </summary>
    private static void CheckCorrespondingKeys(XslElement first, XslElement other)
    {
        foreach (var attr in new string[] { "lang", "order", "collation", "case-order", "data-type" })
        {
            string? s1 = first.GetAttr(attr);
            string? s2 = other.GetAttr(attr);
            if (s1 == null && s2 == null)
                continue;
            if (s1 == null || s2 == null)
                throw XsltException.At(other, "XTDE2210", "Corresponding xsl:merge-key elements differ in the presence of " + attr);
            if (s1.IndexOf('{') >= 0 || s2.IndexOf('{') >= 0)
                continue;
            s1 = s1.JavaTrim();
            s2 = s2.JavaTrim();
            if ("collation".Equals(attr))
            {
                s1 = CollationRegistry.ResolveUri(s1, first.StaticBaseUri);
                s2 = CollationRegistry.ResolveUri(s2, other.StaticBaseUri);
            }
            if (!s1.Equals(s2))
                throw XsltException.At(other, "XTDE2210", "Corresponding xsl:merge-key elements have different values for " + attr);
        }
    }

    /// <summary>Compile an xsl:merge element.</summary>
    public static IInstruction Compile(CompileContext ctx, XslElement el)
    {
        List<Source> sources = new();
        SequenceConstructor? action = null;
        HashSet<string> names = new();
        foreach (var child in el.ElementChildren)
        {
            if (child.IsXsl("merge-source"))
            {
                if (action != null)
                    throw XsltException.At(child, "XTSE0010", "xsl:merge-source must precede xsl:merge-action");
                Source source = CompileSource(ctx, child);
                if (source.Name != null && !names.Add(source.Name))
                    throw XsltException.At(child, "XTSE3190", "Duplicate xsl:merge-source name '" + source.Name + "'");
                if (sources.IsNotEmpty && sources[0].Keys.Count != source.Keys.Count)
                    throw XsltException.At(child, "XTSE2200", "All xsl:merge-source elements must have the same number of xsl:merge-key children");
                sources.Add(source);
            }
            else
                if (child.IsXsl("merge-action"))
                {
                    if (action != null)
                        throw XsltException.At(child, "XTSE0010", "xsl:merge allows only one xsl:merge-action");
                    action = ctx.CompileContent(child);
                }
                else
                    if (child.IsXsl("fallback"))
                    {
                        if (action == null)
                            throw XsltException.At(child, "XTSE0010", "xsl:fallback may only follow xsl:merge-action");
                    }
                    else
                        throw XsltException.At(child, "XTSE0010", "xsl:" + child.LocalName + " is not allowed in xsl:merge");
        }
        if (sources.IsEmpty)
            throw XsltException.At(el, "XTSE0010", "xsl:merge requires at least one xsl:merge-source");
        if (action == null)
            throw XsltException.At(el, "XTSE0010", "xsl:merge requires an xsl:merge-action");
        for (int s = 1; s < sources.Count; ++s)
            for (int k = 0; k < sources.Get(s).Keys.Count; ++k)
                CheckCorrespondingKeys(sources[0].Keys.Get(k).Element, sources.Get(s).Keys.Get(k).Element);
        MergeInstruction instr = new MergeInstruction(el, sources, action);
        return new CompiledInstruction(el, instr.ExecuteImpl);
    }
}
