// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Xml;
using Xena.XPath;
using Xena.XPath.Xdm;
using Xena.Xslt.Runtime;
using Xena.Xslt.Tree;
using Xena.Xslt.Util;

namespace Xena.Xslt.Streaming;

/// <summary>
/// The live state of one streamed document: the reader, the instruction that
/// consumes the records, and the accumulators computed while reading. A port of
/// go-xslt's <code>strbRun</code> (<code>internal/xslt/stream_exec.go</code>).
/// <para/>
/// The host (a streamable <code>xsl:source-document</code>, or the initial
/// template rule of a streamable mode) pushes the run and executes its
/// sequence constructor unchanged, with the live document node as context item.
/// The consumer named by the run (StreamConsumer) then drives the
/// reader: each record (a node selected by a record path) is read in full,
/// handed to the unchanged evaluator, and dropped; everything off the record
/// paths is skipped without being built. Peak memory is the ancestor spine plus
/// one record, plus what a handler retains (an open group). Several record
/// paths are read in the same pass (the prongs of <code>xsl:fork</code>).
/// <para/>
/// A streamed <code>xsl:merge-source</code> reads its records one at a time
/// instead (XsltContext),
/// <c>NextRecord</c>), as the merge needs them.
/// </summary>
internal sealed class StreamedRun
{
    private static readonly object RunDataKey = new object();
    private static long streamedRuns;
    private static readonly ConcurrentDictionary<string, StrongBox<long>> StreamedByKind = new();

    private readonly XdmStreamReader reader;
    private readonly XslElement? consumer;
    private IStreamAccumulators? accumulators;
    private bool driven;

    // The cursor over the records
    private List<StreamRecordPath>? paths;
    private XsltContext? pathContext;
    // How much of each record path the open element chain matches
    private int[] onPath = [];
    // Which paths selected the record last returned
    private bool[] matched = [];
    // The records still held (by the driver and retaining handlers)
    private readonly Dictionary<IXdmNode, int[]> holds = new(ReferenceEqualityComparer.Instance);
    // The ancestors of held records, with the number of held records below
    private readonly Dictionary<IXdmNode, int[]> ancestorHolds = new(ReferenceEqualityComparer.Instance);
    // Completed ancestors of held records, dropped when the last one is released
    private readonly HashSet<IXdmNode> exitedHeld = new(ReferenceEqualityComparer.Instance);

    /// <summary>Constructor.</summary>
    public StreamedRun(XdmStreamReader reader, XslElement? consumer)
    {
        this.reader = reader;
        this.consumer = consumer;
    }

    /// <summary>Set the accumulators of this run.</summary>
    public void SetAccumulators(IStreamAccumulators? accumulators)
    {
        this.accumulators = accumulators;
    }


    private static Stack<StreamedRun> GetStack(Engine engine)
    {
        return engine.GetRunData(RunDataKey, () => new Stack<StreamedRun>());
    }

    /// <summary>Get the innermost live run of an engine.</summary>
    public static StreamedRun? GetActive(Engine engine)
    {
        return GetStack(engine).TryPeek(out var ret) ? ret : null;
    }

    /// <summary>
    /// Make this run the innermost live run of the engine. Pair with
    /// <c>Pop</c> in a finally block.
    /// </summary>
    public void Push(Engine engine)
    {
        GetStack(engine).Push(this);
    }

    /// <summary>
    /// Remove this run from the stack of live runs of the engine, if it is the
    /// innermost one. Otherwise (it was not pushed, or was already popped)
    /// nothing happens.
    /// </summary>
    public void Pop(Engine engine)
    {
        Stack<StreamedRun> stack = GetStack(engine);
        if (stack.TryPeek(out var top) && top == this)
            stack.Pop();
    }

    /// <summary>Get the number of streamed runs in this process.</summary>
    public static long StreamedRunCount => Interlocked.Read(ref streamedRuns);

    /// <summary>
    /// Get the number of streamed runs of one kind of consuming instruction in
    /// this process.
    /// </summary>
    public static long GetStreamedCount(string kind)
    {
        return StreamedByKind.TryGetValue(kind, out var count) ? Interlocked.Read(ref count.Value) : 0;
    }

    /// <summary>
    /// Count one streamed execution, for <see cref="StreamedRunCount"/> and
    /// <see cref="GetStreamedCount(string)"/>. Called by the streamed run
    /// and by an instruction that reads streams record by record.
    /// </summary>
    public static void CountStreamedExecution(string kind)
    {
        Interlocked.Increment(ref streamedRuns);
        Interlocked.Increment(ref StreamedByKind.GetOrAdd(kind, _ => new StrongBox<long>()).Value);
    }

