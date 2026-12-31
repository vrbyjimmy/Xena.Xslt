// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using System.Xml;
using System.Globalization;
using Xena.XPath;
using Xena.XPath.Ast;
using Xena.XPath.Context;
using Xena.XPath.Fn;
using Xena.XPath.Pattern;
using Xena.XPath.Value;
using Xena.XPath.Xdm;
using Xena.XPath.Xdm.Schema;
using Xena.Xslt;
using Xena.Xslt.Schema;
using Xena.Xslt.Compile;
using Xena.Xslt.Pkg;
using Xena.Xslt.Runtime;
using Xena.Xslt.Streaming;
using Xena.Xslt.Tree;

namespace Xena.Xslt.Model;

/// <summary>
/// A compiled stylesheet. Built by the compiler; after compilation it is not
/// modified any more and can be used by several transformations at once, if it
/// is handed to their threads safely (see IXsltExecutable).
/// </summary>
internal sealed class CompiledStylesheet : IXsltExecutable
{
    /// <summary>The global context item declaration (xsl:global-context-item).</summary>
    public sealed record GlobalContextItemDecl(SeqType? As, string Use)
    {}

    /// <summary>
    /// What an expression written on the principal stylesheet element sees:
    /// the element (namespaces, base URI, xpath-default-namespace, default
    /// collation), the function library, the visible global variables and the
    /// decimal formats.
    /// </summary>
    public sealed record HostScope(XslElement Element, FunctionLibrary Functions, List<XdmQName> Variables, FormatDecimalFormat? DefaultDecimalFormat, Dictionary<XdmQName, FormatDecimalFormat> DecimalFormats)
    {}

    private readonly FunctionLibrary functions;
    private readonly XslModule principalModule;
    private readonly List<Template> templates = new();
    private Dictionary<XdmQName, Template> namedTemplates = new();
    private OrderedDictionary<XdmQName, Mode> modes = new();
    private XdmQName defaultMode = Mode.Unnamed;
    private OrderedDictionary<XdmQName, VariableDef> globals = new();
    private Dictionary<XdmQName, XdmSequence> staticValues = new();
    private readonly List<UserFunction> functionsList = new();
    private Dictionary<XdmQName, List<KeyDefinition>> keys = new();
    private readonly OutputDefinition output = new OutputDefinition(null);
    private Dictionary<XdmQName, OutputDefinition> namedOutputs = new();
    private Dictionary<XdmQName, AttributeSet> attributeSets = new();
    private readonly SpaceRules spaceRules = new SpaceRules();
    private GlobalContextItemDecl? globalContextItem;
    private Dictionary<object, object> extensionData = new();
    private readonly List<XslModule> modules = new();
    private bool package;
    private IXdmSchemaSet? schemaSet;
    private bool stripInputTypeAnnotations;
    private readonly HashSet<XdmQName> exposedTemplates = new();
    private readonly HashSet<XdmQName> privateModes = new();
    private readonly HashSet<XdmQName> privateTemplates = new();
    private readonly HashSet<XdmQName> exposedModes = new();
    private PackageModel? packages;
    private Dictionary<VariableDef, VariableDef> originalVariables = new();
    private Dictionary<VariableDef, VariableSlot> originalVariableSlots = new();
    private Dictionary<PackageUnit, Dictionary<XdmQName, VariableDef>> packageGlobals = new();
    private HostScope? hostScope;
    private StreamVerdicts? streamVerdicts;
    private bool hasResultDocument;
    private Dictionary<XslElement, List<XPathExpr>>? explainBodies;

    /// <summary>Create a new, empty compiled stylesheet. The compiler fills it.</summary>
    public CompiledStylesheet(FunctionLibrary functions, XslModule principalModule)
    {
        this.functions = functions;
        this.principalModule = principalModule;
    }

    /// <summary>Get the function library of the stylesheet.</summary>
    public FunctionLibrary FunctionLibrary => this.functions;

