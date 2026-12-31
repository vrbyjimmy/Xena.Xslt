// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using System.Text;
using System.Xml;
using Xena.XPath.Context;
using Xena.XPath.Xdm;
using Xena.Xslt.Util;

namespace Xena.Xslt;

/// <summary>
/// A resolver that reads <code>file:</code> URIs and nothing else. Used for
/// stylesheet modules when the compile options give no resolver; set it on a
/// transform request to let <c>doc()</c>, <c>document()</c> and
/// <c>unparsed-text()</c> read local files. Stylesheet modules
/// (<c>ResolveStylesheetModule</c>) are parsed with node locations,
/// documents (<c>ResolveDocument</c>) without.
/// </summary>
public sealed class FileResourceResolver : IResourceResolver
{
    /// <summary>The shared instance, without external entities.</summary>
    public static readonly FileResourceResolver Instance = new FileResourceResolver(false);

    private readonly bool loadExternalEntities;

    /// <summary>Create a resolver for local files.</summary>
    public FileResourceResolver(bool loadExternalEntities)
    {
        this.loadExternalEntities = loadExternalEntities;
    }

    /// <summary>Get the local file a URI refers to, or <c>null</c> if it is no file URI of an existing file.</summary>
    public static string? GetLocalPath(string absoluteUri)
    {
        if (!absoluteUri.StartsWith("file:", StringComparison.Ordinal))
            return null;
        try
        {
            var s = absoluteUri;
            var hash = s.IndexOf('#');
            if (hash >= 0)
                s = s[..hash];
            var path = new Uri(s).LocalPath;
            return File.Exists(path) ? path : null;
        }
        catch (Exception ex) when (ex is UriFormatException or InvalidOperationException or ArgumentException)
        {
            return null;
        }
    }

    private IXdmNode? ParseImpl(string absoluteUri, bool recordLocations)
    {
        var path = GetLocalPath(absoluteUri);
        if (path == null)
            return null;
        try
        {
            var text = File.ReadAllText(path);
            var ret = XdmParser.Parse(text, recordLocations, absoluteUri, XmlParsing.ResolverFor(text, this.loadExternalEntities));
            if (ret.DocumentUri == null)
                ret.DocumentUri = absoluteUri;
            return ret;
        }
        catch (Exception ex) when (ex is XmlException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Parse the local file, without node locations.</summary>
    public IXdmNode? ResolveDocument(ResourceUri uri)
    {
        return ParseImpl(uri.AbsoluteUri, false);
    }

    /// <summary>Parse the local file with node locations, for error messages that name a line.</summary>
    public IXdmNode? ResolveStylesheetModule(ResourceUri uri)
    {
        return ParseImpl(uri.AbsoluteUri, true);
    }

    /// <summary>
    /// Open the local file for streamed reading, without node locations. Unlike
    /// <see cref="ResolveDocument(ResourceUri)"/>, errors while opening the stream are thrown,
    /// not turned into <c>null</c>.
    /// </summary>
    /// <param name="uri">The URI; its absolute URI is read.</param>
    /// <param name="stripWhitespace">Decides by element name whether whitespace-only text is stripped, or <c>null</c> to keep all text.</param>
    /// <returns>The reader, or <c>null</c> if the URI names no local file.</returns>
    /// <exception cref="XdmStreamUnsupportedException">The document is to be read in full instead.</exception>
    /// <exception cref="XmlException">The stream cannot be opened.</exception>
    public XdmStreamReader? OpenDocumentStream(ResourceUri uri, Func<XdmQName, bool>? stripWhitespace)
    {
        var path = GetLocalPath(uri.AbsoluteUri);
        if (path == null)
            return null;
        var ret = XdmStreamReader.Open(File.OpenRead(path), uri.AbsoluteUri, this.loadExternalEntities, stripWhitespace, false, false);
        if (ret.Document is XdmDocumentNode doc && doc.DocumentUri == null)
            doc.DocumentUri = uri.AbsoluteUri;
        return ret;
    }

    /// <summary>Read the local file as text.</summary>
    public string? ResolveText(ResourceUri uri, string? encoding)
    {
        var path = GetLocalPath(uri.AbsoluteUri);
        if (path == null)
            return null;
        try
        {
            var charset = encoding == null ? new UTF8Encoding(false) : Encoding.GetEncoding(encoding);
            return File.ReadAllText(path, charset);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }
}
