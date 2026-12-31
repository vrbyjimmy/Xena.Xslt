// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using System.Xml;
using Xena.XPath;
using Xena.XPath.Ast;
using Xena.XPath.Context;
using Xena.XPath.Eval;
using Xena.XPath.Fn;
using Xena.XPath.Parser;
using Xena.XPath.Serialize;
using Xena.XPath.Value;
using Xena.XPath.Xdm;
using Xena.Xslt;
using Xena.Xslt.Compile;
using Xena.Xslt.Model;
using Xena.Xslt.Pkg;
using Xena.Xslt.Runtime;
using Xena.Xslt.Tree;

namespace Xena.Xslt.Ext.Transform;

/// <summary>
/// fn:transform (F&amp;O 3.1 section 16.3.2) backed by this XSLT engine. Found by
/// phoxtrot-xpath through <code>META-INF/services</code>, so the function is
/// available wherever phoxtrot-xslt is on the class path: in plain XPath
/// expressions and inside stylesheets (including static expressions).
///
/// Inside a transformation the nested one compiles with the caller's compile
/// options (resolver, library packages), reads documents through the caller's
/// resolver and spends from the caller's step and depth budget. Outside one,
/// the resolver of the calling dynamic context is used for both.
///
/// Supported options: stylesheet-location, stylesheet-node, stylesheet-text,
/// stylesheet-base-uri, package-name with package-version (searched in the
/// library packages of the calling stylesheet), package-location,
/// package-node, package-text, static-params, stylesheet-params, source-node,
/// initial-match-selection, global-context-item, initial-template,
/// initial-mode, initial-function, function-params, template-params,
/// tunnel-params, base-output-uri, delivery-format, serialization-params,
/// post-process and requested-properties. enable-messages decides whether the
/// messages of the nested run reach the message listener of the calling
/// transformation (they are produced either way). xslt-version,
/// vendor-options, cache, enable-trace and enable-assertions are type checked
/// and otherwise ignored, as the specification allows.
/// </summary>
internal sealed class XsltTransformHandler : ITransformHandler
{
    /// <summary>Maximum number of nested fn:transform calls on one thread.</summary>
    public const int MaxNesting = 100;

    private const string KeyOutput = "output";
    private static readonly string[] StylesheetOptions = { "stylesheet-location",
        "stylesheet-node",
        "stylesheet-text",
        "package-name",
        "package-location",
        "package-node",
        "package-text" };
    [ThreadStatic]
    private static int nestingDepth;

    /// <summary>
    /// The declared option types, built on first use. Not in a static initialiser
    /// of the handler: the handler may be created while
    /// the default function library is being built, and parsing the types needs
    /// that library (a lock-order deadlock otherwise).
    /// </summary>
    private sealed class OptionTypes
    {
        internal static Dictionary<string, SeqType> Map = Create();

        private OptionTypes()
        {}


        private static Dictionary<string, SeqType> Create()
        {
            Dictionary<string, SeqType> ret = new();
            StaticContext sc = new StaticContext();
            string[] types = { "base-output-uri",
                "xs:string",
                "cache",
                "xs:boolean",
                "delivery-format",
                "xs:string",
                "enable-assertions",
                "xs:boolean",
                "enable-messages",
                "xs:boolean",
                "enable-trace",
                "xs:boolean",
                "function-params",
                "array(*)",
                "global-context-item",
                "item()",
                "initial-function",
                "xs:QName",
                "initial-match-selection",
                "item()*",
                "initial-mode",
                "xs:QName",
                "initial-template",
                "xs:QName",
                "package-location",
                "xs:string",
                "package-name",
                "xs:string",
                "package-node",
                "node()",
                "package-text",
                "xs:string",
                "package-version",
                "xs:string",
                "post-process",
                "function(xs:string, item()*) as item()*",
                "requested-properties",
                "map(xs:QName, xs:anyAtomicType)",
                "serialization-params",
                "map(xs:anyAtomicType, item()*)",
                "source-node",
                "node()",
                "static-params",
                "map(xs:QName, item()*)",
                "stylesheet-base-uri",
                "xs:string",
                "stylesheet-location",
                "xs:string",
                "stylesheet-node",
                "node()",
                "stylesheet-params",
                "map(xs:QName, item()*)",
                "stylesheet-text",
                "xs:string",
                "template-params",
                "map(xs:QName, item()*)",
                "tunnel-params",
                "map(xs:QName, item()*)",
                "vendor-options",
                "map(xs:QName, item()*)",
                "xslt-version",
                "xs:decimal" };
            for (int i = 0; i < types.Length; i += 2)
                ret.Put(types[i], XPathParser.ParseSequenceType(types[i + 1], sc));
            return ret;
        }
    }

