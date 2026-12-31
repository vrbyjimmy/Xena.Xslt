// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using System.Text;
using Xena.XPath;
using Xena.XPath.Fn;
using Xena.XPath.Value;
using Xena.XPath.Xdm;
using Xena.Xslt.Compile;
using Xena.Xslt.Runtime;
using Xena.Xslt.Schema;
using Xena.Xslt.Streaming;
using Xena.Xslt.Tree;

namespace Xena.Xslt.Instr;

/// <summary>
/// The node constructing instructions (XSLT 3.0 sections 11 and 12):
/// xsl:value-of, xsl:text, xsl:element, xsl:attribute, xsl:comment,
/// xsl:processing-instruction, xsl:namespace, xsl:document, xsl:copy and
/// xsl:copy-of.
/// </summary>
internal sealed class NodeInstructions
{
    private static readonly string NsXmlns = XdmConstants.NsXmlns;

    private static readonly NodeInstructions Instance = new NodeInstructions();

    private NodeInstructions()
    {}

    /// <summary>
    /// The value of an instruction with select or content and a separator
    /// (simple content).
    /// </summary>
    private static string EvaluateValue(XsltContext ctx, XPathExpr? select, SequenceConstructor? body, Avt? separator, bool alwaysSpace)
    {
        string sep = separator != null ? separator.Evaluate(ctx) : select != null || alwaysSpace ? " " : "";
        XdmSequence value;
        if (select != null)
            value = select.Evaluate(ctx);
        else
            if (body != null)
            {
                SequenceOutput @out = new SequenceOutput();
                body.Execute(ctx, @out);
                value = @out.Sequence;
            }
            else
                value = XdmSequence.Empty;
        return SimpleContent.Join(value, sep);
    }

    /// <summary>
    /// xsl:value-of (XSLT 3.0 section 11.4.3): a new text node whose value is
    /// the simple content (section 5.7.2) of the select value or else of the
    /// result of the content. The default separator is a single space with a
    /// select attribute and the zero-length string with content; the separator
    /// attribute value template overrides both. The text node is created even if
    /// its value is empty, and is marked for disabled output escaping if
    /// disable-output-escaping is yes. Processed with XSLT 1.0 behaviour, a
    /// select attribute without separator gives the string value of the first
    /// atomized item only (section 11.4.3).
    /// </summary>
    private static IInstruction CompileValueOf(CompileContext ctx, XslElement el)
    {
        XPathExpr? select = ctx.CompileOptionalExpression(el, "select");
        SequenceConstructor? body = select == null ? ctx.CompileContent(el) : null;
        Avt? sep = ctx.CompileOptionalAvt(el, "separator");
        bool doe = XsltNames.IsXsltTrue(el.GetAttr("disable-output-escaping"));
        bool firstItemOnly = select != null && sep == null && ctx.IsXslt10Behaviour(el);
        return new CompiledInstruction(el, (rtCtx, rtOut) => {
            string value = firstItemOnly ? SimpleContent.GetFirstItemString(select!.Evaluate(rtCtx))
                                                                                      : EvaluateValue(rtCtx, select, body, sep, false);
            IXdmNode text = IXdmNode.CreateText(value);
            if (doe)
                text.DisableOutputEscaping = true;
            rtOut.AppendNew(text);
        });
    }

    /// <summary>
    /// xsl:text (XSLT 3.0 section 11.4.2): the concatenated text children of the
    /// element, as one text node. With expand-text in effect the text is a text
    /// value template; a constant one (and any text without expand-text) becomes
    /// a LiteralText. disable-output-escaping marks the text node.
    /// </summary>
    private static IInstruction CompileText(CompileContext ctx, XslElement el)
    {
        StringBuilder sb = new StringBuilder();
        foreach (var node in el.Children)
            if (node is XslText text)
                sb.Append(text.Value);
        string textText = sb.ToString();
        bool doe = XsltNames.IsXsltTrue(el.GetAttr("disable-output-escaping"));
        if (CompileContext.IsExpandText(el))
        {
            Avt avt = ctx.CompileTextValueTemplate(el, textText);
            if (!avt.IsConstant)
                return new CompiledInstruction(el, (rtCtx, rtOut) => {
                    IXdmNode text = IXdmNode.CreateText(avt.Evaluate(rtCtx));
                    if (doe)
                        text.DisableOutputEscaping = true;
                    rtOut.AppendNew(text);
                });
            return new LiteralText(el, avt.ConstantValue!, doe);
        }
        return new LiteralText(el, textText, doe);
    }