    /// <summary>Check whether a node belongs to a streamed document.</summary>
    public static bool IsStreamedNode(IXdmNode? node)
    {
        return node != null && node.Root is XdmDocumentNode doc && doc.IsStreamed;
    }

    /// <summary>Get the stream reader of this run.</summary>
    public XdmStreamReader Reader => this.reader;

    /// <summary>Get the instruction that consumes the records.</summary>
    public XslElement? Consumer => this.consumer;

    /// <summary>Check whether the consumer has read the document.</summary>
    public bool IsDriven => this.driven;


    private static XPathException ReadError(Exception ex)
    {
        return new XPathException("FODC0002", "The streamed document cannot be read: " + ex.Message);
    }

    /// <summary>
    /// Read on until the end tag of a record, keeping everything inside it, and
    /// compute the accumulators of the nodes read.
    /// </summary>
    private void CaptureTo(IXdmNode record)
    {
        while (true)
        {
            XdmStreamReader.Event @event = this.reader.Next();
            if (@event == XdmStreamReader.Event.End)
                throw new XmlException("Unexpected end of document inside a record");
            IXdmNode node = this.reader.Node;
            if (this.accumulators != null)
            {
                if (@event != XdmStreamReader.Event.Exit)
                    this.accumulators.Enter(node);
                if (@event != XdmStreamReader.Event.Enter)
                    this.accumulators.Exit(node);
            }
            if (@event == XdmStreamReader.Event.Exit && node == record)
                return;
        }
    }

    /// <summary>Drop a completed node, with its accumulator values.</summary>
    private void DropImpl(IXdmNode node)
    {
        if (this.accumulators != null)
            this.accumulators.Forget(node);
        this.reader.Drop(node);
    }

    /// <summary>Drop a completed node, unless a held record is below it.</summary>
    private void DropOrKeep(IXdmNode node)
    {
        if (this.ancestorHolds.ContainsKey(node))
            this.exitedHeld.Add(node);
        else
            DropImpl(node);
    }

    /// <summary>
    /// Set up the cursor over the records of the given paths, with no element
    /// on any path yet, and mark the run as driven: the document of a run is
    /// read once only, either by String)
    /// or with XsltContext).
    /// </summary>
    private void StartCursor(List<StreamRecordPath> paths, XsltContext pathContext)
    {
        if (this.driven)
            throw new InvalidOperationException("The streamed document was already consumed");
        this.driven = true;
        this.paths = paths;
        this.pathContext = pathContext;
        this.onPath = new int[paths.Count];
        this.matched = new bool[paths.Count];
    }

    /// <summary>Apply the predicates of the last step to a candidate record.</summary>
    private bool FilterRecord(IXdmNode node)
    {
        bool ret = false;
        for (int i = 0; i < this.matched.Length; ++i)
            if (this.matched[i])
            {
                var path = this.paths![i];
                int last = path.Length - 1;
                if (path.HasPredicates(last) && !path.AcceptsPredicates(last, node, this.pathContext!))
                    this.matched[i] = false;
                else
                    ret = true;
            }
        return ret;
    }

    /// <summary>
    /// Read on to the next record of any path. Which paths selected it is in
    ///.m_aMatched.
    /// </summary>
    private IXdmNode? NextImpl()
    {
        var pathList = this.paths!;
        var paths = pathList.Count;
        while (true)
        {
            XdmStreamReader.Event @event = this.reader.Next();
            IXdmNode node = this.reader.Node;
            if (@event == XdmStreamReader.Event.End)
            {
                if (this.accumulators != null)
                    this.accumulators.Exit(node);
                return null;
            }
            int depth = this.reader.Depth;
            switch (@event)
            {
                case XdmStreamReader.Event.Enter:
                {
                    if (this.accumulators != null)
                        this.accumulators.Enter(node);
                    bool isRecord = false;
                    bool deeper = false;
                    for (int i = 0; i < paths; ++i)
                    {
                        this.matched[i] = false;
                        var path = this.paths![i];
                        int length = path.Length;
                        if (depth <= length && this.onPath[i] == depth - 1 && path.Matches(depth - 1, node))
                        {
                            if (depth < length)
                            {
                                // Motionless: the start tag decides
                                if (!path.HasPredicates(depth - 1) || path.AcceptsPredicates(depth - 1, node, this.pathContext!))
                                {
                                    this.onPath[i] = depth;
                                    deeper = true;
                                }
                            }
                            else
                            {
                                this.matched[i] = true;
                                isRecord = true;
                            }
                        }
                    }
                    if (isRecord && deeper)
                        throw new InvalidOperationException("A record of one path contains records of another");
                    if (isRecord)
                    {
                        // A record: read it to its end tag
                        CaptureTo(node);
                        if (FilterRecord(node))
                            return node;
                        DropImpl(node);
                    }
                    else
                        if (!deeper && this.accumulators == null)
                        {
                            // Off the record paths nothing can be a record
                            this.reader.SkipSubtree();
                        }
                    // With accumulators every node must be seen: the subtree is read
                    // and each node dropped when it is complete
                    break;
                }
                case XdmStreamReader.Event.Exit:
                    if (this.accumulators != null)
                        this.accumulators.Exit(node);
                    for (int i = 0; i < paths; ++i)
                        if (this.onPath[i] == depth)
                            this.onPath[i] = depth - 1;
                    DropOrKeep(node);
                    break;
                case XdmStreamReader.Event.Leaf:
                {
                    if (this.accumulators != null)
                    {
                        this.accumulators.Enter(node);
                        this.accumulators.Exit(node);
                    }
                    bool isRecord = false;
                    for (int i = 0; i < paths; ++i)
                    {
                        var path = this.paths![i];
                        this.matched[i] = depth == path.Length &&
                            this.onPath[i] == depth - 1 &&
                            path.Matches(depth - 1, node);
                        isRecord |= this.matched[i];
                    }
                    if (isRecord && FilterRecord(node))
                        return node;
                    DropImpl(node);
                    break;
                }
                default:
                    break;
            }
        }
    }

