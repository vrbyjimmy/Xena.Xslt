// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using Xena.XPath;
using Xena.XPath.Context;
using Xena.XPath.Fn;
using Xena.XPath.Serialize;
using Xena.XPath.Value;
using Xena.XPath.Xdm;
using Xena.Xslt;
using Xena.Xslt.Compile;
using Xena.Xslt.Instr;
using Xena.Xslt.Model;
using Xena.Xslt.Pkg;
using Xena.Xslt.Runtime;
using Xena.Xslt.Schema;
using Xena.Xslt.Tree;

namespace Xena.Xslt.Ext.ResultDocument;

/// <summary>
/// xsl:result-document (XSLT 3.0 section 25.1). With an href the content
/// becomes a secondary result: built as a tree (or kept as a raw sequence with
/// build-tree="no"), serialized with the effective output definition (the
/// format named by <code>format</code>, else the unnamed one, overridden by
/// the serialization attributes of the instruction, all of them attribute value
/// templates) and recorded in the transformation result. Without an href the
/// content becomes the principal result, and the instruction's output
/// definition is used for it.
///
/// Errors: XTDE1480 in temporary output state, XTDE1490 for two results with
/// the same URI (also for content added to the principal result next to an
/// xsl:result-document without href), XTDE1500 for writing a URI that was read
/// with fn:doc or document(), XTDE1460 for an unknown format, XTDE0030 for an
/// href that is not a URI reference, SEPM0016 for an invalid serialization
/// parameter value.
/// </summary>
public sealed class ResultDocumentExtension : IXsltExtension
{
    /// <summary>
    /// The output of the secondary result whose body is being executed, so that
    /// a nested xsl:result-document without href at its top level can write to
    /// the principal result.
    /// </summary>
    private static readonly XsltStateKey<IXsltOutput> SecondaryOutput = new("result-document-output", XsltStateScope.ClearedInFunctions);

    /// <summary>The key of the per-run set of written URIs.</summary>
    private static readonly object RunDataUris = new object();

    private const string NsXhtml = "http://www.w3.org/1999/xhtml";

    /// <summary>Serialization parameters that take an xs:boolean value.</summary>
    private static readonly HashSet<string> BooleanParams = ["allow-duplicate-names", "byte-order-mark", "escape-uri-attributes", "include-content-type", "indent", "omit-xml-declaration", "undeclare-prefixes", "build-tree"];

    /// <summary>The compiled instruction.</summary>
    private sealed class ResultDocumentInstruction : AbstractInstruction
    {
        private readonly Avt? href;
        private readonly Avt? format;
        private readonly Avt? parameterDocument;
        private OrderedDictionary<string, Avt> outputAttrs;
        private readonly string? useCharacterMaps;
        private readonly SequenceConstructor body;
        private readonly ValidationRequest? validation;

        internal ResultDocumentInstruction(XslElement element, Avt? href, Avt? format, Avt? parameterDocument, OrderedDictionary<string, Avt> outputAttrs, string? useCharacterMaps, SequenceConstructor body, ValidationRequest? validation)
            : base(element)
        {
            this.href = href;
            this.format = format;
            this.parameterDocument = parameterDocument;
            this.outputAttrs = outputAttrs;
            this.useCharacterMaps = useCharacterMaps;
            this.body = body;
            this.validation = validation;
        }

        /// <summary>
        /// Determine the output definition the instruction starts from. If the
        /// format AVT gives a non-empty value, it is resolved as a QName against
        /// the in-scope namespaces of the instruction (unprefixed means no
        /// namespace), qualified with the package and looked up among the named
        /// xsl:output declarations; otherwise the unnamed output definition of
        /// the stylesheet is used.
        /// </summary>
        private OutputDefinition GetBaseDefinition(XsltContext ctx)
        {
            CompiledStylesheet sheet = ctx.Engine .Stylesheet;
            XslElement el = Element;
            if (this.format != null)
            {
                string format = this.format.Evaluate(ctx).JavaTrim();
                if (!format.IsEmpty)
                {
                    XdmQName? name = el.ResolveQName(format, false);
                    if (name == null)
                        throw new XPathException("XTDE1460", "The format '" + format + "' is not a valid QName with a bound prefix");
                    OutputDefinition? named = sheet.GetNamedOutput(PackageModel.Qualify(el, name));
                    if (named == null)
                        throw new XPathException("XTDE1460", "There is no xsl:output declaration named " + name.EQName);
                    return named.Clone;
                }
            }
            return sheet.Output .Clone;
        }

