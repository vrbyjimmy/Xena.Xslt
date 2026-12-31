// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using Xena.XPath;
using Xena.XPath.Context;
using Xena.XPath.Fn;
using Xena.XPath.Value;
using Xena.XPath.Xdm;

namespace Xena.Xslt;

/// <summary>
/// Options for compiling a stylesheet. Mutable and not copied by the
/// compiler: the compiled stylesheet keeps a reference to them (for the
/// stylesheets compiled by fn:transform), so changes made after compiling
/// reach those nested compilations.
/// </summary>
public sealed class XsltCompileOptions
{
    /// <summary>
    /// A library package made available to xsl:use-package (XSLT 3.0 section
    /// 3.5): its text, its parsed root or only the URI it is read from. The name
    /// and version are taken from the xsl:package element unless given here.
    /// </summary>
    public sealed record PackageSource(string? Text, IXdmNode? Node, string? BaseUri, string? Name, string? Version)
    {
        /// <summary>A package whose name and version are those its xsl:package declares.</summary>
        public PackageSource(string? text, IXdmNode? node, string? baseUri)
            : this(text, node, baseUri, null, null)
        {
        }
    }

    /// <summary>
    /// A schema document the host offers to xsl:import-schema: used for a
    /// declaration that names its namespace but gives no schema location, or
    /// whose schema location cannot be read or has another target namespace
    /// (XSLT 3.0 section 3.15 makes the location a hint). Strict and lax validation also take
    /// from it the declarations of its namespace that the imported schemas lack (section 25.4.1.1).
    /// </summary>
    public sealed record HostSchema(string? Namespace, string SystemId)
    {}

    /// <summary>Schema-awareness is off by default: the processor is a basic processor.</summary>
    public const bool DefaultSchemaAware = false;

    /// <summary>
    /// A <code>streamable="yes"</code> declaration is not binding by default: a
    /// construct that is not guaranteed streamable runs with the whole document in
    /// memory.
    /// </summary>
    public const bool DefaultEnforceStreamability = false;

    /// <summary>
    /// The streaming feature is not claimed by default: the default run neither
    /// analyses streamability for execution nor executes streamed.
    /// </summary>
    public const bool DefaultStreamingClaim = false;

    /// <summary>
    /// The XSLT 1.0 compatibility feature (XSLT 3.0 section 27.4) is claimed by
    /// default: an element with an effective version below 2.0 is processed with
    /// XSLT 1.0 behaviour (section 3.9). Without the claim such an instruction
    /// raises XTDE0160 when it is evaluated.
    /// </summary>
    public const bool DefaultBackwardsCompatibleClaim = true;

    /// <summary>
    /// <code>xsl:result-document</code> with an <code>href</code> attribute is
    /// allowed by default.
    /// </summary>
    public const bool DefaultSecondaryResultsAllowed = true;

    /// <summary>
    /// The expressions of template bodies and of stylesheet functions that are not pure are not kept
    /// for <c>IXsltExecutable.Explain</c> by default: a compiled stylesheet keeps nothing for an
    /// explanation.
    /// </summary>
    public const bool DefaultExplainBodies = false;

    /// <summary>XPath 3.0/3.1 constructs in elements of version 2.0 are not reported by default.</summary>
    public const bool DefaultWarnOnNewerLanguage = false;

    private string? baseUri;
    private IResourceResolver? resolver;
    private OrderedDictionary<XdmQName, XdmSequence> staticParams = new();
    private readonly List<PackageSource> packages = new();
    private bool loadExternalEntities = false;
    private bool readLocalSchemaFiles = true;
    private bool schemaAware = DefaultSchemaAware;
    private bool enforceStreamability = DefaultEnforceStreamability;
    private bool streamingClaim = DefaultStreamingClaim;
    private bool backwardsCompatibleClaim = DefaultBackwardsCompatibleClaim;
    private bool secondaryResultsAllowed = DefaultSecondaryResultsAllowed;
    private bool explainBodies = DefaultExplainBodies;
    private IXsltCompileWarningListener? compileWarningListener;
    private bool warnOnNewerLanguage = DefaultWarnOnNewerLanguage;
    private readonly List<HostSchema> hostSchemas = new();
    private readonly List<Action<FunctionLibrary>> functionContributors = new();
    private XsltThreading threading = XsltThreading.NewThread;

