// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using Xena.XPath.Xdm;
using Xena.Xslt.Compile;
using Xena.Xslt.Instr;
using Xena.Xslt.Tree;

namespace Xena.Xslt.Model;

/// <summary>
/// One compiled xsl:key declaration (XSLT 3.0 section 20.2.1): the match
/// pattern and the key value given either by the use expression or by the
/// sequence constructor. Several declarations may share a name; the compiler
/// requires the declarations of one name within a package to agree in collation
/// (XTSE1220) and composite (XTSE1222).
/// </summary>
internal sealed class KeyDefinition
{
    private readonly XslElement element;
    private readonly XdmQName name;
    private readonly CompiledPattern match;
    private readonly XPathExpr? use;
    private readonly SequenceConstructor? body;
    private readonly bool composite;
    private readonly string collation;
    private readonly bool xslt10;

    /// <summary>Create a key declaration.</summary>
    public KeyDefinition(XslElement element, XdmQName name, CompiledPattern match, XPathExpr? use, SequenceConstructor? body, bool composite, string collation, bool xslt10)
    {
        this.element = element;
        this.name = name;
        this.match = match;
        this.use = use;
        this.body = body;
        this.composite = composite;
        this.collation = collation;
        this.xslt10 = xslt10;
    }

    /// <summary>Get the declaring element.</summary>
    public XslElement Element => this.element;

    /// <summary>Get the key name.</summary>
    public XdmQName Name => this.name;

    /// <summary>Get the match pattern.</summary>
    public CompiledPattern Match => this.match;

    /// <summary>Get the use expression.</summary>
    public XPathExpr? Use => this.use;

    /// <summary>Get the sequence constructor giving the key value.</summary>
    public SequenceConstructor? Body => this.body;

    /// <summary>Check whether the key is composite.</summary>
    public bool IsComposite => this.composite;

    /// <summary>Get the collation of the key.</summary>
    public string Collation => this.collation;

    /// <summary>Check whether this declaration uses XSLT 1.0 behaviour.</summary>
    public bool IsXslt10 => this.xslt10;
}