    /// <summary>The options after the option parameter conventions, by name.</summary>
    private sealed class Options
    {
        private Dictionary<string, XdmSequence> values = new();

        /// <summary>
        /// Read the options map: entries with a non-string key or an unknown
        /// option name are ignored; every known option is converted to its
        /// declared type with the function conversion rules (option parameter
        /// conventions, F&amp;O 3.1 section 1.5).
        /// </summary>
        internal Options(XdmMap map, DynamicContext ctx)
        {
            foreach (var entry in map.Entries())
            {
                XdmAtomic key = entry.Key;
                if (!key.IsStringLike)
                    continue;
                string name = key.StringValue;
                SeqType? type = OptionTypes.Map.Get(name);
                // Unknown options are ignored (option parameter conventions)
                if (type != null)
                    this.values.Put(name, SequenceTypeMatcher.Convert(entry.Value, type, ctx, "XPTY0004"));
            }
        }

        internal bool Has(string name)
        {
            return this.values.ContainsKey(name);
        }

        internal XdmSequence? Get(string name)
        {
            return this.values.Get(name);
        }

        internal IXdmItem? GetItem(string name)
        {
            XdmSequence? seq = this.values.Get(name);
            return seq == null || seq.IsEmpty ? null : seq.First;
        }

        internal string? GetString(string name)
        {
            return GetItem(name) is XdmAtomic atomic ? atomic.StringValue : null;
        }

        internal XdmQName? GetQName(string name)
        {
            return GetItem(name) is XdmAtomic atomic &&
                atomic.Value is XdmQName qName ? qName : null;
        }

        internal XdmMap? GetMap(string name)
        {
            return GetItem(name) is XdmMap map ? map : null;
        }
    }

    /// <summary>
    /// What fn:transform needs from its caller: the static base URI of the call
    /// (for relative locations), the resolver to load and compile the
    /// stylesheet with, the resolver for the nested run, the compile options of
    /// the calling stylesheet (<code>null</code> outside a transformation) and
    /// the calling engine (<code>null</code> outside a transformation).
    /// </summary>
    private sealed record Host(string? StaticBaseUri, IResourceResolver CompileResolver, IResourceResolver? RunResolver, XsltCompileOptions? CallerOptions, Engine? Engine)
    {}

    /// <summary>Create the handler; <see cref="TransformExtension"/> installs one as the processor of fn:transform.</summary>
    public XsltTransformHandler()
    {}

    private static XPathException Invalid(string message)
    {
        return new XPathException("FOXT0002", "fn:transform: " + message);
    }

