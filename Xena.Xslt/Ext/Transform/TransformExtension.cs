// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using Xena.Xslt;
using Xena.Xslt.Compile;
using Xena.Xslt.Model;

namespace Xena.Xslt.Ext.Transform;

/// <summary>
/// The XSLT side of fn:transform: the function itself is registered by
/// Xena.XPath, and this extension installs <see cref="XsltTransformHandler"/> as its
/// processor (<see cref="Xena.XPath.Fn.FnTransform.Handler"/>, unless a host set one) when the
/// extension registry is built, before the first stylesheet compiles. It also remembers the compile options of every stylesheet,
/// so that a transformation started from it compiles with the same resolver and
/// finds the same library packages (option <code>package-name</code>).
/// </summary>
public sealed class TransformExtension : IXsltExtension
{
    private static readonly object KeyOptions = new object();

    /// <summary>Create the extension. Instantiated by reflection when the XsltExtensionRegistry is built.</summary>
    public TransformExtension()
    {
        Xena.XPath.Fn.FnTransform.Handler ??= new XsltTransformHandler();
    }


    internal static XsltCompileOptions? GetCompileOptions(CompiledStylesheet sheet)
    {
        return sheet.GetExtensionData(KeyOptions) is XsltCompileOptions options ? options : null;
    }

    /// <summary>
    /// Register a compile finisher that stores the options of the compiler as
    /// extension data of each compiled stylesheet, for
    /// .getCompileOptions(CompiledStylesheet).
    /// </summary>
    public void Register(XsltExtensionRegistry registry)
    {
        registry.RegisterCompileFinisher(ctx => ctx.Stylesheet
            .PutExtensionData(KeyOptions, ctx.Compiler .Options));
    }
}
