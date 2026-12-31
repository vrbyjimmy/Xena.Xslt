// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using Xena.Xslt.Tree;

namespace Xena.Xslt.Pkg;

/// <summary>
/// One package taking part in a compilation: the principal package or one use
/// of a library package. Its modules are the package module and the modules it
/// includes or imports. A library package used twice is two units.
/// </summary>
internal sealed class PackageUnit
{
    /// <summary>One xsl:use-package of this package with the unit it loaded.</summary>
    public sealed record Use(XslElement Element, PackageUnit Used)
    {}

    private readonly string key;
    private readonly bool principal;
    private readonly List<XslModule> modules = new();
    private readonly List<Use> uses = new();
    private readonly HashSet<string> hidden = new();

    /// <summary>
    /// Create an empty unit; the modules and uses are added while the package is
    /// loaded.
    /// </summary>
    public PackageUnit(string key, bool principal)
    {
        this.key = key;
        this.principal = principal;
    }

    /// <summary>Get the identity of the package source.</summary>
    public string Key => this.key;

    /// <summary>Check whether this is the principal package of the compilation.</summary>
    public bool IsPrincipal => this.principal;

    /// <summary>Get the package module, the first module of the package.</summary>
    public XslModule? PackageModule => this.modules.FirstOrNull;

    /// <summary>Get the root element of the package module.</summary>
    public XslElement? Root
    {
        get
        {
            XslModule? module = PackageModule;
            return module == null ? null : module.Root;
        }
    }

    /// <summary>Get the modules of the package.</summary>
    public List<XslModule> Modules()
    {
        return this.modules;
    }

    /// <summary>Get the uses of other packages by this package.</summary>
    public List<Use> Uses()
    {
        return this.uses;
    }

    /// <summary>Get the hidden components of the used packages.</summary>
    public HashSet<string> Hidden()
    {
        return this.hidden;
    }

    public override string ToString()
    {
        return "package " + this.key;
    }
}
