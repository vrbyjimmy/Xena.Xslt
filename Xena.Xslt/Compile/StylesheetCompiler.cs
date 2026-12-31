// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using Xena.XPath.Numerics;
using System.Globalization;
using System.Text;
using Xena.XPath;
using Xena.XPath.Ast;
using Xena.XPath.Collation;
using Xena.XPath.Context;
using Xena.XPath.Eval;
using Xena.XPath.Fn;
using Xena.XPath.Pattern;
using Xena.XPath.Serialize;
using Xena.XPath.Value;
using Xena.XPath.Xdm;
using Xena.XPath.Xdm.Schema;
using Xena.Xslt;
using Xena.Xslt.Fn;
using Xena.Xslt.Instr;
using Xena.Xslt.Model;
using Xena.Xslt.Pkg;
using Xena.Xslt.Schema;
using Xena.Xslt.Streaming;
using Xena.Xslt.Tree;

namespace Xena.Xslt.Compile;

/// <summary>
/// Compiles a stylesheet: static processing and module loading
/// (StylesheetLoader), static validation, then the declarations in
/// order of import precedence, then the checks across declarations.
/// </summary>
internal sealed class StylesheetCompiler
{
    /// <summary>An xsl:namespace-alias.</summary>
    public sealed record NamespaceAlias(string ResultPrefix, string ResultUri, int Precedence)
    {}

    /// <summary>A reference from xsl:call-template, checked when all templates are known.</summary>
    private sealed record CallTemplateRef(XslElement Element, XdmQName Name, List<XdmQName> NonTunnelParams)
    {}

    /// <summary>
    /// A reference to an attribute set ([xsl:]use-attribute-sets), checked when
    /// all attribute sets are known.
    /// </summary>
    private sealed record AttributeSetRef(XslElement Element, XdmQName Name)
    {}

    /// <summary>
    /// The xsl:function that currently wins for a name and arity, with the import
    /// precedence of its declaration.
    /// </summary>
    private sealed record FunctionEntry(UserFunction Function, int Precedence)
    {}

    /// <summary>The key of an xsl:namespace-alias: its package and literal namespace URI.</summary>
    private sealed record AliasKey(PackageUnit Unit, string LiteralUri)
    {}

    /// <summary>
    /// Declarations that clash with another one of the same name (or key) and the
    /// same import precedence. Such a clash is only an error if no declaration
    /// with the same name and a higher import precedence exists (XSLT 3.0
    /// XTSE0630, XTSE0660, XTSE0770, XTSE0810), so the error is raised only by
    /// <c>Check</c> once all declarations are known.
    /// </summary>
    private sealed class DuplicateTracker
    {
        private Dictionary<object, int> highest = new();
        private OrderedDictionary<object, object[]> duplicates = new();

        /// <summary>Note a declaration.</summary>
        internal void Add(object? key, XslElement el, string? duplicateMessage)
        {
            int precedence = el.Precedence;
            int? highest = this.highest.Get(key!);
            if (highest == null || highest.Value < precedence)
                this.highest.Put(key!, (precedence));
            if (duplicateMessage != null)
            {
                object[]? prev = this.duplicates.Get(key!);
                if (prev == null || ((XslElement)prev[0]).Precedence < precedence)
                    this.duplicates.Put(key!, new object[] { el, duplicateMessage });
            }
        }

        /// <summary>
        /// Raise the error for the first clash (in the order noted) for which no
        /// declaration with a higher import precedence was noted.
        /// </summary>
        internal void Check(string code)
        {
            foreach (var entry in this.duplicates.EntrySet())
            {
                XslElement el = (XslElement)entry.Value[0];
                if (el.Precedence == this.highest.Get(entry.Key))
                    throw XsltException.At(el, code, (string)entry.Value[1]);
            }
        }
    }

    /// <summary>
    /// The declared signature of a stylesheet function: the parameter types and
    /// the return type, each <code>item()*</code> where no <code>as</code>
    /// attribute is given.
    /// </summary>
    private sealed record FunctionSignature(List<SeqType> ParamTypes, SeqType ReturnType)
    {}

    private static readonly XdmQName InitialTemplate = new XdmQName(XsltNames.NsXsl, "initial-template");
    /// <summary>The name xsl:original, by which an overriding component refers to the one it overrides.</summary>
    public static readonly XdmQName XslOriginal = new XdmQName(XsltNames.NsXsl, "original");

    private readonly XsltCompileOptions options;
    private readonly StreamabilityIndex? streamabilityIndex;
    private readonly XsltExtensionRegistry registry;
    private CompiledStylesheet? stylesheet;
    private readonly HashSet<XdmQName> globalNames = new();
    // An unmodifiable copy of m_aGlobalNames that the static contexts share;
    // null after a change until it is needed again
    private HashSet<XdmQName>? globalNameSnapshot;
    private Dictionary<XdmQName, int> globalPrecedences = new();
    private FormatDecimalFormat? defaultDecimalFormat;
    private Dictionary<XdmQName, FormatDecimalFormat> decimalFormats = new();
    private Dictionary<PackageUnit, Dictionary<string, NamespaceAlias>> aliases = new();
    private Dictionary<PackageUnit, object[]> decimalFormatsByUnit = new();
    private Dictionary<string, FunctionEntry> functionsByKey = new();
    private readonly List<UserFunction> homonymLosers = new();
    private Dictionary<XslElement, UserFunction> functionsByElement = new();
    private readonly List<CallTemplateRef> callTemplateRefs = new();
    private readonly List<AttributeSetRef> attributeSetRefs = new();
    private Dictionary<XdmQName, int> namedTemplatePrecedence = new();
    private readonly DuplicateTracker duplicateGlobals = new DuplicateTracker();
    private readonly DuplicateTracker duplicateFunctions = new DuplicateTracker();
    private readonly DuplicateTracker duplicateTemplates = new DuplicateTracker();
    private readonly DuplicateTracker duplicateAliases = new DuplicateTracker();
    private readonly HashSet<OutputDefinition> mergedOutputs = new();
    private int order;
    private readonly HashSet<XslModule> globalContextItemModules = new();
    private readonly List<XslElement> exposes = new();
    private string? globalContextItemAs;
    private PackageModel? packages;
    private Dictionary<UserFunction, FunctionSignature> functionSignatures = new();
    private Dictionary<XslElement, UserFunction> originalFunctions = new();
    // The run-time identities of the static contexts of this compilation (StaticContext.internRunTimeIdentity)
    private Dictionary<object, object> runTimeIdentities = new();
    // The namespace declarations of the literal result elements, one map per content in declaration order
    private Dictionary<string, OrderedDictionary<string, string>> literalNamespaces = new();
    private Dictionary<PackageUnit, FunctionLibrary> unitLibraries = new();
    private Dictionary<XslElement, FunctionLibrary> declLibraries = new();
    private Dictionary<XslElement, XdmQName> originalNames = new();
    private Dictionary<XdmQName, VariableDef> lastGlobals = new();
    private readonly List<VariableDef> allGlobals = new();
    private readonly HashSet<XdmQName> localAttributeSets = new();
    private int originalCounter;
    // The lists that collect the expressions compiled now (a stylesheet function body, the value of
    // a local variable; nested), innermost last
    private readonly List<List<XPathExpr>> exprCollectors = new();
    // The local variables compiled so far, for the decision which are invariant
    private readonly List<LocalVariable> localVariables = new();

    /// <summary>
    /// Create a compiler for one compilation. The streamability index is only
    /// created when the streamability analysis runs at the end, that is when
    /// <c>XsltCompileOptions.IsEnforceStreamability</c> or
    /// <c>XsltCompileOptions.IsStreamingClaim</c> is set.
    /// </summary>
    private StylesheetCompiler(XsltCompileOptions options)
    {
        this.options = options;
        this.registry = XsltExtensionRegistry.Instance;
        this.streamabilityIndex = options.IsEnforceStreamability || options.IsStreamingClaim ? new StreamabilityIndex() : null;
    }

    /// <summary>
    /// Get the index of the parsed expressions, patterns and sequence types of the
    /// compilation, or <c>null</c> if the streamability analysis does not run
    /// (neither <c>XsltCompileOptions.IsEnforceStreamability</c> nor
    /// <c>XsltCompileOptions.IsStreamingClaim</c>).
    /// </summary>
    public StreamabilityIndex? StreamabilityIndex => this.streamabilityIndex;

    /// <summary>Get the stylesheet being compiled.</summary>
    public CompiledStylesheet Stylesheet => this.stylesheet!;

    /// <summary>Get the packages of the compilation.</summary>
    public PackageModel? Packages => this.packages;

    /// <summary>Get the options of the compilation.</summary>
    public XsltCompileOptions Options => this.options;

    /// <summary>Check whether an element is processed with XSLT 1.0 behaviour.</summary>
    public bool IsXslt10Behaviour(XslElement el)
    {
        return this.options.IsBackwardsCompatibleClaim && el.IsXslt10Version;
    }

    /// <summary>Get the extension registry the compiler uses.</summary>
    public XsltExtensionRegistry Registry => this.registry;

    /// <summary>Get the map of the run-time identities of the static contexts.</summary>
    public Dictionary<object, object> RunTimeIdentities => this.runTimeIdentities;

    /// <summary>
    /// Get the one map of this compilation with the given namespace declarations, for the elements
    /// that literal result elements build. Literal result elements with the same declarations in the
    /// same order (usually all namespaces of the stylesheet) then share one map, so that a walk over
    /// the result recognises them by identity (<c>IXdmNode.IsSharingDeclaredNamespaces</c>)
    /// instead of comparing them per element.
    /// </summary>
    public OrderedDictionary<string, string> GetSharedLiteralNamespaces(OrderedDictionary<string, string> declarations)
    {
        // The key keeps the order: equal maps in another order declare the namespaces in another order
        var key = new StringBuilder();
        foreach (var entry in declarations)
            key.Append(entry.Key).Append('\u0001').Append(entry.Value).Append('\u0002');
        return this.literalNamespaces.ComputeIfAbsent(key.ToString(), k => declarations);
    }

    /// <summary>
    /// Note an expression compiled by a CompileContext: while the body of a stylesheet
    /// function is compiled, its expressions are collected for FunctionPurity.
    /// </summary>
    internal void NoteCompiledExpression(XPathExpr expr)
    {
        foreach (var collector in this.exprCollectors)
            collector.Add(expr);
    }

    /// <summary>Run a compilation step and collect the expressions it compiles.</summary>
    internal T CompileCollecting<T>(List<XPathExpr> @out, Func<T> step)
    {
        this.exprCollectors.Add(@out);
        try
        {
            return step();
        }
        finally
        {
            this.exprCollectors.RemoveLastOrNull();
        }
    }

    /// <summary>
    /// Note a compiled local variable for the decision at the end of the compilation whether its
    /// value is the same within a transformation (FunctionPurity.decideInvariantVariables).
    /// </summary>
    internal void RegisterLocalVariable(LocalVariable variable)
    {
        this.localVariables.Add(variable);
    }

    /// <summary>Get the names of the global variables and parameters.</summary>
    public HashSet<XdmQName> GlobalVariableNames => this.globalNames;

    /// <summary>
    /// The names of the global variables and parameters known so far, for the
    /// static contexts of the expressions (see
    /// XdmQName)): one
    /// unmodifiable copy shared by all of them, made again only after a global
    /// was added, instead of one copy per expression.
    /// </summary>
    public HashSet<XdmQName> GlobalVariableNameSnapshot
    {
        get
        {
            HashSet<XdmQName>? ret = this.globalNameSnapshot;
            if (ret == null)
            {
                ret = new HashSet<XdmQName>(this.globalNames);
                this.globalNameSnapshot = ret;
            }
            return ret;
        }
    }