        /// <summary>
        /// Apply the serialization parameter document named by parameter-document
        /// (Serialization 3.1 section 3.1), if the attribute is present and not
        /// empty. The URI is resolved against the static base URI of the
        /// instruction when that is absolute and loaded through the resource
        /// resolver. The last element child of the document must be
        /// <code>output:serialization-parameters</code>. Of its children in that
        /// namespace, the value attribute of each becomes the parameter of the
        /// element's local name, and the element children (character and
        /// map-string attributes) of <code>output:use-character-maps</code> are
        /// added as inline character mappings; entries without both attributes or
        /// whose character is not a single code point are skipped silently. The
        /// parameters are merged with a precedence above that of the attributes of
        /// the instruction: the parameter document takes precedence (XSLT 3.0
        /// section 26.1).
        /// </summary>
        private void ReadParameterDocument(XsltContext ctx, OutputDefinition def)
        {
            if (this.parameterDocument == null)
                return;
            string href = this.parameterDocument.Evaluate(ctx).JavaTrim();
            if (href.IsEmpty)
                return;
            XslElement el = Element;
            string uri = href;
            string? @base = el.StaticBaseUri;
            if (@base != null && FnUri.IsAbsoluteUri(@base))
                uri = FnUri.ResolveUri(href, @base);
            IXdmNode? doc = ctx.DynamicContext .ResourceResolver .ResolveDocument(ResourceUri.Of(uri, href, @base));
            if (doc == null)
                throw new XPathException("SEPM0017", "The serialization parameter document '" + uri + "' cannot be retrieved");
            IXdmNode? root = null;
            for (int i = 0; i < doc.ChildCount; ++i)
                if (doc.GetChildAtIndex(i).IsElement)
                    root = doc.GetChildAtIndex(i);
            if (root == null ||
                !SerializationParams.NsOutput.Equals(root.Name! .NamespaceUri) ||
                !"serialization-parameters".Equals(root.Name .LocalName))
                throw new XPathException("SEPM0017", "'" + uri + "' is not a serialization parameter document");
            Dictionary<string, string> attrs = new();
            for (int i = 0; i < root.ChildCount; ++i)
            {
                IXdmNode param = root.GetChildAtIndex(i);
                if (!param.IsElement || !SerializationParams.NsOutput.Equals(param.Name! .NamespaceUri))
                    continue;
                if ("use-character-maps".Equals(param.Name .LocalName))
                {
                    for (int j = 0; j < param.ChildCount; ++j)
                    {
                        IXdmNode map = param.GetChildAtIndex(j);
                        IXdmNode? @char = map.IsElement ? map.GetAttribute("", "character") : null;
                        IXdmNode? @string = map.IsElement ? map.GetAttribute("", "map-string") : null;
                        if (@char != null && @string != null && @char.Value! .CodePointCount(0, @char.Value! .Length) == 1)
                            def.AddInlineCharacterMapping(@char.Value .CodePointAt(0), @string.Value!);
                    }
                    continue;
                }
                IXdmNode? value = param.GetAttribute("", "value");
                if (value != null)
                    attrs.Put(param.Name.LocalName, value.Value!);
            }
            def.Merge(el, int.MaxValue, attrs);
        }

        /// <summary>
        /// Check the lexical form of an <code>xs:decimal</code> (optional sign,
        /// digits with an optional fraction or a fraction only), as required for
        /// html-version.
        /// </summary>
        internal static bool IsDecimal(string s)
        {
            return s.Matches("[+-]?([0-9]+(\\.[0-9]*)?|\\.[0-9]+)");
        }


        private OutputDefinition GetEffectiveDefinition(XsltContext ctx)
        {
            OutputDefinition ret = GetBaseDefinition(ctx);
            Dictionary<string, string> attrs = new();
            foreach (var entry in this.outputAttrs.EntrySet())
            {
                string param = entry.Key;
                string value = entry.Value .Evaluate(ctx);
                string trimmed = value.JavaTrim();
                if (BooleanParams.Contains(param) && !XsltNames.IsXsltBooleanLexical(trimmed))
                    throw new XPathException("SEPM0016", "Invalid value '" + value + "' for the serialization parameter " + param);
                if ("standalone".Equals(param) && !"omit".Equals(trimmed) && !XsltNames.IsXsltBooleanLexical(trimmed))
                    throw new XPathException("SEPM0016", "Invalid value '" + value + "' for the serialization parameter standalone");
                if ("html-version".Equals(param) && !IsDecimal(trimmed))
                    throw new XPathException("SEPM0016", "Invalid value '" + value + "' for the serialization parameter html-version");
                attrs.Put(param, value);
            }
            if (this.useCharacterMaps != null)
                attrs.Put("use-character-maps", this.useCharacterMaps);
            try
            {
                ret.Merge(Element, int.MaxValue - 1, attrs);
            }
            catch (XsltException ex)
            {
                // A QName in a dynamic value that cannot be resolved
                throw new XPathException("XTDE0030", ex.Message);
            }
            ReadParameterDocument(ctx, ret);
            return ret;
        }

