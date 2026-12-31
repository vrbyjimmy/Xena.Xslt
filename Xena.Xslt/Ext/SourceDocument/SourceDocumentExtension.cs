// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using Xena.XPath;
using Xena.XPath.Context;
using Xena.XPath.Fn;
using Xena.XPath.Xdm;
using Xena.Xslt;
using Xena.Xslt.Compile;
using Xena.Xslt.Ext.Accumulator;
using Xena.Xslt.Instr;
using Xena.Xslt.Model;
using Xena.Xslt.Runtime;
using Xena.Xslt.Schema;
using Xena.Xslt.Tree;

namespace Xena.Xslt.Ext.SourceDocument;

/// <summary>
/// xsl:source-document (XSLT 3.0 section 18.1). Streaming is not claimed, so the document is read
/// in full; the streamable declaration still counts for the accumulator rules that depend on it
/// (XTDE3362).
/// </summary>
public sealed class SourceDocumentExtension : IXsltExtension
{
    /// <summary>Create the extension. Instantiated by reflection when the XsltExtensionRegistry is built.</summary>
    public SourceDocumentExtension()
    {}

    /// <summary>
    /// Compile xsl:source-document (XSLT 3.0 section 18.1). Static checks: streamable must be an XSLT
    /// boolean (XTSE0020); validation must be one of strict, lax, preserve or strip (XTSE0020), and
    /// strict or lax as well as a type attribute need a schema-aware stylesheet (XTSE1660). The
    /// use-accumulators names are registered with the accumulator family.
    ///
    /// At run time the href AVT is trimmed, converted from an IRI and resolved against the static base
    /// URI if that is absolute (a resolution failure is FODC0005). The
    /// document is loaded in full through the document cache of the engine (a <code>null</code>
    /// result, i.e. a fragment identifier that selects nothing, is FODC0002); with validation other
    /// than preserve a deep copy (type annotations dropped for strip) is validated and used instead,
    /// so the cached document stays unchanged. The body runs with the loaded node as context item
    /// (position and size 1) while the accumulators applicable to the tree are restricted to the
    /// use-accumulators names.
    /// </summary>
    private static IInstruction CompileSourceDocument(CompileContext ctx, XslElement el)
    {
        Avt href = ctx.CompileAvt(el, "href", el.GetAttr("href")!);
        string? streamableText = el.GetAttr("streamable");
        if (streamableText != null && !XsltNames.IsXsltBooleanLexical(streamableText))
            throw XsltException.At(el, "XTSE0020", "streamable='" + streamableText + "' is not an XSLT boolean");
        bool streamableFlag = XsltNames.IsXsltTrue(streamableText);
        string? validationText = el.GetAttr("validation");
        bool schemaAware = ctx.Stylesheet .IsSchemaAware;
        if (validationText != null)
        {
            string s = validationText.JavaTrim();
            if (("strict".Equals(s) || "lax".Equals(s)) && !schemaAware)
                throw XsltException.At(el, "XTSE1660", "validation='" + s + "' requires a schema-aware processor");
            if (!"preserve".Equals(s) && !"strip".Equals(s) && !"strict".Equals(s) && !"lax".Equals(s))
                throw XsltException.At(el, "XTSE0020", "validation='" + validationText + "' is not a valid value");
        }
        if (el.HasAttr("type") && !schemaAware)
            throw XsltException.At(el, "XTSE1660", "The type attribute requires a schema-aware processor");
        // Schema-aware: the document is validated (as a copy, the document itself
        // is shared by all retrievals of its URI)
        ValidationRequest? validation = ValidationRequest.Compile(ctx, el, ValidationRequest.Kind.SourceDocument);
        List<XdmQName> accumulators = AccumulatorExtension.RegisterUseAccumulators(ctx, el);
        SequenceConstructor body = ctx.CompileContent(el);
        string? @base = el.StaticBaseUri;
        return new CompiledInstruction(el, (rtCtx, rtOut) => {
            string hrefText = FnUri.IriToUri(href.Evaluate(rtCtx).JavaTrim());
            string uriText;
            try
            {
                uriText = @base != null && FnUri.IsAbsoluteUri(@base) ? FnUri.ResolveUri(hrefText, @base) : hrefText;
            }
            catch (XPathException)
            {
                throw new XPathException("FODC0005", "Invalid URI '" + hrefText + "' in xsl:source-document");
            }
            ResourceUri uri = ResourceUri.Of(uriText, hrefText, @base);
            Engine engine = rtCtx.Engine;
            IXdmNode? node = engine.GetDocument(rtCtx, uri);
            if (node == null)
                throw new XPathException("FODC0002", "The document '" + uriText + "' has no element with the given ID");
            if (validation != null && !validation.IsPreserve)
            {
                IXdmNode copy = NodeCopier.CopyDeep(node.Root, true, !validation.IsStrip);
                copy.DocumentUri = node.Root .DocumentUri;
                validation.Apply(copy);
                node = copy;
            }
            IXdmNode root = node.Root;
            // Without use-accumulators no accumulator applies to the document
            object? previous = AccumulatorExtension.RestrictTree(engine, root, accumulators, streamableFlag);
            try
            {
                body.Execute(rtCtx.WithFocus(node, 1, 1), rtOut);
            }
            finally
            {
                AccumulatorExtension.RestoreTree(engine, root, previous);
            }
        });
    }

    public void Register(XsltExtensionRegistry registry)
    {
        registry.RegisterInstruction("source-document", SourceDocumentExtension.CompileSourceDocument);
    }
}
