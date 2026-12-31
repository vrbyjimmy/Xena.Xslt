// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using System.Text;
using Xena.XPath.Context;
using Xena.XPath.Xdm;
using Xena.Xslt;
using Xena.Xslt.Compile;
using Xena.Xslt.Tree;

namespace Xena.Xslt.Pkg;

/// <summary>
/// The library packages available to xsl:use-package in one compilation, and
/// their resolution by name and package-version ranges (XSLT 3.0 section
/// 3.5.2). Where several versions qualify, the highest one is used.
/// </summary>
public sealed class PackageRegistry
{
    /// <summary>A resolved package.</summary>
    public sealed record ResolvedPackage(string Key, string Name, PackageVersion Version, IXdmNode Root, string? BaseUri)
    {}

    /// <summary>
    /// One configured package source, loaded lazily on the first lookup: its
    /// document element if that is an xsl:package (else
    /// <code>m_bNotPackage</code> when something else was parsed), and its name
    /// and version.
    /// </summary>
    private sealed class KeyValuePair
    {
        internal readonly XsltCompileOptions.PackageSource source;
        internal readonly int index;
        internal bool loaded;
        internal bool notPackage;
        internal IXdmNode root;
        internal string name;
        internal string version;
        // Why the source could not be read, or null
        internal string readError;

        internal KeyValuePair(XsltCompileOptions. PackageSource source, int index)
        {
            this.source = source;
            this.index = index;
        }
    }

    private readonly XsltCompileOptions options;
    private readonly List<KeyValuePair> entries = new();

    /// <summary>
    /// Register the package sources of the options in their order; nothing is
    /// parsed yet.
    /// </summary>
    public PackageRegistry(XsltCompileOptions options)
    {
        this.options = options;
        int i = 0;
        foreach (var source in options.Packages())
            this.entries.Add(new KeyValuePair(source, i++));
    }


    private static IXdmNode? GetDocumentElement(IXdmNode? node)
    {
        if (node == null || node.IsElement)
            return node;
        for (int i = 0; i < node.ChildCount; ++i)
            if (node.GetChildAtIndex(i).IsElement)
                return node.GetChildAtIndex(i);
        return null;
    }

    /// <summary>
    /// Get the document element of a package source, from the first of: the
    /// supplied node, the supplied text (parsed with the source's base URI as
    /// system ID and document URI), or the base URI resolved through the
    /// configured resolver (a FileResourceResolver if none). Parse and
    /// resolution failures do not fail the compilation, so a broken source
    /// simply provides no package; the reason is kept in the entry for the
    /// error message of a package that is not found.
    /// </summary>
    private IXdmNode? ParseImpl(KeyValuePair entry)
    {
        XsltCompileOptions.PackageSource source = entry.source;
        if (source.Node != null)
            return GetDocumentElement(source.Node);
        try
        {
            if (source.Text != null)
            {
                // StringReader reads from the string itself, NonBlockingStringReader would copy it
                InputSource @is = new InputSource(new StringReader(source.Text));
                if (source.BaseUri != null)
                    @is.SetSystemId(source.BaseUri);
                IXdmNode doc = new XdmParser().SetRecordLocations(true).SetLoadExternalEntities(this.options.IsLoadExternalEntities).Parse(@is);
                if (source.BaseUri != null && doc.DocumentUri == null)
                    doc.DocumentUri = source.BaseUri;
                return GetDocumentElement(doc);
            }
        }
        catch (XdmParseException ex)
        {
            entry.readError = ex.Message;
            return null;
        }
        if (source.BaseUri == null)
            return null;
        IResourceResolver resolver = this.options.Resolver != null ? options.Resolver
            : new FileResourceResolver(this.options.IsLoadExternalEntities);
        try
        {
            IXdmNode doc = resolver.ResolveStylesheetModule(ResourceUri.Of(source.BaseUri));
            if (doc != null && doc.IsDocument && doc.DocumentUri == null)
                doc.DocumentUri = source.BaseUri;
            if (doc == null)
                entry.readError = "'" + source.BaseUri + "' cannot be retrieved";
            return GetDocumentElement(doc);
        }
        catch (Exception ex)
        {
            // E.g. a resolver that refuses the URI
            entry.readError = "'" + source.BaseUri + "' cannot be retrieved: " + ex.Message;
            return null;
        }
    }