    /// <summary>Get the principal stylesheet module.</summary>
    public XslModule PrincipalModule => this.principalModule;

    /// <summary>
    /// Check whether the stylesheet is schema-aware, i.e. whether a schema set
    /// is present.
    /// </summary>
    public bool IsSchemaAware => this.schemaSet != null;



    public IXdmSchemaSet? SchemaSet => this.schemaSet;

    /// <summary>Set the in-scope schema definitions.</summary>
    public void SetSchemaSet(IXdmSchemaSet? schemaSet)
    {
        this.schemaSet = schemaSet;
    }

    /// <summary>
    /// Get what the streamability analysis proved guaranteed streamable, or
    /// <c>null</c> if nothing is executed streamed (streaming is not claimed,
    /// <c>XsltCompileOptions.IsStreamingClaim</c>).
    /// </summary>
    public StreamVerdicts? StreamVerdicts => this.streamVerdicts;

    /// <summary>Set the results of the streamability analysis; <c>null</c> if nothing is executed streamed.</summary>
    public void SetStreamVerdicts(StreamVerdicts? streamVerdicts)
    {
        this.streamVerdicts = streamVerdicts;
    }

    /// <summary>
    /// Gets or sets the schemas the host offers for validation beyond the imported ones; <c>null</c> if the stylesheet is not
    /// schema-aware or the host offers none.
    /// </summary>
    public HostSchemaSets? HostSchemaSets { get; set; }

    /// <summary>
    /// Keep the expressions of a template or function body for <c>Explain</c>. Only while
    /// compiling, and only with <c>XsltCompileOptions.IsExplainBodies</c>.
    /// </summary>
    public void AddExplainBody(XslElement element, List<XPathExpr> exprs)
    {
        if (this.explainBodies == null)
            this.explainBodies = new();
        this.explainBodies.Put(element, exprs);
    }

    /// <summary>Check whether any module contains an xsl:result-document.</summary>
    public bool HasResultDocument => this.hasResultDocument;

    /// <summary>Set whether any module contains an xsl:result-document.</summary>
    public void SetHasResultDocument(bool hasResultDocument)
    {
        this.hasResultDocument = hasResultDocument;
    }


    public bool IsStripInputTypeAnnotations => this.stripInputTypeAnnotations;

    /// <summary>Set whether input type annotations are stripped.</summary>
    public void SetStripInputTypeAnnotations(bool strip)
    {
        this.stripInputTypeAnnotations = strip;
    }

    /// <summary>Check whether the principal module is an xsl:package.</summary>
    public bool IsPackage => this.package;

    /// <summary>Set whether the principal module is an xsl:package.</summary>
    public void SetPackage(bool package)
    {
        this.package = package;
    }

    /// <summary>Get the packages of the stylesheet.</summary>
    public PackageModel? Packages => this.packages;

    /// <summary>Set the packages of the stylesheet.</summary>
    public void SetPackages(PackageModel? packages)
    {
        this.packages = packages;
    }

    /// <summary>
    /// Get the overriding global variables and parameters (mutable, filled
    /// during compilation).
    /// </summary>
    public Dictionary<VariableDef, VariableDef> OriginalVariables()
    {
        return this.originalVariables;
    }

    /// <summary>Get the slots of $xsl:original (mutable, filled during compilation).</summary>
    public Dictionary<VariableDef, VariableSlot> OriginalVariableSlots()
    {
        return this.originalVariableSlots;
    }

    /// <summary>
    /// Get the package specific global variables (mutable, filled during
    /// compilation).
    /// </summary>
    public Dictionary<PackageUnit, Dictionary<XdmQName, VariableDef>> PackageGlobals()
    {
        return this.packageGlobals;
    }

    /// <summary>Check whether more than one package takes part in the stylesheet.</summary>
    public bool IsMultiPackage => this.packages != null && this.packages.IsMultiPackage;

    /// <summary>
    /// Get the named templates made public by xsl:expose (mutable, filled during
    /// compilation).
    /// </summary>
    public HashSet<XdmQName> ExposedTemplates()
    {
        return this.exposedTemplates;
    }