    /// <summary>
    /// Get the unnamed decimal format of the stylesheet. In a multi-package compilation this is the
    /// one of the principal package; for expressions on a given element use <c>GetDefaultDecimalFormat</c>.
    /// </summary>
    public FormatDecimalFormat? DefaultDecimalFormat => this.defaultDecimalFormat;

    /// <summary>Get the named decimal formats of the stylesheet. For expressions on a given element use <c>GetDecimalFormats</c>, which also covers a multi-package compilation.</summary>
    public Dictionary<XdmQName, FormatDecimalFormat> DecimalFormats => this.decimalFormats;

    /// <summary>
    /// Look up the xsl:namespace-alias of the principal package for a literal
    /// namespace URI (XSLT 3.0 section 11.1.4).
    /// </summary>
    public NamespaceAlias? GetNamespaceAlias(string stylesheetUri)
    {
        Dictionary<string, NamespaceAlias>? map = this.aliases.Get(this.packages!.Principal);
        return map == null ? null : map.Get(stylesheetUri);
    }

    /// <summary>Look up the xsl:namespace-alias of the package of an element for a literal namespace URI.</summary>
    public NamespaceAlias? GetNamespaceAlias(XslElement el, string stylesheetUri)
    {
        Dictionary<string, NamespaceAlias>? map = this.aliases.Get(this.packages!.GetUnit(el));
        return map == null ? null : map.Get(stylesheetUri);
    }

    /// <summary>Check whether a namespace URI is the result namespace of an xsl:namespace-alias.</summary>
    public bool IsNamespaceAliasResult(XslElement el, string uri)
    {
        Dictionary<string, NamespaceAlias>? map = this.aliases.Get(this.packages!.GetUnit(el));
        if (map != null)
            foreach (var alias in map.Values)
                if (alias.ResultUri.Equals(uri))
                    return true;
        return false;
    }

    /// <summary>Get the unnamed decimal format for expressions on an element.</summary>
    public FormatDecimalFormat? GetDefaultDecimalFormat(XslElement el)
    {
        object[]? formats = this.decimalFormatsByUnit.Get(this.packages!.GetUnit(el));
        return formats == null ? defaultDecimalFormat : (FormatDecimalFormat)formats[0];
    }

    /// <summary>Get the named decimal formats for expressions on an element.</summary>
    public Dictionary<XdmQName, FormatDecimalFormat> GetDecimalFormats(XslElement el)
    {
        object[]? formats = this.decimalFormatsByUnit.Get(this.packages!.GetUnit(el));
        return formats == null ? decimalFormats : (Dictionary<XdmQName, FormatDecimalFormat>)formats[1];
    }

    /// <summary>
    /// Walk up from an element to the declaration that contains it: the
    /// top-level element below the module root, or the element directly below an
    /// xsl:override. The module root itself and a parentless element are
    /// returned unchanged.
    /// </summary>
    private static XslElement GetDeclaration(XslElement el)
    {
        XslElement ret = el;
        while (ret.Parent != null && ret.Parent.Parent != null && !ret.Parent.IsXsl("override"))
            ret = ret.Parent;
        return ret;
    }

    /// <summary>Get the function library for expressions on an element.</summary>
    public FunctionLibrary GetFunctionLibraryFor(XslElement el)
    {
        if (this.declLibraries.IsNotEmpty)
        {
            FunctionLibrary? lib = this.declLibraries.Get(GetDeclaration(el));
            if (lib != null)
                return lib;
        }
        if (this.unitLibraries.IsNotEmpty)
        {
            FunctionLibrary? lib = this.unitLibraries.Get(this.packages!.GetUnit(el));
            if (lib != null)
                return lib;
        }
        return this.stylesheet!.FunctionLibrary;
    }

    /// <summary>Check whether a global variable is hidden from the code at an element.</summary>
    public bool IsGlobalVariableHidden(XslElement el, XdmQName name)
    {
        return this.packages != null && this.packages.IsHidden(el, PackageComponent.GetSymbolicName("variable", name, 0));
    }

    /// <summary>
    /// Map the name xsl:original in a reference to a template or attribute set
    /// inside an overriding declaration to the name under which the overridden
    /// component is kept (XSLT 3.0 section 3.5.3.4). Any other name, and
    /// xsl:original outside a declaration that registered an original name, is
    /// returned unchanged.
    /// </summary>
    public XdmQName MapOriginalName(XslElement el, XdmQName name)
    {
        if (!XslOriginal.Equals(name) || this.originalNames.IsEmpty)
            return name;
        XdmQName? ret = this.originalNames.Get(GetDeclaration(el));
        return ret != null ? ret : name;
    }

    /// <summary>
    /// Map the name in a reference to an attribute set: a private attribute set
    /// whose name is declared in several packages is local to its package. If
    /// the name, qualified by the package of the referring element
    /// (PackageModel.qualify), is one of those local attribute sets, the
    /// qualified name is returned, otherwise the name itself.
    /// </summary>
    public XdmQName MapAttributeSetName(XslElement el, XdmQName name)
    {
        if (this.localAttributeSets.IsEmpty)
            return name;
        XdmQName qualified = PackageModel.Qualify(el, name);
        return this.localAttributeSets.Contains(qualified) ? qualified : name;
    }

    /// <summary>
    /// Find the attribute sets that must be kept apart per package: a
    /// non-overriding xsl:attribute-set whose name is declared in at least two
    /// packages and whose visibility (as changed by xsl:expose, else as
    /// declared) is <code>private</code>. Their package-qualified names are
    /// collected for XdmQName).
    /// </summary>
    private void FindLocalAttributeSets(List<XslElement> decls)
    {
        Dictionary<XdmQName, HashSet<PackageUnit>> units = new();
        foreach (var el in decls)
            if (el.IsXsl("attribute-set") && !PackageModel.IsOverride(el))
            {
                PackageComponent? comp = PackageChecks.GetComponent(el);
                if (comp != null)
                    units.ComputeIfAbsent(comp.Name!, k => new()).Add(this.packages!.GetUnit(el));
            }
        foreach (var el in decls)
            if (el.IsXsl("attribute-set") && !PackageModel.IsOverride(el))
            {
                PackageComponent? comp = PackageChecks.GetComponent(el);
                if (comp == null || units.Get(comp.Name!)!.Count < 2)
                    continue;
                PackageChecks.Exposure? exposure = this.packages!.GetExposure(PackageChecks.GetModuleRoot(el));
                string? visibility = exposure != null && exposure.ByElement.ContainsKey(el) ? exposure.ByElement.Get(el)
                                                                                                                                                                                                      : comp.Visibility;
                if ("private".Equals(visibility))
                    this.localAttributeSets.Add(PackageModel.Qualify(el, comp.Name!));
            }
    }

    /// <summary>
    /// Create a fresh name <code>xsl:original-N</code> under which the component
    /// overridden by a declaration is kept, and remember it for
    /// XdmQName).
    /// </summary>
    private XdmQName CreateOriginalName(XslElement decl)
    {
        XdmQName ret = new XdmQName(XsltNames.NsXsl, "original-" + (++this.originalCounter));
        this.originalNames.Put(decl, ret);
        return ret;
    }

    /// <summary>
    /// <code>fn:function-lookup</code> in a used package finds the package's own
    /// functions: a function declared only by the principal package does not
    /// exist there, an override is not seen (the package's own original is), and
    /// an abstract function does not exist.
    /// </summary>
    private void RestrictLookupInUsedPackage(PackageUnit unit, FunctionLibrary lib)
    {
        foreach (var entry in this.functionsByKey.Values)
        {
            UserFunction func = entry.Function;
            UserFunction? own = func;
            if (this.packages!.IsInPrincipal(func.Element))
            {
                own = this.originalFunctions.Get(func.Element);
                if (own != null && this.packages.GetUnit(own.Element) != unit)
                    own = null;
            }
            if (own == null || "abstract".Equals(own.Visibility))
                lib.HideFromLookup(func.Name, func.Arity);
            else
                if (own != func)
                {
                    FunctionSignature? sig = this.functionSignatures.Get(own);
                    lib.RegisterForLookup(own.Name, sig!.ParamTypes, sig.ReturnType, own.Call, true);
                }
        }
    }

    /// <summary>
    /// Build the function libraries that differ from the stylesheet-wide one. In
    /// a multi-package compilation every package gets a child library, registered
    /// as its scope with the package model, in which the functions the package
    /// sees as hidden are hidden, the functions shadowed by a visible homonym
    /// that the package itself declares are registered again, and (for a used
    /// package) <code>fn:function-lookup</code> is restricted by
    /// FunctionLibrary). Then
    /// every overriding xsl:function gets a child library of its package's one in
    /// which xsl:original names the overridden function for static calls and
    /// function references, but not for <code>fn:function-lookup</code> (XSLT 3.0
    /// section 3.5.3.4).
    /// </summary>
    private void BuildPackageFunctionScopes()
    {
        // In a compilation with several packages each package has its own
        // function scope; the scope also identifies the package of an expression
        // at run time (keys are local to a package)
        if (this.packages!.IsMultiPackage)
            foreach (var unit in this.packages.Units)
            {
                FunctionLibrary lib = this.stylesheet!.FunctionLibrary.CreateChild();
                this.packages.RegisterScope(lib, unit);
                foreach (var entry in this.functionsByKey.Values)
                {
                    UserFunction func = entry.Function;
                    if (unit.Hidden().Contains(PackageComponent.GetSymbolicName("function", func.Name, func.Arity)))
                        lib.Hide(func.Name, func.Arity);
                }
                foreach (var func in this.homonymLosers)
                    if (this.packages.GetUnit(func.Element) == unit)
                    {
                        FunctionSignature? sig = this.functionSignatures.Get(func);
                        lib.RegisterParsed(func.Name, sig!.ParamTypes, sig.ReturnType, func.Call, true);
                    }
                if (unit != this.packages.Principal)
                    RestrictLookupInUsedPackage(unit, lib);
                this.unitLibraries.Put(unit, lib);
            }
        foreach (var entry in this.originalFunctions.EntrySet())
        {
            FunctionLibrary? @base = this.unitLibraries.Get(this.packages.GetUnit(entry.Key));
            FunctionLibrary lib = (@base != null ? @base : this.stylesheet!.FunctionLibrary).CreateChild();
            FunctionSignature? sig = this.functionSignatures.Get(entry.Value);
            lib.RegisterParsed(XslOriginal, sig!.ParamTypes, sig.ReturnType, entry.Value.Call, false);
            // A static call or function reference only, not fn:function-lookup
            lib.HideFromLookup(XslOriginal, sig.ParamTypes.Count);
            this.packages.RegisterScope(lib, this.packages.GetUnit(entry.Key));
            this.declLibraries.Put(entry.Key, lib);
        }
    }

    /// <summary>
    /// Freeze the function libraries of the stylesheet at the end of the
    /// compilation (see <c>FunctionLibrary.Freeze</c>): the stylesheet-wide
    /// one, then the package scopes (its children), then the xsl:original scopes
    /// (children of either). Nothing registers into them at run time, and their
    /// static calls then resolve without reading the modification stamp.
    /// </summary>
    private void FreezeFunctionLibraries()
    {
        this.stylesheet!.FunctionLibrary.Freeze();
        foreach (var lib in this.unitLibraries.Values)
            lib.Freeze();
        foreach (var lib in this.declLibraries.Values)
            lib.Freeze();
    }

    /// <summary>Create a compile context for the global scope.</summary>
    public CompileContext CreateGlobalContext()
    {
        return new CompileContext(this, null);
    }

