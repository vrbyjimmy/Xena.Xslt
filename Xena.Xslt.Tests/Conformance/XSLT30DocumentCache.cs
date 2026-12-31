// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using System.Xml;
using Xena.XPath.Xdm;

namespace Xena.Xslt.Tests.Conformance;

/// <summary>
/// Parses and caches the documents of one test set by absolute path, so the
/// same file yields the same node (the principal source and
/// <code>fn:doc</code> on its URI are identical). Unlike the QT3 cache, external
/// DTD subsets and entities are read: the suite's sources rely on local DTDs
/// for entities and ID attributes, and the Go harness reads them too. A file
/// that cannot be parsed is remembered with its error. Documents are parsed
/// without node locations; the stylesheet modules the resolver serves
/// (.getStylesheetModule(Path)) are parsed and cached separately, with
/// them. One instance per test set; not thread-safe.
/// </summary>
public sealed class XSLT30DocumentCache
{
    private readonly Dictionary<string, IXdmNode> docs = new(StringComparer.Ordinal);
    private readonly Dictionary<string, IXdmNode> modules = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Exception> failed = new(StringComparer.Ordinal);

    private IXdmNode GetOrThrow(string file, Dictionary<string, IXdmNode> cache, bool recordLocations)
    {
        if (cache.TryGetValue(file, out var cached))
            return cached;
        if (this.failed.TryGetValue(file, out var failed))
            throw failed;
        if (!File.Exists(file))
        {
            var ex = new XmlException("No such file: " + file, new FileNotFoundException(file));
            this.failed[file] = ex;
            throw ex;
        }
        try
        {
            var doc = XmlParsing.ParseFile(file, XSLT30ResourceResolver.GetFileUri(file), recordLocations, true);
            cache[file] = doc;
            return doc;
        }
        catch (Exception ex) when (ex is XmlException or IOException)
        {
            var error = ex as XmlException ?? new XmlException(ex.Message, ex);
            this.failed[file] = error;
            throw error;
        }
    }

    /// <summary>Get a document, parsing it on first access, or throw the parse error.</summary>
    public IXdmNode GetDocumentOrThrow(string file)
    {
        return GetOrThrow(file, this.docs, false);
    }

    /// <summary>Get a file parsed as a stylesheet module, parsing it on first access.</summary>
    public IXdmNode? GetStylesheetModule(string file)
    {
        try
        {
            return GetOrThrow(file, this.modules, true);
        }
        catch (XmlException)
        {
            return null;
        }
    }

    /// <summary>Get a document, parsing it on first access.</summary>
    public IXdmNode? GetDocument(string file)
    {
        try
        {
            return GetDocumentOrThrow(file);
        }
        catch (XmlException)
        {
            return null;
        }
    }
}
