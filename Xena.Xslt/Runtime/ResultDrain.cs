// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using System.Xml;
using Xena.XPath;
using Xena.XPath.Serialize;
using Xena.XPath.Value;
using Xena.XPath.Xdm;

namespace Xena.Xslt.Runtime;

/// <summary>
/// Writes the principal result tree while it is built and releases every part
/// that can no longer change, so that the memory used does not grow with the
/// size of the result. The parts go to a serializer or, for a SAX result, to a
/// content handler (IResultDrainSink).
///
/// The engine builds elements bottom-up: an instruction creates the element,
/// fills it through its own ContentOutput and appends it to the
/// enclosing output when it is complete. The elements under construction form
/// a chain from the document node down to the innermost one (the levels here),
/// each detached from its parent until it is complete. Only the innermost level
/// receives content. A level is committed (its start tag written) when it gets
/// its first child or a child level: XTDE0410 forbids attributes and namespaces
/// after that, so the start tag is final. Of the children of the innermost
/// committed level all but the last are written and detached as they arrive
/// (the last may be a text node that still grows); when a child level is
/// opened, all children before it are. When a committed level is complete, its
/// remaining children and its end tag are written. An element whose
/// instruction changes its content after it was added (inherit-namespaces="no",
/// validation) is no level: it is built in full and written as one node, like
/// everything constructed in a temporary output (variables, xsl:try,
/// xsl:where-populated and others).
///
/// Serialization errors are raised at the end, as in the serialization of a
/// complete tree, so that a dynamic error later in the run takes precedence;
/// nothing is written after the first one.
/// </summary>
public sealed class ResultDrain
{
    private static long DrainedRuns;

    /// <summary>An element (or the document node) under construction.</summary>
    private sealed class Level
    {
        internal readonly ContentOutput content;
        internal bool committed;

        internal Level(ContentOutput content)
        {
            this.content = content;
        }
    }

    /// <summary>Writes through the incremental serializer.</summary>
    private sealed class SerializerSink : IResultDrainSink
    {
        private readonly XdmIncrementalSerializer serializer;

        internal SerializerSink(XdmIncrementalSerializer serializer)
        {
            this.serializer = serializer;
        }

        public void WriteNode(IXdmNode node)
        {
            this.serializer.WriteNode(node);
        }

        public void StartElement(IXdmNode element)
        {
            this.serializer.StartElement(element);
        }

        public void EndElement()
        {
            this.serializer.EndElement();
        }

        public void Finish()
        {
            this.serializer.Finish();
        }

        public void Flush()
        {
            this.serializer.Flush();
        }
    }

    private readonly SerializationParams @params;
    private readonly IResultDrainSink sink;
    private readonly bool text;
    private readonly bool html;
    private readonly ContentOutput document;
    private readonly List<Level> levels = new();
    // The level whose element is being appended to its parent
    private Level closing;
    private XPathException error;

    private ResultDrain(SerializationParams? @params, IResultDrainSink sink, string? baseUri)
    {
        this.@params = @params;
        this.sink = sink;
        this.text = @params != null && SerializationParams.MethodText.Equals(@params.Method);
        this.html = @params != null && SerializationParams.MethodHtml.Equals(@params.Method);
        IXdmNode document = IXdmNode.CreateDocument();
        if (baseUri != null)
            document.BaseUri = baseUri;
        this.document = new ContentOutput(document, this);
        Level docLevel = new Level(this.document);
        docLevel.committed = true;
        this.levels.Add(docLevel);
        Interlocked.Increment(ref DrainedRuns);
    }

    /// <summary>Create a drain that serializes the result.</summary>
    internal static ResultDrain CreateSerializing(SerializationParams @params, TextWriter writer)
    {
        return new ResultDrain(@params, new SerializerSink(new XdmIncrementalSerializer(@params, writer)), null);
    }

    /// <summary>
    /// Create a drain that passes the result to a SAX content handler, with the
    /// events com.helger.phoxtrot.xdm.bridge.XdmToSax gives for the
    /// complete result tree: the namespace fixup runs as for the xml method, the
    /// serialization checks do not (no serialization happens). The document is
    /// started at once.
    /// </summary>
    internal static ResultDrain CreateXmlWriter(XmlWriter writer, string? baseUri)
    {
        return new ResultDrain(null, new XmlWriterResultSink(writer), baseUri);
    }

    /// <summary>Get the number of drained runs.</summary>
    public static long DrainedRunCount => Interlocked.Read(ref DrainedRuns);

    internal static bool IsNormalizationError(IXdmItem item)
    {
        return (item is IXdmNode node && (node.IsAttribute || node.Kind == XdmNodeKind.Namespace)) ||
            item is XdmMap ||
            item is IXdmFunction;
    }


    internal IXsltOutput Output => this.document;

    private Level GetInnermost()
    {
        return this.levels.LastOrNull;
    }

