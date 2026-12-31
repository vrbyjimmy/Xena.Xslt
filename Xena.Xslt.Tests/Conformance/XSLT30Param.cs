// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using Xena.XPath.Xdm;

namespace Xena.Xslt.Tests.Conformance;

/// <summary>
/// A catalog <code>&lt;param&gt;</code>: a stylesheet parameter (in
/// <code>&lt;test&gt;</code> or <code>&lt;environment&gt;</code>), a parameter of
/// the initial template or mode, or an argument of the initial function.
/// </summary>
public sealed record XSLT30Param(XdmQName? Name, string LexicalName, string Select, string As, bool IsStatic, bool Tunnel, OrderedDictionary<string, string> Namespaces)
{}
