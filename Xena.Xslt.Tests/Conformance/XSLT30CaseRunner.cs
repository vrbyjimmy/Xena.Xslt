// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using System.Xml;
using System.Text;
using Xena.XPath;
using Xena.Xslt.Tests.Conformance.QT3;
using Xena.XPath.Context;
using Xena.XPath.Value;
using Xena.XPath.Xdm;
using Xena.XPath.Xdm.Schema;
using Xena.Xslt;

namespace Xena.Xslt.Tests.Conformance;

/// <summary>
/// Runs one xslt30-test case, a port of Go's <code>runXSLTCase</code>: applies
/// the dependency filter and the Unicode exclusions, finds the principal
/// stylesheet (or package, or a stylesheet embedded in the source), compiles it
/// with its file URI as base URI (so <code>xsl:import</code>/
/// <code>xsl:include</code> resolve), builds the transformation request from the
/// environment and the <code>&lt;test&gt;</code> element, transforms, and
/// checks the assertion.
/// <p>
/// An XPathException (including <code>XsltException</code>) from
/// compiling, preparing or transforming is the error the assertions see. Any
/// other Throwable fails the case as <code>crash:&lt;Class&gt;</code>.
/// </summary>
public sealed class XSLT30CaseRunner
{
    private static readonly XdmQName InitialTemplate = new XdmQName(XdmConstants.NsXsl, "initial-template", "xsl");
    private static readonly Regex XmlDeclEncoding = new Regex("^<\\?xml[^>]*encoding\\s*=\\s*[\"']([A-Za-z0-9._:-]+)[\"']", RegexOptions.CultureInvariant);
    private static readonly Regex PseudoAttrHref = new Regex("href\\s*=\\s*[\"']([^\"']*)[\"']", RegexOptions.CultureInvariant);
    private const int MaxDetailLen = 400;

    /// <summary>
    /// <c>XSLT30_WRITE_TO=true</c>: every transformation is run a second
    /// time writing to a writer, which must give the same characters (or the
    /// same error code); a difference fails the case with "harness".
    /// </summary>
    internal static readonly bool WriteTo = "true".Equals(Environment.GetEnvironmentVariable("XSLT30_WRITE_TO"), StringComparison.OrdinalIgnoreCase);
    /// <summary>The number of transformations compared by the writeTo check.</summary>
    internal static long WriteToCompared;

    /// <summary>The outcome of one case.</summary>
    public sealed record CaseResult(QT3Outcome Outcome, string Detail)
    {
        internal static CaseResult Skip(string reason)
        {
            return new CaseResult(QT3Outcome.Skip(reason), "");
        }
    }

    /// <summary>A case the harness cannot set up (e.g. an unbound prefix in the catalog).</summary>
    private sealed class HarnessException : Exception
    {
        internal HarnessException(string message)
            : base(message)
        {
        }
    }

    private readonly XSLT30Catalog catalog;
    private readonly IXSLT30Compiler compiler;
    private readonly XSLT30StylesheetCache cache;
    private readonly DateTimeOffset now;
    private readonly bool strictErrorCodes;
    private readonly bool runUnicodeExcluded;
    private readonly bool schemaAware;
    private readonly bool streaming;
    private readonly bool backwardsCompatible;

    /// <summary>Create a case runner that claims neither schema-awareness, nor streaming, nor backwards compatibility.</summary>
    public XSLT30CaseRunner(XSLT30Catalog catalog, IXSLT30Compiler compiler, XSLT30StylesheetCache cache, DateTimeOffset now, bool strictErrorCodes, bool runUnicodeExcluded)
        : this(catalog, compiler, cache, now, strictErrorCodes, runUnicodeExcluded, false)
    {
    }

    /// <summary>Create a case runner that claims neither streaming nor backwards compatibility.</summary>
    public XSLT30CaseRunner(XSLT30Catalog catalog, IXSLT30Compiler compiler, XSLT30StylesheetCache cache, DateTimeOffset now, bool strictErrorCodes, bool runUnicodeExcluded, bool schemaAware)
        : this(catalog, compiler, cache, now, strictErrorCodes, runUnicodeExcluded, schemaAware, false)
    {
    }