    /// <summary>
    /// Get the named templates made private by xsl:expose (mutable, filled
    /// during compilation).
    /// </summary>
    public HashSet<XdmQName> PrivateTemplates()
    {
        return this.privateTemplates;
    }

    /// <summary>
    /// Get the modes made public or final by xsl:expose (mutable, filled during
    /// compilation).
    /// </summary>
    public HashSet<XdmQName> ExposedModes()
    {
        return this.exposedModes;
    }

    /// <summary>
    /// Get the modes made private by xsl:expose (mutable, filled during
    /// compilation).
    /// </summary>
    public HashSet<XdmQName> PrivateModes()
    {
        return this.privateModes;
    }

    /// <summary>Get all stylesheet modules (mutable, filled during compilation).</summary>
    public List<XslModule> Modules()
    {
        return this.modules;
    }

    /// <summary>Add a template to the list of all templates.</summary>
    public void AddTemplate(Template template)
    {
        this.templates.Add(template);
    }

    /// <summary>Get all templates of the stylesheet.</summary>
    public List<Template> Templates()
    {
        return this.templates;
    }

    /// <summary>Get the named templates by name (mutable, filled during compilation).</summary>
    public Dictionary<XdmQName, Template> NamedTemplates()
    {
        return this.namedTemplates;
    }

    /// <summary>Look up a named template.</summary>
    public Template? GetNamedTemplate(XdmQName name)
    {
        return this.namedTemplates.Get(name);
    }

    /// <summary>Get a mode, creating it if it does not exist yet.</summary>
    public Mode GetOrCreateMode(XdmQName name)
    {
        return this.modes.ComputeIfAbsent(name, n => new Mode(n));
    }

    /// <summary>Look up an existing mode.</summary>
    public Mode? GetMode(XdmQName name)
    {
        return this.modes.Get(name);
    }

    /// <summary>
    /// Get all modes by name, in the order they were created (mutable, filled
    /// during compilation).
    /// </summary>
    public OrderedDictionary<XdmQName, Mode> Modes()
    {
        return this.modes;
    }

    /// <summary>Get the name of the default mode.</summary>
    public XdmQName DefaultModeName => this.defaultMode;

    /// <summary>Set the name of the default mode.</summary>
    public void SetDefaultModeName(XdmQName name)
    {
        this.defaultMode = name;
    }

    /// <summary>
    /// Get the global variables and parameters (mutable, filled during
    /// compilation).
    /// </summary>
    public OrderedDictionary<XdmQName, VariableDef> Globals()
    {
        return this.globals;
    }

    /// <summary>
    /// Get the values of the static variables and parameters (mutable, filled
    /// during compilation).
    /// </summary>
    public Dictionary<XdmQName, XdmSequence> StaticValues()
    {
        return this.staticValues;
    }

    /// <summary>
    /// Get all user functions of the stylesheet (mutable, filled during
    /// compilation).
    /// </summary>
    public List<UserFunction> Functions()
    {
        return this.functionsList;
    }

    /// <summary>Look up the declarations of a key.</summary>
    public List<KeyDefinition>? GetKey(XdmQName name)
    {
        return this.keys.Get(name);
    }

    /// <summary>Append a key declaration to the list of its name.</summary>
    public void AddKey(KeyDefinition key)
    {
        this.keys.ComputeIfAbsent(key.Name, k => new()).Add(key);
    }

    /// <summary>Get all key declarations by key name.</summary>
    public Dictionary<XdmQName, List<KeyDefinition>> Keys()
    {
        return this.keys;
    }

    /// <summary>Get the unnamed output definition.</summary>
    public OutputDefinition Output => this.output;

    /// <summary>Get a named output definition, creating it if it does not exist yet.</summary>
    public OutputDefinition GetOrCreateNamedOutput(XdmQName name)
    {
        return this.namedOutputs.ComputeIfAbsent(name, n => new OutputDefinition(n));
    }

