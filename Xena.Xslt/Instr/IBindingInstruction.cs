// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using Xena.Xslt.Runtime;

namespace Xena.Xslt.Instr;

/// <summary>
/// An instruction that produces no output but changes the context of the
/// instructions following it in the same sequence constructor (a local
/// xsl:variable binds its value for its following siblings).
/// </summary>
public interface IBindingInstruction : IInstruction
{
    /// <summary>Bind the value of this instruction in a copy of the context.</summary>
    XsltContext Bind(XsltContext ctx);

    /// <summary>
    /// Outside of a sequence constructor a binding instruction only binds: the
    /// context with the new binding is discarded and nothing is written to the
    /// output. SequenceConstructor and ConditionalContent call
    /// .bind(XsltContext) instead and keep the returned context.
    /// </summary>
    void IInstruction.Execute(XsltContext ctx, IXsltOutput @out)
    {
        Bind(ctx);
    }
}