    /// <summary>
    /// The name of a node built by xsl:element (<code>bElement</code>) or
    /// xsl:attribute, from the effective values of the name and namespace
    /// attributes (XSLT 3.0 sections 11.2.2 and 11.3):
    /// <ul>
    /// <li>The name, trimmed of XML whitespace, must be an EQName (lexical QName
    /// or <code>Q{uri}local</code>), otherwise XTDE0820 / XTDE0850.</li>
    /// <li>With a namespace attribute its value is the namespace URI (also for a
    /// <code>Q{}</code> name); the prefix of the name is kept unless the URI is
    /// empty or the prefix is xmlns. The XMLNS namespace is XTDE0835 /
    /// XTDE0865.</li>
    /// <li>Without a namespace attribute a <code>Q{}</code> name gives the URI
    /// directly. Otherwise a prefix is resolved against the in-scope namespaces
    /// of the instruction (xml always to the XML namespace; unbound is XTDE0830 /
    /// XTDE0860); an unprefixed element name takes the default namespace of the
    /// instruction, an unprefixed attribute name no namespace, and the
    /// attribute name xmlns is XTDE0855.</li>
    /// <li>An attribute prefix xmlns is XTDE0860. A prefix that does not fit the
    /// URI with respect to the XML namespace is replaced (by xml for the XML
    /// namespace, else dropped), and the XML namespace always gets the prefix
    /// xml. A resulting XMLNS namespace is XTDE0835 / XTDE0865.</li>
    /// </ul>
    /// A dropped or missing prefix of a name in a namespace is chosen later by
    /// the namespace fixup.
    /// </summary>
    private static XdmQName ComputeName(XsltContext ctx, XslElement el, Avt name, Avt? @namespace, bool element)
    {
        string nameText = XsltNames.TrimXmlWhitespace(name.Evaluate(ctx));
        string nameCode = element ? "XTDE0820" : "XTDE0850";
        if (!XsltNames.IsEQName(nameText))
            throw new XPathException(nameCode, "'" + nameText + "' is not a valid " + (element ? "element" : "attribute") + " name");
        string prefix = "";
        string local = nameText;
        string? uri = null;
        if (nameText.StartsWith("Q{", StringComparison.Ordinal))
        {
            int n = nameText.IndexOf('}');
            uri = nameText[2..n];
            local = nameText[(n + 1)..];
        }
        else
        {
            int n = nameText.IndexOf(':');
            if (n > 0)
            {
                prefix = nameText[0..n];
                local = nameText[(n + 1)..];
            }
        }
        if (@namespace != null)
        {
            uri = @namespace.Evaluate(ctx);
            if (NsXmlns.Equals(uri))
                throw new XPathException(element ? "XTDE0835" : "XTDE0865", "The namespace '" + uri + "' is reserved");
            if (uri.IsEmpty)
                prefix = "";
            else
                if ("xmlns".Equals(prefix))
                    prefix = "";
        }
        else
            if (uri == null)
            {
                if (!element && prefix.IsEmpty && "xmlns".Equals(local))
                    throw new XPathException("XTDE0855", "An attribute cannot be named xmlns");
                if (prefix.IsEmpty)
                    uri = element && el.LookupNamespaceUri("") != null ? el.LookupNamespaceUri("") : ""!;
                else
                {
                    uri = "xml".Equals(prefix) ? XdmConstants.NsXml : el.LookupNamespaceUri(prefix)!;
                    if (uri == null)
                        throw new XPathException(element ? "XTDE0830" : "XTDE0860", "The prefix '" + prefix + "' is not bound");
                }
            }
        if (!element && "xmlns".Equals(prefix))
            throw new XPathException("XTDE0860", "The prefix xmlns cannot be used for an attribute");
        if (XdmConstants.NsXml.Equals(uri) != "xml".Equals(prefix) && !prefix.IsEmpty)
            prefix = XdmConstants.NsXml.Equals(uri) ? "xml" : "";
        if (XdmConstants.NsXml.Equals(uri))
            prefix = "xml";
        if (NsXmlns.Equals(uri))
            throw new XPathException(element ? "XTDE0835" : "XTDE0865", "The namespace '" + uri + "' is reserved");
        return new XdmQName(uri!, local, prefix);
    }

