// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using Xena.Xslt.Compile;
using Xena.Xslt.Instr;
using Xena.Xslt.Tree;

namespace Xena.Xslt.Ext.Fork;

/// <summary>
/// xsl:fork (XSLT 3.0 section 16). Without streaming the result is the
/// concatenation of the results of its xsl:sequence (or single
/// xsl:for-each-group) children, which is what evaluating the content as a
/// sequence constructor gives. The content model is checked by the core.
/// </summary>
internal sealed class ForkExtension : IXsltExtension
{
    /// <summary>Create the extension. Instantiated by reflection when the XsltExtensionRegistry is built.</summary>
    public ForkExtension()
    {}

    /// <summary>
    /// Compile xsl:fork. The content is compiled as an ordinary sequence
    /// constructor, so the prongs run one after the other and their results are
    /// concatenated in order.
    /// </summary>
    private static IInstruction CompileFork(CompileContext ctx, XslElement el)
    {
        SequenceConstructor body = ctx.CompileContent(el);
        return new CompiledInstruction(el, body.Execute);
    }

    public void Register(XsltExtensionRegistry registry)
    {
        registry.RegisterInstruction("fork", ForkExtension.CompileFork);
    }
}