    /// <summary>Look up a named output definition.</summary>
    public OutputDefinition? GetNamedOutput(XdmQName name)
    {
        return this.namedOutputs.Get(name);
    }

    /// <summary>Get all attribute sets by name (mutable, filled during compilation).</summary>
    public Dictionary<XdmQName, AttributeSet> AttributeSets()
    {
        return this.attributeSets;
    }

    /// <summary>Look up an attribute set.</summary>
    public AttributeSet? GetAttributeSet(XdmQName name)
    {
        return this.attributeSets.Get(name);
    }

    /// <summary>
    /// Get the whitespace stripping rules (xsl:strip-space and
    /// xsl:preserve-space).
    /// </summary>
    public SpaceRules SpaceRules => this.spaceRules;

    /// <summary>Get the global context item declaration.</summary>
    public GlobalContextItemDecl? GlobalContextItem => this.globalContextItem;

    /// <summary>Set the global context item declaration.</summary>
    public void SetGlobalContextItem(GlobalContextItemDecl? decl)
    {
        this.globalContextItem = decl!;
    }

    /// <summary>
    /// Compile-time data of instruction families (accumulators, character maps,
    /// ...). Write it only during compilation.
    /// </summary>
    public object? GetExtensionData(object key)
    {
        return this.extensionData.Get(key);
    }

    /// <summary>
    /// Store compile-time data of an instruction family. Call it only during
    /// compilation.
    /// </summary>
    public void PutExtensionData(object key, object? value)
    {
        this.extensionData.Put(key, value!);
    }

    /// <summary>Get all user functions with a given name (all arities).</summary>
    public List<UserFunction> GetFunctionsByName(XdmQName name)
    {
        return this.functionsList.GetAll(x => x.Name.Equals(name));
    }

    /// <summary>Set by the compiler for <c>CreateStaticContext</c>.</summary>
    public void SetHostScope(HostScope? hostScope)
    {
        this.hostScope = hostScope;
    }

    /// <summary>{@inheritDoc} Each call runs a new XsltTransformer.</summary>
    public XsltTransformResult Transform(XsltTransformRequest request)
    {
        return new XsltTransformer(this, request).Run();
    }

    /// <summary>{@inheritDoc} Each call runs a new XsltTransformer.</summary>
    public XsltTransformResult Transform(XsltTransformRequest request, Stream os)
    {
        return new XsltTransformer(this, request).RunTo(os);
    }

    /// <summary>{@inheritDoc} Each call runs a new XsltTransformer.</summary>
    public XsltTransformResult Transform(XsltTransformRequest request, TextWriter writer)
    {
        return new XsltTransformer(this, request).RunTo(writer);
    }

    /// <summary>{@inheritDoc} Each call runs a new XsltTransformer.</summary>
    public XsltTransformResult Transform(XsltTransformRequest request, XmlWriter writer)
    {
        return new XsltTransformer(this, request).RunTo(writer);
    }

    /// <summary>
    /// {@inheritDoc} The context is built from the host scope the compiler set
    /// (<c>SetHostScope</c>), plus the schema set; without a host
    /// scope only the function library and the schema set are set.
    /// </summary>
    public StaticContext CreateStaticContext()
    {
        if (this.hostScope == null)
            return new StaticContext().SetFunctionLibrary(this.functions).SetSchemaSet(this.schemaSet);
        return StaticContexts.Create(this.hostScope.Element, this.hostScope.Functions, this.hostScope.Variables, this.hostScope.DefaultDecimalFormat, this.hostScope.DecimalFormats)
                                                  .SetSchemaSet(this.schemaSet);
    }

    /// <summary>
    /// {@inheritDoc} This implementation never throws
    /// UnsupportedOperationException.
    /// </summary>
    public XsltEvaluation CreateEvaluation(XsltTransformRequest request)
    {
        return new XsltEvaluation(this, request);
    }