    /// <summary>Create a case runner that does not claim backwards compatibility.</summary>
    public XSLT30CaseRunner(XSLT30Catalog catalog, IXSLT30Compiler compiler, XSLT30StylesheetCache cache, DateTimeOffset now, bool strictErrorCodes, bool runUnicodeExcluded, bool schemaAware, bool streaming)
        : this(catalog, compiler, cache, now, strictErrorCodes, runUnicodeExcluded, schemaAware, streaming, false)
    {
    }

    /// <summary>Create a case runner with every claim given explicitly.</summary>
    public XSLT30CaseRunner(XSLT30Catalog catalog, IXSLT30Compiler compiler, XSLT30StylesheetCache cache, DateTimeOffset now, bool strictErrorCodes, bool runUnicodeExcluded, bool schemaAware, bool streaming, bool backwardsCompatible)
    {
        ValueEnforcer.NotNull(catalog, "Catalog");
        ValueEnforcer.NotNull(compiler, "Compiler");
        ValueEnforcer.NotNull(cache, "Cache");
        ValueEnforcer.NotNull(now, "Now");
        this.catalog = catalog;
        this.compiler = compiler;
        this.cache = cache;
        this.now = now;
        this.strictErrorCodes = strictErrorCodes;
        this.runUnicodeExcluded = runUnicodeExcluded;
        this.schemaAware = schemaAware;
        this.streaming = streaming;
        this.backwardsCompatible = backwardsCompatible;
    }


    /// <summary>The innermost frame of the engine where a crash happened, so that a crash can be found from the fail line.</summary>
    private static string CrashSite(Exception t)
    {
        var frames = (t.StackTrace ?? string.Empty).Split('\n');
        var site = frames.FirstOrDefault(x => x.Contains("Xena.", StringComparison.Ordinal)) ?? (frames.Length > 0 ? frames[0] : string.Empty);
        return site.Trim();
    }

    private static string Cut(string? s)
    {
        if (s == null)
            return "";
        string oneLine = s.JavaTrim().Replace('\n', ' ').Replace('\r', ' ');
        return oneLine.Length > MaxDetailLen ? oneLine[0..MaxDetailLen] : oneLine;
    }


    private XSLT30Environment? ResolveEnvironment(XSLT30TestSet set, XSLT30TestCase @case)
    {
        XSLT30Environment? env = @case.Environment;
        if (env == null || !env.IsReference)
            return env;
        XSLT30Environment? found = set.Environments .Get(env.Ref);
        return found != null ? found : this.catalog.Environments .Get(env.Ref);
    }

    /// <summary>
    /// Read an XML file as text, honouring a byte order mark and the encoding
    /// declaration, so that the compiler can parse it from a string.
    /// </summary>
    internal static string ReadXmlText(string file)
    {
        var bytes = File.ReadAllBytes(file);
        var n = bytes.Length;
        if (n >= 3 && bytes[0] == 0xef && bytes[1] == 0xbb && bytes[2] == 0xbf)
            return Encoding.UTF8.GetString(bytes, 3, n - 3);
        if (n >= 2 && bytes[0] == 0xfe && bytes[1] == 0xff)
            return Encoding.BigEndianUnicode.GetString(bytes, 2, n - 2);
        if (n >= 2 && bytes[0] == 0xff && bytes[1] == 0xfe)
            return Encoding.Unicode.GetString(bytes, 2, n - 2);
        var head = Encoding.Latin1.GetString(bytes, 0, Math.Min(n, 200));
        var match = XmlDeclEncoding.Match(head);
        var charset = Encoding.UTF8;
        if (match.Success)
            try
            {
                charset = Encoding.GetEncoding(match.Groups[1].Value);
            }
            catch (ArgumentException)
            {
                // Unknown encoding: leave it to the compiler to complain about UTF-8
            }
        return charset.GetString(bytes);
    }

