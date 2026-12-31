// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using System.Text;
using Xena.XPath;
using Xena.XPath.Context;
using Xena.XPath.Xdm;

namespace Xena.Xslt.Tests.Conformance.QT3;

/// <summary>
/// Resolves the URIs an environment declares (sources with a <c>uri</c>, resources,
/// collections) to local files, a port of Go's <c>fotsResolver</c>. A URI not declared is
/// unavailable, with two exceptions taken over from Go: a <c>file:</c> URI of an existing file
/// (fn:doc requires it to be well-formed XML), and, for unparsed text only, a relative reference
/// resolved against the environment's base directory. The port has no schema processor: the schemas
/// of an environment are not read and its sources are not validated (the features schemaImport and
/// schemaValidation are not claimed).
/// </summary>
public sealed class QT3ResourceResolver : IResourceResolver
{
    private readonly string baseDir;
    private readonly QT3DocumentCache docs;
    private readonly Dictionary<string, string> byUri = [];
    private readonly Dictionary<string, string> encodingByUri = [];
    private readonly Dictionary<string, List<string>> collections = [];

    // Sources of this environment that carry a declared URI, by file
    private readonly Dictionary<string, IXdmNode> reparsed = [];

    /// <summary>
    /// Build the URI map of the environment: every <c>resource</c> with a URI and a file under
    /// its URI (with its declared encoding, lower case) and, for a relative URI, also under that URI
    /// resolved against the base directory; every <c>source</c> with a file under its declared
    /// URI (if any) and its own file URI; every <c>collection</c> under its URI (empty: the
    /// default collection) with the files of its sources, which are also mapped by their file URIs.
    /// </summary>
    public QT3ResourceResolver(QT3Environment env, QT3DocumentCache docs)
    {
        this.baseDir = Path.GetFullPath(env.BaseDir);
        this.docs = docs;
        foreach (var res in env.AllResources)
        {
            if (res.Uri.Length == 0 || res.File.Length == 0)
            {
                continue;
            }

            var path = GetAbsolutePath(this.baseDir, res.File);
            this.byUri[res.Uri] = path;
            this.encodingByUri[res.Uri] = res.Encoding.ToLowerInvariant();

            // A relative resource URI is also found after resolution against the
            // static base URI (the test set directory), as fn:json-doc does it
            if (!res.Uri.Contains(':', StringComparison.Ordinal))
            {
                var resolved = GetFileUri(Path.GetFullPath(Path.Combine(this.baseDir, res.Uri)));
                this.byUri.TryAdd(resolved, path);
                this.encodingByUri.TryAdd(resolved, res.Encoding.ToLowerInvariant());
            }
        }

        // A source is retrievable under its declared uri and under its own file URI
        foreach (var src in env.AllSources)
        {
            if (src.File.Length == 0)
            {
                continue;
            }

            var path = GetAbsolutePath(this.baseDir, src.File);
            if (src.Uri.Length != 0)
            {
                this.byUri[src.Uri] = path;
            }

            this.byUri[GetFileUri(path)] = path;
        }

        foreach (var col in env.AllCollections)
        {
            var paths = new List<string>();
            foreach (var src in col.Sources)
            {
                if (src.File.Length == 0)
                {
                    continue;
                }

                var path = GetAbsolutePath(this.baseDir, src.File);
                paths.Add(path);
                this.byUri[GetFileUri(path)] = path;
            }

            this.collections[col.Uri] = paths;
        }
    }

    /// <summary>
    /// Decode unparsed text: a declared ISO-8859-1 resource encoding (the "HTTP header") wins, then a
    /// byte order mark (UTF-16BE, UTF-16LE, UTF-8; it is removed), then the requested encoding, then
    /// UTF-8. Any other declared encoding is ignored. Except for ISO-8859-1, decoding is strict.
    /// </summary>
    public static string? DecodeText(byte[] bytes, string? declaredEncoding, string? requestedEncoding)
    {
        if (declaredEncoding?.ToLowerInvariant() is "iso-8859-1" or "latin1" or "latin-1")
        {
            return Encoding.Latin1.GetString(bytes);
        }

        var n = bytes.Length;
        if (n >= 2 && bytes[0] == 0xfe && bytes[1] == 0xff)
        {
            return DecodeStrict(bytes, 2, new UnicodeEncoding(true, false, true));
        }

        if (n >= 2 && bytes[0] == 0xff && bytes[1] == 0xfe)
        {
            return DecodeStrict(bytes, 2, new UnicodeEncoding(false, false, true));
        }

        if (n >= 3 && bytes[0] == 0xef && bytes[1] == 0xbb && bytes[2] == 0xbf)
        {
            return DecodeStrict(bytes, 3, new UTF8Encoding(false, true));
        }

        return DecodeStrict(bytes, 0, GetEncoding(requestedEncoding) ?? new UTF8Encoding(false, true));
    }

    /// <summary>Resolve a relative file name of the catalog against a base directory.</summary>
    public static string GetAbsolutePath(string baseDir, string relative) => Path.GetFullPath(Path.Combine(baseDir, relative));

    /// <summary>Get the <c>file:</c> URI of a path.</summary>
    public static string GetFileUri(string path) => new Uri(path).AbsoluteUri;

