// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using Xena.XPath.Xdm;
using Xena.Xslt;

namespace Xena.Xslt.Tests.Conformance;

/// <summary>
/// Compiles a stylesheet for the case runner. The real implementation is
/// .ENGINE (XsltCompiler); unit tests plug in a fake.
/// </summary>
public interface IXSLT30Compiler
{
    /// <summary>Gets the engine under test.</summary>
    static IXSLT30Compiler Engine { get; } = new EngineCompiler();


    /// <summary>Compile a stylesheet from its text.</summary>
    IXsltExecutable Compile(string stylesheet, XsltCompileOptions options);

    /// <summary>Compile an embedded stylesheet from its element.</summary>
    IXsltExecutable Compile(IXdmNode stylesheet, XsltCompileOptions options);
}

/// <summary>The engine under test: <see cref="XsltCompiler"/>.</summary>
internal sealed class EngineCompiler : IXSLT30Compiler
{
    public IXsltExecutable Compile(string stylesheet, XsltCompileOptions options) => XsltCompiler.Compile(stylesheet, options);

    public IXsltExecutable Compile(IXdmNode stylesheet, XsltCompileOptions options) => XsltCompiler.Compile(stylesheet, options);
}
