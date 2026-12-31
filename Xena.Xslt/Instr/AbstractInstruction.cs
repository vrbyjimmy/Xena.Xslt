// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using Xena.Xslt.Runtime;
using Xena.Xslt.Tree;

namespace Xena.Xslt.Instr;

/// <summary>Base class of instructions compiled from a stylesheet element.</summary>
internal abstract class AbstractInstruction : IInstruction
{
    private readonly XslElement element;

    /// <summary>Create an instruction compiled from a stylesheet element.</summary>
    protected AbstractInstruction(XslElement element)
    {
        this.element = element;
    }

    /// <summary>Get the stylesheet element of this instruction.</summary>
    public XslElement Element => this.element;

    public AbstractXslNode? Location => this.element;

    /// <summary>Execute the instruction.</summary>
    public abstract void Execute(XsltContext ctx, IXsltOutput @out);
}