    /// <summary>
    /// xsl:element (XSLT 3.0 section 11.2): a new element with the computed name
    /// (see ._computeName); no namespaces of the stylesheet are copied.
    /// The attribute sets are applied first, then the content runs into the
    /// element; with inherit-namespaces="no" the namespaces are undeclared on
    /// the children, and a validation request is applied last. The element is
    /// appended to the output when complete, and written while it is built only
    /// if neither of these two changes it afterwards (see
    /// ContentOutput.createFor).
    /// </summary>
    private static IInstruction CompileElement(CompileContext ctx, XslElement el)
    {
        Avt name = ctx.CompileAvt(el, "name", el.GetAttr("name")!);
        Avt? @namespace = ctx.CompileOptionalAvt(el, "namespace");
        List<XdmQName> sets = CoreInstructions.GetUseAttributeSets(ctx, el, false);
        SequenceConstructor body = ctx.CompileContent(el);
        bool noInherit = el.HasAttr("inherit-namespaces") && !XsltNames.IsXsltTrue(el.GetAttr("inherit-namespaces"));
        ValidationRequest? validation = ValidationRequest.Compile(ctx, el, ValidationRequest.Kind.Element);
        return new CompiledInstruction(el, (rtCtx, rtOut) => {
            XdmQName qName = ComputeName(rtCtx, el, name, @namespace, true);
            IXdmNode element = IXdmNode.CreateElement(qName);
            ContentOutput content = ContentOutput.CreateFor(element, rtOut, !noInherit && validation == null);
            if (sets.IsNotEmpty)
                rtCtx.Engine.ApplyAttributeSets(sets, rtCtx, content);
            body.Execute(rtCtx, content);
            if (noInherit)
                NamespaceFixup.ApplyNoInherit(content.Parent);
            if (validation != null)
                validation.Apply(content.Parent);
            rtOut.AppendNew(content.Parent);
        });
    }

    /// <summary>
    /// xsl:attribute (XSLT 3.0 section 11.3): a new attribute with the computed
    /// name (see ._computeName; the name is computed before the value)
    /// and the simple content of the select value or the content as value
    /// (default separator a single space with select, zero-length otherwise). A
    /// validation request other than strip is applied to the new attribute.
    /// </summary>
    private static IInstruction CompileAttribute(CompileContext ctx, XslElement el)
    {
        Avt name = ctx.CompileAvt(el, "name", el.GetAttr("name")!);
        Avt? @namespace = ctx.CompileOptionalAvt(el, "namespace");
        XPathExpr? select = ctx.CompileOptionalExpression(el, "select");
        SequenceConstructor? body = select == null ? ctx.CompileContent(el) : null;
        Avt? sep = ctx.CompileOptionalAvt(el, "separator");
        ValidationRequest? validation = ValidationRequest.Compile(ctx, el, ValidationRequest.Kind.Attribute);
        return new CompiledInstruction(el, (rtCtx, rtOut) => {
            XdmQName qName = ComputeName(rtCtx, el, name, @namespace, false);
            string value = EvaluateValue(rtCtx, select, body, sep, false);
            IXdmNode attr = IXdmNode.CreateAttribute(qName, value);
            if (validation != null && !validation.IsStrip)
                validation.Apply(attr);
            rtOut.AppendNew(attr);
        });
    }

    /// <summary>
    /// xsl:comment (XSLT 3.0 section 11.8): a new comment whose value is the
    /// simple content of the select value or the content, with a single space as
    /// separator. A space is inserted after every hyphen that is followed by
    /// another hyphen or ends the value, so the comment can be serialised.
    /// </summary>
    private static IInstruction CompileComment(CompileContext ctx, XslElement el)
    {
        XPathExpr? select = ctx.CompileOptionalExpression(el, "select");
        SequenceConstructor? body = select == null ? ctx.CompileContent(el) : null;
        return new CompiledInstruction(el, (rtCtx, rtOut) => {
            string s = EvaluateValue(rtCtx, select, body, null, true);
            while (s.Contains("--"))
                s = s.Replace("--", "- -");
            if (s.EndsWith("-", StringComparison.Ordinal))
                s = s + " ";
            rtOut.AppendNew(IXdmNode.CreateComment(s));
        });
    }

