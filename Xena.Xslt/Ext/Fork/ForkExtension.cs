// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using Xena.Xslt.Compile;
using Xena.Xslt.Instr;
using Xena.Xslt.Streaming;
using Xena.Xslt.Tree;

namespace Xena.Xslt.Ext.Fork;

/// <summary>
/// xsl:fork (XSLT 3.0 section 16). Without streaming the result is the
/// concatenation of the results of its xsl:sequence (or single
/// xsl:for-each-group) children, which is what evaluating the content as a
/// sequence constructor gives. Over the records of a streamed document every
/// prong reads the same pass (StreamConsumer.CreateFork). The content
/// model is checked by the core.
/// </summary>
internal sealed class ForkExtension : IXsltExtension
{
    /// <summary>Create the extension. Instantiated by reflection when the XsltExtensionRegistry is built.</summary>
    public ForkExtension()
    {}

    /// <summary>
    /// Compile xsl:fork. The content is compiled as an ordinary sequence
    /// constructor, so outside streaming the prongs run one after the other and
    /// their results are concatenated in order. If the streaming analysis made
    /// this xsl:fork the consumer of a streamed document
    /// (StreamConsumer.CreateFork returns non-<c>null</c>), the
    /// instruction first tries to drive all prongs over one pass of the live
    /// stream and falls back to the buffered sequence constructor only when the
    /// records are not consumed that way at run time.
    /// </summary>
    private static IInstruction CompileFork(CompileContext ctx, XslElement el)
    {
        SequenceConstructor body = ctx.CompileContent(el);
        // Over the records of a streamed document, if it is the consumer
        StreamConsumer? streamed = StreamConsumer.CreateFork(ctx, el);
        if (streamed == null)
            return new CompiledInstruction(el, body.Execute);
        return new CompiledInstruction(el, (rtCtx, rtOut) => {
            if (!streamed.Drive(rtCtx, rtOut))
                body.Execute(rtCtx, rtOut);
        });
    }

    public void Register(XsltExtensionRegistry registry)
    {
        registry.RegisterInstruction("fork", ForkExtension.CompileFork);
    }
}
