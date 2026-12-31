// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using System.Xml;
using Xena.XPath.Xdm;

namespace Xena.Xslt.Util;

/// <summary>Parses XML text into an XDM tree that records the line and column of its nodes.</summary>
internal static class XmlParsing
{
    /// <summary>Parse XML text; the base URI, if any, becomes the document URI of the result.</summary>
    /// <param name="text">The XML text.</param>
    /// <param name="baseUri">The base URI of the text, may be <c>null</c>.</param>
    /// <param name="loadExternalEntities">Whether external entities and the external DTD subset are read.</param>
    /// <returns>The document node.</returns>
    /// <exception cref="XmlException">If the text is not well-formed.</exception>
    public static IXdmNode Parse(string text, string? baseUri, bool loadExternalEntities)
    {
        var ret = XdmParser.Parse(text, true, baseUri, ResolverFor(text, loadExternalEntities));
        if (baseUri != null && ret.DocumentUri == null)
            ret.DocumentUri = baseUri;
        return ret;
    }

    /// <summary>Parses a file of a <c>file:</c> URI, without reading external entities.</summary>
    /// <param name="fileUri">The URI of the file.</param>
    /// <returns>The document node, with the URI as its document URI.</returns>
    public static IXdmNode ParseFile(string fileUri) => ParseFile(new Uri(fileUri).LocalPath, fileUri, true, false);

    /// <summary>
    /// Parses a file, reading its external DTD subset and external entities if asked. A document of XML 1.1 is read without them.
    /// </summary>
    /// <param name="path">The path of the file.</param>
    /// <param name="documentUri">The document URI.</param>
    /// <param name="recordLocations">Whether the nodes keep their line and column.</param>
    /// <param name="loadExternalEntities">Whether external entities are read.</param>
    /// <returns>The document node.</returns>
    public static IXdmNode ParseFile(string path, string documentUri, bool recordLocations, bool loadExternalEntities)
    {
        IXdmNode ret;
        if (!loadExternalEntities || IsXml11(path) || !HasDoctype(path))
        {
            using var stream = File.OpenRead(path);
            ret = XdmParser.Parse(stream, recordLocations, documentUri);
        }
        else
        {
            var resolver = new XmlUrlResolver();
            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Parse,
                XmlResolver = resolver,
                MaxCharactersFromEntities = 10_000_000,
                IgnoreWhitespace = false,
                IgnoreComments = false,
                IgnoreProcessingInstructions = false,
            };
            using var stream = File.OpenRead(path);
            using var reader = XmlReader.Create(stream, settings, documentUri);
            ret = XdmParser.Parse(reader, recordLocations, documentUri, resolver);
        }
        ret.DocumentUri ??= documentUri;
        return ret;
    }

    /// <summary>
    /// The resolver of external entities for a text: none when the text has no document type declaration, as it can
    /// not refer to any then (and only a parse without a resolver reads the names of XML 1.0 fifth edition that
    /// System.Xml refuses).
    /// </summary>
    /// <param name="text">The XML text.</param>
    /// <param name="loadExternalEntities">Whether external entities are read.</param>
    /// <returns>The resolver, or <c>null</c>.</returns>
    internal static XmlResolver? ResolverFor(string text, bool loadExternalEntities)
    {
        return loadExternalEntities && text.Contains("<!DOCTYPE", StringComparison.Ordinal) ? new XmlUrlResolver() : null;
    }

    private static bool HasDoctype(string path)
    {
        // The declaration is in the prolog: read up to the first start tag (NULs of UTF-16 and UTF-32 dropped)
        using var stream = File.OpenRead(path);
        var prolog = new System.Text.StringBuilder();
        // The end of the comment or processing instruction the scan is in, whose text may hold any '<'
        string? until = null;
        int b;
        while ((b = stream.ReadByte()) >= 0)
        {
            if (b == 0)
                continue;
            if (until == null && prolog.Length > 0 && prolog[^1] == '<' && b != '!' && b != '?')
                return false;
            prolog.Append((char)b);
            if (until != null)
            {
                if (EndsWith(prolog, until))
                    until = null;
            }
            else if (EndsWith(prolog, "<!--"))
                until = "-->";
            else if (EndsWith(prolog, "<?"))
                until = "?>";
            else if (EndsWith(prolog, "<!DOCTYPE"))
                return true;
        }
        return false;
    }

    private static bool EndsWith(System.Text.StringBuilder text, string end)
    {
        return text.Length >= end.Length && text.ToString(text.Length - end.Length, end.Length) == end;
    }

    /// <summary>Whether the XML declaration of a file says version 1.1.</summary>
    private static bool IsXml11(string path)
    {
        var head = new byte[200];
        int read;
        using (var stream = File.OpenRead(path))
            read = stream.ReadAtLeast(head, head.Length, throwOnEndOfStream: false);
        var text = System.Text.Encoding.Latin1.GetString(head, 0, read).Replace("\0", string.Empty, StringComparison.Ordinal);
        var end = text.IndexOf("?>", StringComparison.Ordinal);
        if (!text.Contains("<?xml", StringComparison.Ordinal) || end < 0)
            return false;
        var decl = text[..end];
        return decl.Contains("version=\"1.1\"", StringComparison.Ordinal) || decl.Contains("version='1.1'", StringComparison.Ordinal);
    }
}
