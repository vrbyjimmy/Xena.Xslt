// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using Xena.Xslt.Runtime;
using Xena.Xslt.Tree;

namespace Xena.Xslt.Instr;

/// <summary>
/// An instruction whose behaviour is given as a function, typically a lambda
/// capturing the compiled parts (expressions, templates, sequence
/// constructors). Most instructions need nothing else.
/// </summary>
public sealed class CompiledInstruction : AbstractInstruction
{
    private readonly IInstructionBody body;

    /// <summary>Create an instruction that runs the given body.</summary>
    public CompiledInstruction(XslElement element, IInstructionBody body)
        : base(element)
    {
        this.body = body;
    }


    public IInstructionBody Body => this.body;

    public override void Execute(XsltContext ctx, IXsltOutput @out)
    {
        this.body.Execute(ctx, @out);
    }

    public override string ToString()
    {
        return "instruction " + Element;
    }
}
