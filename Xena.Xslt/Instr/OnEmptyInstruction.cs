// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using Xena.Xslt.Compile;
using Xena.Xslt.Runtime;
using Xena.Xslt.Tree;

namespace Xena.Xslt.Instr;

/// <summary>
/// xsl:on-empty or xsl:on-non-empty (XSLT 3.0 section 8.4). The enclosing
/// sequence constructor is wrapped in a ConditionalContent that decides
/// whether these are evaluated.
/// </summary>
internal sealed class OnEmptyInstruction : AbstractInstruction
{
    private readonly bool onNonEmpty;
    private readonly XPathExpr? select;
    private readonly SequenceConstructor? body;

    /// <summary>Create an xsl:on-empty or xsl:on-non-empty instruction.</summary>
    public OnEmptyInstruction(XslElement element, bool onNonEmpty, XPathExpr? select, SequenceConstructor? body)
        : base(element)
    {
        this.onNonEmpty = onNonEmpty;
        this.select = select;
        this.body = body;
    }

    /// <summary>Check which of the two instructions this is.</summary>
    public bool IsOnNonEmpty => this.onNonEmpty;

    /// <summary>
    /// Write the value of the select expression, or else the result of the
    /// content, to the output. Whether the instruction runs at all is decided by
    /// the enclosing ConditionalContent, which calls this only when the
    /// condition holds, with the context at the position of the instruction.
    /// </summary>
    public override void Execute(XsltContext ctx, IXsltOutput @out)
    {
        if (this.select != null)
            @out.AppendAll(this.select.Evaluate(ctx));
        else
            this.body!.Execute(ctx, @out);
    }
}