    /// <summary>
    /// xsl:processing-instruction (XSLT 3.0 section 11.6): the name, trimmed of
    /// XML whitespace, must be an NCName other than xml in any case (XTDE0890).
    /// The value is the simple content of the select value or the content, with
    /// a single space as separator; leading whitespace is removed and a space is
    /// inserted between the characters of every <code>?&gt;</code>. The base
    /// URI of the instruction is not set on the new node.
    /// </summary>
    private static IInstruction CompileProcessingInstruction(CompileContext ctx, XslElement el)
    {
        Avt name = ctx.CompileAvt(el, "name", el.GetAttr("name")!);
        XPathExpr? select = ctx.CompileOptionalExpression(el, "select");
        SequenceConstructor? body = select == null ? ctx.CompileContent(el) : null;
        return new CompiledInstruction(el, (rtCtx, rtOut) => {
            string nameText = XsltNames.TrimXmlWhitespace(name.Evaluate(rtCtx));
            if (!XsltNames.IsNCName(nameText) || "xml".Equals(nameText, StringComparison.OrdinalIgnoreCase))
                throw new XPathException("XTDE0890", "'" + nameText + "' is not a valid processing instruction name");
            string s = EvaluateValue(rtCtx, select, body, null, true);
            int start = 0;
            while (start < s.Length && " \t\r\n".IndexOf(s[start], StringComparison.Ordinal) >= 0)
                start++;
            s = s[start..];
            while (s.Contains("?>"))
                s = s.Replace("?>", "? >");
            rtOut.AppendNew(IXdmNode.CreateProcessingInstruction(nameText, s));
        });
    }

    /// <summary>
    /// xsl:namespace (XSLT 3.0 section 11.7): a new namespace node. The prefix
    /// is the name trimmed of XML whitespace: empty for the default namespace,
    /// otherwise an NCName other than xmlns (XTDE0920). The URI is the simple
    /// content of the select value or the content, with a single space as
    /// separator; it must not be empty (XTDE0930) or the XMLNS namespace
    /// (XTDE0905), and the prefix xml and the XML namespace must go together
    /// (XTDE0925).
    /// </summary>
    private static IInstruction CompileNamespace(CompileContext ctx, XslElement el)
    {
        Avt name = ctx.CompileAvt(el, "name", el.GetAttr("name")!);
        XPathExpr? select = ctx.CompileOptionalExpression(el, "select");
        SequenceConstructor? body = select == null ? ctx.CompileContent(el) : null;
        return new CompiledInstruction(el, (rtCtx, rtOut) => {
            string prefix = XsltNames.TrimXmlWhitespace(name.Evaluate(rtCtx));
            if ((!prefix.IsEmpty && !XsltNames.IsNCName(prefix)) || "xmlns".Equals(prefix))
                throw new XPathException("XTDE0920", "'" + prefix + "' is not a valid namespace prefix");
            string uri = EvaluateValue(rtCtx, select, body, null, true);
            if (uri.IsEmpty)
                throw new XPathException("XTDE0930", "The namespace URI of xsl:namespace is empty");
            if (NsXmlns.Equals(uri))
                throw new XPathException("XTDE0905", "The namespace '" + uri + "' is reserved");
            if ("xml".Equals(prefix) != XdmConstants.NsXml.Equals(uri))
                throw new XPathException("XTDE0925", "The xml prefix and the XML namespace must be used together");
            rtOut.AppendNew(IXdmNode.CreateNamespace(prefix, uri));
        });
    }

    /// <summary>
    /// xsl:document (XSLT 3.0 section 11.5): a new document node with the static
    /// base URI of the instruction, filled by the content; a validation request
    /// is applied to it before it is appended to the output.
    /// </summary>
    private static IInstruction CompileDocument(CompileContext ctx, XslElement el)
    {
        SequenceConstructor body = ctx.CompileContent(el);
        string? @base = el.StaticBaseUri;
        ValidationRequest? validation = ValidationRequest.Compile(ctx, el, ValidationRequest.Kind.Document);
        return new CompiledInstruction(el, (rtCtx, rtOut) => {
            IXdmNode doc = IXdmNode.CreateDocument();
            if (@base != null)
                doc.BaseUri = @base;
            body.Execute(rtCtx, new ContentOutput(doc));
            if (validation != null)
                validation.Apply(doc);
            rtOut.AppendNew(doc);
        });
    }