        /// <summary>
        /// Choose the default output method from the result tree (XSLT 3.0
        /// section 26.1): if the first element child of the document node is
        /// named <code>html</code> (compared case insensitively) in no namespace,
        /// html; if it is named <code>html</code> in lower case in the XHTML
        /// namespace, xhtml.
        /// Any other first element, non-whitespace text before the first element,
        /// or no tree at all gives xml.
        /// </summary>
        private static string DetectMethod(IXdmNode? tree)
        {
            if (tree != null)
                for (int i = 0; i < tree.ChildCount; ++i)
                {
                    IXdmNode child = tree.GetChildAtIndex(i);
                    if (child.IsElement)
                    {
                        XdmQName? name = child.Name;
                        if (!name!.HasNamespace && "html".Equals(name.LocalName .ToLowerInvariant()))
                            return SerializationParams.MethodHtml;
                        if (NsXhtml.Equals(name.NamespaceUri) && "html".Equals(name.LocalName))
                            return SerializationParams.MethodXhtml;
                        return SerializationParams.MethodXml;
                    }
                    if (child.IsText && !XsltNames.IsWhitespaceOnly(child.Value))
                        return SerializationParams.MethodXml;
                }
            return SerializationParams.MethodXml;
        }


        private static HashSet<string> GetWrittenUris(Engine engine)
        {
            return engine.GetRunData(RunDataUris, () => new HashSet<string>());
        }

        /// <summary>
        /// Write the content as the principal result (xsl:result-document without
        /// href). The target is the principal output of the engine, or the
        /// current output if the engine has none. This is only allowed at the top
        /// level of the principal output or directly inside the body of a
        /// secondary result, when nothing has been written to the principal
        /// output yet and no earlier xsl:result-document has sealed it; otherwise
        /// XTDE1490 is raised. The effective output definition becomes the
        /// principal one. With validation requested, the content is buffered,
        /// assembled into a document (with the item-separator as text between
        /// items, unless absent) that is validated, and then replayed into the
        /// target; the validated tree itself is not used for the output.
        /// Afterwards the principal output is sealed at its current size, so that
        /// later content counts as a second principal result.
        /// </summary>
        private void WritePrincipal(XsltContext ctx, IXsltOutput @out, OutputDefinition def)
        {
            Engine engine = ctx.Engine;
            IXsltOutput? target = engine.PrincipalOutput;
            if (target == null)
                target = @out;
            // Only allowed when the principal result has no other content: at the
            // top level of the principal output, or within a secondary result
            bool atTop = @out == target || ctx.Get(SecondaryOutput) != null;
            bool empty = !(target is BufferedOutput buffer) || buffer.Count == 0;
            if (!atTop || !empty || engine.PrincipalSealedSize >= 0)
                throw new XPathException("XTDE1490", "xsl:result-document without href writes a second principal result");
            engine.SetPrincipalOutputDefinition(def);
            if (this.validation != null && this.validation.IsValidating)
            {
                // Schema-aware: the principal result tree is validated as requested;
                // a copy of the content is built for that
                BufferedOutput contentBuffer = new BufferedOutput();
                this.body.Execute(ctx.With(SecondaryOutput, null), contentBuffer);
                IXdmNode tree = IXdmNode.CreateDocument();
                ContentOutput content = new ContentOutput(tree);
                // Sequence normalisation puts the item separator into the tree as
                // text (Serialization 3.1 section 2), where validation sees it
                string? separator = def.GetValue("item-separator");
                for (int i = 0; i < contentBuffer.Count; ++i)
                {
                    if (i > 0 && separator != null && !"#absent".Equals(separator))
                        content.AppendNew(IXdmNode.CreateText(separator));
                    content.Append(contentBuffer.Get(i));
                }
                content.FinishTree();
                this.validation.Apply(tree);
                contentBuffer.ReplayAll(target);
            }
            else
                this.body.Execute(ctx.With(SecondaryOutput, null), target);
            engine.SealPrincipalOutput(target is BufferedOutput targetBuffer ? targetBuffer.Count : 0);
        }

