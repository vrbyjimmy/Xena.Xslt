// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using System.Xml;
using Xena.XPath;
using Xena.XPath.Xdm;
using Xena.Xslt.Compile;

namespace Xena.Xslt;

/// <summary>
/// Entry point: compile an XSLT 3.0 stylesheet (or package). Owner: XSLT core
/// workstream.
/// </summary>
public sealed class XsltCompiler
{
    private static readonly XsltCompiler Instance = new XsltCompiler();

    private XsltCompiler()
    {}

    /// <summary>
    /// Parse the stylesheet text (with the base URI of the options as system ID
    /// and document URI, and their external entity setting) and compile it with
    /// XsltCompileOptions).
    /// </summary>
    public static IXsltExecutable Compile(string stylesheet, XsltCompileOptions options)
    {
        ValueEnforcer.NotNull(stylesheet, "Stylesheet");
        ValueEnforcer.NotNull(options, "Options");
        IXdmNode doc;
        try
        {
            doc = XmlParsing.Parse(stylesheet, options.BaseUri, options.IsLoadExternalEntities);
        }
        catch (XmlException ex)
        {
            throw new XsltException("XTSE0010", "The stylesheet is not well-formed: " + ex.Message, options.BaseUri, 0, 0);
        }
        if (options.BaseUri != null && doc.DocumentUri == null)
            doc.DocumentUri = options.BaseUri;
        return Compile(doc, options);
    }

    /// <summary>
    /// Compile from an already parsed stylesheet document (e.g. an embedded
    /// stylesheet element or a stylesheet built in memory). The compilation runs
    /// on the thread <c>XsltCompileOptions.GetThreading</c> selects, by
    /// default a worker thread with a large stack (see LargeStackRunner;
    /// in place when already on one), so deeply nested stylesheets and
    /// expressions do not overflow the caller's stack.
    /// </summary>
    public static IXsltExecutable Compile(IXdmNode stylesheet, XsltCompileOptions options)
    {
        ValueEnforcer.NotNull(stylesheet, "Stylesheet");
        ValueEnforcer.NotNull(options, "Options");
        return LargeStackRunner.Run(() => StylesheetCompiler.Compile(stylesheet, options), "xena-xslt-compile", options.Threading);
    }
}
