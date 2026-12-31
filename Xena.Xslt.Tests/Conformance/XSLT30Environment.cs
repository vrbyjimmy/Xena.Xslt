// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
namespace Xena.Xslt.Tests.Conformance;

/// <summary>
/// An xslt30-test <code>&lt;environment&gt;</code>: either a reference to a
/// named one (only <code>ref</code> set) or a declaration (catalog level, test
/// set level or inline in a test case).
/// </summary>
public sealed record XSLT30Environment(string Name, string Ref, string BaseDir, bool CatalogLevel, List<XSLT30Environment.Source> Sources, List<XSLT30Environment.Module> Stylesheets, List<XSLT30Environment.Module> Packages, List<XSLT30Environment.Schema> Schemas, List<XSLT30Environment.Resource> Resources, List<XSLT30Environment.Collection> Collections, List<XSLT30Param> Params)
{
    /// <summary>A <code>&lt;source&gt;</code>.</summary>
    public sealed record Source(string Role, string File, string Uri, string Select, string Validation, string Streaming, string? Content, bool DefinesStylesheet)
    {}

    /// <summary>A <code>&lt;stylesheet&gt;</code> or <code>&lt;package&gt;</code>.</summary>
    public sealed record Module(string File, string Role, string Uri, string PackageVersion)
    {
        /// <summary>Check whether the module is a secondary one.</summary>
        public bool IsSecondary => "secondary".Equals(this.Role, StringComparison.Ordinal);
    }

    /// <summary>A <code>&lt;schema&gt;</code>.</summary>
    public sealed record Schema(string Uri, string File, string Role)
    {}

    /// <summary>A <code>&lt;resource&gt;</code> for <code>fn:unparsed-text</code>.</summary>
    public sealed record Resource(string File, string Uri, string Encoding, string MediaType)
    {}

    /// <summary>A <code>&lt;collection&gt;</code>.</summary>
    public sealed record Collection(string Uri, List<Source> Sources)
    {}

    /// <summary>Check whether this is only a reference to a named environment.</summary>
    public bool IsReference => this.Ref.Length != 0;

    /// <summary>Gets a text of all the content of the environment, equal for equal environments (a key of the compile cache).</summary>
    public string Key
    {
        get
        {
            static string Join<T>(IEnumerable<T> items) => "[" + string.Join(";", items) + "]";
            return string.Join(
                "|",
                this.Name,
                this.Ref,
                this.BaseDir,
                this.CatalogLevel,
                Join(this.Sources),
                Join(this.Stylesheets),
                Join(this.Packages),
                Join(this.Schemas),
                Join(this.Resources),
                Join(this.Collections.Select(c => c.Uri + Join(c.Sources))),
                Join(this.Params.Select(p => p.Name + "=" + p.Select + "/" + p.As + "/" + p.IsStatic)));
        }
    }
}
