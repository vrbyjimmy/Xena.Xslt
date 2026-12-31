// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using Xena.XPath.Xdm;
using Xena.Xslt.Tree;

namespace Xena.Xslt.Pkg;

/// <summary>
/// One named component of a package manifest (XSLT 3.0 section 3.5.3). An
/// xsl:param is a component of kind "variable".
/// </summary>
internal sealed record PackageComponent(string Kind, XdmQName? Name, int Arity, string Visibility, XslElement? Element)
{
    /// <summary>Build the symbolic name of a component from its kind, name and arity.</summary>
    public static string GetSymbolicName(string kind, XdmQName? name, int arity)
    {
        string s = kind + "#" + (name == null ? "" : name.EQName);
        return "function".Equals(kind) ? s + "#" + arity : s;
    }

    /// <summary>Get the symbolic name of this component.</summary>
    public string SymbolicName => GetSymbolicName(Kind, Name, Arity);

    /// <summary>Create a copy of this component with another visibility.</summary>
    public PackageComponent WithVisibility(string visibility)
    {
        return new PackageComponent(Kind, Name, Arity, visibility, Element);
    }

    /// <summary>
    /// Get a readable label of this component: kind, EQName (or "#unnamed") and
    /// for a function "#" and the arity.
    /// </summary>
    public string Label => Kind + " " + (Name == null ? "#unnamed" : Name.EQName) + ("function".Equals(Kind) ? "#" + Arity : "");
}