        /// <summary>
        /// Serialise a secondary result. The serialization parameters are built
        /// from the definition for the method, adjusted by every registered output
        /// customizer (e.g. character maps) and checked against the tree
        /// (SerializationChecks). The raw sequence is serialised instead of
        /// the tree when no tree was built or an item-separator other than
        /// <code>#absent</code> is set.
        /// </summary>
        private static string SerializeImpl(CompiledStylesheet sheet, OutputDefinition def, string method, XdmSequence raw, IXdmNode? tree)
        {
            SerializationParams @params = def.CreateSerializationParams(method);
            foreach (var customizer in XsltExtensionRegistry.Instance .AllOutputCustomizers)
                customizer(sheet, def, @params);
            SerializationChecks.Check(@params, tree);
            string? separator = def.GetValue("item-separator");
            bool serializeRaw = tree == null || (separator != null && !"#absent".Equals(separator));
            return XdmSerializer.Serialize(serializeRaw ? raw : XdmSequence.Of(tree!), @params);
        }

        /// <summary>
        /// Evaluate the instruction. In temporary output state XTDE1480 is raised.
        /// The effective output definition is computed first; an absent or empty
        /// href writes the principal result (._writePrincipal).
        ///
        /// Otherwise the href must be a URI reference, else XTDE0030 is raised
        /// (XSLT 3.0 section 25.1); it is resolved against the base output URI of
        /// the request (a resolution failure is reported as XTDE0030 as well);
        /// without a base output URI only an already absolute href counts as
        /// absolute. The URI
        /// (absolute, or the href as written) must not have been read with
        /// fn:doc/document() before (XTDE1500) nor written before (XTDE1490). The
        /// body runs into a buffer with current-output-uri set to the absolute URI
        /// (empty if there is none). Unless build-tree is off (by default it is
        /// off only for the json and adaptive methods), the items are assembled
        /// into a document node, with the absolute URI as base URI, and validated
        /// if requested. The method is the declared one or detected from the tree
        /// (._detectMethod). The serialised result is recorded with the
        /// engine under the href as written.
        ///
        /// </summary>
        public override void Execute(XsltContext ctx, IXsltOutput @out)
        {
            if (Engine.IsTemporaryOutputState(ctx))
                throw new XPathException("XTDE1480", "xsl:result-document is not allowed in temporary output state");
            Engine engine = ctx.Engine;
            OutputDefinition def = GetEffectiveDefinition(ctx);
            string href = this.href == null ? "" : this.href.Evaluate(ctx).JavaTrim();
            if (href.IsEmpty)
            {
                WritePrincipal(ctx, @out, def);
                return;
            }

            // The absolute URI of the result
            string? baseOutputUri = engine.Request .BaseOutputUri;
            if (!FnUri.IsValidUriReference(href))
                throw new XPathException("XTDE0030", "The href '" + href + "' of xsl:result-document is not a valid URI reference");
            string absolute = "";
            if (baseOutputUri != null && !baseOutputUri.IsEmpty)
                try
                {
                    absolute = FnUri.ResolveUri(href, baseOutputUri);
                }
                catch (XPathException ex)
                {
                    throw new XPathException("XTDE0030", "The href '" + href + "' cannot be resolved: " + ex.Message);
                }
            else
                if (FnUri.IsAbsoluteUri(href))
                    absolute = href;
            string key = absolute.IsEmpty ? href : absolute;
            Dictionary<string, object> runCache = ctx.DynamicContext .RunCache;
            if (runCache.ContainsKey("fn:doc#" + key))
                throw new XPathException("XTDE1500", "xsl:result-document writes to '" + key + "', which was read before");
            if (!GetWrittenUris(engine).Add(key))
                throw new XPathException("XTDE1490", "Two results are written to the URI '" + key + "'");

            // The content
            BufferedOutput buffer = new BufferedOutput();
            XsltContext bodyCtx = ctx.With(Engine.CurrentOutputUri, absolute).With(SecondaryOutput, buffer);
            this.body.Execute(bodyCtx, buffer);

            string? declaredMethod = def.Method;
            bool buildTree = def.IsBuildTree(declaredMethod != null ? declaredMethod
                : SerializationParams.MethodXml);
            XdmSequence raw;
            IXdmNode? tree = null;
            if (buildTree)
            {
                List<IXdmItem> items = new();
                for (int i = 0; i < buffer.Count; ++i)
                    items.Add(buffer.Get(i));
                tree = IXdmNode.CreateDocument();
                if (!absolute.IsEmpty)
                    tree.BaseUri = absolute;
                ContentOutput content = new ContentOutput(tree);
                buffer.ReplayAll(content);
                content.FinishTree();
                // Schema-aware: the result tree is validated as requested
                if (this.validation != null)
                    this.validation.Apply(tree);
                raw = XdmSequence.Of(items);
            }
            else
                raw = buffer.Sequence;
            string method = declaredMethod != null ? declaredMethod : DetectMethod(tree);
            string serialized = SerializeImpl(engine.Stylesheet, def, method, raw, tree);
            engine.AddSecondaryResult(new XsltTransformResult.SecondaryResult(href, raw, tree, serialized));
        }
    }