    /// <summary>
    /// Determine the Host of a call. Inside a transformation the compile
    /// resolver is the one of the calling stylesheet's compile options (a
    /// FileResourceResolver honouring its load-external-entities setting
    /// if it has none or the options are unknown) and the run resolver is the
    /// one of the calling request. Otherwise (plain XPath, or a static
    /// expression during compilation) the resolver of the dynamic context
    /// serves both.
    /// </summary>
    private static Host GetHost(DynamicContext ctx)
    {
        string? baseUri = ctx.StaticContext.BaseUri;
        if (ctx.Host is Engine engine)
        {
            XsltCompileOptions? options = TransformExtension.GetCompileOptions(engine.Stylesheet);
            IResourceResolver? compileResolver = options == null ? null : options.Resolver;
            if (compileResolver == null)
                compileResolver = new FileResourceResolver(options != null &&
                    options.IsLoadExternalEntities);
            return new Host(baseUri, compileResolver, engine.Request.Resolver, options, engine);
        }
        // A plain XPath expression, or a static expression of a stylesheet being
        // compiled: its resolver is the one of the compilation, and the options of
        // that compilation are the host
        IResourceResolver resolver = ctx.ResourceResolver;
        return new Host(baseUri, resolver, resolver, ctx.Host is XsltCompileOptions compileOptions ? compileOptions : null, null);
    }


    private static string? Resolve(string uri, string? @base)
    {
        if (FnUri.IsAbsoluteUri(uri))
            return uri;
        if (@base == null || @base.IsEmpty)
            return null;
        try
        {
            return FnUri.ResolveUri(uri, @base);
        }
        catch (XPathException)
        {
            return null;
        }
    }

    /// <summary>
    /// The value of a requested property given as boolean: an <code>xs:boolean</code>
    /// or one of the strings "yes", "true", "1", "no", "false", "0" (XSLT 3.0
    /// section 3.4 notation, F&amp;O 3.1 section 17.2.4 for fn:transform).
    /// </summary>
    private static bool? GetRequestedBoolean(XdmSequence value)
    {
        IXdmItem? item = value.IsEmpty ? null : value.First;
        if (!(item is XdmAtomic atomic))
            return null;
        if (atomic.Type == AtomicType.Boolean)
            return (atomic.BooleanValue);
        string s = atomic.StringValue.JavaTrim();
        if (!XsltNames.IsXsltTrue(s) && !"no".Equals(s) && !"false".Equals(s) && !"0".Equals(s))
            return null;
        return (XsltNames.IsXsltTrue(s));
    }

    /// <summary>
    /// The requested value of the property xsl:supports-backwards-compatibility,
    /// which this processor can configure either way: the nested stylesheet is
    /// compiled with or without the XSLT 1.0 compatibility feature as requested.
    /// </summary>
    private static bool? GetRequestedBackwardsCompatibility(Options opts) => GetRequestedProperty(opts, "supports-backwards-compatibility");

    /// <summary>
    /// The requested value of the property xsl:supports-streaming, which this processor can configure either way: the nested
    /// stylesheet is compiled with or without the streaming claim as requested.
    /// </summary>
    private static bool? GetRequestedStreaming(Options opts) => GetRequestedProperty(opts, "supports-streaming");

    private static bool? GetRequestedProperty(Options opts, string localName)
    {
        XdmMap? map = opts.GetMap("requested-properties");
        if (map == null)
            return null;
        foreach (var entry in map.Entries())
            if (entry.Key.Value is XdmQName name &&
                XsltNames.NsXsl.Equals(name.NamespaceUri) &&
                localName.Equals(name.LocalName))
                return GetRequestedBoolean(entry.Value);
        return null;
    }

    /// <summary>
    /// Check the requested properties this processor has a fixed answer for.
    /// Every other property is left alone (the specification allows ignoring a
    /// request).
    /// </summary>
    private static void CheckRequestedProperties(Options opts)
    {
        XdmMap? map = opts.GetMap("requested-properties");
        if (map == null)
            return;
        foreach (var entry in map.Entries())
        {
            if (!(entry.Key.Value is XdmQName name) || !XsltNames.NsXsl.Equals(name.NamespaceUri))
                continue;
            bool have;
            switch (name.LocalName)
            {
                case "supports-namespace-axis":
                    have = true;
                    break;
                case "supports-dynamic-evaluation":
                    have = true;
                    break;
                default:
                    continue;
            }
            bool? requested = GetRequestedBoolean(entry.Value);
            if (requested == null)
                continue;
            bool requestedFlag = requested.Value;
            if (requestedFlag != have)
                throw new XPathException("FOXT0001", "fn:transform: the requested property xsl:" +
                    name.LocalName +
                    "=" +
                    requestedFlag +
                    " is not available");
        }
    }

