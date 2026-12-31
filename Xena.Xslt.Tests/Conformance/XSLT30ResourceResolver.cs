// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using System.Xml;
using System.IO.Enumeration;
using Xena.XPath;
using Xena.Xslt.Tests.Conformance.QT3;
using Xena.XPath.Context;
using Xena.XPath.Xdm;

namespace Xena.Xslt.Tests.Conformance;

/// <summary>
/// Resolves what a stylesheet reads at run time (<code>document()</code>,
/// <code>fn:doc</code>, <code>fn:collection</code>,
/// <code>fn:unparsed-text</code>) for one test case. Sources, resources and
/// collection members declared by the environment are found under their
/// declared URI, that URI resolved against the test-set directory, and their
/// file URI. Any other <code>file:</code> URI of an existing file is read
/// directly, the way the Go engine reads a relative reference resolved against
/// the stylesheet. Network URIs are never fetched (the Go harness is offline by
/// default too).
/// </summary>
public sealed class XSLT30ResourceResolver : IResourceResolver
{
    private readonly XSLT30DocumentCache docs;
    private Dictionary<string, IXdmNode> prepared = new();
    private Dictionary<string, string> byUri = new();
    private Dictionary<string, string> encodingByUri = new();
    private Dictionary<string, List<string>> collections = new();
    // Per declared collection URI: the fragment identifier of each member
    // (null for a whole document), parallel to m_aCollections
    private Dictionary<string, List<string>> collectionFragments = new();

    /// <summary>Create a resolver for one environment of a test set.</summary>
    public XSLT30ResourceResolver(XSLT30Environment? env, string testSetDir, XSLT30DocumentCache docs)
    {
        this.docs = docs;
        if (env == null)
            return;
        string baseDir = env.BaseDir .FullPath();
        string setDir = testSetDir.FullPath();
        foreach (var res in env.Resources)
        {
            if (res.Uri .IsEmpty || res.File .IsEmpty)
                continue;
            string path = GetAbsolutePath(baseDir, res.File);
            foreach (var uri in GetUriForms(res.Uri, setDir))
            {
                this.byUri.PutIfAbsent(uri, path);
                if (!res.Encoding .IsEmpty)
                    this.encodingByUri.PutIfAbsent(uri, res.Encoding);
            }
        }
        foreach (var src in env.Sources)
        {
            if (src.File .IsEmpty)
                continue;
            string path = GetAbsolutePath(baseDir, src.File);
            if (!src.Uri .IsEmpty)
                foreach (var uri in GetUriForms(src.Uri, setDir))
                    this.byUri.PutIfAbsent(uri, path);
            this.byUri.PutIfAbsent(GetFileUri(path), path);
        }
        foreach (var col in env.Collections)
        {
            List<string> paths = new();
            List<string> fragments = new();
            foreach (var src in col.Sources)
            {
                // The content lives in @file; @uri is what the stylesheet sees
                string file = src.File;
                if (file.IsEmpty)
                    file = src.Uri;
                if (file.IsEmpty || file.IndexOf(':') >= 0)
                    continue;
                int hash = file.IndexOf('#');
                string? fragment = null;
                if (hash >= 0)
                {
                    fragment = file[(hash + 1)..];
                    file = file[0..hash];
                }
                string path = GetAbsolutePath(baseDir, file);
                paths.Add(path);
                fragments.Add(fragment!);
                this.byUri.PutIfAbsent(GetFileUri(path), path);
            }
            foreach (var uri in GetUriForms(col.Uri, setDir))
            {
                this.collections.PutIfAbsent(uri, paths);
                this.collectionFragments.PutIfAbsent(uri, fragments);
            }
        }
    }

    /// <summary>The URI as declared and, if relative, resolved against the directory.</summary>
    private static List<string> GetUriForms(string uri, string dir)
    {
        var ret = new List<string> { uri };
        if (!uri.IsEmpty && uri.IndexOf(':') < 0)
            try
            {
                ret.Add(GetFileUri(PathOps.Resolve(dir, uri).FullPath()));
            }
            catch (Exception ex) when (ex is ArgumentException or UriFormatException or NotSupportedException)
            {
                // not a usable relative path
            }
        return ret;
    }


