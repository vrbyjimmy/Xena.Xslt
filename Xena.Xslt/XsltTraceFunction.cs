// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using Xena.XPath.Xdm;

namespace Xena.Xslt;

/// <summary>
/// An executed stylesheet function (<code>xsl:function</code>) as passed to an
/// IXsltTraceListener.
/// </summary>
public sealed record XsltTraceFunction(XdmQName Name, int Arity, string? ModuleUri, int Line, int Column)
{}