    /// <summary>Get the parsed document of a source of the environment.</summary>
    public IXdmNode? GetSourceDocument(QT3Environment.Source source)
    {
        if (source.File.Length == 0)
        {
            return null;
        }

        var path = GetAbsolutePath(this.baseDir, source.File);
        if (source.Role.StartsWith('$') && source.Uri.Length != 0)
        {
            // A variable-bound source with a declared URI is the document known by
            // that URI: its document URI is the declared one, and fn:doc of either
            // URI returns this same node. Like Go.
            if (this.docs.GetDocument(path) == null)
            {
                return null;
            }

            try
            {
                var doc = QT3DocumentCache.ParseFile(path);
                doc.DocumentUri = source.Uri;
                this.reparsed[path] = doc;
                return doc;
            }
            catch (System.Xml.XmlException)
            {
                return null;
            }
        }

        return this.docs.GetDocument(path);
    }

    /// <summary>
    /// Resolve <c>fn:doc</c>: a declared URI, else any <c>file:</c> URI. A source this
    /// resolver re-parsed is returned as that node, anything else through the document cache.
    /// </summary>
    public IXdmNode? ResolveDocument(ResourceUri uri)
    {
        var file = this.byUri.GetValueOrDefault(uri.AbsoluteUri) ?? FileUriToPath(uri.AbsoluteUri);
        if (file == null)
        {
            return null;
        }

        return this.reparsed.GetValueOrDefault(file) ?? this.docs.GetDocument(file);
    }

    /// <summary>
    /// Resolve a stylesheet module: the file of a declared URI, else of any <c>file:</c> URI,
    /// parsed with node locations each time (no cache: a module need not be the same node per call).
    /// </summary>
    public IXdmNode? ResolveStylesheetModule(ResourceUri uri)
    {
        var file = this.byUri.GetValueOrDefault(uri.AbsoluteUri) ?? FileUriToPath(uri.AbsoluteUri);
        if (file == null || !File.Exists(file))
        {
            return null;
        }

        try
        {
            return QT3DocumentCache.ParseFile(file, true);
        }
        catch (System.Xml.XmlException)
        {
            return null;
        }
    }

    /// <summary>
    /// Resolve unparsed text (see <see cref="GetTextPath"/>) and decode it with <see cref="DecodeText"/>,
    /// using the encoding declared for exactly this URI.
    /// </summary>
    public string? ResolveText(ResourceUri uri, string? encoding)
    {
        var path = this.GetTextPath(uri.AbsoluteUri);
        if (path == null)
        {
            return null;
        }

        byte[] bytes;
        try
        {
            bytes = File.ReadAllBytes(path);
        }
        catch (IOException)
        {
            return null;
        }

        return DecodeText(bytes, this.encodingByUri.GetValueOrDefault(uri.AbsoluteUri), encoding)
            ?? throw XPathException.Of("FOUT1190", "The resource '" + uri.AbsoluteUri + "' cannot be decoded");
    }

    /// <inheritdoc/>
    public IReadOnlyList<IXdmItem>? ResolveCollection(ResourceUri uri)
    {
        if (!this.collections.TryGetValue(uri.AbsoluteUri, out var paths))
        {
            return null;
        }

        var ret = new List<IXdmItem>();
        foreach (var path in paths)
        {
            if (this.docs.GetDocument(path) is { } doc)
            {
                ret.Add(doc);
            }
        }

        return ret;
    }

    /// <inheritdoc/>
    public IReadOnlyList<string>? ResolveUriCollection(ResourceUri uri) =>
        this.collections.TryGetValue(uri.AbsoluteUri, out var paths) ? paths.Select(GetFileUri).ToList() : null;

    private static string? FileUriToPath(string uri)
    {
        if (!uri.StartsWith("file:", StringComparison.Ordinal))
        {
            return null;
        }

        try
        {
            var parsed = new Uri(uri);
            return parsed.IsFile ? Path.GetFullPath(parsed.LocalPath) : null;
        }
        catch (UriFormatException)
        {
            return null;
        }
    }

    private static Encoding? GetEncoding(string? name)
    {
        if (string.IsNullOrEmpty(name))
        {
            return null;
        }

        try
        {
            var found = CodePagesEncodingProvider.Instance.GetEncoding(name) ?? Encoding.GetEncoding(name);
            return Encoding.GetEncoding(found.CodePage, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    private static string? DecodeStrict(byte[] bytes, int offset, Encoding encoding)
    {
        try
        {
            return encoding.GetString(bytes, offset, bytes.Length - offset);
        }
        catch (DecoderFallbackException)
        {
            return null;
        }
    }

    /// <summary>
    /// Find the file for unparsed text: a declared URI first; then a <c>file:</c> URI, mapped to
    /// its declared entry if its normalised form is declared (<c>file:/x</c> and
    /// <c>file:///x</c>); then, for a relative reference without scheme or leading slash, the
    /// path resolved against the base directory. The last two are only used if they name an existing
    /// regular file.
    /// </summary>
    private string? GetTextPath(string uri)
    {
        if (this.byUri.TryGetValue(uri, out var declared))
        {
            return declared;
        }

        var candidate = FileUriToPath(uri);
        if (candidate != null && this.byUri.TryGetValue(GetFileUri(candidate), out var declaredByPath))
        {
            // file:/x and file:///x name the same file
            return declaredByPath;
        }

        if (candidate == null && uri.Length != 0 && !uri.Contains(':', StringComparison.Ordinal) && !uri.StartsWith('/'))
        {
            candidate = Path.GetFullPath(Path.Combine(this.baseDir, uri));
        }

        return candidate != null && File.Exists(candidate) ? candidate : null;
    }
}