    /// <summary>
    /// Serialise one complete node (with its subtree) of the result. Unless the
    /// output method is text, the namespace fixup runs on it first; for the html
    /// method the content checks of SerializationChecks run on the whole
    /// subtree. A serialisation error is recorded, not thrown (it is raised by
    /// .finish()); after the first error nothing more is written.
    /// </summary>
    private void Write(IXdmNode node)
    {
        if (this.error != null)
            return;
        try
        {
            if (!this.text)
                NamespaceFixup.FixNamespaces(node);
            if (this.html)
                SerializationChecks.CheckHtmlContent(this.@params, node, true);
            this.sink.WriteNode(node);
        }
        catch (XPathException ex)
        {
            this.error = ex;
        }
    }

    /// <summary>
    /// Commit a level: mark it committed and write the start tag of its element,
    /// after the namespace fixup of that element alone (not for the text method)
    /// and the html checks of the element itself. Does nothing for a level that
    /// is already committed; after an earlier error the level is only marked.
    /// A serialisation error is recorded as in ._write(IXdmNode).
    /// </summary>
    private void Commit(Level level)
    {
        if (level.committed)
            return;
        level.committed = true;
        if (this.error != null)
            return;
        IXdmNode element = level.content.Parent;
        try
        {
            if (!this.text)
                NamespaceFixup.FixElement(element);
            if (this.html)
                SerializationChecks.CheckHtmlContent(this.@params, element, false);
            this.sink.StartElement(element);
        }
        catch (XPathException ex)
        {
            this.error = ex;
        }
    }

    /// <summary>
    /// Write the end tag of the innermost started element, unless an error was
    /// recorded (which it records in the same way).
    /// </summary>
    private void EndElementImpl()
    {
        if (this.error != null)
            return;
        try
        {
            this.sink.EndElement();
        }
        catch (XPathException ex)
        {
            this.error = ex;
        }
    }

    /// <summary>Write and detach the children of a level, all or all but the last.</summary>
    private void WriteChildren(Level level, bool all)
    {
        IXdmNode parent = level.content.Parent;
        int keep = all ? 0 : 1;
        while (parent.ChildCount > keep)
        {
            IXdmNode child = parent.GetChildAtIndex(0);
            Write(child);
            parent.RemoveChild(child);
        }
        if (all)
            level.content.ForgetLastText();
    }

    /// <summary>
    /// An instruction starts an element that it appends to the innermost level
    /// when complete.
    /// </summary>
    internal ContentOutput? OpenElement(ContentOutput parent, IXdmNode element)
    {
        Level innermost = GetInnermost();
        if (innermost.content != parent || this.closing != null)
            return null;
        // Nothing else is appended to the parent before the element
        Commit(innermost);
        WriteChildren(innermost, true);
        ContentOutput ret = new ContentOutput(element, this);
        this.levels.Add(new Level(ret));
        return ret;
    }

    /// <summary>Called before content is appended to a level.</summary>
    internal bool BeforeAppend(ContentOutput content, IXdmItem? item)
    {
        if (content == this.document && item != null && IsNormalizationError(item))
        {
            // Raised at the end, as when the complete result is normalised
            if (this.error == null)
                this.error = new XPathException("SENR0001", "The principal result contains an attribute or namespace node, a map or a function");
            return false;
        }
        Level innermost = GetInnermost();
        if (innermost.content == content)
            return true;
        int levels = this.levels.Count;
        if (levels >= 2 && this.levels.Get(levels - 2).content == content && item == innermost.content.Parent)
        {
            // The innermost element is complete
            this.closing = this.levels.RemoveLastOrNull();
            return true;
        }
        throw new InvalidOperationException("The principal result is not built in the order its incremental serialization relies on");
    }

    /// <summary>Called after content was appended to the innermost level.</summary>
    internal void AfterAppend(ContentOutput content)
    {
        Level innermost = GetInnermost();
        if (innermost.content != content)
            throw new InvalidOperationException("Content was appended to an element that is not the innermost one under construction");
        IXdmNode parent = innermost.content.Parent;
        Level closed = this.closing;
        if (closed != null)
        {
            this.closing = null;
            if (closed.committed)
            {
                // Its start tag is written: the rest follows, and it is released
                IXdmNode element = closed.content.Parent;
                if (parent.ChildCount != 1 || parent.GetChildAtIndex(0) != element)
                    throw new InvalidOperationException("The completed element is not the only child of its unwritten parent");
                WriteChildren(closed, true);
                EndElementImpl();
                parent.RemoveChild(element);
                return;
            }
        }
        if (parent.ChildCount > 0)
        {
            Commit(innermost);
            WriteChildren(innermost, false);
        }
    }

    /// <summary>Write what is left of the result and flush the writer.</summary>
    internal void Finish()
    {
        if (this.levels.Count != 1 || this.closing != null)
            throw new InvalidOperationException((this.levels.Count - 1) + " elements of the principal result are not complete");
        WriteChildren(this.levels.FirstOrNull, true);
        if (this.error != null)
        {
            FlushQuietly();
            throw this.error;
        }
        this.sink.Finish();
    }

    /// <summary>Write what was serialized so far, after an error.</summary>
    internal void FlushQuietly()
    {
        try
        {
            this.sink.Flush();
        }
        catch (UncheckedIOException ex)
        {
            // The original error is reported
        }
    }
}
