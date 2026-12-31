// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using Xena.XPath.Xdm;

namespace Xena.Xslt;

/// <summary>
/// An executed <code>xsl:template</code> as passed to an
/// IXsltTraceListener: a template rule invoked by
/// <code>xsl:apply-templates</code>, <code>xsl:next-match</code> or
/// <code>xsl:apply-imports</code>, or a named template invoked by
/// <code>xsl:call-template</code> or as initial template. Two values are equal
/// when all components are equal, so they can serve as keys for per-template
/// statistics.
/// </summary>
public sealed record XsltTraceTemplate(string? MatchPattern, XdmQName? Mode, XdmQName? Name, double Priority, string? ModuleUri, int Line, int Column)
{
    /// <summary>Check whether the template was invoked as a template rule.</summary>
    public bool IsTemplateRule => MatchPattern != null;
}