    /// <summary>
    /// Parse a stylesheet given as text. The base URI, if any, becomes the system
    /// ID of the parse and the document URI of the result if the parser did not
    /// set one.
    /// </summary>
    private static IXdmNode ParseImpl(string text, string? baseUri, bool external)
    {
        try
        {
            return XmlParsing.Parse(text, baseUri, external);
        }
        catch (XmlException ex)
        {
            throw Invalid("the stylesheet is not well-formed: " + ex.Message);
        }
    }

    /// <summary>Retrieve a stylesheet or package module by URI.</summary>
    private static IXdmNode Fetch(string location, Host host)
    {
        string? uriText = Resolve(location, host.StaticBaseUri);
        if (uriText == null)
            throw Invalid("the location '" + location + "' cannot be resolved");
        try
        {
            ResourceUri uri = ResourceUri.Of(uriText, location, host.StaticBaseUri);
            IXdmNode? doc = host.CompileResolver.ResolveStylesheetModule(uri);
            if (doc == null)
            {
                string? text = host.CompileResolver.ResolveText(uri, null);
                if (text == null)
                    throw Invalid("the stylesheet '" + location + "' cannot be retrieved");
                doc = ParseImpl(text, uriText, false);
            }
            return doc;
        }
        catch (XPathException ex)
        {
            if (ex.Code.StartsWith("FOXT", StringComparison.Ordinal))
                throw;
            // A resolver that fails (e.g. a JAXP URIResolver that refuses the URI):
            // not retrievable either, with its reason
            throw Invalid("the stylesheet '" + location + "' cannot be retrieved: " + ex.Message);
        }
    }

    /// <summary>The package named by package-name and package-version.</summary>
    private static IXdmNode FindPackage(string name, string versionRanges, Host host)
    {
        PackageVersionRanges? ranges = PackageVersionRanges.Parse(versionRanges.JavaTrim());
        if (ranges == null)
            throw Invalid("'" + versionRanges + "' is not a valid package-version range");
        PackageRegistry.ResolvedPackage? package = host.CallerOptions == null ? null
            : new PackageRegistry(host.CallerOptions).Find(name, ranges);
        if (package == null)
            throw Invalid("there is no package '" + name + "' with version " + versionRanges);
        return package.Root;
    }

    /// <summary>
    /// Build the compile options of the nested stylesheet: the given base URI,
    /// the compile resolver of the host, the load-external-entities setting, the
    /// backwards compatibility claim (the same processor runs the nested
    /// stylesheet), the library packages and the function contributors of the
    /// calling stylesheet if known, and the values
    /// of the static-params option as static parameters.
    /// </summary>
    private static XsltCompileOptions CreateCompileOptions(Options opts, Host host, string? baseUri)
    {
        XsltCompileOptions ret = new XsltCompileOptions();
        ret.SetBaseUri(baseUri);
        ret.SetResolver(host.CompileResolver);
        if (host.CallerOptions != null)
        {
            ret.SetLoadExternalEntities(host.CallerOptions.IsLoadExternalEntities);
            ret.SetReadLocalSchemaFiles(host.CallerOptions.IsReadLocalSchemaFiles);
            ret.SetBackwardsCompatibleClaim(host.CallerOptions.IsBackwardsCompatibleClaim);
            // The same processor runs the nested stylesheet: it claims streaming as the caller does
            ret.SetStreamingClaim(host.CallerOptions.IsStreamingClaim);
            ret.SetEnforceStreamability(host.CallerOptions.IsEnforceStreamability);
            ret.SetSecondaryResultsAllowed(host.CallerOptions.IsSecondaryResultsAllowed);
            ret.Packages().AddAll(host.CallerOptions.Packages());
            ret.FunctionContributors().AddAll(host.CallerOptions.FunctionContributors());
        }
        // A requested xsl:supports-backwards-compatibility configures the claim
        bool? backwards = GetRequestedBackwardsCompatibility(opts);
        if (backwards != null)
            ret.SetBackwardsCompatibleClaim(backwards.Value);
        // A requested xsl:supports-streaming configures the claim; without it streamability is not enforced either
        bool? streaming = GetRequestedStreaming(opts);
        if (streaming != null)
        {
            ret.SetStreamingClaim(streaming.Value);
            if (!streaming.Value)
                ret.SetEnforceStreamability(false);
        }
        XdmMap? statics = opts.GetMap("static-params");
        if (statics != null)
            foreach (var entry in statics.Entries())
                ret.SetStaticParam((XdmQName)entry.Key.Value, entry.Value);
        return ret;
    }