    /// <summary>
    /// Record an xsl:call-template for the checks at the end (XTSE0650, XTSE0680,
    /// XTSE0690).
    /// </summary>
    public void RegisterCallTemplate(XslElement el, XdmQName name, List<XdmQName> nonTunnelParams)
    {
        this.callTemplateRefs.Add(new CallTemplateRef(el, name, nonTunnelParams));
    }

    /// <summary>Record a use-attribute-sets reference for the check at the end (XTSE0710).</summary>
    public void RegisterAttributeSetRef(XslElement el, XdmQName name)
    {
        this.attributeSetRefs.Add(new AttributeSetRef(el, name));
    }

    /// <summary>Get the default mode in scope for an element.</summary>
    public static XdmQName GetDefaultMode(XslElement el)
    {
        XslElement? owner = el.GetStandardAttrOwner("default-mode");
        if (owner == null)
            return Mode.Unnamed;
        string s = owner.GetStandardAttr("default-mode")!.JavaTrim();
        if (s.IsEmpty || "#unnamed".Equals(s))
            return Mode.Unnamed;
        XdmQName? ret = owner.ResolveQName(s, false);
        if (ret == null)
            throw XsltException.At(owner, "XTSE0020", "default-mode='" + s + "' is not a valid QName");
        return ret;
    }

    private static bool HasContent(XslElement el)
    {
        foreach (var node in el.Children)
            if (node is XslElement || !((XslText)node).IsWhitespaceOnly)
                return true;
        return false;
    }

    /// <summary>
    /// Reject a pattern that calls one of the functions that are not allowed in
    /// patterns: <code>fn:current-group</code> (XTSE1060),
    /// <code>fn:current-grouping-key</code> (XTSE1070),
    /// <code>fn:current-merge-group</code> (XTSE3470) and
    /// <code>fn:current-merge-key</code> (XTSE3500). A pattern that is not a
    /// CompiledXsltPattern is not inspected.
    /// </summary>
    private void CheckPatternFunctions(XslElement el, XsltPattern pattern)
    {
        if (!(pattern is CompiledXsltPattern cp))
            return;
        string[][] forbidden = [["current-group", "XTSE1060"],
                                                                            ["current-grouping-key", "XTSE1070"], ["current-merge-group", "XTSE3470"], ["current-merge-key", "XTSE3500"]];
        foreach (var entry in forbidden)
        {
            Predicate<XdmQName> filter = n => XdmConstants.NsFn.Equals(n.NamespaceUri) &&
                entry[0].Equals(n.LocalName);
            if (cp.ContainsFunction(filter))
                throw XsltException.At(el, entry[1], entry[0] + "() may not be used in a pattern");
        }
    }

    /// <summary>
    /// Compile a pattern on an element including the checks for functions not
    /// allowed in patterns.
    /// </summary>
    public CompiledPattern CompileCheckedPattern(CompileContext ctx, XslElement el, string pattern)
    {
        CompiledPattern ret = ctx.CompilePattern(el, pattern);
        CheckPatternFunctions(el, ret.Pattern);
        return ret;
    }

    /// <summary>
    /// Record an xsl:namespace-alias for the package of the element (XSLT 3.0
    /// section 11.1.4), keyed by the literal namespace URI (empty for
    /// <code>#default</code> without a default namespace). The declaration with
    /// the higher import precedence wins; at equal precedence the later one
    /// wins, which also takes its result prefix. A declaration that maps the
    /// same URI to a different result URI than an earlier one with the same
    /// precedence is noted in .m_aDuplicateAliases: XTSE0810 is raised
    /// once all declarations are known, unless one with a higher precedence
    /// exists.
    /// </summary>
    private void PrepareNamespaceAlias(XslElement el)
    {
        string styPrefix = el.GetAttr("stylesheet-prefix")!.JavaTrim();
        string resPrefix = el.GetAttr("result-prefix")!.JavaTrim();
        string? styUri = el.LookupNamespaceUri("#default".Equals(styPrefix) ? "" : styPrefix);
        string? resUri = el.LookupNamespaceUri("#default".Equals(resPrefix) ? "" : resPrefix);
        if ((!"#default".Equals(styPrefix) && styUri == null) || (!"#default".Equals(resPrefix) && resUri == null))
            throw XsltException.At(el, "XTSE0812", "A prefix of xsl:namespace-alias is not bound");
        string key = styUri == null ? "" : styUri;
        NamespaceAlias alias = new NamespaceAlias("#default".Equals(resPrefix) ? "" : resPrefix, resUri == null ? "" : resUri, el.Precedence);
        Dictionary<string, NamespaceAlias> aliases = this.aliases.ComputeIfAbsent(this.packages!.GetUnit(el), k => new());
        NamespaceAlias? prev = aliases.Get(key);
        bool conflict = prev != null &&
            prev.Precedence == alias.Precedence &&
            !prev.ResultUri.Equals(alias.ResultUri);
        this.duplicateAliases.Add(new AliasKey(this.packages.GetUnit(el), key), el, conflict ? "Conflicting xsl:namespace-alias declarations for '" + styPrefix + "'" : null);
        if (prev == null || prev.Precedence <= alias.Precedence)
            aliases.Put(key, alias);
    }

    private static int FirstCodePoint(string s)
    {
        return s.IsEmpty ? 0 : Arith.CodePointAt(s, 0);
    }

    /// <summary>
    /// Build the decimal formats from xsl:decimal-format declarations (XSLT 3.0
    /// section 5.4). The declarations are grouped by name (the unnamed one under
    /// an internal key); for each attribute the value of the declarations with
    /// the highest import precedence that specify it is taken, unspecified
    /// attributes keep the default of FormatDecimalFormat. Single
    /// character properties take the first code point of the value. The result is
    /// stored in the default decimal format and the named decimal formats of this
    /// compiler, which the caller resets per package in a multi-package
    /// compilation.
    /// </summary>
    private void PrepareDecimalFormats(List<XslElement> decls)
    {
        Dictionary<XdmQName, List<XslElement>> byName = new();
        XdmQName defaultKey = new XdmQName(XsltNames.NsXsl, "#default");
        foreach (var el in decls)
        {
            string? nameText = el.GetAttr("name");
            XdmQName name = nameText == null ? defaultKey : CreateGlobalContext().ResolveQName(el, nameText, false);
            byName.ComputeIfAbsent(name, k => new()).Add(el);
        }
        string[] attrs = { "decimal-separator",
            "grouping-separator",
            "percent",
            "per-mille",
            "zero-digit",
            "digit",
            "pattern-separator",
            "minus-sign",
            "infinity",
            "NaN",
            "exponent-separator" };
        foreach (var entry in byName.EntrySet())
        {
            FormatDecimalFormat.Builder builder = FormatDecimalFormat.NewBuilder();
            XslElement errEl = entry.Value[0];
            foreach (var attrText in attrs)
            {
                int max = int.MinValue;
                foreach (var el in entry.Value)
                    if (el.HasAttr(attrText))
                        max = Math.Max(max, el.Precedence);
                if (max == int.MinValue)
                    continue;
                string? valueText = null;
                foreach (var el in entry.Value)
                {
                    if (el.Precedence != max || !el.HasAttr(attrText))
                        continue;
                    string? v = el.GetAttr(attrText);
                    if (valueText != null && !valueText.Equals(v))
                        throw XsltException.At(el, "XTSE1290", "Conflicting xsl:decimal-format declarations for " + attrText);
                    valueText = v!;
                    if ("zero-digit".Equals(attrText))
                        errEl = el;
                }
                switch (attrText)
                {
                    case "decimal-separator" : builder.DecimalSeparator(FirstCodePoint(valueText!));
break;
                    case "grouping-separator" : builder.GroupingSeparator(FirstCodePoint(valueText!));
break;
                    case "percent" : builder.Percent(FirstCodePoint(valueText!));
break;
                    case "per-mille" : builder.PerMille(FirstCodePoint(valueText!));
break;
                    case "zero-digit" :
                    {
                        int c = FirstCodePoint(valueText!);
                        if (!JavaCharacter.IsDigit(c) || JavaCharacter.Digit(c, 10) != 0)
                            throw XsltException.At(errEl, "XTSE1295", "zero-digit must be a digit with value zero");
                        builder.ZeroDigit(c);
                    }
break;
                    case "digit" : builder.Digit(FirstCodePoint(valueText!));
break;
                    case "pattern-separator" : builder.PatternSeparator(FirstCodePoint(valueText!));
break;
                    case "minus-sign" : builder.MinusSign(FirstCodePoint(valueText!));
break;
                    case "infinity" : builder.Infinity(valueText!);
break;
                    case "NaN" : builder.Nan(valueText!);
break;
                    case "exponent-separator" : builder.ExponentSeparator(FirstCodePoint(valueText!));
break;
                    default :
                    {
                        // not reached
                    }
break;
                }
            }
            FormatDecimalFormat format = builder.Build();
            int[] syms = { format.DecimalSeparator,
                format.GroupingSeparator,
                format.Percent,
                format.PerMille,
                format.Digit,
                format.PatternSeparator };
            HashSet<int> seen = new();
            foreach (var c in syms)
            {
                if (!seen.Add((c)))
                    throw XsltException.At(errEl, "XTSE1300", "The picture symbols of xsl:decimal-format must be distinct");
                if (c >= format.ZeroDigit && c <= format.ZeroDigit + 9)
                    throw XsltException.At(errEl, "XTSE1300", "A picture symbol of xsl:decimal-format collides with the digits");
            }
            if (entry.Key.Equals(defaultKey))
                this.defaultDecimalFormat = format;
            else
                this.decimalFormats.Put(entry.Key, format);
        }
    }

