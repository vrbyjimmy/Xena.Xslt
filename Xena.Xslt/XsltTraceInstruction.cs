// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using Xena.XPath.Xdm;

namespace Xena.Xslt;

/// <summary>
/// An executed instruction of a sequence constructor as passed to an
/// IXsltTraceListener: an XSLT instruction such as
/// <code>xsl:if</code>, <code>xsl:variable</code> or
/// <code>xsl:apply-templates</code>, an extension instruction or a literal
/// result element.
/// </summary>
public sealed record XsltTraceInstruction(XdmQName Name, string? ModuleUri, int Line, int Column)
{}