    /// <summary>Locate and compile the stylesheet or package.</summary>
    private static IXsltExecutable CompileImpl(Options opts, Host host)
    {
        string? explicitBase = opts.Has("stylesheet-base-uri") ? Resolve(opts.GetString("stylesheet-base-uri")!, host.StaticBaseUri)
                                                                                                                                      : null;
        if (opts.Has("stylesheet-location") || opts.Has("package-location"))
        {
            string? location = opts.GetString(opts.Has("stylesheet-location") ? "stylesheet-location"
                : "package-location");
            IXdmNode doc = Fetch(location!, host);
            string? uri = Resolve(location!, host.StaticBaseUri);
            if (uri != null && !uri.Equals(doc.DocumentUri))
            {
                // The location is the static base URI of the stylesheet, also when
                // the resolver found the document under another URI
                doc = NodeCopier.CopyDeep(doc, true);
                doc.DocumentUri = uri;
                doc.BaseUri = uri;
            }
            return XsltCompiler.Compile(doc, CreateCompileOptions(opts, host, uri));
        }
        if (opts.Has("stylesheet-text") || opts.Has("package-text"))
        {
            string? text = opts.GetString(opts.Has("stylesheet-text") ? "stylesheet-text" : "package-text");
            return XsltCompiler.Compile(text!, CreateCompileOptions(opts, host, explicitBase));
        }
        if (opts.Has("stylesheet-node") || opts.Has("package-node"))
        {
            IXdmNode? node = (IXdmNode)opts.GetItem(opts.Has("stylesheet-node") ? "stylesheet-node" : "package-node")!;
            // The node's own base URI is the default; stylesheet-base-uri is used
            // when it has none (whether it has an effect otherwise is
            // implementation-defined)
            string? @base = FnAccessor.GetBaseUri(node!);
            if (@base == null)
                @base = explicitBase!;
            return XsltCompiler.Compile(node!, CreateCompileOptions(opts, host, @base));
        }
        if (opts.Has("package-name"))
        {
            string? version = opts.Has("package-version") ? opts.GetString("package-version") : "*";
            IXdmNode package = FindPackage(opts.GetString("package-name")!.JavaTrim(), version!, host);
            return XsltCompiler.Compile(package, CreateCompileOptions(opts, host, FnAccessor.GetBaseUri(package)));
        }
        throw Invalid("no stylesheet is supplied");
    }