    /// <summary>Create a new instance with the default settings.</summary>
    public XsltCompileOptions()
    {}

    /// <summary>Get the base URI of the stylesheet.</summary>
    public string? BaseUri => this.baseUri;

    /// <summary>Set the base URI of the stylesheet, against which import and include hrefs resolve.</summary>
    public XsltCompileOptions SetBaseUri(string? baseUri)
    {
        this.baseUri = baseUri!;
        return this;
    }

    /// <summary>Get the resolver used at compile time.</summary>
    public IResourceResolver? Resolver => this.resolver;

    /// <summary>
    /// Set the resolver for stylesheet modules (xsl:import, xsl:include) and documents read at compile
    /// time.
    /// </summary>
    public XsltCompileOptions SetResolver(IResourceResolver? resolver)
    {
        this.resolver = resolver;
        return this;
    }

    /// <summary>Get the values of the static stylesheet parameters.</summary>
    public OrderedDictionary<XdmQName, XdmSequence> StaticParams()
    {
        return this.staticParams;
    }

    /// <summary>Set the value of a static stylesheet parameter. A previous value of the same name is replaced.</summary>
    public XsltCompileOptions SetStaticParam(XdmQName name, XdmSequence value)
    {
        ValueEnforcer.NotNull(name, "Name");
        ValueEnforcer.NotNull(value, "Value");
        this.staticParams.Put(name, value);
        return this;
    }

    /// <summary>Get the library packages available to xsl:use-package.</summary>
    public List<PackageSource> Packages()
    {
        return this.packages;
    }

    /// <summary>Add a library package.</summary>
    public XsltCompileOptions AddPackage(PackageSource package)
    {
        ValueEnforcer.NotNull(package, "Package");
        this.packages.Add(package);
        return this;
    }

    /// <summary>Get the function contributors of this compilation.</summary>
    public List<Action<FunctionLibrary>> FunctionContributors()
    {
        return this.functionContributors;
    }

    /// <summary>
    /// Add extension functions for the stylesheets compiled with these options
    /// only, unlike
    /// <c>XsltExtensionRegistry.RegisterFunctions</c>,
    /// which adds them for every stylesheet of the JVM. The contributor is called,
    /// in the order of addition and after the globally registered contributors,
    /// for the function library of the stylesheet (so the functions are visible
    /// to <code>xsl:evaluate</code> too) and for the library of its static
    /// expressions (<code>use-when</code>, static variables and parameters,
    /// shadow attributes), so <code>function-available</code> gives the same
    /// answer there as at run time. A stylesheet compiled by
    /// <code>fn:transform</code> from it gets the same contributors. A
    /// contributor is therefore called at least twice per compilation and must
    /// register the same functions each time.
    /// </summary>
    public XsltCompileOptions AddFunctionContributor(Action<FunctionLibrary> contributor)
    {
        ValueEnforcer.NotNull(contributor, "Contributor");
        this.functionContributors.Add(contributor);
        return this;
    }

    /// <summary>Check whether external DTDs and entities of stylesheet modules are loaded.</summary>
    public bool IsLoadExternalEntities => this.loadExternalEntities;

    /// <summary>Set whether external DTDs and entities of stylesheet modules are loaded.</summary>
    public XsltCompileOptions SetLoadExternalEntities(bool loadExternalEntities)
    {
        this.loadExternalEntities = loadExternalEntities;
        return this;
    }

    /// <summary>Check whether schema documents may be read from local files.</summary>
    public bool IsReadLocalSchemaFiles => this.readLocalSchemaFiles;

    /// <summary>
    /// Control the local file reads of <code>xsl:import-schema</code>. A
    /// <code>schema-location</code> is read through the
    /// resolver if one is set; without
    /// one it is read as a local file only if this is <code>true</code>. The
    /// documents a schema document references (<code>xs:include</code>,
    /// <code>xs:import</code>, <code>xs:redefine</code>,
    /// <code>xs:override</code>) are read by the schema processor itself, from
    /// local files only if this is <code>true</code> and never from the network.
    /// Host schemas (<c>HostSchemas</c>) are read regardless.
    /// </summary>
    public XsltCompileOptions SetReadLocalSchemaFiles(bool readLocalSchemaFiles)
    {
        this.readLocalSchemaFiles = readLocalSchemaFiles;
        return this;
    }