    /// <summary>
    /// Find the stylesheet element embedded in a source document, named by its
    /// <code>&lt;?xml-stylesheet href="#id"?&gt;</code> (XSLT 3.0 section 3.13).
    /// </summary>
    private static IXdmNode FindEmbeddedStylesheet(IXdmNode doc)
    {
        string? idText = null;
        foreach (var child in doc.GetAllChildren())
            if (child.Kind == XdmNodeKind.ProcessingInstruction &&
                "xml-stylesheet".Equals(child.Name! .LocalName))
            {
                var match = PseudoAttrHref.Match(child.Value ?? string.Empty);
                if (match.Success && match.Groups[1].Value.StartsWith('#'))
                {
                    idText = match.Groups[1].Value[1..];
                    break;
                }
            }
        if (idText != null)
        {
            // Iterative walk in document order
            var stack = new List<IXdmNode> { doc };
            while (stack.IsNotEmpty)
            {
                var node = stack[^1];
                stack.RemoveAt(stack.Count - 1);
                if (node.IsElement)
                {
                    IXdmNode? xmlID = node.GetAttribute(XdmConstants.NsXml, "id");
                    IXdmNode? id = node.GetAttribute("", "id");
                    if ((xmlID != null && idText.Equals(xmlID.Value)) || (id != null && idText.Equals(id.Value)))
                        return node;
                }
                for (int i = node.ChildCount - 1; i >= 0; --i)
                    stack.Add(node.GetChildAtIndex(i));
            }
        }
        throw XPathException.Of("XTSE0010", "No embedded stylesheet found via <?xml-stylesheet href=\"#id\"?>");
    }

    /// <summary>
    /// Evaluate a catalog expression (parameter value, context item, initial
    /// match selection) with the namespaces of its catalog element, the
    /// stylesheet URI as static base URI (as if the stylesheet evaluated it) and
    /// the source document as focus.
    /// </summary>
    private XdmSequence EvaluateImpl(string expr, IDictionary<string, string> namespaces, IXdmItem? focus, XSLT30ResourceResolver resolver, string baseUri)
    {
        var eval = new QT3EngineEvaluator(this.now);
        eval.SetBaseUri(baseUri);
        foreach (var entry in namespaces)
            if (!"xml".Equals(entry.Key))
                eval.DeclareNamespace(entry.Key, entry.Value);
        eval.SetContextItem(focus);
        eval.SetResourceResolver(resolver);
        return eval.Evaluate(expr, new());
    }

    /// <summary>Run the transformation again, writing to a writer, and compare.</summary>
    private static void CompareWriteTo(IXsltExecutable executable, XsltTransformRequest request, string? expected, string? expectedCode)
    {
        Interlocked.Increment(ref WriteToCompared);
        StringWriter sw = new StringWriter();
        string? code = null;
        try
        {
            executable.Transform(request, sw);
        }
        catch (XPathException ex)
        {
            code = ex.Code;
        }
        if (expectedCode != null || code != null)
        {
            if (expectedCode == null || !expectedCode.Equals(code))
                throw new HarnessException("writeTo: error " + code + " instead of " + expectedCode);
        }
        else
            if (!sw.ToString().Equals(expected))
                throw new HarnessException("writeTo: different output: " + Cut(sw.ToString()));
    }

    private static bool IsSerializationOnlyError(string code)
    {
        return code.StartsWith("SE", StringComparison.Ordinal) && !"SENR0001".Equals(code);
    }

    // (The SAX and JAXP comparisons of phoxtrot are not ported: .NET has no such APIs.)
    private XdmSequence EvaluateParam(XSLT30Param param, IXdmItem? focus, XSLT30ResourceResolver resolver, string baseUri)
    {
        string expr = param.Select;
        string @as = param.As;
        if (!@as.IsEmpty && @as.Matches("[\\p{L}_][\\p{L}\\p{N}._:-]*") && !@as.Contains("("))
            expr = @as + "((" + expr + "))";
        return EvaluateImpl(expr, param.Namespaces, focus, resolver, baseUri);
    }


    private static XdmQName RequireName(XSLT30Param param)
    {
        XdmQName? ret = param.Name;
        if (ret == null)
            throw new HarnessException("Unbound prefix in catalog parameter name '" + param.LexicalName + "'");
        return ret;
    }