    /// <summary>
    /// xsl:copy (XSLT 3.0 section 11.9.1), a shallow copy of the item selected by
    /// the select expression (which becomes the focus for the content) or else
    /// of the context item:
    /// <ul>
    /// <li>An empty select value produces nothing; more than one item is
    /// XTTE3180, an absent context item without select XTTE0945.</li>
    /// <li>An atomic value or function item is appended unchanged; the content
    /// is not evaluated.</li>
    /// <li>A document node: the content runs straight into the output if the
    /// output only needs the content (see
    /// <c>IXsltOutput.GetDocumentContentOutput</c>); otherwise a new document
    /// node gets the unparsed entities and base URI of the original, the
    /// content, and the validation request, and is appended.</li>
    /// <li>An element: a shallow copy with the base URI of the original and, for
    /// copy-namespaces="yes" (the default), its in-scope namespaces; then as for
    /// xsl:element the attribute sets, the content, inherit-namespaces="no" and
    /// the validation request.</li>
    /// <li>Any other node is copied without evaluating the content or the
    /// attribute sets; a validation request other than strip is applied (with
    /// the XTTE0950 check for preserve and, for an attribute, its type
    /// annotation kept).</li>
    /// </ul>
    /// </summary>
    private static IInstruction CompileCopy(CompileContext ctx, XslElement el)
    {
        XPathExpr? select = ctx.CompileOptionalExpression(el, "select");
        bool copyNamespaces = !el.HasAttr("copy-namespaces") || XsltNames.IsXsltTrue(el.GetAttr("copy-namespaces"));
        List<XdmQName> sets = CoreInstructions.GetUseAttributeSets(ctx, el, false);
        SequenceConstructor body = ctx.CompileContent(el);
        bool noInherit = el.HasAttr("inherit-namespaces") && !XsltNames.IsXsltTrue(el.GetAttr("inherit-namespaces"));
        ValidationRequest? validation = ValidationRequest.Compile(ctx, el, ValidationRequest.Kind.Copy);
        return new CompiledInstruction(el, (rtCtx, rtOut) => {
            XsltContext ctx2 = rtCtx;
            IXdmItem? item;
            if (select != null)
            {
                XdmSequence seq = select.Evaluate(rtCtx);
                if (seq.IsEmpty)
                    return;
                if (seq.Count > 1)
                    throw new XPathException("XTTE3180", "The select expression of xsl:copy returns more than one item");
                item = seq.Get(0);
                ctx2 = rtCtx.WithFocus(item, 1, 1);
            }
            else
            {
                item = rtCtx.ContextItem;
                if (item == null)
                    throw new XPathException("XTTE0945", "xsl:copy is used while the context item is absent");
            }
            if (!(item is IXdmNode node))
            {
                rtOut.Append(item);
                return;
            }
            switch (node.Kind)
            {
                case XdmNodeKind.Document:
                {
                    IXsltOutput? docOut = rtOut.DocumentContentOutput;
                    if (docOut != null)
                        body.Execute(ctx2, docOut);
                    else
                    {
                        IXdmNode doc = IXdmNode.CreateDocument();
                        NodeCopier.CopyUnparsedEntities(node, doc);
                        // The copy keeps the base URI of the original (base-uri-053)
                        string? docBase = FnAccessor.GetBaseUri(node);
                        if (docBase != null)
                            doc.BaseUri = docBase;
                        body.Execute(ctx2, new ContentOutput(doc));
                        if (validation != null)
                            validation.Apply(doc);
                        rtOut.AppendNew(doc);
                    }
                    break;
                }
                case XdmNodeKind.Element:
                {
                    IXdmNode copy = NodeCopier.CopyShallow(node);
                    copy.BaseUri = FnAccessor.GetBaseUri(node);
                    if (copyNamespaces)
                        ctx2.Engine.CopyInScopeNamespaces(node, copy);
                    ContentOutput content = ContentOutput.CreateFor(copy, rtOut, !noInherit && validation == null);
                    if (sets.IsNotEmpty)
                        ctx2.Engine.ApplyAttributeSets(sets, ctx2, content);
                    body.Execute(ctx2, content);
                    if (noInherit)
                        NamespaceFixup.ApplyNoInherit(content.Parent);
                    if (validation != null)
                        validation.Apply(content.Parent);
                    rtOut.AppendNew(content.Parent);
                    break;
                }
                default:
                {
                    IXdmNode copy = NodeCopier.CopyShallow(node);
                    if (validation != null && !validation.IsStrip)
                    {
                        if (validation.IsPreserve)
                            ValidationRequest.CheckPreserveCopy(node, copyNamespaces);
                        if (node.IsAttribute)
                            NodeCopier.CopyAnnotation(node, copy);
                        validation.Apply(copy);
                    }
                    rtOut.AppendNew(copy);
                    break;
                }
            }
        });
    }