    /// <summary>Check whether the stylesheet is compiled schema-aware.</summary>
    public bool IsSchemaAware => this.schemaAware;

    /// <summary>
    /// Claim schema-awareness (XSLT 3.0 section 27.2) for the stylesheet:
    /// xsl:import-schema, the validation and type attributes, typed input and the
    /// schema type tests of a schema-aware processor. It needs a
    /// schema processor, the NuGet package Xena.Xsd (see
    /// <c>XdmSchemaSupport.IsAvailable</c>);
    /// compiling with the claim fails otherwise. Without it, the processor is a
    /// basic processor.
    /// </summary>
    public XsltCompileOptions SetSchemaAware(bool schemaAware)
    {
        this.schemaAware = schemaAware;
        return this;
    }

    /// <summary>Get the schema documents the host offers to xsl:import-schema.</summary>
    public List<HostSchema> HostSchemas()
    {
        return this.hostSchemas;
    }

    /// <summary>
    /// Check whether streamability declarations are binding. Default
    /// <see cref="DefaultEnforceStreamability"/>.
    /// </summary>
    public bool IsEnforceStreamability => this.enforceStreamability;

    /// <summary>
    /// Make a <code>streamable="yes"</code> declaration binding: a construct
    /// declared streamable that is not guaranteed streamable (XSLT 3.0 section 19)
    /// is then a static error (XTSE3430) instead of running with the whole
    /// document in memory, which XTSE3430 permits when "the user has indicated
    /// that the processor is to handle this situation by processing the
    /// stylesheet without streaming". The streamability analysis runs at the end
    /// of compilation and raises XTSE3430 (or XTSE3155 for a declared-streamable
    /// function without parameters); without this option or the streaming claim
    /// it does not run at all.
    /// </summary>
    /// <param name="enforceStreamability"><c>true</c> to make streamability declarations binding.</param>
    /// <returns>this for chaining</returns>
    public XsltCompileOptions SetEnforceStreamability(bool enforceStreamability)
    {
        this.enforceStreamability = enforceStreamability;
        return this;
    }

    /// <summary>
    /// Check whether the streaming feature is claimed. Default
    /// <see cref="DefaultStreamingClaim"/>.
    /// </summary>
    public bool IsStreamingClaim => this.streamingClaim;

    /// <summary>
    /// Claim the optional streaming conformance feature of XSLT 3.0 for the
    /// stylesheet: <code>system-property('xsl:supports-streaming')</code> then
    /// reports "yes", the streamability analysis runs at the end of compilation
    /// and its verdicts are kept with the stylesheet, so that streamable
    /// constructs execute streamed and the run-time streaming rules apply.
    /// </summary>
    /// <param name="streamingClaim"><c>true</c> to claim streaming.</param>
    /// <returns>this for chaining</returns>
    public XsltCompileOptions SetStreamingClaim(bool streamingClaim)
    {
        this.streamingClaim = streamingClaim;
        return this;
    }

    /// <summary>Get the threading mode of the compilation.</summary>
    public XsltThreading Threading => this.threading;

    /// <summary>
    /// Choose the thread the compilation runs on (see XsltThreading):
    /// a new thread with a large stack per call (the default), a thread of a
    /// shared pool, or the calling thread, which then needs a stack deep enough
    /// for the nesting of the stylesheet.
    /// </summary>
    public XsltCompileOptions SetThreading(XsltThreading threading)
    {
        ValueEnforcer.NotNull(threading, "Threading");
        this.threading = threading;
        return this;
    }

    /// <summary>Check whether the XSLT 1.0 compatibility feature is claimed.</summary>
    public bool IsBackwardsCompatibleClaim => this.backwardsCompatibleClaim;

