// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using Xena.XPath.Xdm;

namespace Xena.Xslt.Tree;

/// <summary>
/// One stylesheet module (the principal module or one reached through
/// xsl:include / xsl:import).
/// </summary>
internal sealed class XslModule
{
    private readonly string? uri;
    private readonly IXdmNode sourceDocument;
    private XslElement? root;
    private bool simplified;
    private string packageQualifier = "";

    /// <summary>Constructor.</summary>
    public XslModule(string? uri, IXdmNode sourceDocument)
    {
        this.uri = uri;
        this.sourceDocument = sourceDocument;
    }

    /// <summary>Get the URI of the module.</summary>
    public string? Uri => this.uri;

    /// <summary>Get the parsed source of the module.</summary>
    public IXdmNode SourceDocument => this.sourceDocument;

    /// <summary>Get the root element of the module.</summary>
    public XslElement? Root => this.root;

    /// <summary>Set the root element of the module.</summary>
    public void SetRoot(XslElement root)
    {
        this.root = root;
    }

    /// <summary>Check whether this is a simplified stylesheet module.</summary>
    public bool IsSimplified => this.simplified;

    /// <summary>Set whether this is a simplified stylesheet module.</summary>
    public void SetSimplified(bool simplified)
    {
        this.simplified = simplified;
    }

    /// <summary>Get the package qualifier of the module.</summary>
    public string PackageQualifier => this.packageQualifier;

    /// <summary>Set the package qualifier of the module.</summary>
    public void SetPackageQualifier(string packageQualifier)
    {
        this.packageQualifier = packageQualifier;
    }

    public override string ToString()
    {
        return "module " + this.uri;
    }
}
