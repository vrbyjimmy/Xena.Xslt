// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using Xena.Xslt.Compile;

namespace Xena.Xslt.Ext.Number;

/// <summary>Registers the xsl:number instruction.</summary>
internal sealed class NumberExtension : IXsltExtension
{
    /// <summary>Create the extension. Instantiated by reflection when the XsltExtensionRegistry is built.</summary>
    public NumberExtension()
    {}

    /// <summary>Register the compiler of the xsl:number instruction.</summary>
    public void Register(XsltExtensionRegistry registry)
    {
        registry.RegisterInstruction("number", NumberInstruction.Compile);
    }
}
