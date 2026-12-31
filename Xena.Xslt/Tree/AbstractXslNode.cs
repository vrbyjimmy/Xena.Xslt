// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
namespace Xena.Xslt.Tree;

/// <summary>
/// A node of a stylesheet module after static processing (use-when, shadow
/// attributes): either an element or a text node. Comments and processing
/// instructions of the stylesheet are not represented, adjacent text is merged.
/// Every node is an XslElement or an XslText.
/// </summary>
internal abstract class AbstractXslNode
{
    private readonly XslModule module;
    private XslElement? parent;

    /// <summary>Constructor.</summary>
    protected AbstractXslNode(XslModule module)
    {
        this.module = module;
    }

    /// <summary>Get the stylesheet module of this node.</summary>
    public XslModule Module => this.module;

    /// <summary>Get the parent element of this node.</summary>
    public XslElement? Parent => this.parent;

    internal void SetParent(XslElement? parent)
    {
        this.parent = parent!;
    }

    /// <summary>Get the source line of this node.</summary>
    public abstract int Line { get; }

    /// <summary>Get the source column of this node.</summary>
    public abstract int Column { get; }
}
