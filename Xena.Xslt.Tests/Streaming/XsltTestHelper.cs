// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using Xena.XPath.Value;
using Xena.XPath.Xdm;

namespace Xena.Xslt.Tests.Streaming;

/// <summary>Shared helpers of the streaming tests.</summary>
internal static class XsltTestHelper
{
    /// <summary>The usual stylesheet start tag.</summary>
    public const string Sheet = "<xsl:stylesheet version='3.0' xmlns:xsl='http://www.w3.org/1999/XSL/Transform'" +
        " xmlns:xs='http://www.w3.org/2001/XMLSchema'>";

    /// <summary>The stylesheet end tag.</summary>
    public const string End = "</xsl:stylesheet>";

    public static IXdmNode Parse(string xml) => XdmParser.Parse(xml);

    /// <summary>Compile and run a stylesheet, returning the serialized principal result.</summary>
    public static string Transform(string sheet, string? source, IDictionary<string, string>? parameters)
    {
        var exec = XsltCompiler.Compile(sheet, new XsltCompileOptions());
        var request = new XsltTransformRequest();
        if (source != null)
        {
            request.SetGlobalContextItem(Parse(source));
        }

        if (parameters != null)
        {
            foreach (var entry in parameters)
            {
                request.Params()[new XdmQName(entry.Key)] = XdmSequence.Of(XdmAtomic.Untyped(entry.Value));
            }
        }

        return exec.Transform(request).PrincipalSerialized;
    }

    /// <summary>A fresh empty temporary directory, deleted at process end at the latest.</summary>
    public static string NewTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "xena-xslt-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    /// <summary>The file URI of a path.</summary>
    public static string FileUri(string path) => new Uri(Path.GetFullPath(path)).AbsoluteUri;
}