    /// <summary>
    /// Create the UserFunction for an xsl:function before any body is
    /// compiled, so that all expressions can call it (XSLT 3.0 section 10.3). The
    /// parameters and the declared types are compiled, <code>cache="yes"</code>
    /// or <code>new-each-time="no"</code> turns on memoisation (section 10.3.8),
    /// and the signature is recorded. An overriding function remembers the
    /// function it replaces as its xsl:original. A function shadowed by a visible
    /// homonym from another package is only kept for the scope of its own
    /// package. Otherwise the function is registered in the stylesheet-wide
    /// library if no function with this name and arity, or only one with a lower
    /// import precedence, is registered yet. A second function with the same
    /// name, arity and import precedence is noted in
    /// .m_aDuplicateFunctions: XTSE0770 is raised once all functions are
    /// known, unless one with a higher precedence exists.
    /// </summary>
    private void PrepareFunction(XslElement el)
    {
        CompileContext ctx = CreateGlobalContext();
        XdmQName name = ctx.ResolveQName(el, el.GetAttr("name")!, false);
        List<VariableDef> @params = new();
        List<SeqType> paramTypes = new();
        foreach (var paramEl in el.GetXslChildren("param"))
        {
            XdmQName paramName = ctx.ResolveQName(paramEl, paramEl.GetAttr("name")!, false);
            string? paramAsText = paramEl.GetAttr("as");
            SeqType? type = paramAsText == null ? null : ctx.CompileSequenceType(paramEl, paramAsText);
            @params.Add(new VariableDef(paramEl, VariableKind.FunctionParam, paramName, null, null, type, false, true));
            paramTypes.Add(type != null ? type : ctx.CompileSequenceType(paramEl, "item()*"));
        }
        string? asText = el.GetAttr("as");
        SeqType? @as = asText == null ? null : ctx.CompileSequenceType(el, asText);
        string? visibility = el.GetAttr("visibility");
        UserFunction func = new UserFunction(el, name, @params, @as, visibility == null ? null : visibility.JavaTrim());
        // A constructor function of an imported simple type has the same name
        if (@params.Count == 1 &&
            this.stylesheet!.IsSchemaAware &&
            !XdmConstants.NsXs.Equals(name.NamespaceUri) &&
            this.stylesheet.SchemaSet!.GetTypeDefinition(name) != null &&
            !this.stylesheet.SchemaSet.GetTypeDefinition(name)!.IsComplex)
            throw XsltException.At(el, "XTSE0770", "The function " + name.EQName + "#1 clashes with the constructor function of a schema type");
        string key = name.EQName + "#" + @params.Count;
        FunctionEntry? prev = this.functionsByKey.Get(key);
        bool duplicate = prev != null && prev.Precedence == el.Precedence;
        this.duplicateFunctions.Add(key, el, duplicate ? "Duplicate function " + key : null);
        func.SetMemoize(XsltNames.IsXsltTrue(el.GetAttr("cache")) || "no".Equals(el.GetAttr("new-each-time")));
        this.functionsByElement.Put(el, func);
        SeqType returnType = @as != null ? @as : ctx.CompileSequenceType(el, "item()*");
        this.functionSignatures.Put(func, new FunctionSignature(paramTypes, returnType));
        if (prev != null && PackageModel.IsOverride(el))
            this.originalFunctions.Put(el, prev.Function);
        if (this.packages != null && !PackageModel.IsOverride(el))
        {
            PackageComponent? comp = PackageChecks.GetComponent(el);
            if (comp != null && this.packages.IsShadowedByVisibleHomonym(el, comp))
            {
                // Only the code of its own package still calls it
                this.homonymLosers.Add(func);
                return;
            }
        }
        if (prev == null || prev.Precedence < el.Precedence)
        {
            this.functionsByKey.Put(key, new FunctionEntry(func, el.Precedence));
            // Registered as context dependent, so that a function item (f#1)
            // captures the transformation it was created in: it may be called after
            // that transformation ended (fn:transform returning a function item)
            this.stylesheet!.FunctionLibrary.RegisterParsed(name, paramTypes, returnType, func.Call, true);
        }
    }

    /// <summary>
    /// Make the name of a global xsl:variable or xsl:param known before any
    /// expression is compiled, and track the highest import precedence it is
    /// declared with, which decides the winning declaration in
    /// boolean) (XSLT 3.0 section 9.5). A
    /// second binding with the same name and import precedence is noted in
    /// .m_aDuplicateGlobals: XTSE0630 is raised once all bindings are
    /// known, unless one with a higher precedence exists.
    /// </summary>
    private void PrepareGlobal(XslElement el)
    {
        XdmQName name = CreateGlobalContext().ResolveQName(el, el.GetAttr("name")!, false);
        int? prev = this.globalPrecedences.Get(name);
        bool duplicate = prev != null && prev.Value == el.Precedence;
        this.duplicateGlobals.Add(name, el, duplicate ? "Duplicate global variable $" + name.EQName : null);
        if (prev == null || prev.Value < el.Precedence)
            this.globalPrecedences.Put(name, (el.Precedence));
        if (this.globalNames.Add(name))
            this.globalNameSnapshot = null;
    }

    /// <summary>
    /// Apply an xsl:mode declaration to its mode (XSLT 3.0 section 6.6.1). The
    /// declaration with the highest import precedence (the later one at equal
    /// precedence) becomes the mode's declaration. For each attribute given, the
    /// value is normalised (booleans to <code>yes</code>/<code>no</code>,
    /// use-accumulators to the sorted expanded names) and applied if no value
    /// with a higher precedence was seen. A different value at the same
    /// precedence is only noted in <code>aSeen</code>: the caller raises XTSE0545
    /// for it unless a value with a higher precedence replaced it later.
    /// </summary>
    private void PrepareMode(XslElement el, Dictionary<Mode, Dictionary<string, object[]>> seen)
    {
        XdmQName name = el.HasAttr("name") ? CreateGlobalContext().ResolveQName(el, el.GetAttr("name")!, false)
                                                                                                : Mode.Unnamed;
        Mode mode = this.stylesheet!.GetOrCreateMode(name);
        Dictionary<string, object[]> attrs = seen.ComputeIfAbsent(mode, k => new());
        if (mode.Declaration == null || mode.Declaration.Precedence <= el.Precedence)
            mode.SetDeclaration(el);
        foreach (var attrText in new string[] { "on-no-match", "on-multiple-match", "warning-on-no-match", "warning-on-multiple-match", "visibility", "streamable", "typed", "use-accumulators" })
        {
            string? v = el.GetAttr(attrText);
            if (v == null)
                continue;
            string valueText = v.JavaTrim();
            if ("streamable".Equals(attrText) || attrText.StartsWith("warning-", StringComparison.Ordinal))
                valueText = XsltNames.IsXsltTrue(valueText) ? "yes" : "no";
            else
                if ("use-accumulators".Equals(attrText))
                {
                    List<string> names = new();
                    foreach (var token in XsltNames.Tokenize(valueText))
                        names.Add(token.StartsWith("#", StringComparison.Ordinal) ? token : CreateGlobalContext().ResolveQName(el, token, false).EQName);
                    names.Sort(string.CompareOrdinal);
                    valueText = string.Join(" ", names);
                }
            object[]? prev = attrs.Get(attrText);
            if (prev != null)
            {
                int prevPrec = ((int?) prev[1]).Value;
                if (prevPrec > el.Precedence)
                    continue;
                if (prevPrec == el.Precedence && !prev[0].Equals(valueText))
                {
                    // A conflict, unless a declaration with higher precedence follows
                    prev[2] = el;
                    continue;
                }
            }
            attrs.Put(attrText, new object[] { valueText, (el.Precedence), null! });
            switch (attrText)
            {
                case "on-no-match" : mode.SetOnNoMatch(OnNoMatch.GetFromIDOrNull(valueText)!.Value);
break;
                case "on-multiple-match" : mode.SetFailOnMultipleMatch("fail".Equals(valueText));
break;
                case "warning-on-no-match" : mode.SetWarningOnNoMatch(XsltNames.IsXsltTrue(valueText));
break;
                case "warning-on-multiple-match" : mode.SetWarningOnMultipleMatch(XsltNames.IsXsltTrue(valueText));
break;
                case "visibility" : mode.SetVisibility(valueText);
break;
                case "typed" : mode.SetTyped(valueText);
break;
                case "streamable" : mode.SetStreamable(XsltNames.IsXsltTrue(valueText));
break;
                default :
                {
                    // use-accumulators has no effect here
                }
break;
            }
        }
    }

    /// <summary>
    /// Compile an xsl:template (XSLT 3.0 sections 6 and 10.1): the match pattern
    /// with the pattern function checks, the modes (<code>#all</code>,
    /// <code>#default</code>, <code>#unnamed</code> or names; the default mode
    /// without a mode attribute), the priority, the result type, an optional
    /// xsl:context-item, the parameters and the body. In a schema-aware
    /// stylesheet the pattern is rewritten for a mode with
    /// <code>typed="strict"</code> or <code>"lax"</code> (section 6.6.3; strict
    /// wins if any of the modes is strict). An overriding named template keeps
    /// the overridden one reachable under a fresh xsl:original name. The
    /// template is added to the stylesheet; a named template is also registered
    /// by name if it has the highest import precedence so far. A second named
    /// template with the same name and import precedence is noted in
    /// .m_aDuplicateTemplates: XTSE0660 is raised once all templates are
    /// compiled, unless one with a higher precedence exists.
    /// </summary>
    private void CompileTemplate(XslElement el)
    {
        CompileContext global = CreateGlobalContext();
        CompiledPattern? pattern = null;
        string? matchText = el.GetAttr("match");
        if (matchText != null)
            pattern = CompileCheckedPattern(global, el, matchText);
        XdmQName? name = global.ResolveQNameAttr(el, "name", false);
        List<XdmQName> modes = new();
        bool allModes = false;
        string? modeText = el.GetAttr("mode");
        if (modeText == null)
            modes.Add(GetDefaultMode(el));
        else
            foreach (var token in XsltNames.Tokenize(modeText))
                switch (token)
                {
                    case "#all" : allModes = true;
break;
                    case "#default" : modes.Add(GetDefaultMode(el));
break;
                    case "#unnamed" : modes.Add(Mode.Unnamed);
break;
                    default : modes.Add(global.ResolveQName(el, token, false));
break;
                }
        foreach (var mode in modes)
            this.stylesheet!.GetOrCreateMode(mode);
        if (pattern != null && this.stylesheet!.IsSchemaAware)
        {
            // Schema-aware: in a mode with typed="strict" or "lax", an element name
            // in the first step of the pattern names an element declaration
            bool? strict = null;
            foreach (var mode in modes)
            {
                string? typed = this.stylesheet.GetMode(mode)!.Typed;
                if ("strict".Equals(typed))
                    strict = true;
                else
                    if ("lax".Equals(typed) && strict == null)
                        strict = false;
            }
            if (strict != null)
                try
                {
                    pattern = new CompiledPattern(XsltPatternParser.RewriteForTypedMode(pattern.Pattern, this.stylesheet.SchemaSet!, strict.Value), pattern.StaticContext);
                }
                catch (XPathException ex)
                {
                    throw XsltException.At(el, ex.Code, ex.Message);
                }
        }
        double? priority = null;
        string? priorityText = el.GetAttr("priority");
        if (priorityText != null)
        {
            string s = priorityText.JavaTrim();
            if (!XsltNames.IsDecimalLexical(s))
                throw XsltException.At(el, "XTSE0530", "priority='" + priorityText + "' is not a valid number");
            priority = double.Parse(s, CultureInfo.InvariantCulture);
        }
        string? asText = el.GetAttr("as");
        Template template = new Template(el, pattern, name, modes, allModes, priority, asText == null ? null : global.CompileSequenceType(el, asText));
        List<XslElement> contextItems = el.GetXslChildren("context-item");
        if (contextItems.Count > 1)
            throw XsltException.At(contextItems.Get(1), "XTSE0010", "Only one xsl:context-item is allowed");
        if (contextItems.IsNotEmpty)
        {
            XslElement ci = contextItems[0];
            AbstractXslNode? first = null;
            foreach (var node in el.Children)
                if (node is XslElement || !((XslText)node).IsWhitespaceOnly)
                {
                    first = node;
                    break;
                }
            if (first != ci)
                throw XsltException.At(ci, "XTSE0010", "xsl:context-item must be the first child of xsl:template");
            string useText = ci.GetAttr("use") == null ? "optional" : ci.GetAttr("use")!.JavaTrim();
            if (!"required".Equals(useText) && !"optional".Equals(useText) && !"absent".Equals(useText))
                throw XsltException.At(ci, "XTSE0020", "use='" + useText + "' is not allowed on xsl:context-item");
            if ("absent".Equals(useText) && ci.HasAttr("as"))
                throw XsltException.At(ci, "XTSE3088", "use='absent' cannot be combined with an as attribute");
            // A template rule always has a context item
            if (name == null && "absent".Equals(useText))
                throw XsltException.At(ci, "XTSE0020", "use='absent' is not allowed on xsl:context-item of a template without a name");
            string? cIAs = ci.GetAttr("as");
            template.SetContextItem(new Template.ContextItemDecl(cIAs == null ? null : global.CompileSequenceType(ci, cIAs), useText));
        }
        // Only for IXsltExecutable.explain: the expressions of the parameters and the body
        List<XPathExpr>? explainExprs = this.options.IsExplainBodies ? new() : null;
        if (explainExprs != null)
            this.exprCollectors.Add(explainExprs);
        try
        {
            CompileContext ctx = global;
            foreach (var paramEl in el.GetXslChildren("param"))
            {
                VariableDef param = ctx.CompileVariable(paramEl, VariableKind.TemplateParam);
                template.AddParam(param);
                ctx = ctx.WithVariable(param.Name);
                param.SetSlot(ctx.GetVariableSlotOrThrow(param.Name));
            }
            if (name != null && PackageModel.IsOverride(el))
            {
                // xsl:call-template name="xsl:original" calls the overridden template
                Template? original = this.stylesheet!.GetNamedTemplate(name);
                if (original != null)
                    this.stylesheet.NamedTemplates().Put(CreateOriginalName(el), original);
            }
            template.SetBody(ctx.CompileContent(el));
        }
        finally
        {
            if (explainExprs != null)
                this.exprCollectors.RemoveLastOrNull();
        }
        if (explainExprs != null)
            this.stylesheet!.AddExplainBody(el, explainExprs);
        this.stylesheet!.AddTemplate(template);
        if (name != null)
        {
            int? prev = this.namedTemplatePrecedence.Get(name);
            bool duplicate = prev != null && prev.Value == el.Precedence;
            this.duplicateTemplates.Add(name, el, duplicate ? "Duplicate named template " + name.EQName : null);
            if (prev == null || prev.Value < el.Precedence)
            {
                this.namedTemplatePrecedence.Put(name, (el.Precedence));
                this.stylesheet.NamedTemplates().Put(name, template);
            }
        }
    }

