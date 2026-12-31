// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using Xena.Xslt.Compile;
using Xena.Xslt.Model;
using Xena.Xslt.Runtime;
using Xena.Xslt.Tree;
using Xena.Xslt.Util;

namespace Xena.Xslt.Streaming;

/// <summary>
/// The streamed branch of an instruction that can consume the records of a
/// streamed document (<code>xsl:for-each</code>,
/// <code>xsl:apply-templates</code>, <code>xsl:copy-of</code>,
/// <code>xsl:iterate</code>, <code>xsl:for-each-group</code>,
/// <code>xsl:fork</code>). The instruction creates it at compile time and asks
/// it first at run time: if a StreamedRun names the instruction as its
/// consumer, the records are read from the stream and handed to the per-item
/// code of the instruction (StreamHandlerFactory); otherwise the
/// instruction runs buffered as always.
/// <para/>
/// An <code>xsl:fork</code> consumes when each of its prongs is an
/// <code>xsl:sequence</code> made of one consuming instruction (or the fork is
/// one <code>xsl:for-each-group</code>) and no record path selects nodes
/// within the records of another: every prong gets the records of its path in
/// the same pass, writes its result into its own buffer, and the buffers are
/// concatenated in prong order at the end (XSLT 3.0 section 16). Memory grows
/// with the results of the prongs, not with the input. A port of go-xslt's
/// <code>stream_fork.go</code>, which requires one record path for all prongs.
/// </summary>
internal sealed class StreamConsumer
{
    // Key of the compile-time map of the instructions that have a streamed
    // branch
    private static readonly object ExtensionKey = typeof (StreamConsumer);

    private readonly XslElement element;
    // One path and handler factory per population; several for xsl:fork
    private readonly List<StreamRecordPath> paths;
    private readonly List<StreamHandlerFactory> factories;
    private readonly bool fork;

    private StreamConsumer(XslElement element, List<StreamRecordPath> paths, List<StreamHandlerFactory> factories, bool fork)
    {
        this.element = element;
        this.paths = paths;
        this.factories = factories;
        this.fork = fork;
    }

    /// <summary>
    /// Run the instruction over the records of the live stream, if it is the
    /// consumer of the innermost live run.
    /// </summary>
    public bool Drive(XsltContext ctx, IXsltOutput @out)
    {
        var run = StreamedRun.GetActive(ctx.Engine);
        if (run == null || run.Consumer != this.element || run.IsDriven)
            return false;
        if (!this.fork)
        {
            run.Drive(this.paths, [this.factories[0](ctx, @out, run)], ctx, this.element.LocalName);
            return true;
        }
        // Each prong writes into its own buffer
        List<BufferedOutput> buffers = new();
        List<IStreamRecordHandler> handlers = new();
        foreach (var factory in this.factories)
        {
            BufferedOutput buffer = new BufferedOutput();
            buffers.Add(buffer);
            handlers.Add(factory(ctx, buffer, run));
        }
        run.Drive(this.paths, handlers, ctx, this.element.LocalName);
        foreach (var buffer in buffers)
            buffer.ReplayAll(@out);
        return true;
    }



    private static Dictionary<XslElement, StreamConsumer> GetMap(CompiledStylesheet sheet)
    {
        var ret = (Dictionary<XslElement, StreamConsumer>?)sheet.GetExtensionData(ExtensionKey);
        if (ret == null)
        {
            ret = new(ReferenceEqualityComparer.Instance);
            sheet.PutExtensionData(ExtensionKey, ret);
        }
        return ret;
    }

    /// <summary>Create the streamed branch of a consuming instruction.</summary>
    public static StreamConsumer? Create(CompileContext ctx, XslElement el, XPathExpr? select, StreamHandlerFactory factory)
    {
        if (!ctx.Compiler.Options.IsStreamingClaim)
            return null;
        var path = StreamRecordPath.Of(select);
        if (path == null)
            return null;
        StreamConsumer ret = new StreamConsumer(el, [path], [factory], false);
        GetMap(ctx.Stylesheet).Put(el, ret);
        return ret;
    }


    private static XslElement? GetProngConsumer(XslElement prong)
    {
        if (prong.HasAttr("select"))
            return null;
        XslElement? ret = null;
        foreach (var node in prong.Children)
        {
            if (node is XslText text)
            {
                if (text.IsWhitespaceOnly && !text.IsXmlSpacePreserve)
                    continue;
                return null;
            }
            if (node is XslElement child)
            {
                if (ret != null)
                    return null;
                ret = child;
            }
        }
        return ret;
    }

    /// <summary>
    /// Create the streamed branch of an xsl:fork, after its content was
    /// compiled.
    /// </summary>
    public static StreamConsumer? CreateFork(CompileContext ctx, XslElement el)
    {
        if (!ctx.Compiler.Options.IsStreamingClaim)
            return null;
        Dictionary<XslElement, StreamConsumer> map = GetMap(ctx.Stylesheet);
        List<StreamRecordPath> paths = new();
        List<StreamHandlerFactory> factories = new();
        foreach (var node in el.Children)
        {
            if (node is XslText text)
            {
                if (text.IsWhitespaceOnly && !text.IsXmlSpacePreserve)
                    continue;
                return null;
            }
            XslElement child = (XslElement)node;
            if (child.IsXsl("fallback"))
                continue;
            XslElement? consumer;
            if (child.IsXsl("for-each-group"))
                consumer = child;
            else
                if (child.IsXsl("sequence"))
                    consumer = GetProngConsumer(child);
                else
                    return null;
            var prong = consumer == null ? null : map.Get(consumer);
            if (prong == null || prong.fork)
                return null;
            paths.AddAll(prong.paths);
            factories.AddAll(prong.factories);
        }
        if (paths.IsEmpty)
            return null;
        for (int i = 0; i < paths.Count; ++i)
            for (int j = i + 1; j < paths.Count; ++j)
                if (paths.Get(i).IsNestedWith(paths.Get(j)))
                    return null;
        StreamConsumer ret = new StreamConsumer(el, paths, factories, true);
        map.Put(el, ret);
        return ret;
    }

    /// <summary>Check whether an instruction was compiled with a streamed branch.</summary>
    public static bool IsConsumer(CompiledStylesheet sheet, XslElement el)
    {
        return sheet.GetExtensionData(ExtensionKey) is Dictionary<XslElement, StreamConsumer> consumers && consumers.ContainsKey(el);
    }
}