    /// <summary>
    /// For the explanation: whether the principal result can be written while it is built (see
    /// <code>XsltTransformer._createDrain</code>), as far as the stylesheet decides it; output
    /// properties of a request and the serialization parameters can still prevent it.
    /// </summary>
    private string GetWriteWhileBuilt()
    {
        if (IsSchemaAware)
            return "no (schema-aware)";
        if (this.hasResultDocument)
            return "no (xsl:result-document)";
        string? method = this.output.Method;
        if (method == null)
            return "no (no explicit output method; SAX results only)";
        if (!this.output.IsBuildTree(method))
            return "no (no tree is built)";
        return "yes, if the serialization parameters allow it";
    }

    /// <summary>
    /// For the explanation: a key and whether its index is built from the document's name index
    /// (every match pattern ends in exact names) or by a walk over the tree.
    /// </summary>
    private static void ExplainKey(XdmQName name, List<KeyDefinition> defs, ExplainNode parent)
    {
        ExplainNode node = parent.AddChild("key");
        node.SetAttribute("name", name.EQName);
        bool fromNames = true;
        foreach (var def in defs)
        {
            PatternFinalNames? names = def.Match.Pattern.FinalNames;
            if (names == null)
                fromNames = false;
        }
        node.SetAttribute("index", fromNames ? "from the name index" : "tree walk");
        foreach (var def in defs)
        {
            def.Match.Pattern.Explain(node);
            if (def.Use != null)
                def.Use.Explain(node).SetAttribute("role", "use");
        }
    }

    /// <summary>
    /// For the explanation: the expressions of a template or function body kept with
    /// <c>XsltCompileOptions.SetExplainBodies</c>, grouped by the
    /// instruction (or literal result element) they are written on, in the order they were compiled.
    /// </summary>
    private void ExplainBody(XslElement element, ExplainNode parent)
    {
        List<XPathExpr>? exprs = this.explainBodies == null ? null : this.explainBodies.Get(element);
        if (exprs == null)
        {
            parent.SetAttribute("body", "not kept (compile with XsltCompileOptions.setExplainBodies (true))");
            return;
        }
        ExplainNode body = parent.AddChild("body");
        body.SetAttribute("expressions", exprs.Count.ToString(CultureInfo.InvariantCulture));
        XslElement? lastElement = null;
        ExplainNode? instruction = null;
        foreach (var expr in exprs)
        {
            if (expr.Element != lastElement || instruction == null)
            {
                lastElement = expr.Element;
                instruction = body.AddChild("instruction");
                instruction.SetAttribute("name", lastElement.Name.LexicalName);
                if (lastElement.Line > 0)
                    instruction.SetAttribute("line", lastElement.Line.ToString(CultureInfo.InvariantCulture));
            }
            expr.Explain(instruction);
        }
    }

    /// <summary>For the explanation: the template of a rule or a named template, with its body.</summary>
    private void ExplainTemplate(Template template, ExplainNode node)
    {
        XslElement element = template.Element;
        if (element.Line > 0)
            node.SetAttribute("line", element.Line.ToString(CultureInfo.InvariantCulture));
        if (template.Params.IsNotEmpty)
            node.SetAttribute("params", template.Params.Count.ToString(CultureInfo.InvariantCulture));
        ExplainBody(element, node);
    }