    /// <summary>Create the extension. Instantiated by reflection when the XsltExtensionRegistry is built.</summary>
    public ResultDocumentExtension()
    {}

    /// <summary>
    /// Compile xsl:result-document. Every serialization attribute of
    /// OutputDefinition.ATTRIBUTES except version and use-character-maps
    /// is compiled as an AVT; output-version supplies the version parameter. A
    /// constant value of a boolean parameter that is not an XSLT boolean, or of
    /// html-version that is not a decimal, is the static error XTSE0020. Each
    /// name in use-character-maps (not an AVT) must be a valid QName with a
    /// bound prefix (XTSE0280); whether the maps exist is checked by the
    /// character map family. href, format and parameter-document are AVTs
    /// evaluated at run time. An href attribute is the static error XTSE0010 if
    /// the compile options forbid secondary results
    /// (com.helger.phoxtrot.xslt.XsltCompileOptions.isSecondaryResultsAllowed()).
    /// </summary>
    private static IInstruction CompileImpl(CompileContext ctx, XslElement el)
    {
        // Static, whatever the value and whether it is ever evaluated, as Saxon does under secure processing
        if (el.GetAttr("href") != null && !ctx.Compiler .Options .IsSecondaryResultsAllowed)
            throw XsltException.At(el, "XTSE0010", "xsl:result-document with an href attribute is disabled by the compile options");
        OrderedDictionary<string, Avt> outputAttrs = new();
        foreach (var attr in OutputDefinition.Attributes)
        {
            // "version" is the XSLT version here; the serialization parameter is
            // output-version. use-character-maps is not an AVT.
            if ("version".Equals(attr) || "use-character-maps".Equals(attr))
                continue;
            Avt? avt = ctx.CompileOptionalAvt(el, attr);
            if (avt != null)
                outputAttrs.Put(attr, avt);
        }
        Avt? outputVersion = ctx.CompileOptionalAvt(el, "output-version");
        if (outputVersion != null)
            outputAttrs.Put("version", outputVersion);
        // A constant value can be checked statically
        foreach (var entry in outputAttrs.EntrySet())
        {
            Avt avt = entry.Value;
            if (avt.IsConstant && (BooleanParams.Contains(entry.Key) || "html-version".Equals(entry.Key)))
            {
                string value = avt.ConstantValue! .JavaTrim();
                if (BooleanParams.Contains(entry.Key) ? !XsltNames.IsXsltBooleanLexical(value)
                                                                                                              : !ResultDocumentInstruction.IsDecimal(value))
                    throw XsltException.At(el, "XTSE0020", "Invalid value '" + avt.ConstantValue + "' for the attribute " + entry.Key);
            }
        }
        string? useCharacterMaps = el.GetAttr("use-character-maps");
        if (useCharacterMaps != null)
            foreach (var token in XsltNames.Tokenize(useCharacterMaps))
                if (el.ResolveQName(token, false) == null)
                    throw XsltException.At(el, "XTSE0280", "'" + token + "' in use-character-maps is not a valid QName with a bound prefix");
        return new ResultDocumentInstruction(el, ctx.CompileOptionalAvt(el, "href"), ctx.CompileOptionalAvt(el, "format"), ctx.CompileOptionalAvt(el, "parameter-document"), outputAttrs, useCharacterMaps, ctx.CompileContent(el), ValidationRequest.Compile(ctx, el, ValidationRequest.Kind.Document));
    }

    public void Register(XsltExtensionRegistry registry)
    {
        registry.RegisterInstruction("result-document", ResultDocumentExtension.CompileImpl);
    }
}