    /// <summary>
    /// Build the request of the nested run from the options. It uses the run
    /// resolver and the current date and time of the caller, and inside a
    /// transformation shares the caller's execution budget, interrupt and trace
    /// listener, and its message listener unless enable-messages is false. It
    /// sets the initial template, mode and function (with function-params as
    /// arguments),
    /// stylesheet-params, template-params and tunnel-params. source-node becomes
    /// the initial match selection and the root of its tree the global context
    /// item (F&amp;O 3.1 section 16.3.2); otherwise initial-match-selection is
    /// used as given. An explicit global-context-item overrides both.
    /// base-output-uri is resolved against the static base URI of the call, and
    /// kept as given if that fails.
    /// </summary>
    private static XsltTransformRequest CreateRequest(Options opts, Host host, DynamicContext ctx)
    {
        XsltTransformRequest ret = new XsltTransformRequest();
        ret.SetResolver(host.RunResolver);
        ret.SetParseXmlEntityResolver(ctx.ParseXmlEntityResolver);
        ret.SetCurrentDateTime(ctx.CurrentDateTime);
        if (host.Engine != null)
        {
            ret.SetSharedBudget(host.Engine.Budget);
            ret.SetInterrupt(host.Engine.Request.Interrupt);
            bool enableMessages = !(opts.GetItem("enable-messages") is XdmAtomic enable) ||
                enable.BooleanValue;
            if (enableMessages)
                ret.SetMessageListener(host.Engine.Request.MessageListener);
            ret.SetTraceListener(host.Engine.TraceListener);
        }
        if (opts.Has("initial-template"))
            ret.SetInitialTemplate(opts.GetQName("initial-template"));
        if (opts.Has("initial-mode"))
            ret.SetInitialMode(opts.GetQName("initial-mode"));
        if (opts.Has("initial-function"))
        {
            ret.SetInitialFunction(opts.GetQName("initial-function"));
            if (opts.GetItem("function-params") is XdmArray args)
                ret.FunctionArgs().AddAll(args.Members());
        }
        XdmMap? @params = opts.GetMap("stylesheet-params");
        if (@params != null)
            foreach (var entry in @params.Entries())
                ret.Params().Put((XdmQName)entry.Key.Value, entry.Value);
        foreach (var key in new string[] { "template-params", "tunnel-params" })
        {
            XdmMap? map = opts.GetMap(key);
            if (map != null)
                foreach (var entry in map.Entries())
                    ret.TemplateParams()
                          .Add(new XsltTransformRequest.TemplateParam((XdmQName)entry.Key.Value, entry.Value, "tunnel-params".Equals(key)));
        }
        // source-node: the initial match selection, and the root of its tree is
        // the global context item
        IXdmItem? globalItem = null;
        if (opts.Has("source-node"))
        {
            IXdmNode? node = (IXdmNode)opts.GetItem("source-node")!;
            ret.SetInitialMatchSelection(XdmSequence.Of(node!));
            globalItem = node!.Root;
        }
        else
            if (opts.Has("initial-match-selection"))
                ret.SetInitialMatchSelection(opts.Get("initial-match-selection"));
        if (opts.Has("global-context-item"))
            globalItem = opts.GetItem("global-context-item")!;
        ret.SetGlobalContextItem(globalItem);
        if (opts.Has("base-output-uri"))
        {
            string? baseOutput = opts.GetString("base-output-uri");
            string? resolved = Resolve(baseOutput!, host.StaticBaseUri);
            ret.SetBaseOutputUri(resolved != null ? resolved : baseOutput);
        }
        return ret;
    }