    /// <summary>
    /// Check the case's assertion against the outcome, with a checker for the
    /// test-set directory and, in a schema-aware run, the stylesheet's schema
    /// set.
    /// </summary>
    private QT3Outcome CheckImpl(XSLT30TestSet set, XSLT30TestCase @case, XSLT30Actual actual, IXdmSchemaSet? schemaSet)
    {
        return new XSLT30AssertionChecker(set.Dir, this.now, this.strictErrorCodes, schemaSet).Check(@case.Result!, actual);
    }

    /// <summary>
    /// The part of the compile cache key for the static parameters: per
    /// parameter (sorted by expanded name) its expanded name, <code>as</code>,
    /// <code>select</code> and the namespaces in scope on the catalogue element
    /// (which resolve the prefixes in <code>select</code> and <code>as</code>);
    /// and, if there is any static parameter, the environment the values are
    /// evaluated in (its sources, collections and resources are what
    /// <code>doc()</code> and friends in a <code>select</code> see).
    /// </summary>
    internal static string GetStaticParamKey(IEnumerable<XSLT30Param> staticParams, XSLT30Environment? env)
    {
        var key = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var param in staticParams)
            key[param.Name?.ToString() ?? "null"] = param.As + "\u0001" + param.Select + "\u0001" + string.Join(",", param.Namespaces.Select(e => e.Key + "=" + e.Value));
        if (key.Count == 0)
            return "";
        return string.Join(",", key.Select(e => e.Key + "=" + e.Value)) + "\u0002" + env?.Key;
    }

    /// <summary>
    /// Register a library package file for <code>xsl:use-package</code>: under
    /// the name and version the catalog gives (if it gives a name; a blank
    /// version means none), and in any case without a name, so the compiler
    /// registers it under the identity its own <code>xsl:package</code>
    /// declares.
    /// </summary>
    private static void AddPackage(List<XsltCompileOptions.PackageSource> packages, string path, XSLT30Environment. Module module)
    {
        string uri = XSLT30ResourceResolver.GetFileUri(path);
        if (!module.Uri .IsEmpty)
            packages.Add(new XsltCompileOptions.PackageSource(null, null, uri, module.Uri .JavaTrim(), module.PackageVersion .IsBlank ? null : module.PackageVersion .JavaTrim()));
        packages.Add(new XsltCompileOptions.PackageSource(null, null, uri));
    }

    /// <summary>
    /// Compile (through the shared cache) and run one case:
    /// <ol>
    /// <li>Parameters: those of the environment, then those of the test, which
    /// override by name; static ones go to the compiler, the others to the
    /// request.</li>
    /// <li>Library packages: those of the environment and the secondary
    /// <code>&lt;package&gt;</code> elements of the test.</li>
    /// <li>Compilation, with external entities read, the stylesheet's file URI as
    /// base URI and the claimed options (schema-aware with the host schemas,
    /// streaming with binding streamability). The cache key is the file,
    /// embedded or not, the static parameters (see
    /// .getStaticParamKey), the packages and the host schemas.</li>
    /// <li>The principal source: the environment source with role
    /// <code>.</code>, or one with neither role nor URI if no role
    /// <code>.</code> exists (the last matching one wins). It is inline content
    /// (with the test-set file as base URI unless declared in the catalog), a
    /// file (from the document cache, or freshly parsed and validated in a
    /// schema-aware run), or built by its <code>select</code> alone (e.g.
    /// <code>parse-xml(...)</code>). A file that does not exist is a harness
    /// failure. Secondary
    /// sources with <code>validation</code> are validated and registered with
    /// the resolver in a schema-aware run.</li>
    /// <li>The global context item: the source, or the first item of the
    /// <code>&lt;context-item select&gt;</code> (or the source's
    /// <code>select</code>) evaluated with the source as focus.</li>
    /// <li>The invocation: an initial template (default
    /// <code>xsl:initial-template</code>), else an initial function with its
    /// arguments, else an initial mode with its initial match selection; the
    /// template or mode parameters, tunnel or not.</li>
    /// <li><code>&lt;output file&gt;</code> sets the base output URI (an empty
    /// file the test-set directory, <code>#absent</code> none);
    /// <code>result-var</code> names the result variable.</li>
    /// <li>In a streaming run, a source declared streamed that is nothing but
    /// the initial match selection of the (default) initial mode is passed by
    /// URI to be read as a stream.</li>
    /// </ol>
    /// With <c>XSLT30_WRITE_TO=true</c> the transformation is repeated
    /// into a writer and compared (._compareWriteTo).
    /// </summary>
    private XSLT30Actual TransformImpl(XSLT30TestSet set, XSLT30TestCase @case, XSLT30Environment? env, string stylesheet, bool embedded, XSLT30DocumentCache docs, Wrapper<IXdmSchemaSet> schemaSetOut)
    {
        string dir = set.Dir .FullPath();
        XSLT30Invocation test = @case.Test;
        XSLT30ResourceResolver resolver = new XSLT30ResourceResolver(env, dir, docs);
        string baseUri = XSLT30ResourceResolver.GetFileUri(stylesheet);

        // Parameters: the environment's first, the test's override them
        OrderedDictionary<XdmQName, XSLT30Param> staticParams = new();
        OrderedDictionary<XdmQName, XSLT30Param> @params = new();
        List<XSLT30Param> allParams = new();
        if (env != null)
            allParams.AddAll(env.Params);
        allParams.AddAll(test.Params);
        foreach (var param in allParams)
            (param.IsStatic ? staticParams : @params).Put(RequireName(param), param);

        // Library packages for xsl:use-package: those of the environment and the
        // secondary <package> elements of the test. The catalogue's uri and
        // package-version are only a hint, so each file is also registered with
        // the identity its own xsl:package declares.
        List<XsltCompileOptions.PackageSource> packages = new();
        if (env != null)
            foreach (var module in env.Packages)
                if (!module.File .IsEmpty)
                    AddPackage(packages, XSLT30ResourceResolver.GetAbsolutePath(env.BaseDir, module.File), module);
        foreach (var module in test.Packages)
            if (module.IsSecondary && !module.File .IsEmpty)
                AddPackage(packages, XSLT30ResourceResolver.GetAbsolutePath(dir, module.File), module);
        StringBuilder packageKey = new StringBuilder();
        foreach (var package in packages)
            packageKey.Append('\u0001').Append(package.Name).Append('@').Append(package.Version).Append('=').Append(package.BaseUri);

        // Compile
        string staticKey = GetStaticParamKey(staticParams.Values, env);
        // Schema-aware: the schemas of the environment are offered to
        // xsl:import-schema
        List<XsltCompileOptions.HostSchema> hostSchemas = this.schemaAware ? XSLT30SchemaSupport.GetHostSchemas(env, this.catalog.RootDir)
                                                                                                                                                                          : new();
        string key = stylesheet.ToString() +
            (embedded ? "\u0003embedded" : "") +
            "\u0000" +
            staticKey +
            packageKey +
            (this.schemaAware ? "\u0004" + hostSchemas : "");
        IXsltExecutable executable = this.cache.GetOrCompile(key, () => {
            XsltCompileOptions options = new XsltCompileOptions().SetLoadExternalEntities(true);
            options.Packages().AddAll(packages);
            if (this.schemaAware)
            {
                options.SetSchemaAware(true);
                options.HostSchemas().AddAll(hostSchemas);
            }
            if (this.streaming)
                options.SetStreamingClaim(true).SetEnforceStreamability(true);
            // Explicit in both directions: the engine claims it by default
            options.SetBackwardsCompatibleClaim(this.backwardsCompatible);
            foreach (var param in staticParams.Values)
                options.SetStaticParam(param.Name!, EvaluateParam(param, null, resolver, baseUri));
            if (embedded)
            {
                // The source carries the stylesheet (defines-stylesheet="true")
                options.SetBaseUri(baseUri);
                IXdmNode doc;
                try
                {
                    // A stylesheet: with node locations, as the compiler's own parse
                    doc = XmlParsing.ParseFile(stylesheet, XSLT30ResourceResolver.GetFileUri(stylesheet), true, true);
                }
                catch (XmlException ex)
                {
                    throw XPathException.Of("XTSE0010", "Cannot read the source with the embedded stylesheet: " + ex.Message);
                }
                return this.compiler.Compile(FindEmbeddedStylesheet(doc), options);
            }
            string text;
            try
            {
                text = ReadXmlText(stylesheet);
            }
            catch (IOException ex)
            {
                throw XPathException.Of("XTSE0165", "Cannot read stylesheet " + stylesheet + ": " + ex.Message);
            }
            options.SetBaseUri(baseUri);
            return this.compiler.Compile(text, options);
        });

        // The principal source: role ".", or a source with neither role nor uri
        // when there is no role "." source; the last one found wins, like Go
        IXdmNode? source = null;
        string sourceSelect = "";
        bool sourceStreamed = false;
        // The file of the principal source, if it can be read as a stream
        string? streamablePath = null;
        if (env != null)
        {
            bool hasExplicitPrimary = false;
            foreach (var src in env.Sources)
                if (".".Equals(src.Role))
                    hasExplicitPrimary = true;
            foreach (var src in env.Sources)
            {
                if (!".".Equals(src.Role) && !(src.Role .IsEmpty && src.Uri .IsEmpty && !hasExplicitPrimary))
                    continue;
                try
                {
                    string? validation = this.schemaAware ? XSLT30SchemaSupport.GetValidationMode(env, src) : null;
                    // <source streaming="true"/> declares the principal source streamed
                    string streaming = src.Streaming .JavaTrim();
                    sourceStreamed = "true".Equals(streaming) || "yes".Equals(streaming);
                    streamablePath = null;
                    if (src.Content != null && !src.Content .IsBlank)
                    {
                        // Inline content has the base URI of the file it is written in
                        var systemId = !env.CatalogLevel && set.File != null ? XSLT30ResourceResolver.GetFileUri(set.File) : null;
                        source = XmlParsing.Parse(src.Content, systemId, true);
                        sourceSelect = src.Select .JavaTrim();
                        if (validation != null)
                            XSLT30SchemaSupport.ValidateSource(source, validation, executable, env);
                    }
                    else
                        if (!src.File .IsEmpty)
                        {
                            string path = XSLT30ResourceResolver.GetAbsolutePath(env.BaseDir, src.File);
                            if (!File.Exists(path))
                                throw new HarnessException("Principal source file '" + path + "' does not exist");
                            if (validation != null)
                            {
                                // A fresh tree, as validation annotates it in place
                                source = XmlParsing.ParseFile(path, XSLT30ResourceResolver.GetFileUri(path), false, true);
                                XSLT30SchemaSupport.ValidateSource(source, validation, executable, env);
                            }
                            else
                            {
                                source = docs.GetDocumentOrThrow(path);
                                streamablePath = path;
                            }
                            sourceSelect = src.Select .JavaTrim();
                        }
                        else
                            if (!src.Select .IsBlank)
                            {
                                // Wholly specified by select="parse-xml('...')"
                                XdmSequence sel = EvaluateImpl(src.Select, new Dictionary<string, string>(), null, resolver, baseUri);
                                if (sel.IsSingleton && sel.First is IXdmNode node)
                                    source = node;
                                sourceSelect = "";
                            }
                }
                catch (XmlException ex)
                {
                    throw XPathException.Of("FODC0002", "Source document is not well-formed: " + ex.Message);
                }
            }
        }

        // Secondary sources the catalog wants validated (read by document()/doc())
        if (this.schemaAware && env != null)
            foreach (var src in env.Sources)
            {
                if (".".Equals(src.Role) || src.File .IsEmpty)
                    continue;
                string modeText = src.Validation .JavaTrim();
                if (!"strict".Equals(modeText) && !"lax".Equals(modeText))
                    continue;
                string path = XSLT30ResourceResolver.GetAbsolutePath(env.BaseDir, src.File);
                try
                {
                    IXdmNode doc = XmlParsing.ParseFile(path, XSLT30ResourceResolver.GetFileUri(path), false, true);
                    XSLT30SchemaSupport.ValidateSource(doc, modeText, executable, env);
                    resolver.PutDocument(path, doc);
                }
                catch (XmlException)
                {
                    // left to the engine
                }
            }

        // Assertions may name schema components of the stylesheet
        schemaSetOut.Set(executable.SchemaSet);

        XsltTransformRequest request = new XsltTransformRequest();
        request.SetResolver(resolver);
        request.SetCurrentDateTime(this.now);
        if (this.streaming && sourceStreamed)
            request.SetSourceStreamed(true);

        // Global context item
        IXdmItem? contextItem = source;
        string contextSelect = test.ContextItemSelect != null ? test.ContextItemSelect : sourceSelect;
        if (!contextSelect.IsBlank)
        {
            XdmSequence sel = EvaluateImpl(contextSelect, test.Namespaces, source, resolver, baseUri);
            contextItem = sel.IsEmpty ? null : sel.First!;
        }
        request.SetGlobalContextItem(contextItem);

        foreach (var param in @params.Values)
            request.Params()[RequireName(param)] = EvaluateParam(param, source, resolver, baseUri);

        XSLT30Invocation.Entry? template = test.InitialTemplate;
        XSLT30Invocation.Entry? function = test.InitialFunction;
        XSLT30Invocation.Entry? mode = test.InitialMode;
        XSLT30Invocation.Entry? entryWithParams = null;
        if (template != null)
        {
            if (template.IsNameUnresolved)
                throw new HarnessException("Unbound prefix in initial template name '" + template.LexicalName + "'");
            request.SetInitialTemplate(template.Name != null ? template.Name : InitialTemplate);
            entryWithParams = template;
        }
        else
            if (function != null)
            {
                if (function.Name == null)
                    throw new HarnessException("Unbound or missing initial function name '" +
                        function.LexicalName +
                        "'");
                request.SetInitialFunction(function.Name);
                foreach (var param in function.Params)
                    request.FunctionArgs().Add(EvaluateParam(param, source, resolver, baseUri));
            }
            else
                if (mode != null)
                {
                    if (mode.IsNameUnresolved)
                        throw new HarnessException("Unbound prefix in initial mode name '" + mode.LexicalName + "'");
                    request.SetInitialMode(mode.Name);
                    if (!mode.Select .IsBlank)
                        request.SetInitialMatchSelection(EvaluateImpl(mode.Select, mode.Namespaces, source, resolver, baseUri));
                    entryWithParams = mode;
                }
        if (entryWithParams != null)
            foreach (var param in entryWithParams.Params)
                request.TemplateParams()
                                .Add(new XsltTransformRequest.TemplateParam(RequireName(param), EvaluateParam(param, source, resolver, baseUri), param.Tunnel));

        // <output file> establishes the base output URI; "#absent" means none
        string resultVar = XSLT30Actual.DefaultResultVar;
        XSLT30Invocation.OutputSpec? output = test.Output;
        if (output != null)
        {
            if (!"#absent".Equals(output.File))
            {
                string uri = XSLT30ResourceResolver.GetFileUri(XSLT30ResourceResolver.GetAbsolutePath(dir, output.File));
                if (output.File .IsEmpty && !uri.EndsWith("/", StringComparison.Ordinal))
                    uri += "/";
                request.SetBaseOutputUri(uri);
            }
            if (!output.ResultVar .IsEmpty)
                resultVar = output.ResultVar;
        }

        // A streamed principal source that is only the initial match selection of
        // the initial mode is read as a stream (the engine falls back to the
        // parsed document when it does not stream it)
        if (this.streaming &&
            sourceStreamed &&
            streamablePath != null &&
            contextSelect.IsBlank &&
            @params.Count == 0 &&
            template == null &&
            function == null &&
            (mode == null || (mode.Select.IsBlank && mode.Params.Count == 0)))
        {
            request.SetGlobalContextItem(null);
            request.SetStreamedSourceUri(XSLT30ResourceResolver.GetFileUri(streamablePath));
        }

        XsltTransformResult result;
        try
        {
            result = executable.Transform(request);
        }
        catch (XPathException ex)
        {
            if (WriteTo)
            {
                CompareWriteTo(executable, request, null, ex.Code);
            }
            throw;
        }
        if (WriteTo && !request.IsRawDelivery)
        {
            CompareWriteTo(executable, request, result.PrincipalSerialized, null);
        }
        return XSLT30Actual.OfResult(result, function != null || (output != null && "no".Equals(output.Tree)), resultVar, output != null && "yes".Equals(output.Serialize), request.BaseOutputUri);
    }

    /// <summary>
    /// Run one test case.
    /// <p>
    /// The order: the dependency filter (XSLT30Dependencies), the
    /// Unicode exclusions (unless switched off) and a missing assertion each
    /// give a skip. The principal module is the last non-secondary
    /// <code>&lt;stylesheet&gt;</code> of the test, overridden by the last
    /// non-secondary <code>&lt;package&gt;</code>; else the last non-secondary
    /// stylesheet of the environment; else the last source with
    /// <code>defines-stylesheet="true"</code> (embedded). It is resolved against
    /// the test-set directory; no module at all is a skip
    /// (<code>no-stylesheet</code>). An XPathException from the
    /// transformation becomes the error the assertion sees; a harness problem
    /// fails the case with <code>harness</code>, any other throwable (also from
    /// the check) with <code>crash:&lt;class&gt;</code>. The detail of a fail
    /// is the error code and message, or the start of the output.
    /// </summary>
    public CaseResult Run(XSLT30TestSet set, XSLT30TestCase @case, XSLT30DocumentCache docs)
    {
        string? skip = XSLT30Dependencies.GetSkipReason(set.Dependencies, @case.Dependencies, this.schemaAware, this.streaming, this.backwardsCompatible);
        if (skip != null)
            return CaseResult.Skip(skip);
        if (!this.runUnicodeExcluded)
        {
            string? exclusion = XSLT30UnicodeExclusions.GetExclusionReason(set.Name, @case);
            if (exclusion != null)
                return CaseResult.Skip(exclusion);
        }
        if (@case.Result == null)
            return CaseResult.Skip("no-assertion");

        // The principal module: a <stylesheet> or <package> of the test that is
        // not secondary, else one of the environment, else a stylesheet embedded
        // in a source. All resolve against the test-set directory, like Go.
        XSLT30Environment? env = ResolveEnvironment(set, @case);
        string file = "";
        foreach (var module in @case.Test.Stylesheets)
            if (!module.IsSecondary)
                file = module.File;
        foreach (var module in @case.Test.Packages)
            if (!module.IsSecondary)
                file = module.File;
        if (file.IsEmpty && env != null)
            foreach (var module in env.Stylesheets)
                if (!module.IsSecondary)
                    file = module.File;
        bool embedded = false;
        if (file.IsEmpty && env != null)
            foreach (var src in env.Sources)
                if (src.DefinesStylesheet && !src.File .IsEmpty)
                {
                    file = src.File;
                    embedded = true;
                }
        if (file.IsEmpty)
            return CaseResult.Skip("no-stylesheet");
        string stylesheet = XSLT30ResourceResolver.GetAbsolutePath(set.Dir, file);

        XSLT30Actual actual;
        string detail = "";
        Wrapper<IXdmSchemaSet> schemaSet = new();
        try
        {
            actual = TransformImpl(set, @case, env, stylesheet, embedded, docs, schemaSet);
        }
        catch (XPathException ex)
        {
            actual = XSLT30Actual.OfError(ex);
            detail = ex.Code + " " + Cut(ex.Message);
        }
        catch (HarnessException ex)
        {
            return new CaseResult(QT3Outcome.Fail("harness"), Cut(ex.Message));
        }
        catch (Exception t)
        {
            return new CaseResult(QT3Outcome.Fail("crash:" + t.GetType().Name), Cut(t.Message + " " + CrashSite(t)));
        }

        try
        {
            QT3Outcome outcome = CheckImpl(set, @case, actual, schemaSet.Get());
            if (outcome.IsFail && detail.IsEmpty && actual.Error == null)
                detail = "got: " + Cut(actual.Output);
            return new CaseResult(outcome, outcome.IsFail ? detail : "");
        }
        catch (Exception t)
        {
            return new CaseResult(QT3Outcome.Fail("crash:" + t.GetType().Name), Cut(t.Message + " " + CrashSite(t)));
        }
    }
}
