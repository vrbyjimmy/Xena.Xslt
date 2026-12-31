// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using Xena.XPath;
using Xena.XPath.Value;
using Xena.XPath.Xdm;
using Xena.Xslt;
using Xena.Xslt.Runtime;
using Xena.Xslt.Tree;

namespace Xena.Xslt.Instr;

/// <summary>
/// A sequence constructor containing xsl:on-empty / xsl:on-non-empty (XSLT 3.0
/// section 8.4): the other instructions run first into buffers; if all their
/// items are vacuous (XSLT 3.0 section 8.4.2), only the xsl:on-empty
/// instructions contribute, otherwise everything except the xsl:on-empty
/// instructions.
/// </summary>
internal sealed class ConditionalContent : IInstruction
{
    private readonly AbstractXslNode? location;
    private readonly IInstruction[] parts;

    /// <summary>
    /// Create the conditional content of a sequence constructor that contains
    /// xsl:on-empty or xsl:on-non-empty instructions.
    /// </summary>
    public ConditionalContent(AbstractXslNode? location, List<IInstruction> parts)
    {
        this.location = location;
        this.parts = parts.ToArray();
    }

    /// <summary>Check whether an item is vacuous.</summary>
    public static bool IsDeemedEmpty(IXdmItem item)
    {
        if (item is IXdmNode node)
        {
            if (node.IsText)
                return node.Value!.IsEmpty;
            if (node.IsDocument)
                return node.ChildCount == 0;
            return false;
        }
        if (item is XdmAtomic atomic)
            return atomic.Lexical.IsEmpty;
        if (item is XdmArray array)
        {
            foreach (var member in array.Members())
                foreach (var memberItem in member)
                    if (!IsDeemedEmpty(memberItem))
                        return false;
            return true;
        }
        return false;
    }

    /// <summary>
    /// Evaluate the sequence constructor in two passes (XSLT 3.0 sections 8.4.2
    /// and 8.4.3). First every ordinary instruction runs, in order, into a
    /// buffer of its own; binding instructions update the context as usual, and
    /// the context at the position of every instruction is remembered. Every
    /// instruction counts one step against the execution budget. Then the result
    /// is written in document order: if any buffered item is not vacuous (see
    /// <c>IsDeemedEmpty</c>), the buffers are replayed and the
    /// xsl:on-non-empty instructions are evaluated in their place; otherwise the
    /// buffers are discarded and only the xsl:on-empty instructions are
    /// evaluated. A conditional instruction runs with the variables in scope at
    /// its position. Dynamic errors are located at the failing instruction, or
    /// at the sequence constructor if the instruction has no location. With a
    /// trace listener for instructions, every traced instruction is enclosed in
    /// its enter and leave calls where it runs: an xsl:on-empty or
    /// xsl:on-non-empty instruction only when it is evaluated.
    /// </summary>
    public void Execute(XsltContext ctx, IXsltOutput @out)
    {
        List<BufferedOutput> buffers = new();
        List<XsltContext> contexts = new();
        bool empty = true;
        XsltContext cur = ctx;
        IXsltTraceListener? trace = ctx.Engine.InstructionTraceListener;
        foreach (var part in this.parts)
        {
            ctx.Engine.Step();
            BufferedOutput buffer = new BufferedOutput();
            buffers.Add(buffer);
            contexts.Add(cur);
            // xsl:on-empty and xsl:on-non-empty are traced where they run
            bool traced = trace != null && !(part is OnEmptyInstruction);
            XsltTraceInstruction? info = traced ? SequenceConstructor.GetTraceInstruction(part, this.location) : null;
            if (info != null)
                trace!.OnInstructionEnter(info);
            try
            {
                if (part is IBindingInstruction binding)
                    cur = binding.Bind(cur);
                else
                    if (!(part is OnEmptyInstruction))
                    {
                        part.Execute(cur, buffer);
                        for (int i = 0; i < buffer.Count && empty; ++i)
                            if (!IsDeemedEmpty(buffer.Get(i)))
                                empty = false;
                    }
            }
            catch (XPathException ex) when (XsltException.NeedsLocation(ex, part.Location != null ? part.Location : this.location))
            {
                throw XsltException.Locate(ex, part.Location != null ? part.Location : this.location);
            }
            finally
            {
                if (info != null)
                    trace!.OnInstructionLeave(info);
            }
        }
        for (int i = 0; i < this.parts.Length; ++i)
        {
            IInstruction part = this.parts[i];
            if (part is OnEmptyInstruction marker)
            {
                // Evaluated only when its condition holds, with the variables in
                // scope at its position
                if (marker.IsOnNonEmpty != empty)
                {
                    XsltTraceInstruction? info = trace != null ? SequenceConstructor.GetTraceInstruction(marker, this.location)
                                                                                                                        : null;
                    if (info != null)
                        trace!.OnInstructionEnter(info);
                    try
                    {
                        marker.Execute(contexts.Get(i), @out);
                    }
                    catch (XPathException ex) when (XsltException.NeedsLocation(ex, marker.Location))
                    {
                        throw XsltException.Locate(ex, marker.Location);
                    }
                    finally
                    {
                        if (info != null)
                            trace!.OnInstructionLeave(info);
                    }
                }
            }
            else
                if (!empty)
                    buffers.Get(i).ReplayAll(@out);
        }
    }

    public AbstractXslNode? Location => this.location;
}
