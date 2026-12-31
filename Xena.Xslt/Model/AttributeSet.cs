// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using Xena.XPath.Xdm;
using Xena.Xslt.Instr;
using Xena.Xslt.Tree;

namespace Xena.Xslt.Model;

/// <summary>
/// An attribute set: all xsl:attribute-set declarations of one name, in order
/// of import precedence and declaration. Each declaration expands its own
/// use-attribute-sets before its own attributes.
/// </summary>
internal sealed class AttributeSet
{
    /// <summary>One xsl:attribute-set declaration.</summary>
    public sealed record Decl(XslElement Element, List<XdmQName> Uses, SequenceConstructor Body)
    {}

    private readonly XdmQName name;
    private readonly List<Decl> decls = new();

    /// <summary>Create a new attribute set without declarations.</summary>
    public AttributeSet(XdmQName name)
    {
        this.name = name;
    }

    /// <summary>Get the name of the attribute set.</summary>
    public XdmQName Name => this.name;

    /// <summary>
    /// Append one declaration. The compiler adds them in expansion order: lower
    /// import precedence first, then declaration order, so that a later
    /// declaration's attributes override an earlier one's (XSLT 3.0 section
    /// 10.2.4).
    /// </summary>
    public void AddDecl(Decl decl)
    {
        this.decls.Add(decl);
    }

    /// <summary>Get all declarations of this attribute set.</summary>
    public List<Decl> Decls()
    {
        return this.decls;
    }
}