    /// <summary>
    /// Compile a simplified stylesheet module (XSLT 3.0 section 3.8): the
    /// literal result element at the root becomes the body of a template rule
    /// matching <code>/</code> in the unnamed mode.
    /// </summary>
    private void CompileSimplifiedTemplate(XslElement el)
    {
        CompileContext global = CreateGlobalContext();
        CompiledPattern pattern = global.CompilePattern(el, "/");
        Template template = new Template(el, pattern, null, [Mode.Unnamed], false, null, null);
        this.stylesheet!.GetOrCreateMode(Mode.Unnamed);
        IInstruction? instr = global.CompileInstruction(el);
        List<IInstruction> list = new();
        if (instr != null)
            list.Add(instr);
        template.SetBody(new SequenceConstructor(el, list));
        this.stylesheet.AddTemplate(template);
    }

    /// <summary>
    /// A cheap, conservative test whether a declaration may refer to
    /// xsl:original: some attribute value of the element or of a descendant
    /// element contains the text <code>original</code>. Text content is not
    /// inspected. Iterative, so deep trees cannot overflow the stack.
    /// </summary>
    private static bool MentionsOriginal(XslElement el)
    {
        List<XslElement> stack = [el];
        while (stack.IsNotEmpty)
        {
            XslElement cur = stack.RemoveLast();
            foreach (var valueText in cur.AllAttributes.Values)
                if (valueText.Contains("original"))
                    return true;
            foreach (var child in cur.Children)
                if (child is XslElement childEl)
                    stack.Add(childEl);
        }
        return false;
    }


    private VariableDef? GetOwnGlobal(PackageUnit unit, XdmQName name)
    {
        VariableDef? ret = null;
        foreach (var var in this.allGlobals)
            if (var.Name.Equals(name) &&
                this.packages!.GetUnit(var.Element) == unit &&
                (ret == null || var.Element.Precedence >= ret.Element.Precedence))
                ret = var;
        return ret;
    }

    /// <summary>
    /// The declaration of a global variable a package sees looking down its
    /// xsl:use-package dependencies: its own declaration if there is one, else
    /// the first found depth first in the used packages, in the order of the
    /// xsl:use-package elements. The recursion stops once it is deeper than the
    /// number of packages, so a cycle cannot loop.
    /// </summary>
    private VariableDef? GetGlobalViewDown(PackageUnit unit, XdmQName name, int depth)
    {
        VariableDef? ret = GetOwnGlobal(unit, name);
        if (ret != null || depth > packages!.Units.Count)
            return ret;
        foreach (var use in unit.Uses())
        {
            VariableDef? sub = GetGlobalViewDown(use.Used, name, depth + 1);
            if (sub != null)
                return sub;
        }
        return null;
    }

    /// <summary>
    /// With several packages, a package may see another declaration of a global
    /// variable than the one with the highest import precedence: its own
    /// override when two packages override one used package differently, or the
    /// declaration of the package it uses when two used packages declare the same
    /// name. For every name declared more than once, each package's view is the
    /// one found by the import precedence,
    /// replaced by a declaration in an xsl:override of the xsl:use-package
    /// chain above it (the outermost user wins). A view that differs from the
    /// winning global is stored in the stylesheet's package globals.
    /// </summary>
    private void ComputePackageGlobals()
    {
        Dictionary<PackageUnit, PackageUnit.Use> users = new();
        Dictionary<PackageUnit.Use, PackageUnit> userUnits = new();
        foreach (var unit in this.packages!.Units)
            foreach (var use in unit.Uses())
            {
                users.Put(use.Used, use);
                userUnits.Put(use, unit);
            }
        HashSet<XdmQName> names = new();
        HashSet<XdmQName> multi = new();
        foreach (var var in this.allGlobals)
            if (!names.Add(var.Name))
                multi.Add(var.Name);
        foreach (var name in multi)
        {
            VariableDef? winner = this.stylesheet!.Globals().Get(name);
            foreach (var unit in this.packages.Units)
            {
                VariableDef? view = GetGlobalViewDown(unit, name, 0);
                // An override by a using package replaces the declaration
                PackageUnit? cur = unit;
                int guard = 0;
                while (users.ContainsKey(cur!) && guard++ < this.packages.Units.Count)
                {
                    PackageUnit.Use? use = users.Get(cur!);
                    foreach (var @override in use!.Element.GetXslChildren("override"))
                        foreach (var var in this.allGlobals)
                            if (var.Name.Equals(name) && var.Element.Parent == @override)
                                view = var;
                    cur = userUnits.Get(use);
                }
                if (view != null && view != winner)
                    this.stylesheet.PackageGlobals().ComputeIfAbsent(unit, k => new()).Put(name, view);
            }
        }
    }

    /// <summary>
    /// Compile a global xsl:variable or xsl:param (XSLT 3.0 section 9.5). The
    /// variable does not see itself. An overriding declaration that may mention
    /// xsl:original (see ._mentionsOriginal(XslElement)) gets
    /// <code>$xsl:original</code> bound to the previously compiled declaration of
    /// the same name, recorded as its original variable (section 3.5.3.4). Every
    /// compiled declaration is kept for the per-package views; it becomes the
    /// stylesheet's global binding if its import precedence is the highest for
    /// the name.
    /// </summary>
    private void CompileGlobal(XslElement el, bool paramFlag)
    {
        XdmQName ownName = CreateGlobalContext().ResolveQName(el, el.GetAttr("name")!, false);
        CompileContext ctx = CreateGlobalContext().WithoutGlobalVariable(ownName);
        // Only bound if it may be referenced: evaluating it could fail (an
        // abstract variable has no value)
        VariableDef? original = PackageModel.IsOverride(el) && MentionsOriginal(el) ? lastGlobals.Get(ownName) : null;
        if (original != null)
            ctx = ctx.WithVariable(XslOriginal);
        VariableDef var = ctx.CompileVariable(el, paramFlag ? VariableKind.GlobalParam : VariableKind.GlobalVariable);
        if (original != null)
        {
            this.stylesheet!.OriginalVariables().Put(var, original);
            this.stylesheet.OriginalVariableSlots().Put(var, ctx.GetVariableSlotOrThrow(XslOriginal));
        }
        this.lastGlobals.Put(ownName, var);
        this.allGlobals.Add(var);
        int? winner = this.globalPrecedences.Get(var.Name);
        if (winner != null && winner.Value == el.Precedence)
            this.stylesheet!.Globals().Put(var.Name, var);
    }

    /// <summary>
    /// Compile an xsl:key declaration (XSLT 3.0 section 20.2.1): the match
    /// pattern with the pattern function checks, the key value from either the
    /// use attribute or the content, the effective collation (the collation
    /// attribute resolved against the static base URI, else the default
    /// collation), the composite flag and whether the declaration is processed
    /// with XSLT 1.0 behaviour (section 20.2.2). Several declarations of one key
    /// are added side by side; only those of the same package are compared.
    /// </summary>
    private void CompileKey(XslElement el)
    {
        CompileContext ctx = CreateGlobalContext();
        XdmQName name = ctx.ResolveQName(el, el.GetAttr("name")!, false);
        CompiledPattern match = CompileCheckedPattern(ctx, el, el.GetAttr("match")!);
        bool content = HasContent(el);
        XPathExpr? use = null;
        SequenceConstructor? body = null;
        if (el.HasAttr("use"))
        {
            if (content)
                throw XsltException.At(el, "XTSE1205", "xsl:key has both a use attribute and content");
            use = ctx.CompileExpression(el, "use", el.GetAttr("use")!);
        }
        else
        {
            if (!content)
                throw XsltException.At(el, "XTSE1205", "xsl:key requires a use attribute or content");
            body = ctx.CompileContent(el);
        }
        string collation;
        if (el.HasAttr("collation"))
        {
            collation = CollationRegistry.ResolveUri(el.GetAttr("collation")!.JavaTrim(), el.StaticBaseUri);
            if (CollationRegistry.GetCollation(collation) == null)
                throw XsltException.At(el, "XTSE1210", "The collation '" + collation + "' of xsl:key is not supported");
        }
        else
            collation = StaticContexts.GetDefaultCollation(el);
        bool composite = XsltNames.IsXsltTrue(el.GetAttr("composite"));
        List<KeyDefinition>? prev = this.stylesheet!.GetKey(name);
        if (prev != null)
            foreach (var other in prev)
            {
                if (this.packages!.GetUnit(other.Element) != this.packages.GetUnit(el))
                    continue;
                if (!other.Collation.Equals(collation))
                    throw XsltException.At(el, "XTSE1220", "The declarations of key " + name.EQName + " use different collations");
                if (other.IsComposite != composite)
                    throw XsltException.At(el, "XTSE1222", "The declarations of key " + name.EQName + " differ in composite");
            }
        this.stylesheet.AddKey(new KeyDefinition(el, name, match, use, body, composite, collation, IsXslt10Behaviour(el)));
    }

