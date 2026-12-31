// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using Xena.XPath;
using Xena.Xslt;
using Xena.Xslt.Runtime;
using Xena.Xslt.Tree;

namespace Xena.Xslt.Instr;

/// <summary>
/// A compiled sequence constructor: instructions executed in order. A binding
/// instruction (local variable) changes the context of the following
/// instructions. Every instruction counts against the execution budget, and a
/// dynamic error gets the location of the innermost instruction it passed.
/// </summary>
internal sealed class SequenceConstructor : IInstruction
{
    /// <summary>The empty sequence constructor.</summary>
    public static readonly SequenceConstructor Empty = new SequenceConstructor(null, new IInstruction[0]);

    private readonly AbstractXslNode? location;
    private readonly IInstruction[] instructions;

    /// <summary>Create a sequence constructor from its instructions.</summary>
    public SequenceConstructor(AbstractXslNode? location, List<IInstruction> instructions)
        : this(location, instructions.ToArray())
    {
    }

    private SequenceConstructor(AbstractXslNode? location, IInstruction[] instructions)
    {
        this.location = location;
        this.instructions = instructions;
    }

    public AbstractXslNode? Location => this.location;

    /// <summary>Check whether the sequence constructor is empty.</summary>
    public bool IsEmpty => this.instructions.Length == 0;

    /// <summary>Get the number of instructions.</summary>
    public int Count => this.instructions.Length;

    /// <summary>Get the instruction at an index.</summary>
    public IInstruction Get(int index)
    {
        return this.instructions[index];
    }

    /// <summary>Describe an instruction for the trace listener.</summary>
    internal static XsltTraceInstruction? GetTraceInstruction(IInstruction instr, AbstractXslNode? owner)
    {
        if (instr.Location is XslElement el && el != owner)
            return new XsltTraceInstruction(el.Name, el.Module.Uri, el.Line, el.Column);
        return null;
    }

    /// <summary>
    /// IXsltOutput) with a trace listener for
    /// instructions: each traced instruction (see
    /// AbstractXslNode)) is enclosed in its
    /// enter and leave calls, after its step was counted; the leave call also
    /// happens when the instruction raises an error.
    /// </summary>
    private void ExecuteTraced(XsltContext ctx, IXsltOutput @out, IXsltTraceListener trace)
    {
        Engine engine = ctx.Engine;
        XsltContext cur = ctx;
        foreach (var instr in this.instructions)
        {
            engine.Step();
            XsltTraceInstruction? info = GetTraceInstruction(instr, this.location);
            if (info != null)
                trace.OnInstructionEnter(info);
            try
            {
                if (instr is IBindingInstruction binding)
                    cur = binding.Bind(cur);
                else
                    instr.Execute(cur, @out);
            }
            catch (XPathException ex) when (XsltException.NeedsLocation(ex, instr.Location != null ? instr.Location : this.location))
            {
                throw XsltException.Locate(ex, instr.Location != null ? instr.Location : this.location);
            }
            finally
            {
                if (info != null)
                    trace.OnInstructionLeave(info);
            }
        }
    }

    /// <summary>
    /// Run the instructions in order. Before each instruction one step is
    /// counted against the execution budget of the engine. A binding instruction
    /// (local variable) writes nothing; the context it returns is used for all
    /// following instructions. A dynamic error raised by an instruction is
    /// located at that instruction, or at the sequence constructor if the
    /// instruction has no location; an error that already has a location keeps
    /// it (see XsltException.locate). When the engine has a trace
    /// listener for instructions, the instructions are traced (see
    /// IXsltTraceListener)).
    /// </summary>
    public void Execute(XsltContext ctx, IXsltOutput @out)
    {
        Engine engine = ctx.Engine;
        IXsltTraceListener? trace = engine.InstructionTraceListener;
        if (trace != null)
        {
            ExecuteTraced(ctx, @out, trace);
            return;
        }
        XsltContext cur = ctx;
        foreach (var instr in this.instructions)
        {
            engine.Step();
            try
            {
                if (instr is IBindingInstruction binding)
                    cur = binding.Bind(cur);
                else
                    instr.Execute(cur, @out);
            }
            catch (XPathException ex) when (XsltException.NeedsLocation(ex, instr.Location != null ? instr.Location : this.location))
            {
                throw XsltException.Locate(ex, instr.Location != null ? instr.Location : this.location);
            }
        }
    }
}
