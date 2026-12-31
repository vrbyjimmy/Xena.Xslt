// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using Xena.Xslt.Instr;
using Xena.Xslt.Tree;

namespace Xena.Xslt.Compile;

/// <summary>Compiles one XSLT instruction element of a sequence constructor.</summary>
public interface IInstructionCompiler
{
    /// <summary>Compile an instruction.</summary>
    IInstruction? Compile(CompileContext ctx, XslElement element);
}
