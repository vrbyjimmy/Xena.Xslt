// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using Xena.XPath.Value;
using Xena.XPath.Xdm;

namespace Xena.Xslt.Runtime;

/// <summary>
/// An output that keeps the items of a sequence constructor as they are. New
/// nodes are finished (namespace fixup, document order) when they are appended,
/// since they become visible as items immediately.
/// </summary>
public sealed class SequenceOutput : IXsltOutput
{
    private readonly XdmSequence.Builder items = new XdmSequence.Builder();

    /// <summary>Create a new empty sequence output.</summary>
    public SequenceOutput()
    {}

    public void Append(IXdmItem item)
    {
        this.items.Add(item);
    }

    /// <summary>
    /// Keep all items of a sequence, in order. Optimisation: one bulk addition, which shares the item
    /// array of the sequence if nothing was collected before (xsl:sequence, a sorting xsl:for-each).
    /// </summary>
    public void AppendAll(XdmSequence seq)
    {
        this.items.AddAll(seq);
    }

    /// <summary>
    /// Finish the new node right away (namespace fixup and document order
    /// numbering via NamespaceFixup.finish(IXdmNode)) and keep it as an
    /// item.
    /// </summary>
    public void AppendNew(IXdmNode node)
    {
        NamespaceFixup.Finish(node);
        this.items.Add(node);
    }

    /// <summary>Get the number of items collected so far.</summary>
    public int Size()
    {
        return this.items.Count;
    }

    /// <summary>Build the sequence of the collected items.</summary>
    public XdmSequence Sequence => this.items.Build();
}
