// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using Xena.Xslt.Runtime;

namespace Xena.Xslt.Instr;

/// <summary>The run-time behaviour of a CompiledInstruction.</summary>
public interface IInstructionBody
{
    /// <summary>Execute the instruction.</summary>
    void Execute(XsltContext ctx, IXsltOutput @out);
}