    /// <summary>
    /// xsl:copy-of (XSLT 3.0 section 11.9.2): every node of the select value is
    /// deep-copied (with its namespaces unless copy-namespaces="no"), every
    /// other item is appended unchanged. A copied element without a base URI
    /// gets the static base URI of the instruction. With a validation request
    /// the copies keep their type annotations until the request is applied to
    /// each copy (for preserve after the XTTE0950 check). Without validation the
    /// instruction can be the consumer of a streamed run: then every streamed
    /// record is copied as it arrives (always without type annotations).
    /// </summary>
    private static IInstruction CompileCopyOf(CompileContext ctx, XslElement el)
    {
        XPathExpr select = ctx.CompileRequiredExpression(el, "select");
        bool copyNamespaces = !el.HasAttr("copy-namespaces") || XsltNames.IsXsltTrue(el.GetAttr("copy-namespaces"));
        string? staticBase = el.StaticBaseUri;
        ValidationRequest? validation = ValidationRequest.Compile(ctx, el, ValidationRequest.Kind.CopyOf);
        // Schema-aware: copies keep their annotations (and schema ID properties)
        // until the request is applied; strip keeps the ID properties
        bool keepAnnotations = validation != null;
        // Over the records of a streamed document, if it is the consumer
        StreamHandlerFactory factory = (rtCtx, rtOut, run) => IStreamRecordHandler.Of((record, position) => {
            IXdmNode copy = NodeCopier.CopyDeep(record, copyNamespaces, false);
            if (copy.IsElement && copy.BaseUri == null)
                copy.BaseUri = staticBase;
            rtOut.AppendNew(copy);
        });
        StreamConsumer? streamed = validation == null ? StreamConsumer.Create(ctx, el, select, factory) : null;
        return new CompiledInstruction(el, (rtCtx, rtOut) => {
            if (streamed != null && streamed.Drive(rtCtx, rtOut))
                return;
            foreach (var item in select.Evaluate(rtCtx))
                if (item is IXdmNode node)
                {
                    if (keepAnnotations && validation!.IsPreserve)
                        ValidationRequest.CheckPreserveCopy(node, copyNamespaces);
                    IXdmNode copy = NodeCopier.CopyDeep(node, copyNamespaces, keepAnnotations);
                    if (copy.IsElement && copy.BaseUri == null)
                        copy.BaseUri = staticBase;
                    if (keepAnnotations)
                        validation!.Apply(copy);
                    rtOut.AppendNew(copy);
                }
                else
                    rtOut.Append(item);
        });
    }

    internal static void Register(XsltExtensionRegistry registry)
    {
        registry.RegisterInstruction("value-of", NodeInstructions.CompileValueOf);
        registry.RegisterInstruction("text", NodeInstructions.CompileText);
        registry.RegisterInstruction("element", NodeInstructions.CompileElement);
        registry.RegisterInstruction("attribute", NodeInstructions.CompileAttribute);
        registry.RegisterInstruction("comment", NodeInstructions.CompileComment);
        registry.RegisterInstruction("processing-instruction", NodeInstructions.CompileProcessingInstruction);
        registry.RegisterInstruction("namespace", NodeInstructions.CompileNamespace);
        registry.RegisterInstruction("document", NodeInstructions.CompileDocument);
        registry.RegisterInstruction("copy", NodeInstructions.CompileCopy);
        registry.RegisterInstruction("copy-of", NodeInstructions.CompileCopyOf);
    }
}