    /// <summary>
    /// Read the serialization parameter document named by the parameter-document
    /// attribute of an xsl:output (XSLT 3.0 section 26, Serialization 3.1
    /// section 3.1) at compile time. The URI is resolved against an absolute
    /// static base URI and loaded through the configured resolver, else a
    /// FileResourceResolver. Each child element of the document element
    /// in the output namespace contributes its <code>value</code> attribute under
    /// its local name; <code>output:use-character-maps</code> adds its
    /// <code>output:character-map</code> entries as inline character mappings.
    /// The document element must be <code>output:serialization-parameters</code>.
    /// Nothing happens without the attribute.
    /// </summary>
    private void ReadParameterDocument(XslElement el, Dictionary<string, string> attrs, OutputDefinition def)
    {
        string? href = el.GetAttr("parameter-document");
        if (href == null)
            return;
        string? @base = el.StaticBaseUri;
        string uri = href.JavaTrim();
        try
        {
            if (@base != null && FnUri.IsAbsoluteUri(@base))
                uri = FnUri.ResolveUri(uri, @base);
        }
        catch (XPathException)
        {
            throw XsltException.At(el, "XTSE0020", "Invalid parameter-document URI '" + href + "'");
        }
        IResourceResolver resolver = this.options.Resolver != null ? options.Resolver
            : new FileResourceResolver(this.options.IsLoadExternalEntities);
        IXdmNode? doc;
        try
        {
            doc = resolver.ResolveDocument(ResourceUri.Of(uri, href.JavaTrim(), @base));
        }
        catch (XPathException ex)
        {
            // A resolver that fails (e.g. one that refuses the URI): not
            // retrievable either, with its reason
            throw XsltException.At(el, "XTSE0020", "The parameter document '" + uri + "' cannot be retrieved: " + ex.Message, ex);
        }
        if (doc == null)
            throw XsltException.At(el, "XTSE0020", "The parameter document '" + uri + "' cannot be retrieved");
        IXdmNode? root = null;
        for (int i = 0; i < doc.ChildCount; ++i)
            if (doc.GetChildAtIndex(i).IsElement)
                root = doc.GetChildAtIndex(i);
        if (root == null ||
            !SerializationParams.NsOutput.Equals(root.Name!.NamespaceUri) ||
            !"serialization-parameters".Equals(root.Name.LocalName))
            throw XsltException.At(el, "SEPM0017", "'" + uri + "' is not a serialization parameter document");
        for (int i = 0; i < root.ChildCount; ++i)
        {
            IXdmNode param = root.GetChildAtIndex(i);
            if (!param.IsElement || !SerializationParams.NsOutput.Equals(param.Name!.NamespaceUri))
                continue;
            if ("use-character-maps".Equals(param.Name.LocalName))
            {
                for (int j = 0; j < param.ChildCount; ++j)
                {
                    IXdmNode map = param.GetChildAtIndex(j);
                    IXdmNode? @char = map.IsElement ? map.GetAttribute("", "character") : null;
                    IXdmNode? @string = map.IsElement ? map.GetAttribute("", "map-string") : null;
                    // An invalid parameter document is a serialization error (XSLT 3.0
                    // section 26.1, Serialization 3.1 section 3.1)
                    if (@char != null && Arith.CodePointCount(@char.Value!) != 1)
                        throw XsltException.At(el, "SEPM0017", "output:character-map/@character must be a single character");
                    if (@char != null && @string != null)
                        def.AddInlineCharacterMapping(Arith.CodePointAt(@char.Value!, 0), @string.Value!);
                }
                continue;
            }
            IXdmNode? value = param.GetAttribute("", "value");
            if (value != null)
                attrs.Put(param.Name.LocalName, value.Value!);
        }
    }

    /// <summary>
    /// Merge an xsl:output declaration into its output definition (XSLT 3.0
    /// section 26): the named one (package qualified) or, for an unnamed
    /// declaration of the principal package, the principal output definition. An
    /// unnamed declaration in a used package is ignored. The parameters from a
    /// parameter document take precedence over the attributes (XSLT 3.0 section
    /// 26.1); the merge by import precedence is done by
    /// ICommonsMap); its
    /// conflicts are checked once all declarations are compiled.
    /// </summary>
    private void CompileOutput(XslElement el)
    {
        Dictionary<string, string> attrs = new();
        string? nameText = el.GetAttr("name");
        // Only the unnamed xsl:output of the principal package describes the
        // principal result; named outputs are local to a package
        if (nameText == null && !this.packages!.IsInPrincipal(el))
            return;
        OutputDefinition def = nameText != null ? stylesheet!.GetOrCreateNamedOutput(PackageModel.Qualify(el, CreateGlobalContext().ResolveQName(el, nameText, false)))
                                                                                                : this.stylesheet!.Output;
        foreach (var attrText in OutputDefinition.Attributes)
        {
            string? v = el.GetAttr(attrText);
            if (v != null)
                attrs.Put(attrText, v);
        }
        ReadParameterDocument(el, attrs, def);
        def.Merge(el, el.Precedence, attrs);
        this.mergedOutputs.Add(def);
    }

    /// <summary>
    /// Add the whitespace stripping rules of an xsl:strip-space or
    /// xsl:preserve-space declaration (XSLT 3.0 section 4.4.2), one per name test
    /// in the elements attribute: <code>*</code>, <code>*:local</code>,
    /// <code>prefix:*</code>, <code>Q{uri}*</code> or an EQName. An unprefixed
    /// name is put into the namespace of an inherited xpath-default-namespace
    /// (section 5.1.2). Each rule carries the declaration's import precedence.
    /// </summary>
    private void CompileSpace(XslElement el, bool strip)
    {
        string? xpathDefault = el.GetInheritedStandardAttr("xpath-default-namespace");
        foreach (var token in XsltNames.Tokenize(el.GetAttr("elements")!))
        {
            SpaceRules.Rule rule;
            if ("*".Equals(token))
                rule = new SpaceRules.Rule("", "", true, true, strip, el.Precedence);
            else
                if (token.StartsWith("*:", StringComparison.Ordinal))
                {
                    if (!XsltNames.IsNCName(token[2..]))
                        throw XsltException.At(el, "XTSE0010", "'" + token + "' is not a valid name test");
                    rule = new SpaceRules.Rule("", token[2..], true, false, strip, el.Precedence);
                }
                else
                    if (token.EndsWith(":*", StringComparison.Ordinal) && !token.StartsWith("Q{", StringComparison.Ordinal))
                    {
                        string? uri = el.LookupNamespaceUri(token[..^2]);
                        if (uri == null)
                            throw XsltException.At(el, "XTSE0280", "The prefix of '" + token + "' is not bound");
                        rule = new SpaceRules.Rule(uri, "", false, true, strip, el.Precedence);
                    }
                    else
                        if (token.StartsWith("Q{", StringComparison.Ordinal) && token.EndsWith("}*", StringComparison.Ordinal))
                            rule = new SpaceRules.Rule(token[2..^2], "", false, true, strip, el.Precedence);
                        else
                        {
                            XdmQName name = CreateGlobalContext().ResolveQName(el, token, false);
                            if (!name.HasPrefix && !token.StartsWith("Q{", StringComparison.Ordinal) && xpathDefault != null)
                                name = new XdmQName(xpathDefault.JavaTrim(), name.LocalName);
                            rule = new SpaceRules.Rule(name.NamespaceUri, name.LocalName, false, false, strip, el.Precedence);
                        }
            foreach (var other in this.stylesheet!.SpaceRules.Rules())
                if (other.Strip != strip &&
                    other.Precedence == rule.Precedence &&
                    other.NamespaceUri.Equals(rule.NamespaceUri) &&
                    other.LocalName.Equals(rule.LocalName) &&
                    other.AnyNamespace == rule.AnyNamespace &&
                    other.AnyLocalName == rule.AnyLocalName)
                    throw XsltException.At(el, "XTSE0270", "Conflicting xsl:strip-space and xsl:preserve-space for '" + token + "'");
            this.stylesheet.SpaceRules.AddRule(rule);
        }
    }

    /// <summary>
    /// Compile an xsl:attribute-set declaration (XSLT 3.0 section 10.2) and add
    /// it as one more declaration of the attribute set with its (possibly
    /// package-local) name. The names in use-attribute-sets are mapped for
    /// xsl:original and package-local sets and registered for the checks at the
    /// end. An overriding declaration first moves all previous declarations of
    /// the name to a fresh xsl:original name (section 3.5.3.4), so that it
    /// replaces them instead of being merged with them.
    /// </summary>
    private void CompileAttributeSet(XslElement el)
    {
        CompileContext ctx = CreateGlobalContext();
        XdmQName name = MapAttributeSetName(el, ctx.ResolveQName(el, el.GetAttr("name")!, false));
        if (PackageModel.IsOverride(el))
        {
            // An overriding attribute set replaces the overridden one, which stays
            // reachable as xsl:original
            this.stylesheet!.AttributeSets().Remove(name, out var original);
            if (original != null)
            {
                XdmQName originalName = CreateOriginalName(el);
                AttributeSet renamed = new AttributeSet(originalName);
                renamed.Decls().AddAll(original.Decls());
                this.stylesheet.AttributeSets().Put(originalName, renamed);
            }
        }
        List<XdmQName> uses = new();
        string? usesText = el.GetAttr("use-attribute-sets");
        if (usesText != null)
            foreach (var token in XsltNames.Tokenize(usesText))
            {
                XdmQName use = MapAttributeSetName(el, MapOriginalName(el, ctx.ResolveQName(el, token, false)));
                uses.Add(use);
                RegisterAttributeSetRef(el, use);
            }
        SequenceConstructor body = ctx.CompileSequenceConstructor(el, el.Children);
        this.stylesheet!.AttributeSets().ComputeIfAbsent(name, n => new AttributeSet(n)).AddDecl(new AttributeSet.Decl(el, uses, body));
    }

    /// <summary>
    /// Apply an xsl:global-context-item declaration (XSLT 3.0 section 3.5.6). In
    /// a library package it is ignored unless it says
    /// <code>use="required"</code>. In the principal package it sets the
    /// stylesheet's global context item; all such declarations must agree in use
    /// and in the normalised required type.
    /// </summary>
    private void CompileGlobalContextItem(XslElement el)
    {
        string? asText = el.GetAttr("as");
        string useText = el.GetAttr("use") == null ? "optional" : el.GetAttr("use")!.JavaTrim();
        if (!this.packages!.IsInPrincipal(el))
        {
            // A declaration in a library package is ignored, unless it requires a
            // context item, which a library package cannot be given
            if ("required".Equals(useText))
                throw XsltException.At(el, "XTTE0590", "A library package declares xsl:global-context-item use='required'");
            return;
        }
        CompiledStylesheet.GlobalContextItemDecl? prev = this.stylesheet!.GlobalContextItem;
        CompiledStylesheet.GlobalContextItemDecl @new = new CompiledStylesheet.GlobalContextItemDecl(asText == null ? null
            : CreateGlobalContext().CompileSequenceType(el, asText), useText);
        if (!this.globalContextItemModules.Add(el.Module))
            throw XsltException.At(el, "XTSE3087", "A stylesheet module may contain only one xsl:global-context-item");
        string? asNorm = @new.As == null ? null : SequenceTypeMatcher.GetAsString(@new.As);
        if (prev != null && (!prev.Use.Equals(@new.Use) || !Equals(globalContextItemAs, asNorm)))
            throw XsltException.At(el, "XTSE3087", "Conflicting xsl:global-context-item declarations");
        this.globalContextItemAs = asNorm;
        this.stylesheet.SetGlobalContextItem(@new);
    }

