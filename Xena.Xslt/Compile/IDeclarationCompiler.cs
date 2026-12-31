// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using Xena.Xslt.Tree;

namespace Xena.Xslt.Compile;

/// <summary>
/// Compiles one top-level declaration element (a child of xsl:stylesheet). It
/// stores what it compiles in the stylesheet, typically via
/// Object).
/// </summary>
public interface IDeclarationCompiler
{
    /// <summary>Compile a top-level declaration.</summary>
    void Compile(CompileContext ctx, XslElement element);
}