    /// <summary>
    /// Claim the optional XSLT 1.0 compatibility feature (XSLT 3.0 sections 3.9
    /// and 27.4) for the stylesheet. With the claim, every element whose
    /// effective version is below 2.0 is processed with XSLT 1.0 behaviour: the
    /// XPath expressions and patterns in its attributes are compiled in XPath
    /// 1.0 compatibility mode (text value templates excepted), a call of an
    /// unknown function outside the standard function namespace raises XTDE1425
    /// only when it is evaluated, and the XSLT constructs of section 3.9.1 take
    /// their XSLT 1.0 behaviour (first item of an attribute value template, of
    /// xsl:value-of without separator, of xsl:number value and of an xsl:sort
    /// key; xsl:call-template may pass undeclared parameters; keys compare as
    /// strings). <code>system-property('xsl:supports-backwards-compatibility')</code>
    /// then reports "yes". Without the claim such an instruction raises the
    /// dynamic error XTDE0160 when it is evaluated.
    /// </summary>
    public XsltCompileOptions SetBackwardsCompatibleClaim(bool backwardsCompatibleClaim)
    {
        this.backwardsCompatibleClaim = backwardsCompatibleClaim;
        return this;
    }

    /// <summary>Check whether secondary results with <code>href</code> are allowed.</summary>
    public bool IsSecondaryResultsAllowed => this.secondaryResultsAllowed;

    /// <summary>
    /// Allow or forbid secondary results. With <code>false</code>, an
    /// <code>xsl:result-document</code> that has an <code>href</code> attribute
    /// (any value, an attribute value template included) is the static error
    /// XTSE0010 when it is compiled, whether or not it is ever evaluated; one
    /// without <code>href</code>, which writes to the principal result, and one
    /// excluded by <code>use-when</code> stay allowed. This applies to every
    /// module and package of the stylesheet, and a stylesheet compiled by
    /// <code>fn:transform</code> from it inherits the setting. Set it to
    /// <code>false</code> for stylesheets that may not write files.
    /// </summary>
    public XsltCompileOptions SetSecondaryResultsAllowed(bool secondaryResultsAllowed)
    {
        this.secondaryResultsAllowed = secondaryResultsAllowed;
        return this;
    }

    /// <summary>
    /// Check whether the compiled stylesheet keeps the expressions of its bodies for
    /// <c>IXsltExecutable.Explain</c>.
    /// </summary>
    public bool IsExplainBodies => this.explainBodies;

    /// <summary>
    /// Keep the expressions of template bodies and of stylesheet functions that are not pure for
    /// <c>IXsltExecutable.Explain</c>, which then lists them per template and function. They are
    /// collected while the bodies are compiled and kept by the compiled stylesheet (one list per
    /// template and function); a run never reads them. Without this setting the explanation names the
    /// templates and functions only. The expressions of a pure function are explained either way.
    /// </summary>
    public XsltCompileOptions SetExplainBodies(bool explainBodies)
    {
        this.explainBodies = explainBodies;
        return this;
    }

    /// <summary>Get the compile warning listener.</summary>
    public IXsltCompileWarningListener? CompileWarningListener => this.compileWarningListener;

    /// <summary>
    /// Set the listener that receives the warnings of the compiler. The compiler reports warnings
    /// only for checks that are switched on (see <c>SetWarnOnNewerLanguage</c>). A nested
    /// <code>fn:transform</code> does not inherit it.
    /// </summary>
    public XsltCompileOptions SetCompileWarningListener(IXsltCompileWarningListener? listener)
    {
        this.compileWarningListener = listener;
        return this;
    }

    /// <summary>Check whether XPath 3.0/3.1 constructs in elements of version 2.0 are reported.</summary>
    public bool IsWarnOnNewerLanguage => this.warnOnNewerLanguage;

    /// <summary>
    /// Report every XPath 3.0/3.1 construct and every function outside the XPath 2.0 function library
    /// (F&amp;O 1.0 and the XSLT 2.0 functions) in an expression, pattern or sequence type of an
    /// element whose effective version is at least 2.0 and below 3.0 to the
    /// listener, with
    /// the location of the element (see
    /// <c>StaticContext.SetXPath20WarningListener</c>
    /// for the constructs). Such a stylesheet is still processed as XSLT 3.0 (XSLT 3.0 section 3.9),
    /// but would fail on an XSLT 2.0 processor. The static expressions (<code>use-when</code>, static
    /// variables and parameters, shadow attributes) and XSLT 3.0 instructions are not checked. Nothing
    /// is reported without a listener.
    /// </summary>
    public XsltCompileOptions SetWarnOnNewerLanguage(bool warnOnNewerLanguage)
    {
        this.warnOnNewerLanguage = warnOnNewerLanguage;
        return this;
    }
}