    /// <summary>
    /// For the explanation: what the streamability analysis proved guaranteed streamable, which is
    /// executed streamed (only with the streaming claim).
    /// </summary>
    private void ExplainStreaming(ExplainNode parent)
    {
        var node = parent.AddChild("streaming");
        var verdicts = this.streamVerdicts;
        if (verdicts == null)
        {
            node.SetAttribute("claimed", "no (nothing is executed streamed)");
            return;
        }
        node.SetAttribute("claimed", "yes");
        if (verdicts.IsDeclarationsFailed)
            node.SetAttribute("declarations", "failed (nothing is executed streamed)");
        foreach (var mode in this.modes.Values)
            if (mode.IsStreamable)
                node.AddChild("mode")
                    .SetAttribute("name", mode.ToString())
                    .SetAttribute("verdict", verdicts.IsModeStreamable(mode.Name) ? "guaranteed streamable (streamed for a streamed source)" : "not guaranteed streamable (runs with the whole document)");
        var accumulators = new List<XdmQName>(verdicts.AllStreamableAccumulators);
        accumulators.Sort((a, b) => string.CompareOrdinal(a.EQName, b.EQName));
        foreach (var name in accumulators)
            node.AddChild("accumulator").SetAttribute("name", name.EQName).SetAttribute("verdict", "guaranteed streamable");
        foreach (var element in verdicts.AllStreamedElements)
        {
            var child = node.AddChild("instruction");
            child.SetAttribute("name", element.Name.LexicalName);
            if (element.Line > 0)
                child.SetAttribute("line", element.Line.ToString(CultureInfo.InvariantCulture));
            child.SetAttribute("verdict", "guaranteed streamable, executed streamed");
        }
    }


    public ExplainNode Explain()
    {
        ExplainNode ret = new ExplainNode("stylesheet");
        ret.SetAttribute("default-mode", this.defaultMode.Equals(Mode.Unnamed) ? "#unnamed" : this.defaultMode.EQName);
        if (IsSchemaAware)
            ret.SetAttribute("schema-aware", "true");
        ExplainNode output = ret.AddChild("output");
        if (this.output.Method != null)
            output.SetAttribute("method", this.output.Method);
        output.SetAttribute("write-while-built", GetWriteWhileBuilt());
        ExplainStreaming(ret);
        foreach (var mode in this.modes.Values)
            mode.Explain(ret, this.ExplainTemplate);
        // The named templates are kept in a hash map: sorted by name for a stable explanation
        List<XdmQName> templateNames = new(this.namedTemplates.KeySet());
        templateNames.Sort(static (a, b) => string.CompareOrdinal(a.EQName, b.EQName));
        foreach (var templateName in templateNames)
        {
            Template? template = this.namedTemplates.Get(templateName);
            // xsl:original is kept under a generated name besides the name of the overriding template
            if (templateName.Equals(template!.Name))
                ExplainTemplate(template, ret.AddChild("template").SetAttribute("name", templateName.EQName));
        }
        foreach (var function in this.functionsList)
        {
            ExplainNode node = ret.AddChild("function");
            node.SetAttribute("name", function.Name.EQName);
            node.SetAttribute("arity", function.Arity.ToString(CultureInfo.InvariantCulture));
            node.SetAttribute("pure", function.IsDeterministic ? "true" : "false");
            node.SetAttribute("run-independent", function.IsRunIndependentFunction ? "true" : "false");
            List<XPathExpr>? bodyExprs = function.BodyExpressions;
            if (bodyExprs == null)
            {
                // Only the expressions of a body of pure-function instructions are kept anyway
                ExplainBody(function.Element, node);
            }
            else
                foreach (var expr in bodyExprs)
                    expr.Explain(node);
        }
        foreach (var var in this.globals.Values)
        {
            ExplainNode node = ret.AddChild(var.Kind == VariableKind.GlobalParam ? "param" : "variable");
            node.SetAttribute("name", var.Name.EQName);
            if (var.As != null)
                node.SetAttribute("as", ExprPrinter.GetAsString(var.As));
            if (this.staticValues.ContainsKey(var.Name))
                node.SetAttribute("static", "true");
            if (var.Select != null)
                var.Select.Explain(node);
            else
                if (var.Body != null)
                    node.SetAttribute("value", "sequence constructor");
        }
        // The keys are kept in a hash map: sorted by name for a stable explanation
        List<XdmQName> keyNames = new(this.keys.KeySet());
        keyNames.Sort(static (a, b) => string.CompareOrdinal(a.EQName, b.EQName));
        foreach (var keyName in keyNames)
            ExplainKey(keyName, this.keys.Get(keyName)!, ret);
        return ret;
    }
}
