// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using Xena.Xslt.Compile;

namespace Xena.Xslt.Ext.Iterate;

/// <summary>
/// The iteration family (XSLT 3.0 section 7.2): xsl:iterate, xsl:break,
/// xsl:next-iteration and xsl:on-completion.
/// </summary>
internal sealed class IterateExtension : IXsltExtension
{
    /// <summary>Create the extension. Instantiated by reflection when the XsltExtensionRegistry is built.</summary>
    public IterateExtension()
    {}

    public void Register(XsltExtensionRegistry registry)
    {
        registry.RegisterInstruction("iterate", IterateInstruction.CompileIterate);
        registry.RegisterInstruction("break", IterateInstruction.CompileBreak);
        registry.RegisterInstruction("next-iteration", IterateInstruction.CompileNextIteration);
    }
}
