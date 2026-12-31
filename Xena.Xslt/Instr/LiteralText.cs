// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using Xena.XPath.Xdm;
using Xena.Xslt.Runtime;
using Xena.Xslt.Tree;

namespace Xena.Xslt.Instr;

/// <summary>
/// Fixed text of a sequence constructor (literal text or xsl:text): produces a
/// text node.
/// </summary>
internal sealed class LiteralText : IInstruction
{
    private readonly AbstractXslNode? location;
    private readonly string text;
    private readonly bool disableOutputEscaping;

    /// <summary>Create a literal text whose output is escaped as usual.</summary>
    public LiteralText(AbstractXslNode? location, string text)
        : this(location, text, false)
    {
    }

    /// <summary>Create a literal text.</summary>
    public LiteralText(AbstractXslNode? location, string text, bool disableOutputEscaping)
    {
        this.location = location;
        this.text = text;
        this.disableOutputEscaping = disableOutputEscaping;
    }

    /// <summary>Get the fixed text of this instruction.</summary>
    public string Text => this.text;

    /// <summary>
    /// Append a new text node with the fixed text, marked for disabled output
    /// escaping if the instruction asked for it. The text node is appended even
    /// if the text is empty; zero-length text nodes are dropped later when the
    /// content is constructed (XSLT 3.0 section 5.7.1).
    /// </summary>
    public void Execute(XsltContext ctx, IXsltOutput @out)
    {
        IXdmNode text = IXdmNode.CreateText(this.text);
        if (this.disableOutputEscaping)
            text.DisableOutputEscaping = true;
        @out.AppendNew(text);
    }

    public AbstractXslNode? Location => this.location;
}
