// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using Xena.XPath.Xdm;

namespace Xena.Xslt;

/// <summary>
/// An evaluated XPath expression of a stylesheet as passed to an
/// IXsltTraceListener: the expression of an attribute such as
/// <code>test</code> or <code>select</code>, one expression part of an
/// attribute value template, or one expression part of a text value template.
/// Two values are equal when all components are equal, so they can serve as
/// keys for per-expression statistics.
/// </summary>
public sealed record XsltTraceExpression(XdmQName ElementName, XdmQName? AttributeName, string Source, string? ModuleUri, int Line, int Column)
{}