    /// <summary>Serialize again with serialization-params overriding the xsl:output.</summary>
    private static string Reserialize(IXsltExecutable exec, XdmSequence value, string? method, XdmMap overrides, DynamicContext ctx)
    {
        SerializationParams given = SerializationParamsReader.FromMap(overrides, ctx);
        string effectiveMethod = method != null ? method : SerializationParams.MethodXml;
        XdmAtomic methodKey = XdmAtomic.String("method");
        if (overrides.ContainsKey(methodKey))
            effectiveMethod = given.Method;
        SerializationParams @params;
        if (exec is CompiledStylesheet sheet)
        {
            OutputDefinition def = sheet.Output;
            @params = def.CreateSerializationParams(effectiveMethod);
            foreach (var customizer in XsltExtensionRegistry.Instance.AllOutputCustomizers)
                customizer(sheet, def, @params);
        }
        else
            @params = new SerializationParams().SetMethod(effectiveMethod);
        foreach (var key in overrides.AllKeys)
        {
            if (!key.IsStringLike)
                continue;
            switch (key.StringValue)
            {
                case "allow-duplicate-names" : @params.SetAllowDuplicateNames(given.IsAllowDuplicateNames);
break;
                case "byte-order-mark" : @params.SetByteOrderMark(given.IsByteOrderMark);
break;
                case "cdata-section-elements" : foreach (var name in given.AllCdataSectionElements) @params.AddCdataSectionElement(name);
break;
                case "doctype-public" : @params.SetDoctypePublic(given.DoctypePublic);
break;
                case "doctype-system" : @params.SetDoctypeSystem(given.DoctypeSystem);
break;
                case "encoding" : @params.SetEncoding(given.Encoding);
break;
                case "escape-uri-attributes" : @params.SetEscapeUriAttributes(given.IsEscapeUriAttributes);
break;
                case "html-version" : @params.SetHtmlVersion(given.HtmlVersion);
break;
                case "include-content-type" : @params.SetIncludeContentType(given.IsIncludeContentType);
break;
                case "indent" : @params.SetIndent(given.IsIndent);
break;
                case "item-separator" : @params.SetItemSeparator(given.ItemSeparator);
break;
                case "json-node-output-method" : @params.SetJsonNodeOutputMethod(given.JsonNodeOutputMethod);
break;
                case "media-type" : @params.SetMediaType(given.MediaType);
break;
                case "normalization-form" : @params.SetNormalizationForm(given.NormalizationForm);
break;
                case "omit-xml-declaration" : @params.SetOmitXmlDeclaration(given.IsOmitXmlDeclaration);
break;
                case "standalone" : @params.SetStandalone(given.Standalone);
break;
                case "suppress-indentation" : foreach (var name in given.AllSuppressIndentation) @params.AddSuppressIndentation(name);
break;
                case "undeclare-prefixes" : @params.SetUndeclarePrefixes(given.IsUndeclarePrefixes);
break;
                case "use-character-maps" : foreach (var mapping in given.CharacterMap) @params.AddCharacterMapping(mapping.Key, mapping.Value);
break;
                case "version" : @params.SetVersion(given.Version);
break;
                default :
                {
                    // method is handled above; unknown parameters are ignored
                }
break;
            }
        }
        return XdmSerializer.Serialize(value, @params);
    }

    /// <summary>Shape one result document by delivery-format.</summary>
    private static XdmSequence Deliver(string format, XdmSequence raw, IXdmNode? tree, string serialized, string? method, IXsltExecutable exec, XdmMap? serParams, DynamicContext ctx)
    {
        switch (format)
        {
            case "serialized":
                if (serParams != null)
                    return XdmSequence.Of(XdmAtomic.String(Reserialize(exec, tree != null ? XdmSequence.Of(tree) : raw, method, serParams, ctx)));
                return XdmSequence.Of(XdmAtomic.String(serialized));
            case "raw":
                return raw;
            default:
                return tree != null ? XdmSequence.Of(tree) : raw;
        }
    }

    /// <summary>
    /// Apply the post-process function, if any, to one result document: it is
    /// called with the key of the result in the result map and the delivered
    /// value, and its result replaces the value.
    /// </summary>
    private static XdmSequence PostProcess(IXdmFunction? func, string keyText, XdmSequence value, DynamicContext ctx)
    {
        if (func == null)
            return value;
        List<XdmSequence> args = new();
        args.Add(XdmSequence.Of(XdmAtomic.String(keyText)));
        args.Add(value);
        return func.Call(ctx, args);
    }