    /// <summary>
    /// Compile one top-level element by its kind. A non-XSLT element is the body
    /// of a simplified stylesheet if it is the root of a simplified module, else
    /// a user-defined data element that is ignored (XSLT 3.0 section 3.7.3).
    /// Static variables and parameters are compiled only if a static value was
    /// computed for them. Declarations already handled in the preparation
    /// (decimal-format, namespace-alias, mode) or by the loader (include,
    /// import) are skipped; xsl:import-schema was compiled before everything else
    /// by a schema-aware processor. xsl:expose of the principal package is kept
    /// for ExposeChecker. Other names are given to a registered
    /// DeclarationCompiler.
    /// </summary>
    private void CompileDeclaration(XslElement el)
    {
        if (!el.IsInXslNamespace)
        {
            if (el.Module.IsSimplified && el == el.Module.Root)
                CompileSimplifiedTemplate(el);
            else
                if (el.Name.NamespaceUri.IsEmpty)
                    throw XsltException.At(el, "XTSE0130", "A top-level element must have a non-null namespace URI");
            return;
        }
        string local = el.LocalName;
        switch (local)
        {
            case "template" : CompileTemplate(el);
break;
            case "variable":
case "param" :
            {
                if (!XsltNames.IsXsltTrue(el.GetAttr("static")) || this.stylesheet!.StaticValues().ContainsKey(CreateGlobalContext().ResolveQName(el, el.GetAttr("name")!, false)))
                    CompileGlobal(el, "param".Equals(local));
            }
break;
            case "function" :
            {
                UserFunction? func = this.functionsByElement.Get(el);
                CompileContext ctx = CreateGlobalContext();
                foreach (var param in func!.Params)
                {
                    ctx = ctx.WithVariable(param.Name);
                    param.SetSlot(ctx.GetVariableSlotOrThrow(param.Name));
                }
                // The expressions of the body are collected for the decision whether the function is pure
                List<XPathExpr> exprs = new();
                CompileContext bodyCtx = ctx;
                func.SetBody(CompileCollecting(exprs, () => bodyCtx.CompileContent(el)));
                func.SetBodyExpressions(FunctionPurity.IsPureStructure(el) ? exprs : null);
                if (this.options.IsExplainBodies)
                    this.stylesheet!.AddExplainBody(el, exprs);
                this.stylesheet!.Functions().Add(func);
            }
break;
            case "key" : CompileKey(el);
break;
            case "output" : CompileOutput(el);
break;
            case "strip-space" : CompileSpace(el, true);
break;
            case "preserve-space" : CompileSpace(el, false);
break;
            case "attribute-set" : CompileAttributeSet(el);
break;
            case "global-context-item" : CompileGlobalContextItem(el);
break;
            case "decimal-format":
case "namespace-alias":
case "mode":
case "include":
case "import" :
            {
                // handled before
            }
break;
            case "expose" :
            {
                if (!el.Parent!.IsXsl("package"))
                    throw XsltException.At(el, "XTSE0010", "xsl:expose is only allowed in xsl:package");
                // The xsl:expose of a used package is applied by the package model
                if (this.packages!.IsInPrincipal(el))
                    this.exposes.Add(el);
            }
break;
            case "import-schema" :
            {
                // Compiled before all other declarations by a schema-aware processor
                if (!this.stylesheet!.IsSchemaAware)
                    throw XsltException.At(el, "XTSE1650", "xsl:import-schema requires a schema-aware processor");
            }
break;
            default :
            {
                DeclarationCompiler? compiler = this.registry.GetDeclarationCompiler(local);
                if (compiler != null)
                    compiler(CreateGlobalContext(), el);
                else
                    if (!el.IsForwardsCompatible)
                        throw XsltException.At(el, "XTSE0010", ElementValidator.TopLevelDeclarations.Contains(local) ? "xsl:" + local + " is not supported"
                            : "xsl:" + local + " is not allowed at the top level");
            }
break;
        }
    }

    /// <summary>
    /// Check the syntax of a package version (XSLT 3.0 section 3.5.1): one or
    /// more dot-separated non-empty runs of ASCII digits, optionally followed by
    /// hyphen-separated NCNames.
    /// </summary>
    private static bool IsPackageVersion(string s)
    {
        if (s.IsEmpty)
            return false;
        string[] parts = s.Split('-');
        foreach (var num in parts[0].Split('.'))
            if (num.IsEmpty || !num.All(c => c >= '0' && c <= '9'))
                return false;
        for (int i = 1; i < parts.Length; ++i)
            if (!XsltNames.IsNCName(parts[i]))
                return false;
        return true;
    }

    /// <summary>
    /// The check for <code>declared-modes="yes"</code> (XSLT 3.0 section
    /// 3.5.4.1): every mode named or implied (the default? mode) by a template
    /// rule or an xsl:apply-templates in the subtree must have an xsl:mode
    /// declaration. <code>#all</code> and <code>#current</code> name no
    /// particular mode. Recurses over the element children, so the depth follows
    /// the nesting of the stylesheet; it is limited to
    /// StylesheetLoader.MAX_DEPTH.
    /// </summary>
    private void CheckDeclaredModesRecursive(XslElement el, int depth)
    {
        if (depth >= StylesheetLoader.MaxDepth)
            throw XsltException.At(el, "XPDY0130", "The stylesheet is nested more than " + StylesheetLoader.MaxDepth + " levels deep");
        bool templateRule = el.IsXsl("template") && el.HasAttr("match");
        if (templateRule || el.IsXsl("apply-templates"))
        {
            List<XdmQName> refs = new();
            string? modeText = el.GetAttr("mode");
            if (modeText == null)
                refs.Add(GetDefaultMode(el));
            else
                foreach (var token in XsltNames.Tokenize(modeText))
                    switch (token)
                    {
                        case "#all":
case "#current" :
                        {
                            // no particular mode
                        }
break;
                        case "#unnamed" : refs.Add(Mode.Unnamed);
break;
                        case "#default" : refs.Add(GetDefaultMode(el));
break;
                        default : refs.Add(CreateGlobalContext().ResolveQName(el, token, false));
break;
                    }
            foreach (var @ref in refs)
            {
                Mode mode = this.stylesheet!.GetMode(@ref)!;
                if (mode == null || mode.Declaration == null)
                    throw XsltException.At(el, "XTSE3085", "The mode " + (Mode.Unnamed.Equals(@ref) ? "#unnamed" : @ref.EQName) + " is not declared by an xsl:mode declaration");
            }
        }
        foreach (var child in el.ElementChildren)
            CheckDeclaredModesRecursive(child, depth + 1);
    }

    /// <summary>
    /// Checks that apply only when the root of a package is an xsl:package: the
    /// syntax of package-version (XTSE0020), the boolean declared-modes
    /// (XTSE0020) and, unless declared-modes is false, that all modes used are
    /// declared (XTSE3085) in all modules of the package.
    /// </summary>
    private void CheckPackage(XslElement root, List<XslModule> modules)
    {
        string? version = root.GetAttr("package-version");
        if (version != null && !IsPackageVersion(version))
            throw XsltException.At(root, "XTSE0020", "package-version='" + version + "' is not a valid package version");
        string? declared = root.GetAttr("declared-modes");
        if (declared != null && !XsltNames.IsXsltBooleanLexical(declared))
            throw XsltException.At(root, "XTSE0020", "declared-modes='" + declared + "' is not a boolean");
        if (declared == null || XsltNames.IsXsltTrue(declared))
            foreach (var module in modules)
                if (module.Root != null)
                    CheckDeclaredModesRecursive(module.Root, 0);
    }

    /// <summary>
    /// Distribute the template rules over the modes (XSLT 3.0 section 6.4). The
    /// unnamed mode and the default mode always exist. A template with an
    /// explicit priority yields one rule; without one, each alternative of a
    /// union pattern becomes its own rule with its default priority (section
    /// 6.5). Every rule gets the next declaration order number. A template for
    /// <code>#all</code> goes into every mode known at this point, otherwise into
    /// its listed modes. Finally the rules of every mode are sorted.
    /// </summary>
    private void BuildModes()
    {
        this.stylesheet!.GetOrCreateMode(Mode.Unnamed);
        this.stylesheet.GetOrCreateMode(this.stylesheet.DefaultModeName);
        foreach (var template in this.stylesheet.Templates())
        {
            CompiledPattern? pattern = template.Pattern;
            if (pattern == null)
                continue;
            List<TemplateRule> rules = new();
            if (template.Priority != null)
                rules.Add(new TemplateRule(template, pattern, template.Priority.Value, this.order++));
            else
                foreach (var alt in pattern.Pattern.Alternatives)
                    rules.Add(new TemplateRule(template, new CompiledPattern(alt, pattern.StaticContext), alt.DefaultPriority, this.order++));
            if (template.IsAllModes)
            {
                foreach (var mode in this.stylesheet.Modes().Values)
                    foreach (var rule in rules)
                        mode.AddRule(rule);
            }
            else
                foreach (var modeName in template.Modes)
                    foreach (var rule in rules)
                        this.stylesheet.GetOrCreateMode(modeName).AddRule(rule);
        }
        foreach (var mode in this.stylesheet.Modes().Values)
            mode.SortRules();
    }

    /// <summary>
    /// Depth first search for an attribute set that uses itself, directly or
    /// indirectly, through use-attribute-sets (XTSE0720, XSLT 3.0 section 10.2).
    /// Unknown names are ignored here (XTSE0710 is checked separately). The
    /// recursion depth is the number of distinct attribute sets on one use
    /// chain, limited to StylesheetLoader.MAX_DEPTH.
    /// </summary>
    private void CheckAttributeSetCycleRecursive(XdmQName name, List<XdmQName> stack, HashSet<XdmQName> done)
    {
        if (done.Contains(name))
            return;
        AttributeSet? set = this.stylesheet!.GetAttributeSet(name);
        if (set == null)
            return;
        if (stack.Contains(name))
            throw XsltException.At(set.Decls()[0].Element, "XTSE0720", "The attribute set " + name.EQName + " uses itself");
        if (stack.Count >= StylesheetLoader.MaxDepth)
            throw XsltException.At(set.Decls()[0].Element, "XPDY0130", "The attribute sets use each other more than " + StylesheetLoader.MaxDepth + " levels deep");
        stack.Add(name);
        foreach (var decl in set.Decls())
            foreach (var use in decl.Uses)
                CheckAttributeSetCycleRecursive(use, stack, done);
        stack.RemoveLast();
        done.Add(name);
    }

    /// <summary>
    /// The checks across declarations once all are compiled. Each recorded
    /// xsl:call-template must find a named template not hidden from its package
    /// (XTSE0650), pass only non-tunnel parameters the template declares as
    /// non-tunnel (XTSE0680, unless the call is processed with XSLT 1.0
    /// behaviour) and supply all its required non-tunnel parameters
    /// (XTSE0690). Each use-attribute-sets reference must find a non-hidden
    /// attribute set (XTSE0710); a streamable attribute set may only use
    /// attribute sets all of whose declarations are streamable (XTSE0730). Then
    /// the declarations of every attribute set are sorted by import precedence
    /// and checked for cycles (XTSE0720).
    /// </summary>
    private void CheckReferences()
    {
        foreach (var @ref in this.callTemplateRefs)
        {
            Template? template = this.stylesheet!.GetNamedTemplate(@ref.Name);
            if (template == null || this.packages!.IsHidden(@ref.Element, PackageComponent.GetSymbolicName("template", @ref.Name, 0)))
                throw XsltException.At(@ref.Element, "XTSE0650", "No template named " + @ref.Name.EQName);
            foreach (var paramName in @ref.NonTunnelParams)
            {
                bool found = false;
                foreach (var param in template.Params)
                    if (param.Name.Equals(paramName) && !param.IsTunnel)
                        found = true;
                // Not an error for an xsl:call-template processed with XSLT 1.0
                // behaviour (XSLT 3.0 section 10.1.2)
                if (!found && !IsXslt10Behaviour(@ref.Element))
                    throw XsltException.At(@ref.Element, "XTSE0680", "The template " + @ref.Name.EQName + " has no parameter $" + paramName.EQName);
            }
            foreach (var param in template.Params)
                if (param.IsRequired && !param.IsTunnel && !@ref.NonTunnelParams.Contains(param.Name))
                    throw XsltException.At(@ref.Element, "XTSE0690", "The required parameter $" + param.Name.EQName + " is not supplied");
        }
        foreach (var @ref in this.attributeSetRefs)
            if (this.stylesheet!.GetAttributeSet(@ref.Name) == null ||
                this.packages!.IsHidden(@ref.Element, PackageComponent.GetSymbolicName("attribute-set", @ref.Name, 0)))
                throw XsltException.At(@ref.Element, "XTSE0710", "No attribute set named " + @ref.Name.EQName);
        // A streamable attribute set may only use streamable attribute sets
        // (XTSE0730)
        foreach (var @ref in this.attributeSetRefs)
            if (@ref.Element.IsXsl("attribute-set") && XsltNames.IsXsltTrue(@ref.Element.GetAttr("streamable")))
                foreach (var decl in this.stylesheet!.GetAttributeSet(@ref.Name)!.Decls())
                    if (!XsltNames.IsXsltTrue(decl.Element.GetAttr("streamable")))
                        throw XsltException.At(@ref.Element, "XTSE0730", "The streamable attribute set uses the attribute set " +
                            @ref.Name.EQName +
                                                                                                ", which is not declared streamable");
        // Circular attribute sets (XTSE0720)
        foreach (var set in this.stylesheet!.AttributeSets().Values)
        {
            Arith.StableSort(set.Decls(), (a, b) => a.Element.Precedence.CompareTo(b.Element.Precedence));
            List<XdmQName> stack = new();
            HashSet<XdmQName> done = new();
            CheckAttributeSetCycleRecursive(set.Name, stack, done);
        }
    }

