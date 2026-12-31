// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
namespace Xena.Xslt.Compile;

/// <summary>
/// An instruction family (xsl:number, xsl:for-each-group, ...) registering its
/// instructions, declarations, functions and hooks. Implementations need a
/// public no-argument constructor; see XsltExtensionRegistry for how
/// they are found.
/// </summary>
internal interface IXsltExtension
{
    /// <summary>
    /// Register the instructions, declarations, functions and hooks of the
    /// extension.
    /// </summary>
    void Register(XsltExtensionRegistry registry);
}
