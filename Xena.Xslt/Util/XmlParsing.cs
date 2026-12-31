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
        var ret = XdmParser.Parse(text, true, baseUri, loadExternalEntities ? new XmlUrlResolver() : null);
        if (baseUri != null && ret.DocumentUri == null)
            ret.DocumentUri = baseUri;
        return ret;
    }

    /// <summary>Parse a local XML file given by its URI, without external entities.</summary>
    /// <param name="fileUri">The absolute <c>file:</c> URI.</param>
    /// <returns>The document node.</returns>
    /// <exception cref="XmlException">If the file is not well-formed.</exception>
    /// <exception cref="IOException">If the file cannot be read.</exception>
    public static IXdmNode ParseFile(string fileUri)
    {
        using var stream = File.OpenRead(new Uri(fileUri).LocalPath);
        var ret = XdmParser.Parse(stream, true, fileUri);
        ret.DocumentUri ??= fileUri;
        return ret;
    }
}
