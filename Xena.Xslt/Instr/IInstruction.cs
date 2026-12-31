// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using Xena.Xslt.Runtime;
using Xena.Xslt.Tree;

namespace Xena.Xslt.Instr;

/// <summary>
/// A compiled instruction of a sequence constructor. Implementations are
/// immutable (a compiled stylesheet is used by several threads at once); all
/// run-time state lives in the XsltContext and the engine.
/// </summary>
internal interface IInstruction
{
    /// <summary>Execute the instruction.</summary>
    void Execute(XsltContext ctx, IXsltOutput @out);

    /// <summary>Get the stylesheet node of this instruction.</summary>
    AbstractXslNode? Location { get; }
}