    private static string? FileUriToPath(string uri)
    {
        if (!uri.StartsWith("file:", StringComparison.Ordinal))
            return null;
        try
        {
            string noFragment = uri.IndexOf('#') >= 0 ? uri[0..uri.IndexOf('#')] : uri;
            return new Uri(noFragment).LocalPath.FullPath();
        }
        catch (Exception)
        {
            // URISyntaxException, IllegalArgumentException, FileSystemNotFoundException
            return null;
        }
    }

    /// <summary>
    /// Map an absolute URI to a file: a URI declared by the environment (in any
    /// of its forms, see the constructor) first; else, for a <code>file:</code>
    /// URI, the declared file with the same path (<code>file:/x</code> and
    /// <code>file:///x</code> are the same file), else that file itself if it
    /// exists. Any other URI gives <code>null</code>.
    /// </summary>
    private string? GetPath(string absoluteUri)
    {
        string? declared = this.byUri.Get(absoluteUri);
        if (declared != null)
            return declared;
        string? candidate = FileUriToPath(absoluteUri);
        if (candidate == null)
            return null;
        // file:/x and file:///x name the same file
        string? declaredByPath = this.byUri.Get(GetFileUri(candidate));
        if (declaredByPath != null)
            return declaredByPath;
        return File.Exists(candidate) ? candidate : null;
    }

    /// <summary>Resolve a relative file name of the catalog against a base directory.</summary>
    public static string GetAbsolutePath(string baseDir, string relative)
    {
        return PathOps.Resolve(baseDir, relative).FullPath();
    }

    /// <summary>Get the <code>file:</code> URI of a path.</summary>
    public static string GetFileUri(string path)
    {
        return QT3ResourceResolver.GetFileUri(path);
    }

    /// <summary>Check whether the environment declares collections.</summary>
    public bool HasCollections => this.collections.IsNotEmpty;

    /// <summary>Use a prepared document (a validated secondary source) for a file.</summary>
    public void PutDocument(string path, IXdmNode doc)
    {
        this.prepared.Put(path, doc);
    }

    /// <summary>
    /// The document for <code>fn:doc</code>/<code>document()</code>: a prepared
    /// (validated) document if one was registered for the file, else the parsed
    /// document of the test set's cache (so the same file is always the same
    /// node).
    /// </summary>
    public IXdmNode? ResolveDocument(ResourceUri uri)
    {
        string? path = GetPath(uri.AbsoluteUri);
        if (path == null)
            return null;
        IXdmNode? prepared = this.prepared.Get(path);
        return prepared != null ? prepared : this.docs.GetDocument(path);
    }

    /// <summary>
    /// The stylesheet module for <code>xsl:include</code>,
    /// <code>xsl:import</code>, a package or <code>fn:transform</code>: the file
    /// the URI maps to, parsed with node locations by the test set's cache (a
    /// different node than .resolveDocument(ResourceUri) returns for the same
    /// file). Prepared (validated) documents are source documents and not used
    /// here.
    /// </summary>
    public IXdmNode? ResolveStylesheetModule(ResourceUri uri)
    {
        string? path = GetPath(uri.AbsoluteUri);
        return path == null ? null : this.docs.GetStylesheetModule(path);
    }

    /// <summary>
    /// The text for <code>fn:unparsed-text</code> and friends: the file is read
    /// and decoded like the QT3 harness does, with the encoding declared by the
    /// environment's <code>&lt;resource&gt;</code> for that exact URI taking
    /// precedence over the requested one.
    /// </summary>
    public string? ResolveText(ResourceUri uri, string? encoding)
    {
        string? path = GetPath(uri.AbsoluteUri);
        if (path == null)
            return null;
        byte[] bytes;
        try
        {
            bytes = File.ReadAllBytes(path);
        }
        catch (IOException)
        {
            return null;
        }
        string? ret = QT3ResourceResolver.DecodeText(bytes, this.encodingByUri.Get(uri.AbsoluteUri), encoding);
        if (ret == null)
            throw XPathException.Of("FOUT1190", "The resource '" + uri.AbsoluteUri + "' cannot be decoded");
        return ret;
    }

