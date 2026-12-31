// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using Xena.XPath;

namespace Xena.Xslt;

/// <summary>
/// A warning of the stylesheet compiler, reported to the IXsltCompileWarningListener of
/// XsltCompileOptions.setCompileWarningListener(IXsltCompileWarningListener).
/// </summary>
public sealed record XsltCompileWarning(string Message, string? ModuleUri, int Line, int Column, XPathLanguageWarning? LanguageWarning)
{}
