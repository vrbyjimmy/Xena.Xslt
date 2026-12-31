// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using Xena.XPath.Xdm;

namespace Xena.Xslt.Tree;

/// <summary>
/// A text node of a stylesheet module (adjacent text, also across removed
/// comments and processing instructions, is merged).
/// </summary>
internal sealed class XslText : AbstractXslNode
{
    private readonly string value;
    private readonly int line;
    private readonly int column;

    /// <summary>Constructor.</summary>
    public XslText(XslModule module, string value, int line, int column)
        : base(module)
    {
        this.value = value;
        this.line = line;
        this.column = column;
    }

    /// <summary>Get the text of this node.</summary>
    public string Value => this.value;

    public override int Line => this.line;

    public override int Column => this.column;

    /// <summary>Check whether this text is whitespace only.</summary>
    public bool IsWhitespaceOnly
    {
        get
        {
            for (int i = 0; i < this.value.Length; ++i)
            {
                char c = this.value[i];
                if (c != ' ' && c != '\t' && c != '\n' && c != '\r')
                    return false;
            }
            return true;
        }
    }

    /// <summary>
    /// Find the nearest ancestor element within the stylesheet module that
    /// carries <code>xml:space</code> (XSLT 3.0 section 4.3: such text is not
    /// stripped from the stylesheet).
    /// </summary>
    public bool IsXmlSpacePreserve
    {
        get
        {
            for (XslElement? cur = Parent!; cur != null; cur = cur.Parent)
            {
                string? s = cur.GetAttribute(XdmConstants.NsXml, "space");
                if (s != null)
                    return "preserve".Equals(s.JavaTrim());
            }
            return false;
        }
    }

    public override string ToString()
    {
        return "text '" + this.value + "'";
    }
}
