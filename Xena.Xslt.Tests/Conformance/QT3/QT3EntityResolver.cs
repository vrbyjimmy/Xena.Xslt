// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using System.Xml;

namespace Xena.Xslt.Tests.Conformance.QT3;

/// <summary>
/// The entity resolver of <c>fn:parse-xml</c> for the suite (phoxtrot's <c>QT3ResourceResolver.PARSE_XML_ENTITY_RESOLVER</c>):
/// the external DTD subset and external entities are read from local files (the suite's), never from the network.
/// </summary>
internal sealed class QT3EntityResolver : XmlResolver
{
    /// <summary>The one instance.</summary>
    public static readonly QT3EntityResolver Instance = new();

    private QT3EntityResolver()
    {
    }

    /// <inheritdoc/>
    public override object? GetEntity(Uri absoluteUri, string? role, Type? ofObjectToReturn)
    {
        if (!absoluteUri.IsFile)
        {
            throw new XmlException("Only a file of the suite is read: " + absoluteUri);
        }

        return File.OpenRead(absoluteUri.LocalPath);
    }
}