    /// <summary>
    /// A directory collection <code>dir/?select=pattern</code>: the files of
    /// the directory whose names match the glob pattern, sorted by name.
    /// </summary>
    private static List<string>? GetDirectoryCollection(string uri)
    {
        int query = uri.IndexOf("?select=", StringComparison.Ordinal);
        if (query < 0)
            return null;
        var dir = FileUriToPath(uri[0..query]);
        if (dir == null || !Directory.Exists(dir))
            return null;
        var glob = uri[(query + 8)..];
        try
        {
            return Directory.EnumerateFiles(dir)
                .Where(path => FileSystemName.MatchesSimpleExpression(glob, Path.GetFileName(path), ignoreCase: false))
                .Order(StringComparer.Ordinal)
                .ToList();
        }
        catch (IOException)
        {
            return null;
        }
    }

    /// <summary>
    /// The paths of a collection: a declared one (a directory URI matches with
    /// or without the trailing slash) or a directory collection.
    /// </summary>
    private List<string>? GetCollectionPaths(string uri)
    {
        List<string>? ret = this.collections.Get(uri);
        if (ret == null)
            ret = this.collections.Get(uri.EndsWith("/", StringComparison.Ordinal) ? uri[..^1] : uri + "/")!;
        if (ret == null)
            ret = GetDirectoryCollection(uri)!;
        return ret;
    }

    /// <summary>The element with the given xml:id or id attribute, or <code>null</code>.</summary>
    private static IXdmNode? FindById(IXdmNode root, string id)
    {
        var stack = new List<IXdmNode> { root };
        while (stack.Count != 0)
        {
            var cur = stack[^1];
            stack.RemoveAt(stack.Count - 1);
            if (cur.IsElement)
            {
                var xmlId = cur.GetAttribute(XdmConstants.NsXml, "id");
                var plainId = cur.GetAttribute("", "id");
                if ((xmlId != null && id.Equals(xmlId.Value?.Trim(), StringComparison.Ordinal)) || (plainId != null && id.Equals(plainId.Value?.Trim(), StringComparison.Ordinal)))
                    return cur;
            }
            for (int i = cur.ChildCount - 1; i >= 0; --i)
                stack.Add(cur.GetChildAtIndex(i));
        }
        return null;
    }

    /// <summary>
    /// The documents of a collection, in declaration order (or file name order
    /// for a directory collection). A member declared as <code>file#id</code>
    /// contributes the element with that <code>xml:id</code> or <code>id</code>
    /// instead of the document.
    /// </summary>
    public IReadOnlyList<IXdmItem>? ResolveCollection(ResourceUri uri)
    {
        List<string>? paths = GetCollectionPaths(uri.AbsoluteUri);
        if (paths == null)
            return null;
        List<string>? fragments = this.collectionFragments.Get(uri.AbsoluteUri);
        if (fragments == null)
            fragments = this.collectionFragments.Get(uri.AbsoluteUri .EndsWith("/", StringComparison.Ordinal) ? uri.AbsoluteUri[..^1] : uri.AbsoluteUri + "/")!;
        List<IXdmNode> ret = new();
        for (int i = 0; i < paths.Count; ++i)
        {
            IXdmNode doc;
            try
            {
                doc = this.docs.GetDocumentOrThrow(paths.Get(i));
            }
            catch (XmlException ex)
            {
                throw new XPathException("FODC0002", "Member '" + paths.Get(i) + "' of collection '" + uri.AbsoluteUri + "' cannot be parsed", ex);
            }
            // A member "file#id" is the element with that ID (collection-004)
            string? fragment = fragments != null && fragments.Count == paths.Count ? fragments.Get(i) : null;
            if (fragment == null)
                ret.Add(doc);
            else
            {
                IXdmNode? element = FindById(doc, fragment);
                if (element == null)
                    throw new XPathException("FODC0002", "Member '" + paths.Get(i) + "#" + fragment + "' of collection '" + uri.AbsoluteUri + "' not found");
                ret.Add(element);
            }
        }
        return ret;
    }

    /// <summary>
    /// The <code>file:</code> URIs of the members of a collection (for
    /// <code>fn:uri-collection</code>), in the order of
    /// .resolveCollection(ResourceUri); fragments of members are not part of
    /// them.
    /// </summary>
    public IReadOnlyList<string>? ResolveUriCollection(ResourceUri uri)
    {
        List<string>? paths = GetCollectionPaths(uri.AbsoluteUri);
        if (paths == null)
            return null;
        List<string> ret = new();
        foreach (var path in paths)
            ret.Add(GetFileUri(path));
        return ret;
    }
}