    /// <summary>
    /// Hold a record: it and its ancestors stay linked, with their accumulator
    /// values, until.release(IXdmNode) was called as often.
    /// </summary>
    private void Hold(IXdmNode record, int holds)
    {
        this.holds.Put(record, new int[] { holds });
        for (IXdmNode? cur = record.Parent; cur != null; cur = cur.Parent)
            this.ancestorHolds.ComputeIfAbsent(cur, k => new int[1])[0]++;
    }

    /// <summary>
    /// Release a record returned by.nextRecord() or retained by a
    /// handler. When nothing holds it any more, it is dropped, and so are its
    /// completed ancestors that hold no other record.
    /// </summary>
    public void Release(IXdmNode record)
    {
        var count = this.holds.Get(record);
        if (count != null && --count[0] > 0)
            return;
        this.holds.Remove(record);
        if (count == null)
        {
            DropImpl(record);
            return;
        }
        // The ancestors, bottom-up, before the record is detached
        List<IXdmNode> free = new();
        for (IXdmNode? cur = record.Parent; cur != null; cur = cur.Parent)
        {
            var below = this.ancestorHolds.Get(cur);
            if (below != null && --below[0] == 0)
            {
                this.ancestorHolds.Remove(cur);
                if (this.exitedHeld.Remove(cur))
                    free.Add(cur);
            }
        }
        DropImpl(record);
        foreach (var ancestor in free)
            DropImpl(ancestor);
    }

    /// <summary>
    /// Read the document and hand every record of each path to the handler of
    /// that path, in document order. Called once, by the consumer.
    /// </summary>
    public void Drive(List<StreamRecordPath> paths, List<IStreamRecordHandler> handlers, XsltContext pathContext, string kind)
    {
        StartCursor(paths, pathContext);
        CountStreamedExecution(kind);
        int handlersCount = handlers.Count;
        int[] positions = new int[handlersCount];
        try
        {
            while (true)
            {
                var record = NextImpl();
                if (record == null)
                    break;
                // The driver holds the record while the handlers see it, so that a
                // handler can release it at once
                int holds = 1;
                for (int i = 0; i < handlersCount; ++i)
                    if (this.matched[i] && !handlers.Get(i).IsDone && handlers.Get(i).IsRetaining)
                        holds++;
                Hold(record, holds);
                bool allDone = true;
                for (int i = 0; i < handlersCount; ++i)
                {
                    IStreamRecordHandler handler = handlers.Get(i);
                    if (this.matched[i] && !handler.IsDone)
                        handler.Handle(record, ++positions[i]);
                    allDone &= handler.IsDone;
                }
                Release(record);
                // Every handler has stopped (xsl:break): the rest is not read
                if (allDone)
                    return;
            }
            foreach (var handler in handlers)
                if (!handler.IsDone)
                    handler.Complete();
        }
        catch (Exception ex) when (ex is XmlException or IOException)
        {
            throw ReadError(ex);
        }
    }

    /// <summary>
    /// Start reading the records of one path one at a time, with
    /// <c>NextRecord</c>.
    /// </summary>
    public void StartPull(StreamRecordPath path, XsltContext pathContext)
    {
        StartCursor([path], pathContext);
    }

    /// <summary>
    /// Read the next record of a run started with
    /// XsltContext).
    /// </summary>
    public IXdmNode? NextRecord()
    {
        if (this.paths == null)
            throw new InvalidOperationException("StartPull was not called");
        try
        {
            return NextImpl();
        }
        catch (Exception ex) when (ex is XmlException or IOException)
        {
            throw ReadError(ex);
        }
    }
}