    /// <summary>
    /// One fn:transform call (F&amp;O 3.1 section 16.3.2): read and check the
    /// options, compile the stylesheet, run it and build the result map.
    ///
    /// The checks raise FOXT0002 when more than one way of supplying the
    /// stylesheet is given, when initial-template and initial-mode or
    /// source-node and initial-match-selection are combined, or when
    /// delivery-format is not document, serialized or raw; requested properties
    /// that cannot be met raise FOXT0001. Inside a transformation the nested
    /// run counts as one level of the caller's depth budget.
    ///
    /// The principal result is stored under the base output URI, or "output"
    /// without one, and only if it is not empty. Each secondary result is
    /// stored under its href resolved against the base output URI (the href
    /// as given if that fails). Each value is shaped by delivery-format and
    /// then passed through post-process.
    /// </summary>
    private static XdmMap Run(DynamicContext ctx, XdmMap options)
    {
        Options opts = new Options(options, ctx);

        int stylesheets = 0;
        foreach (var name in StylesheetOptions)
            if (opts.Has(name))
                stylesheets++;
        if (stylesheets > 1)
            throw Invalid("only one of the options stylesheet-location, stylesheet-node, stylesheet-text, package-name, package-location, package-node and package-text may be given");
        if (opts.Has("initial-template") && opts.Has("initial-mode"))
            throw Invalid("initial-template and initial-mode are mutually exclusive");
        if (opts.Has("source-node") && opts.Has("initial-match-selection"))
            throw Invalid("source-node and initial-match-selection are mutually exclusive");
        string format = opts.Has("delivery-format") ? opts.GetString("delivery-format")!.JavaTrim() : "document";
        if (!"document".Equals(format) && !"serialized".Equals(format) && !"raw".Equals(format))
            throw Invalid("invalid delivery-format '" + format + "'");
        CheckRequestedProperties(opts);

        Host host = GetHost(ctx);
        IXsltExecutable exec = CompileImpl(opts, host);
        XsltTransformRequest request = CreateRequest(opts, host, ctx);
        request.SetRawDelivery("raw".Equals(format));
        XsltTransformResult result;
        if (host.Engine != null)
        {
            // The nested transformation counts as one level of the caller's depth
            ExecutionBudget budget = host.Engine.Budget;
            budget.EnterDepth();
            try
            {
                result = exec.Transform(request);
            }
            finally
            {
                budget.LeaveDepth();
            }
        }
        else
            result = exec.Transform(request);

        XdmMap? serParams = opts.GetMap("serialization-params");
        IXdmFunction? postProcess = opts.GetItem("post-process") is IXdmFunction func ? func : null;
        string? baseOutputUri = request.BaseOutputUri;
        XdmMap.Builder @out = new XdmMap.Builder();
        // No principal result at all (everything went to xsl:result-document):
        // the map has no entry for it
        if (!result.PrincipalRaw.IsEmpty)
        {
            string keyText = baseOutputUri != null ? baseOutputUri : KeyOutput;
            XdmSequence value = Deliver(format, result.PrincipalRaw, result.PrincipalTree, result.PrincipalSerialized, result.PrincipalMethod, exec, serParams, ctx);
            @out.Put(XdmAtomic.String(keyText), PostProcess(postProcess, keyText, value, ctx));
        }
        foreach (var secondary in result.SecondaryResults)
        {
            // The key is the absolute URI of the document
            string? keyText = Resolve(secondary.Href, baseOutputUri);
            if (keyText == null)
                keyText = secondary.Href;
            XdmSequence value = Deliver(format, secondary.Raw, secondary.Tree, secondary.Serialized, null, exec, serParams, ctx);
            @out.Put(XdmAtomic.String(keyText), PostProcess(postProcess, keyText, value, ctx));
        }
        return @out.Build();
    }

    /// <summary>
    /// Run fn:transform, guarding against runaway recursion: the number of
    /// nested calls on the current thread is counted and a call beyond
    /// .MAX_NESTING raises XPDY0130.
    /// </summary>
    public XdmMap Transform(DynamicContext ctx, XdmMap options)
    {
        int nesting = nestingDepth;
        if (nesting >= MaxNesting)
            throw new XPathException("XPDY0130", "fn:transform calls are nested more than " + MaxNesting + " levels deep");
        nestingDepth = nesting + 1;
        try
        {
            return Run(ctx, options);
        }
        finally
        {
            nestingDepth = nesting;
        }
    }
}