    private static bool HasResultDocument(List<XslModule> modules)
    {
        foreach (var module in modules)
        {
            XslElement? root = module.Root;
            if (root == null)
                continue;
            Stack<XslElement> stack = new();
            stack.Push(root);
            while (!stack.IsEmpty)
            {
                XslElement el = stack.Pop();
                if (el.IsXsl("result-document"))
                    return true;
                foreach (var child in el.ElementChildren)
                    stack.Push(child);
            }
        }
        return false;
    }

    /// <summary>
    /// The whole compilation. In order:
    /// <ol>
    /// <li>Load the principal module and all included, imported and used
    /// modules (StylesheetLoader), arrange the declarations by import
    /// precedence (lowest first) and validate each module tree
    /// (ElementValidator); the input-type-annotations values of all
    /// modules must agree (XTSE0265). Analyse the package model.</li>
    /// <li>Create the stylesheet with the default function library plus the
    /// extension functions (and the streaming claim functions if claimed), the
    /// static values from the loader and the default mode.</li>
    /// <li>Preparation, so that expressions can refer to everything: in a
    /// schema-aware compilation the imported schemas first, then namespace
    /// aliases, global names, decimal formats (per package with several
    /// packages), stylesheet functions and modes (XTSE0545 for an unresolved
    /// conflict of mode attributes), then the per-package function libraries and
    /// package-local attribute sets.</li>
    /// <li>Compile every declaration, build the modes, the per-package views of
    /// globals and run the package checks; for a principal xsl:package also the
    /// abstract component checks, xsl:expose and the modes made private.</li>
    /// <li>The checks across declarations, the registered
    /// ICompileFinishers, and the streamability analysis if enabled (its
    /// verdicts are kept only with the streaming claim).</li>
    /// <li>Record whether any module has an xsl:result-document, and the host
    /// scope of the principal stylesheet element for
    /// IXsltExecutable.createStaticContext.</li>
    /// </ol>
    /// </summary>
    private CompiledStylesheet CompileImpl(IXdmNode source)
    {
        IXdmNode? rootSrc = source;
        if (source.IsDocument)
        {
            rootSrc = null;
            for (int i = 0; i < source.ChildCount; ++i)
                if (source.GetChildAtIndex(i).IsElement)
                {
                    rootSrc = source.GetChildAtIndex(i);
                    break;
                }
            if (rootSrc == null)
                throw new XsltException("XTSE0010", "The stylesheet has no document element", this.options.BaseUri, 0, 0);
        }
        StylesheetLoader loader = new StylesheetLoader(this.options);
        XslModule principal = loader.LoadModule(rootSrc, this.options.BaseUri, true);
        List<StylesheetLoader.Level> levels = loader.ArrangeByPrecedence(principal);
        string? inputTypeAnnotations = null;
        foreach (var module in loader.AllModules)
            if (module.Root != null)
            {
                ElementValidator.ValidateTree(module.Root, this.options.IsSchemaAware);
                string? s = module.Root.GetAttr("input-type-annotations");
                if (s != null && module.Root.IsInXslNamespace && !"unspecified".Equals(s.JavaTrim()))
                {
                    if (inputTypeAnnotations != null && !inputTypeAnnotations.Equals(s.JavaTrim()))
                        throw XsltException.At(module.Root, "XTSE0265", "Conflicting input-type-annotations values");
                    inputTypeAnnotations = s.JavaTrim();
                }
            }
        this.packages = loader.Packages;
        this.packages.Analyse();

        // The XSLT and stylesheet functions go into a child of the shared default library
        FunctionLibrary lib = FunctionLibrary.Default.CreateChild();
        this.registry.ContributeFunctions(lib);
        // The extension functions of this compilation only, after the global ones
        foreach (var contributor in this.options.FunctionContributors())
            contributor(lib);
        XsltFunctions.RegisterClaims(lib, this.options.IsStreamingClaim, this.options.IsBackwardsCompatibleClaim);
        this.stylesheet = new CompiledStylesheet(lib, principal);
        this.stylesheet.SetPackages(this.packages);
        this.stylesheet.Modules().AddAll(loader.AllModules);
        foreach (var entry in loader.StaticValues.EntrySet())
            this.stylesheet.StaticValues().Put(entry.Key, entry.Value);
        if (!principal.IsSimplified)
            this.stylesheet.SetDefaultModeName(GetDefaultMode(principal.Root!));

        // Preparation: everything expressions may refer to
        List<XslElement> all = new();
        foreach (var level in levels)
            all.AddAll(level.Declarations);
        if (this.options.IsSchemaAware)
        {
            // The in-scope schema definitions must exist before any expression is
            // compiled
            this.stylesheet.SetSchemaSet(SchemaImportCompiler.Compile(all, this.packages, this.options));
            // Further declarations for validation (XSLT 3.0 section 25.4.1.1)
            if (this.options.HostSchemas().Count > 0)
                this.stylesheet.HostSchemaSets = new HostSchemaSets(this.options.HostSchemas());
            this.stylesheet.SetStripInputTypeAnnotations("strip".Equals(inputTypeAnnotations));
        }
        List<XslElement> decimalFormats = new();
        Dictionary<Mode, Dictionary<string, object[]>> modeAttrs = new();
        foreach (var el in all)
            if (el.IsInXslNamespace)
                switch (el.LocalName)
                {
                    case "namespace-alias" : PrepareNamespaceAlias(el);
break;
                    case "decimal-format" : decimalFormats.Add(el);
break;
                    case "variable":
case "param" : PrepareGlobal(el);
break;
                    default :
                    {
                        // later
                    }
break;
                }
        this.duplicateAliases.Check("XTSE0810");
        this.duplicateGlobals.Check("XTSE0630");
        if (this.packages.IsMultiPackage)
        {
            foreach (var unit in this.packages.Units)
            {
                this.defaultDecimalFormat = null;
                this.decimalFormats.Clear();
                PrepareDecimalFormats(decimalFormats.GetAll(x => this.packages.GetUnit(x) == unit));
                this.decimalFormatsByUnit.Put(unit, new object[] { this.defaultDecimalFormat!, new Dictionary<XdmQName, FormatDecimalFormat>(this.decimalFormats) });
            }
            object[]? principalFormats = this.decimalFormatsByUnit.Get(this.packages.Principal);
            this.defaultDecimalFormat = (FormatDecimalFormat)principalFormats![0];
            this.decimalFormats.Clear();
        }
        else
            PrepareDecimalFormats(decimalFormats);
        foreach (var el in all)
            if (el.IsXsl("function"))
                PrepareFunction(el);
            else
                if (el.IsXsl("mode"))
                    PrepareMode(el, modeAttrs);
        this.duplicateFunctions.Check("XTSE0770");
        foreach (var entry in modeAttrs.EntrySet())
            foreach (var attr in entry.Value.EntrySet())
                if (attr.Value[2] != null)
                    throw XsltException.At((XslElement)attr.Value[2], "XTSE0545", "Conflicting xsl:mode/@" + attr.Key + " declarations for mode " + entry.Key);

        BuildPackageFunctionScopes();
        if (this.packages.IsMultiPackage)
            FindLocalAttributeSets(all);
        foreach (var el in all)
            CompileDeclaration(el);
        this.duplicateTemplates.Check("XTSE0660");
        foreach (var def in this.mergedOutputs)
            def.CheckConflicts();

        if (this.stylesheet.GetNamedTemplate(InitialTemplate) == null)
        {
            // nothing to do: xsl:initial-template is optional
        }
        BuildModes();
        if (this.packages.IsMultiPackage)
            ComputePackageGlobals();
        foreach (var unit in this.packages.Units)
            if (unit.Root != null && unit.Root.IsXsl("package"))
                CheckPackage(unit.Root, unit.Modules());
        if (principal.Root!.IsXsl("package"))
        {
            this.stylesheet.SetPackage(true);
            List<XslElement> roots = new();
            foreach (var module in this.packages.Principal.Modules())
                if (module.Root != null && !module.IsSimplified)
                    roots.Add(module.Root);
            PackageChecks.CheckOwnAbstract(roots);
            ExposeChecker.Check(CreateGlobalContext(), this.exposes);
            // A mode used only implicitly that xsl:expose makes private
            PackageChecks.Exposure? exposure = this.packages.GetExposure(principal.Root);
            if (exposure != null)
                foreach (var entry in exposure.ImplicitModes.EntrySet())
                    if ("private".Equals(entry.Value))
                        this.stylesheet.PrivateModes().Add(entry.Key);
        }
        CheckReferences();
        CompileContext global = CreateGlobalContext();
        foreach (var finisher in this.registry.AllCompileFinishers)
            finisher(global);
        // XTSE3430/XTSE3155: what the stylesheet declares streamable must be
        // guaranteed streamable (XSLT 3.0 section 19)
        if (this.streamabilityIndex != null)
        {
            var verdicts = XsltStreamability.Check(this, this.streamabilityIndex, this.options.IsEnforceStreamability);
            // Only a processor claiming streaming executes streamed
            if (this.options.IsStreamingClaim)
                this.stylesheet.SetStreamVerdicts(verdicts);
        }
        // Optimisation: computed once per stylesheet instead of per run; decides per run whether the
        // principal result can be drained
        this.stylesheet.SetHasResultDocument(HasResultDocument(this.stylesheet.Modules()));
        FreezeFunctionLibraries();
        // With all functions known: which are pure, so that the evaluator may keep their calls
        FunctionPurity.Decide(this.stylesheet.Functions());
        FunctionPurity.DecideInvariantVariables(this.localVariables);
        // For host expressions (IXsltExecutable.createStaticContext): the scope of
        // the principal stylesheet element
        XslElement root = principal.Root;
        if (root != null)
        {
            HashSet<XdmQName> variables = global.VariablesInScope;
            if (this.packages.IsMultiPackage)
                variables.RemoveIf(x => IsGlobalVariableHidden(root, x));
            this.stylesheet.SetHostScope(new CompiledStylesheet.HostScope(root, GetFunctionLibraryFor(root), new(variables), GetDefaultDecimalFormat(root), new(GetDecimalFormats(root))));
        }
        return this.stylesheet;
    }

    /// <summary>Compile a stylesheet.</summary>
    public static CompiledStylesheet Compile(IXdmNode source, XsltCompileOptions options)
    {
        if (options.IsSchemaAware && !XdmSchemaSupport.IsAvailable)
            throw new InvalidOperationException("A schema-aware stylesheet needs a schema processor: reference the NuGet package Xena.Xsd");
        return new StylesheetCompiler(options).CompileImpl(source);
    }
}
