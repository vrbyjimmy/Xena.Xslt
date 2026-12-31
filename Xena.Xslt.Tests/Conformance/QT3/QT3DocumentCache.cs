// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using Xena.XPath.Xdm;

namespace Xena.Xslt.Tests.Conformance.QT3;

/// <summary>
/// Parses and caches the documents of one test set by absolute path, so the
/// same file yields the same node: a source document and the result of
/// <c>fn:doc</c> on its URI are identical, which is what
/// <c>fn:doc</c>'s stability rule asks for. A file that cannot be parsed
/// is remembered as unavailable. Documents validated against a schema are
/// not supported (no schema processor). One instance per test set; not thread-safe.
/// </summary>
public sealed class QT3DocumentCache
{
    private Dictionary<string, IXdmNode> docs = new();
    private readonly HashSet<string> failed = new();

    /// <summary>Create an empty cache.</summary>
    public QT3DocumentCache()
    {}

    /// <summary>Get a document, parsing it on first access.</summary>
    public IXdmNode? GetDocument(string file)
    {
        if (this.docs.TryGetValue(file, out var cached))
            return cached;
        if (this.failed.Contains(file))
            return null;
        if (!File.Exists(file))
        {
            this.failed.Add(file);
            return null;
        }

        try
        {
            var doc = ParseFile(file);
            this.docs[file] = doc;
            return doc;
        }
        catch (System.Xml.XmlException)
        {
            this.failed.Add(file);
            return null;
        }
    }

    /// <summary>Parses a file, its document URI the file URI.</summary>
    internal static IXdmNode ParseFile(string file, bool recordLocations = false)
    {
        using var stream = File.OpenRead(file);
        return XdmParser.Parse(stream, recordLocations, new Uri(file).AbsoluteUri);
    }
}
