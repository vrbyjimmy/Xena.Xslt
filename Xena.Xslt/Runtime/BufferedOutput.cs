// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using Xena.XPath.Value;
using Xena.XPath.Xdm;

namespace Xena.Xslt.Runtime;

/// <summary>
/// An output that records what a sequence constructor writes, including which
/// nodes are new, so it can be inspected and then replayed into the real
/// output (xsl:on-empty, xsl:where-populated, xsl:try with rollback, ...). New
/// nodes are not finished until they are replayed or .getSequence() is
/// called.
/// </summary>
public sealed class BufferedOutput : IXsltOutput
{
    private readonly List<IXdmItem> items = new();
    private readonly List<bool> @new = new();

    /// <summary>Create a new empty buffered output.</summary>
    public BufferedOutput()
    {}

    public void Append(IXdmItem item)
    {
        this.items.Add(item);
        this.@new.Add(false);
    }

    public void AppendNew(IXdmNode node)
    {
        this.items.Add(node);
        this.@new.Add(true);
    }

    /// <summary>Get the number of recorded items.</summary>
    public int Size()
    {
        return this.items.Count;
    }

    /// <summary>Get a recorded item.</summary>
    public IXdmItem Get(int index)
    {
        return this.items.Get(index);
    }

    /// <summary>Check whether a recorded item is a new node.</summary>
    public bool IsNew(int index)
    {
        return this.@new.Get(index);
    }

    /// <summary>Replay one recorded item into another output.</summary>
    public void Replay(int index, IXsltOutput target)
    {
        if (IsNew(index))
            target.AppendNew((IXdmNode)this.items.Get(index));
        else
            target.Append(this.items.Get(index));
    }

    /// <summary>Replay everything recorded into another output. Call at most once.</summary>
    public void ReplayAll(IXsltOutput target)
    {
        for (int i = 0; i < this.items.Count; ++i)
            Replay(i, target);
    }

    /// <summary>
    /// Get the recorded items as a sequence, finishing the new nodes (namespace
    /// fixup and document order).
    /// </summary>
    public XdmSequence Sequence
    {
        get
        {
            for (int i = 0; i < this.items.Count; ++i)
                if (IsNew(i))
                    NamespaceFixup.Finish((IXdmNode)this.items.Get(i));
            return XdmSequence.Of(this.items);
        }
    }
}
