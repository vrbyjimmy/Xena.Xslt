// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using Xena.XPath.Xdm;

namespace Xena.Xslt;

/// <summary>
/// An evaluated global variable or parameter (a top-level
/// <code>xsl:variable</code> or <code>xsl:param</code>) as passed to an
/// IXsltTraceListener. Two values are equal when all components are
/// equal.
/// </summary>
public sealed record XsltTraceVariable(XdmQName Name, bool Parameter, string? ModuleUri, int Line, int Column)
{}
