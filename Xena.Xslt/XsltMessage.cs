// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using Xena.XPath.Value;
using Xena.XPath.Xdm;

namespace Xena.Xslt;

/// <summary>
/// One message of a transformation: an executed <code>xsl:message</code>, a
/// failed <code>xsl:assert</code> or a processor warning, as passed to an
/// IXsltMessageListener and attached to an XsltException.
/// </summary>
public sealed record XsltMessage(XsltMessageKind Kind, string Text, XdmSequence Content, bool Terminate, XdmQName? ErrorCode, string? ModuleUri, int Line, int Column)
{}