    /// <summary>
    /// Load an entry once. An xsl:package document element is kept with its
    /// trimmed name and package-version attributes; any other document element
    /// marks the entry as "not a package". A name given with the source replaces
    /// the attribute, and so does a non-blank version.
    /// </summary>
    private void Load(KeyValuePair entry)
    {
        if (entry.loaded)
            return;
        entry.loaded = true;
        IXdmNode root = ParseImpl(entry);
        if (root != null &&
            XsltNames.NsXsl.Equals(root.Name .NamespaceUri) &&
            "package".Equals(root.Name .LocalName))
        {
            entry.root = root;
            IXdmNode name = root.GetAttribute("", "name");
            IXdmNode version = root.GetAttribute("", "package-version");
            entry.name = name == null ? null : name.Value .Trim();
            entry.version = version == null ? null : version.Value .Trim();
        }
        else
            if (root != null)
                entry.notPackage = true;
        if (entry.source.Name != null)
            entry.name = entry.source.Name .Trim();
        if (entry.source.Version != null && !entry.source.Version .IsBlank)
            entry.version = entry.source.Version .Trim();
    }

    /// <summary>Find a package by name and package-version ranges.</summary>
    public ResolvedPackage? Find(string name, PackageVersionRanges ranges)
    {
        KeyValuePair best = null;
        PackageVersion bestVersion = null;
        foreach (var entry in this.entries)
        {
            Load(entry);
            if (entry.root == null || !name.Equals(entry.name))
                continue;
            PackageVersion version = PackageVersion.Parse(entry.version == null || entry.version.IsEmpty ? PackageVersion.DefaultVersion
                : entry.version);
            if (version == null || !ranges.Matches(version))
                continue;
            if (best == null || version.CompareTo(bestVersion) > 0)
            {
                best = entry;
                bestVersion = version;
            }
        }
        if (best == null)
            return null;
        string baseUri = best.source.BaseUri != null ? best.source.BaseUri : best.root.Root .DocumentUri;
        string key = baseUri != null ? baseUri : "#package" + best.index;
        return new ResolvedPackage(key, name, bestVersion, best.root, baseUri);
    }

    /// <summary>Resolve the package an xsl:use-package names.</summary>
    public ResolvedPackage Resolve(XslElement use)
    {
        if (use.GetAttr("name") == null)
            throw XsltException.At(use, "XTSE0010", "xsl:use-package requires a name attribute");
        string name = use.GetAttr("name").Trim();
        string rangesText = use.GetAttr("package-version") == null ? "*" : use.GetAttr("package-version").Trim();
        PackageVersionRanges ranges = PackageVersionRanges.Parse(rangesText);
        if (ranges == null)
            throw XsltException.At(use, "XTSE0020", "'" + rangesText + "' is not a valid package-version range");
        ResolvedPackage ret = Find(name, ranges);
        if (ret == null)
        {
            // Section 3.11.1 applied to packages: the resource supplied for the name
            // does not contain a package
            foreach (var entry in this.entries)
                if (entry.notPackage && name.Equals(entry.name))
                    throw XsltException.At(use, "XTSE0165", "The package source for '" + name + "' is not an xsl:package");
            // The sources that could not be read and may have been the one: no
            // name given, or the name looked for
            StringBuilder reasons = new StringBuilder();
            foreach (var entry in this.entries)
                if (entry.readError != null && (entry.source.Name == null || name.Equals(entry.source.Name .Trim())))
                    reasons.Append(reasons.IsEmpty ? "; package sources that could not be read: " : "; ").Append(entry.readError);
            throw XsltException.At(use, "XTSE3000", "No package named '" + name + "' with a version matching '" + rangesText + "' is available" + reasons);
        }
        return ret;
    }
}
