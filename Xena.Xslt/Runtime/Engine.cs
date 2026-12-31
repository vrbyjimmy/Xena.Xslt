// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using System.Xml;
using Xena.XPath;
using Xena.XPath.Collation;
using Xena.XPath.Context;
using Xena.XPath.Eval;
using Xena.XPath.Fn;
using Xena.XPath.Ops;
using Xena.XPath.Pattern;
using Xena.XPath.Value;
using Xena.XPath.Xdm;
using Xena.Xslt;
using Xena.Xslt.Model;
using Xena.Xslt.Pkg;
using Xena.Xslt.Tree;

namespace Xena.Xslt.Runtime;

/// <summary>
/// The state of one transformation: global variables (evaluated on first use, XTDE0640 for circular
/// definitions), template rule selection and invocation, built-in template rules, keys, documents,
/// messages, secondary results and the execution budget (XPDY0130 when the number of instructions or
/// the nesting depth exceeds the limits).
/// </summary>
internal sealed class Engine
{
    /// <summary>The current output URI (fn:current-output-uri).</summary>
    public static readonly XsltStateKey<string> CurrentOutputUri = new("current-output-uri", XsltStateScope.ClearedInFunctions);

    /// <summary>
    /// Default maximum number of executed instructions, used when the request sets none (see
    /// <c>XsltTransformRequest.SetMaxSteps</c>).
    /// </summary>
    public const long DefaultMaxSteps = 20_000_000L;
    /// <summary>Default maximum nesting depth of templates and functions.</summary>
    public const int DefaultMaxDepth = 10_000;

    // NaN equals nothing: a unique key that is never searched for
    private static readonly object NanKey = new object();
    // The key indexes built from the name index of the document, for tests
    private static long KeyIndexesFromNames;
    // The key() calls that looked up the declarations, the index and the collation themselves, for tests
    private static long KeyFullLookups;

    /// <summary>
    /// Identifies one built key index: a key name, the root of the tree it indexes and, in a
    /// multi-package stylesheet, the package whose xsl:key declarations it uses (<code>null</code>
    /// otherwise).
    /// </summary>
    private sealed record KeyIndexId(XdmQName Name, IXdmNode Root, PackageUnit? Unit)
    {}

    /// <summary>
    /// A key name as written in a key() call, the static context it was resolved in and the resolved
    /// name (see StaticContext)).
    /// </summary>
    private sealed record KeyName(string Lexical, StaticContext StaticContext, XdmQName Name)
    {}

    /// <summary>
    /// One key lookup that succeeded (see IXdmNode)): the key
    /// name, the tree root, the static context of the caller (in a multi-package stylesheet, where it selects the package,
    /// <code>null</code> otherwise), the built index and the settings of the first declaration.
    /// </summary>
    private sealed record KeyLookup(XdmQName Name, IXdmNode Root, StaticContext? StaticContext, Dictionary<object, XdmSequence> Index, ICollation? Collation, bool Composite, bool AsStrings)
    {}

    private readonly CompiledStylesheet sheet;
    private readonly XsltTransformRequest request;
    private readonly DynamicContext rootDyn;
    private readonly DynamicContext patternDyn;
    // The pattern context with the static context of the last pattern matched (getPatternContext
    // (StaticContext))
    private DynamicContext? lastPatternDyn;
    private IXdmItem? globalContextItem;
    private bool globalVariablesWithoutFocus;
    private Dictionary<XdmQName, XdmSequence> globalValues = new();
    private readonly HashSet<XdmQName> globalsInProgress = new();
    private Dictionary<VariableDef, XdmSequence> originalValues = new();
    private readonly HashSet<VariableDef> originalsInProgress = new();
    // Per key: the nodes of each lookup key as a sequence in document order without duplicates
    private Dictionary<KeyIndexId, Dictionary<object, XdmSequence>> keyIndexes = new();
    private readonly HashSet<XdmQName> keysInProgress = new();
    private readonly List<XsltMessage> messages = new();
    private readonly List<XsltTransformResult.SecondaryResult> secondaryResults = new();
    private IXsltOutput? principalOutput;
    private OutputDefinition? principalOutputDefinition;
    private int principalSealedSize = -1;
    private Dictionary<object, object> runData = new();
    private readonly ExecutionBudget budget;
    // The trace listener of the request, null for none
    private readonly IXsltTraceListener? traceListener;
    // The trace listener if it wants instructions, null otherwise
    private readonly IXsltTraceListener? instructionTraceListener;
    // The trace listener if it wants pattern matches, expressions and global variables, null otherwise
    private readonly IXsltTraceListener? expressionTraceListener;
    // The source element with namespace declarations whose in-scope namespaces were copied last
    // (see copyInScopeNamespaces), null before the first one
    private IXdmNode? lastNamespaceSource;
    // The declarations the copies of m_aLastNamespaceSource and of the elements below it get, shared
    // by all of them
    private OrderedDictionary<string, string>? lastCopiedNamespaces;
    // The key names of the last two key() calls with another name, most recent first, null before
    private KeyName? recentKeyName0;
    private KeyName? recentKeyName1;
    // The lookups of the last two key() calls with another name or tree, most recent first, null before
    private KeyLookup? recentKeyLookup0;
    private KeyLookup? recentKeyLookup1;

    /// <summary>
    /// Set up the run-wide state of one transformation. The execution budget is the shared one of the
    /// request (a nested <code>fn:transform</code>) or a new one with the requested limits; a
    /// non-positive limit means the default, a maximum number of steps of
    /// XsltTransformRequest.UNLIMITED_STEPS means no step limit and a maximum depth of
    /// XsltTransformRequest<c>UnlimitedDepth</c> no depth limit. The dynamic context gets the
    /// function library of the stylesheet, the static base URI of the principal module, the current
    /// date/time and interrupt of the request, a resolver that applies xsl:strip-space to every
    /// document it returns, and this engine as resolver of global variables. Two contexts are derived
    /// from it: the root context, whose state always holds .CURRENT_OUTPUT_URI (the base
    /// output URI of the request, or the empty string) so that its absence marks temporary output
    /// state, and the pattern context with an empty state. The trace listener of the request is asked
    /// once whether it traces instructions and once whether it traces expressions.
    /// </summary>
    public Engine(CompiledStylesheet sheet, XsltTransformRequest request)
    {
        this.sheet = sheet;
        this.request = request;
        if (request.SharedBudget != null)
            this.budget = request.SharedBudget;
        else
            this.budget = new ExecutionBudget(request.MaxSteps > 0 ? request.MaxSteps : DefaultMaxSteps, request.MaxDepth > 0 ? request.MaxDepth : DefaultMaxDepth);
        this.traceListener = request.TraceListener;
        this.instructionTraceListener = this.traceListener != null && this.traceListener.IsTraceInstructions ? traceListener
            : null;
        this.expressionTraceListener = this.traceListener != null && this.traceListener.IsTraceExpressions ? traceListener
            : null;
        StaticContext sc = new StaticContext();
        sc.SetFunctionLibrary(sheet.FunctionLibrary);
        XslModule principal = sheet.PrincipalModule;
        if (principal.Root != null)
            sc.SetBaseUri(principal.Root.StaticBaseUri);
        DynamicContext dyn = new DynamicContext(sc);
        dyn.SetHost(this);
        if (request.CurrentDateTime != null)
            dyn.SetCurrentDateTime(request.CurrentDateTime.Value);
        dyn.SetInterrupt(request.Interrupt);
        dyn.SetResourceResolver(new StrippingResolver(this, request.Resolver));
        dyn.SetParseXmlEntityResolver(request.ParseXmlEntityResolver);
        dyn.SetContextGlobalVariableResolver((d, n) => this.ResolveGlobal(d, n)!);
        string? outputUri = request.BaseOutputUri;
        XsltState state = XsltState.Empty;
        // Always set, so that its absence marks temporary output state
        state = state.With(CurrentOutputUri, outputUri != null ? outputUri : "");
        this.rootDyn = dyn.WithHostState(state);
        this.patternDyn = dyn.WithHostState(XsltState.Empty);
    }

    /// <summary>
    /// A resolver that applies xsl:strip-space to the documents it returns, so that documents read by
    /// document() and fn:doc are stripped too.
    /// </summary>
    private sealed class StrippingResolver : IResourceResolver
    {
        private readonly Engine engine;
        private readonly IResourceResolver @delegate;

        internal StrippingResolver(Engine engine, IResourceResolver? @delegate)
        {
            this.engine = engine;
            this.@delegate = @delegate!;
        }

        public IXdmNode? ResolveDocument(ResourceUri uri)
        {
            IXdmNode? doc = this.@delegate == null ? null : this.@delegate.ResolveDocument(uri);
            return doc == null ? null : this.engine.StripWhitespace(doc);
        }

        /// <summary>
        /// A stylesheet module comes from the delegate as it is: xsl:strip-space of this stylesheet does
        /// not apply to it.
        /// </summary>
        public IXdmNode? ResolveStylesheetModule(ResourceUri uri)
        {
            return this.@delegate == null ? null : this.@delegate.ResolveStylesheetModule(uri);
        }

        public string? ResolveText(ResourceUri uri, string? encoding)
        {
            return this.@delegate == null ? null : this.@delegate.ResolveText(uri, encoding);
        }


        public IReadOnlyList<IXdmItem>? ResolveCollection(ResourceUri uri)
        {
            return this.@delegate == null ? null : this.@delegate.ResolveCollection(uri);
        }


        public IReadOnlyList<string>? ResolveUriCollection(ResourceUri uri)
        {
            return this.@delegate == null ? null : this.@delegate.ResolveUriCollection(uri);
        }
    }

    /// <summary>Get the compiled stylesheet this engine runs.</summary>
    public CompiledStylesheet Stylesheet => this.sheet;

    /// <summary>Get the request of this transformation.</summary>
    public XsltTransformRequest Request => this.request;

    /// <summary>Get the trace listener of the request.</summary>
    public IXsltTraceListener? TraceListener => this.traceListener;

    /// <summary>Get the trace listener for instructions.</summary>
    public IXsltTraceListener? InstructionTraceListener => this.instructionTraceListener;

    /// <summary>Get the trace listener for pattern matches, expressions and global variables.</summary>
    public IXsltTraceListener? ExpressionTraceListener => this.expressionTraceListener;

    /// <summary>
    /// Get the step count the trace listener measures with: the executed instructions of the
    /// execution budget (shared with the transformations started by <code>fn:transform</code>) plus
    /// the XPath steps of this run. Only the difference of two values is meaningful.
    /// </summary>
    public long TraceStepCount => this.budget.Steps + this.rootDyn.StepCount;

    /// <summary>Count one executed instruction.</summary>
    public void Step()
    {
        if (this.budget.Step())
            this.rootDyn.CheckInterrupt();
    }

    /// <summary>Enter a template or function invocation.</summary>
    public void EnterDepth()
    {
        this.budget.EnterDepth();
    }

    /// <summary>Leave a template or function invocation: the counterpart of <c>EnterDepth</c>.</summary>
    public void LeaveDepth()
    {
        this.budget.LeaveDepth();
    }

    /// <summary>Get the execution budget.</summary>
    public ExecutionBudget Budget => this.budget;

    /// <summary>Get the context patterns are matched in.</summary>
    public DynamicContext PatternContext => this.patternDyn;

    /// <summary>Get the pattern context for a static context.</summary>
    public DynamicContext GetPatternContext(StaticContext @static)
    {
        DynamicContext? last = this.lastPatternDyn;
        // Optimisation: the patterns of a stylesheet mostly have equivalent static contexts, so a match
        // creates no context
        if (last != null && last.StaticContext.IsRunTimeEquivalent(@static))
            return last;
        DynamicContext ret = this.patternDyn.WithStaticContext(@static);
        this.lastPatternDyn = ret;
        return ret;
    }

    /// <summary>Create the root context of the transformation.</summary>
    public XsltContext CreateRootContext()
    {
        return new XsltContext(this, this.rootDyn);
    }

    /// <summary>Get the global context item.</summary>
    public IXdmItem? GlobalContextItem => this.globalContextItem;

    /// <summary>
    /// Gets the principal source document given by its URI (<c>XsltTransformRequest.SetStreamedSourceUri</c>) when it is the
    /// initial match selection, streamed or read in full, or <c>null</c>.
    /// </summary>
    public IXdmNode? StreamedPrincipalSource { get; private set; }

    /// <summary>Set the principal source document given by its URI, see <see cref="StreamedPrincipalSource"/>.</summary>
    /// <param name="source">The document node.</param>
    public void SetStreamedPrincipalSource(IXdmNode source)
    {
        this.StreamedPrincipalSource = source;
    }

    /// <summary>Set the global context item.</summary>
    public void SetGlobalContextItem(IXdmItem? item)
    {
        this.globalContextItem = item;
    }

    /// <summary>
    /// Evaluate global variables (not parameters) without context item: the principal source is
    /// declared streamed and the initial mode is streamable, so a global variable cannot navigate the
    /// streamed document (go-xslt <code>streamedVarsNoFocus</code>, <code>streamable-116</code>).
    /// </summary>
    public void SetGlobalVariablesWithoutFocus(bool withoutFocus)
    {
        this.globalVariablesWithoutFocus = withoutFocus;
    }

    /// <summary>Per-run data of instruction families (accumulator values, ...).</summary>
    public T GetRunData<T>(object key, Func<T> factory)
    {
        return (T)this.runData.ComputeIfAbsent(key, k => factory()!);
    }

    /// <summary>
    /// Evaluate one global variable or parameter (XSLT 3.0 section 9.5), without caching. An abstract
    /// variable that was not overridden raises XTDE3052. The evaluation context has an empty XSLT
    /// state; the global context item is the focus (with no current item) unless it is absent, the
    /// declaration belongs to a used library package rather than the principal one, or it is a
    /// variable (not a parameter) while global variables are evaluated without focus (see
    /// <c>SetGlobalVariablesWithoutFocus</c>). A declaration in xsl:override sees the value
    /// of the declaration it overrides as <code>$xsl:original</code>. For a parameter the value
    /// supplied in the request is converted to the declared type; with no supplied value a required
    /// parameter raises XTDE0050 and any other falls back to its default (the select expression or
    /// content).
    /// </summary>
    private XdmSequence EvaluateGlobal(VariableDef def)
    {
        XdmQName name = def.Name;
        string? visibility = def.Element.GetAttr("visibility");
        if (visibility != null && "abstract".Equals(visibility.JavaTrim()))
            throw XsltException.At(def.Element, "XTDE3052", "The abstract variable $" + name.EQName + " was not overridden");
        XsltContext ctx = CreateRootContext().WithState(XsltState.Empty);
        // A global of a used library package has no global context item
        if (this.globalContextItem != null &&
            (!this.sheet.IsMultiPackage || this.sheet.Packages!.IsInPrincipal(def.Element)) &&
            !(this.globalVariablesWithoutFocus && def.Kind != VariableKind.GlobalParam))
        {
            // The global context item is the focus, but there is no current item
            ctx = new XsltContext(this, ctx.WithFocus(this.globalContextItem, 1, 1).DynamicContext.WithCurrentItem(null));
        }
        VariableDef? original = this.sheet.OriginalVariables().Get(def);
        if (original != null)
            ctx = ctx.WithSlotValue(this.sheet.OriginalVariableSlots().Get(def)!, GetOriginalValue(original));
        XdmSequence? value = null;
        if (def.Kind == VariableKind.GlobalParam)
        {
            XdmSequence? supplied = this.request.Params().Get(name);
            if (supplied != null)
                value = def.Convert(supplied, ctx);
            else
                if (def.IsRequired)
                    throw XsltException.At(def.Element, "XTDE0050", "No value was supplied for the required parameter $" + name.EQName);
        }
        if (value == null)
            value = def.Evaluate(ctx);
        return value;
    }

    /// <summary>
    /// Evaluate one global variable or parameter with ._evaluateGlobal(VariableDef). With an
    /// expression trace listener the evaluation is enclosed in its global variable enter and leave
    /// calls; the leave call also happens when the evaluation ends with an error.
    /// </summary>
    private XdmSequence ComputeGlobal(VariableDef def)
    {
        IXsltTraceListener? trace = this.expressionTraceListener;
        if (trace == null)
            return EvaluateGlobal(def);
        XslElement el = def.Element;
        XsltTraceVariable info = new XsltTraceVariable(def.Name, def.Kind == VariableKind.GlobalParam, el.Module.Uri, el.Line, el.Column);
        trace.OnGlobalVariableEnter(info);
        long start = TraceStepCount;
        try
        {
            return EvaluateGlobal(def);
        }
        finally
        {
            trace.OnGlobalVariableLeave(info, TraceStepCount - start);
        }
    }

    /// <summary>
    /// The value of a global declaration looked up as a declaration rather than by name: the
    /// overridden original seen as <code>$xsl:original</code>, or the declaration a package sees for a
    /// name. Cached per declaration (separately from the by-name cache of
    /// <c>GetGlobalValue</c>); a re-entrant request for the same declaration raises
    /// XTDE0640 (XSLT 3.0 section 9.11), and errors are located at the declaration.
    /// </summary>
    private XdmSequence GetOriginalValue(VariableDef def)
    {
        XdmSequence? known = this.originalValues.Get(def);
        if (known != null)
            return known;
        if (!this.originalsInProgress.Add(def))
            throw XsltException.At(def.Element, "XTDE0640", "Circular definition of the global variable $" + def.Name.EQName);
        try
        {
            XdmSequence ret = ComputeGlobal(def);
            this.originalValues.Put(def, ret);
            return ret;
        }
        catch (XPathException ex) when (XsltException.NeedsLocation(ex, def.Element))
        {
            throw XsltException.Locate(ex, def.Element);
        }
        finally
        {
            this.originalsInProgress.Remove(def);
        }
    }

    /// <summary>
    /// Resolve a global variable reference for the XPath evaluator. In a stylesheet with
    /// package-specific globals, the package of the referencing expression is found from its function
    /// library, and a declaration that package sees for the name wins. Otherwise the declaration with
    /// the highest import precedence applies: the compile-time value of a static variable or parameter
    /// is returned unless a non-static declaration of the same name is in effect, then an already
    /// computed value, then the value computed now.
    /// </summary>
    private XdmSequence? ResolveGlobal(DynamicContext dyn, XdmQName name)
    {
        if (this.sheet.PackageGlobals().IsNotEmpty)
        {
            PackageUnit unit = this.sheet.Packages!
                .GetUnitForScope(dyn.StaticContext.FunctionLibrary);
            Dictionary<XdmQName, VariableDef>? own = this.sheet.PackageGlobals().Get(unit);
            VariableDef? ownDef = own == null ? null : own.Get(name);
            if (ownDef != null)
                return GetOriginalValue(ownDef);
        }
        VariableDef? def = this.sheet.Globals().Get(name);
        // A non-static declaration with higher import precedence than a static
        // one of the same name is in effect at run time (static-027)
        XdmSequence? @static = this.sheet.StaticValues().Get(name);
        if (@static != null && (def == null || XsltNames.IsXsltTrue(def.Element.GetAttr("static"))))
            return @static;
        XdmSequence? known = this.globalValues.Get(name);
        if (known != null)
            return known;
        if (def == null)
            return null;
        return GetGlobalValue(def);
    }

    /// <summary>Get the value of a global variable or parameter.</summary>
    public XdmSequence GetGlobalValue(VariableDef def)
    {
        XdmQName name = def.Name;
        XdmSequence? known = this.globalValues.Get(name);
        if (known != null)
            return known;
        if (!this.globalsInProgress.Add(name))
            throw XsltException.At(def.Element, "XTDE0640", "Circular definition of the global variable $" + name.EQName);
        try
        {
            XdmSequence value = ComputeGlobal(def);
            this.globalValues.Put(name, value);
            return value;
        }
        catch (XPathException ex) when (XsltException.NeedsLocation(ex, def.Element))
        {
            throw XsltException.Locate(ex, def.Element);
        }
        finally
        {
            this.globalsInProgress.Remove(name);
        }
    }

    /// <summary>
    /// Evaluate all global parameters, so that missing required parameters and type errors are
    /// reported even if the parameter is never used.
    /// </summary>
    public void CheckGlobalParams()
    {
        foreach (var def in this.sheet.Globals().Values)
            if (def.Kind == VariableKind.GlobalParam && !this.sheet.StaticValues().ContainsKey(def.Name))
                if (def.IsRequired || this.request.Params().ContainsKey(def.Name))
                    GetGlobalValue(def);
    }

    /// <summary>
    /// Strip whitespace text nodes from a document according to xsl:strip-space/xsl:preserve-space
    /// (XSLT 3.0 section 4.4.2). Returns the same document if nothing is stripped.
    /// </summary>
    public IXdmNode StripWhitespace(IXdmNode doc)
    {
        SpaceRules rules = this.sheet.SpaceRules;
        if (rules.IsNoStripping)
            return doc;
        return WhitespaceStripper.Strip(doc, rules);
    }

    private static int GetFirstIndexFrom(int[] indexes, int start)
    {
        if (start == 0)
            return 0;
        int pos = Array.BinarySearch(indexes, start);
        return pos >= 0 ? pos : -pos - 1;
    }

    /// <summary>Describe a template for the trace listener.</summary>
    private static XsltTraceTemplate CreateTraceTemplate(Template template, TemplateRule? rule, Mode? mode)
    {
        XslElement el = template.Element;
        return new XsltTraceTemplate(rule != null ? rule.Pattern.Pattern.Source : null, mode != null ? mode.Name : null, template.Name, rule != null ? rule.Priority : double.NaN, el.Module.Uri, el.Line, el.Column);
    }

    /// <summary>
    /// Match the pattern of a template rule against an item. With an expression trace listener the
    /// match is enclosed in its pattern match enter and leave calls; the leave call also happens when
    /// the match ends with an error (then as not matched).
    /// </summary>
    private bool IsPatternMatch(TemplateRule rule, Mode mode, IXdmItem item, XsltContext ctx)
    {
        IXsltTraceListener? trace = this.expressionTraceListener;
        if (trace == null)
            return rule.Pattern.Matches(item, ctx);
        XsltTraceTemplate info = CreateTraceTemplate(rule.Template, rule, mode);
        trace.OnPatternMatchEnter(info, item);
        long start = TraceStepCount;
        bool matched = false;
        try
        {
            matched = rule.Pattern.Matches(item, ctx);
            return matched;
        }
        finally
        {
            trace.OnPatternMatchLeave(info, item, matched, TraceStepCount - start);
        }
    }

    /// <summary>
    /// Match the pattern of the rule at a position of a mode against an item, as
    /// XsltContext) does. A rule that the rule
    /// index marks as matched by node kind (<c>Mode.GetMatchedKindMask</c>) is answered from the
    /// kind of the item, unless an expression trace listener wants to see the match.
    /// </summary>
    private bool IsRulePatternMatch(Mode mode, int index, TemplateRule rule, IXdmItem item, XsltContext ctx)
    {
        int kindMask = mode.GetMatchedKindMask(index);
        // Optimisation: a pattern that reads only the node kind (@*|node(), *, text()) is not matched;
        // the cancellation check of _findRule stands for its own
        if (kindMask != 0 && this.expressionTraceListener == null)
            return item is IXdmNode node && (kindMask & (1 << (int)NodeTestMatcher.GetKind(node))) != 0;
        return IsPatternMatch(rule, mode, item, ctx);
    }

    /// <summary>
    /// Test one rule of a mode for ._findRule: its import precedence must lie in the range and
    /// its pattern must match the item. With <code>bCheckMultiple</code> the following rules of the
    /// same precedence and priority are tested as well (on-multiple-match="fail" or
    /// warning-on-multiple-match="yes").
    /// </summary>
    private bool IsRuleMatch(Mode mode, int index, IXdmItem item, XsltContext ctx, int minPrecedence, int maxPrecedence, bool checkMultiple)
    {
        List<TemplateRule> rules = mode.Rules();
        TemplateRule rule = rules.Get(index);
        int prec = rule.Precedence;
        if (prec < minPrecedence || prec > maxPrecedence)
            return false;
        if (!IsRulePatternMatch(mode, index, rule, item, ctx))
            return false;
        if (checkMultiple)
        {
            int size = rules.Count;
            for (int j = index + 1; j < size; ++j)
            {
                TemplateRule other = rules.Get(j);
                if (other.Precedence != prec || other.Priority != rule.Priority)
                    break;
                if (other.Template != rule.Template && IsRulePatternMatch(mode, j, other, item, ctx))
                {
                    if (mode.IsFailOnMultipleMatch)
                        throw XsltException.At(rule.Template.Element, "XTDE0540", "Several template rules match the item and the mode specifies on-multiple-match='fail'");
                    AddWarning(rule.Template.Element, "Several template rules of the same import precedence and priority match the item in mode " +
                        mode.Name.EQName +
                        "; the one declared last is used");
                    break;
                }
            }
        }
        return true;
    }

    /// <summary>
    /// Find the first rule of a mode that matches an item, scanning the rules in their sorted order
    /// (import precedence, then priority, then declaration order, best first; XSLT 3.0 section 6.4).
    /// Only rules whose import precedence lies in the given range are considered (xsl:apply-imports),
    /// and with <code>aAfter</code> the scan starts behind that rule (xsl:next-match). For a plain
    /// selection in a mode with on-multiple-match="fail", the following rules of the same precedence
    /// and priority are tested as well and another matching template raises XTDE0540; with
    /// warning-on-multiple-match="yes" (and a message listener) they are tested too, and another
    /// matching template gives a warning before the best rule is used.
    /// </summary>
    private TemplateRule? FindRuleImpl(Mode mode, IXdmItem item, XsltContext ctx, TemplateRule? after, int minPrecedence, int maxPrecedence)
    {
        List<TemplateRule> rules = mode.Rules();
        int start = 0;
        if (after != null)
        {
            start = rules.IndexOf(after) + 1;
            if (start == 0)
                return null;
        }
        bool checkMultiple = after == null &&
            (mode.IsFailOnMultipleMatch ||
            (mode.IsWarningOnMultipleMatch && HasMessageListener));
        int[]? candidates = mode.GetCandidateRuleIndexes(item);
        if (candidates == null)
        {
            // No rule index: every rule in order
            int size = rules.Count;
            for (int i = start; i < size; ++i)
                if (IsRuleMatch(mode, i, item, ctx, minPrecedence, maxPrecedence, checkMultiple))
                    return rules.Get(i);
            return null;
        }
        // Optimisation: only the candidates of the rule index, merged in rule order; the rules left
        // out cannot match the item. One cancellation check stands for those of the
        // matches skipped
        ctx.Engine.PatternContext.CheckInterrupt();
        int[]? parent = mode.GetParentRuleIndexes(item);
        int candidate = GetFirstIndexFrom(candidates, start);
        int parentCount = GetFirstIndexFrom(parent!, start);
        // The two lists are disjoint and ascending (the named and kind rules of the name were merged
        // when the index was built): the smaller next position first
        while (candidate < candidates.Length || parentCount < parent!.Length)
        {
            int i;
            if (parentCount >= parent!.Length || (candidate < candidates.Length && candidates[candidate] < parent[parentCount]))
                i = candidates[candidate++];
            else
                i = parent[parentCount++];
            if (IsRuleMatch(mode, i, item, ctx, minPrecedence, maxPrecedence, checkMultiple))
                return rules.Get(i);
        }
        return null;
    }

    /// <summary>Find the template rule of a mode that best matches an item.</summary>
    public TemplateRule? FindRule(Mode mode, IXdmItem item, XsltContext ctx)
    {
        return FindRuleImpl(mode, item, ctx, null, int.MinValue, int.MaxValue);
    }

    private static bool IsSameItems(XdmSequence a, XdmSequence b)
    {
        if (a == b)
            return true;
        if (a.Count != b.Count)
            return false;
        for (int i = 0; i < a.Count; ++i)
            if (a.Get(i) != b.Get(i))
                return false;
        return true;
    }

    /// <summary>
    /// The value of a template parameter that was passed lazily (see
    /// XsltContext)): the supplied value,
    /// converted to the declared type of the parameter, computed when the body first reads it. A
    /// conversion error is located at the parameter and carries the xsl:try scope of the call, so that
    /// an xsl:try in the body does not catch it.
    /// </summary>
    private sealed class LazyParamValue : VariableFrame.AbstractLazyValue
    {
        private readonly VariableDef param;
        private readonly ParamValue.LazySource source;
        // The context of the body at the binding; set right after binding, released after the
        // evaluation
        internal XsltContext? ctx;

        internal LazyParamValue(VariableDef param, ParamValue. LazySource source)
        {
            this.param = param;
            this.source = source;
        }


        protected override XdmSequence Compute(VariableFrame holder)
        {
            XdmSequence supplied = this.source.Get();
            XsltContext? ctx = this.ctx!.WithFrame(holder);
            try
            {
                return this.param.Convert(supplied, ctx);
            }
            catch (XPathException ex) when (LazyVariableException.NeedsWrap(ex, this.param.Element, ctx.Get(TryScope.Key)))
            {
                throw LazyVariableException.Of(ex, this.param.Element, ctx.Get(TryScope.Key));
            }
        }

        protected override void OnComputed()
        {
            this.ctx = null;
        }
    }

    /// <summary>
    /// Bind the parameters of a template and run its body. The supplied tunnel parameters are added to
    /// the tunnel parameters of the state. A declared xsl:context-item is checked first:
    /// use="required" without a context item raises XTTE3090, use="absent" removes the focus, and a
    /// context item that does not match the declared type raises XTTE0590. Each declared parameter
    /// takes the supplied value of the same name (a tunnel parameter from the state, any other from
    /// the non-tunnel supplied values), converted to its declared type; without one a required
    /// parameter raises XTDE0700 and any other is evaluated from its default. Supplied parameters the
    /// template does not declare are ignored. The body runs one nesting level deeper; with an
    /// <code>as</code> type its result is buffered and converted (XTTE0505 when it does not match),
    /// and the buffered output is replayed unchanged if the conversion kept the very same items.
    /// </summary>
    private void RunTemplate(Template template, XsltContext caller, IXdmItem? item, int position, int size, XsltState callState, List<ParamValue> @params, IXsltOutput @out)
    {
        XsltState state = callState;
        foreach (var param in @params)
            if (param.Tunnel)
                state = state.WithTunnelParam(param.Name, param.Value()!);
        Template.ContextItemDecl? ci = template.ContextItem;
        bool absentFocus = false;
        if (ci != null)
        {
            if ("required".Equals(ci.Use) && item == null)
                throw XsltException.At(template.Element, "XTTE3090", "The template requires a context item");
            if ("absent".Equals(ci.Use))
                absentFocus = true;
            else
                if (item != null && ci.As != null && !SequenceTypeMatcher.Matches(XdmSequence.Of(item), ci.As))
                    throw XsltException.At(template.Element, "XTTE0590", "The context item does not match the declared type");
        }
        List<VariableDef> declared = template.ParamsView();
        // Optimisation: the context of the body is created once, with the frame of the parameters
        // (they share the layout of the body), so binding them changes the frame in place
        VariableFrameLayout? layout = declared.IsEmpty ? null
            : declared[0].SlotOrThrow.Layout;
        XsltContext ctx = absentFocus ? caller.ForCall(null, 0, 0, state, layout)
                                                                        : caller.ForCall(item, position, size, state, layout);
        foreach (var param in template.Params)
        {
            XdmSequence? value = null;
            ParamValue.LazySource? lazy = null;
            if (param.IsTunnel)
                value = state.GetTunnelParam(param.Name)!;
            else
                foreach (var supplied in @params)
                    if (!supplied.Tunnel && supplied.Name.Equals(param.Name))
                    {
                        lazy = supplied.Lazy!;
                        if (lazy == null)
                            value = supplied.Value();
                        break;
                    }
            if (lazy != null)
            {
                // Optimisation: a parameter passed lazily is evaluated and converted when the body reads it
                LazyParamValue lazyValue = new LazyParamValue(param, lazy);
                ctx = ctx.WithLazySlotValue(param.SlotOrThrow, lazyValue);
                lazyValue.ctx = ctx;
                continue;
            }
            try
            {
                if (value == null)
                {
                    if (param.IsRequired)
                        throw XsltException.At(param.Element, "XTDE0700", "No value was supplied for the required parameter $" +
                            param.Name.EQName);
                    value = param.Evaluate(ctx);
                }
                else
                    value = param.Convert(value, ctx);
            }
            catch (XPathException ex) when (XsltException.NeedsLocation(ex, param.Element))
            {
                throw XsltException.Locate(ex, param.Element);
            }
            ctx = ctx.WithSlotValue(param.SlotOrThrow, value);
        }
        EnterDepth();
        try
        {
            if (template.As == null)
                template.Body.Execute(ctx, @out);
            else
            {
                BufferedOutput buffer = new BufferedOutput();
                template.Body.Execute(ctx, buffer);
                XdmSequence raw = buffer.Sequence;
                XdmSequence converted;
                try
                {
                    converted = SequenceTypeMatcher.Convert(raw, template.As, ctx.DynamicContext, "XTTE0505");
                }
                catch (XPathException ex) when (XsltException.NeedsLocation(ex, template.Element))
                {
                    throw XsltException.Locate(ex, template.Element);
                }
                if (IsSameItems(raw, converted))
                    buffer.ReplayAll(@out);
                else
                    @out.AppendAll(converted);
            }
        }
        finally
        {
            LeaveDepth();
        }
    }

    /// <summary>
    /// Invoke a template rule for an item (apply-templates, next-match, apply-imports). With a trace
    /// listener the run of the template is enclosed in its template rule enter and leave calls; the
    /// leave call also happens when the template ends with an error.
    /// </summary>
    private void InvokeRule(TemplateRule rule, Mode mode, XsltContext caller, IXdmItem item, int position, int size, List<ParamValue> @params, IXsltOutput @out)
    {
        XsltState state = caller.State.ForTemplateCall().WithCurrentRule(rule, mode);
        IXsltTraceListener? trace = this.traceListener;
        if (trace == null)
            RunTemplate(rule.Template, caller, item, position, size, state, @params, @out);
        else
        {
            XsltTraceTemplate info = CreateTraceTemplate(rule.Template, rule, mode);
            trace.OnTemplateRuleEnter(info, item);
            try
            {
                RunTemplate(rule.Template, caller, item, position, size, state, @params, @out);
            }
            finally
            {
                trace.OnTemplateRuleLeave(info, item);
            }
        }
    }

    /// <summary>
    /// Apply templates in the same mode to the children of a node, preceded by its attributes if
    /// requested, passing the parameters on (the implicit xsl:apply-templates of a built-in rule).
    /// </summary>
    private void ApplyToChildren(IXdmNode node, bool attributes, Mode mode, XsltContext ctx, List<ParamValue> @params, IXsltOutput @out)
    {
        int attributesCount = attributes ? node.AttributeCount : 0;
        int children = node.ChildCount;
        // Optimisation: sized exactly, so the buffer neither grows nor is copied when the sequence is
        // built (the walk of the built-in rules runs this for every element)
        XdmSequence.Builder items = new XdmSequence.Builder(attributesCount + children);
        for (int i = 0; i < attributesCount; ++i)
            items.Add(node.GetAttributeAtIndex(i));
        for (int i = 0; i < children; ++i)
            items.Add(node.GetChildAtIndex(i));
        ApplyTemplates(ctx, items.Build(), mode, @params, @out);
    }

    /// <summary>
    /// Declare the in-scope namespaces of a source element on its shallow copy (xsl:copy with
    /// copy-namespaces="yes", the built-in shallow-copy rule), with the result of
    /// boolean) in the all-in-scope mode: every
    /// in-scope namespace except the <code>xml</code> one, in the order of
    /// <c>IXdmNode.GetInScopeNamespaces</c>. The in-scope namespaces of an element are those of its
    /// nearest ancestor-or-self that declares namespaces; without one nothing is declared and nothing
    /// is built. Otherwise the declarations are built once for that element and shared
    /// (<c>IXdmNode.DeclareSharedNamespaces</c>) by the copies of every element
    /// whose nearest declaring ancestor-or-self it is, until another one is met. This relies on a node
    /// reachable by xsl:copy not changing its namespace declarations within a run (trees are finished
    /// before an expression can reach them).
    /// </summary>
    public void CopyInScopeNamespaces(IXdmNode source, IXdmNode copy)
    {
        // Optimisation: the walk up to the nearest declaring element reads only the declarations and
        // builds no map; an element of a document without namespace declarations stops at the root
        IXdmNode? declaring = source;
        while (declaring != null && !declaring.HasDeclaredNamespaces)
            declaring = declaring.Parent;
        if (declaring == null)
            return;
        // Optimisation: the copies of the elements below one declaring element (an identity transform of
        // a document whose namespaces are declared on its document element) share one map instead of
        // building the in-scope namespaces per element
        if (declaring != this.lastNamespaceSource)
        {
            OrderedDictionary<string, string> namespaces = new();
            foreach (var entry in declaring.GetInScopeNamespaces().EntrySet())
                if (!"xml".Equals(entry.Key) && !entry.Value.IsEmpty)
                    namespaces.Put(entry.Key, entry.Value);
            this.lastNamespaceSource = declaring;
            this.lastCopiedNamespaces = namespaces;
        }
        if (this.lastCopiedNamespaces!.IsNotEmpty)
            copy.DeclareSharedNamespaces(this.lastCopiedNamespaces!);
    }

    /// <summary>
    /// Apply the built-in template rule of a mode (XSLT 3.0 section 6.7). Any item in a mode with
    /// on-no-match="fail" raises XTDE0555. An array is copied unchanged with shallow-copy and
    /// deep-copy, ignored with deep-skip, and with text-only-copy and shallow-skip templates are
    /// applied to its flattened members. Atomic values, maps and other function items are copied
    /// unchanged (shallow-copy, deep-copy) or dropped (the skip variants and text-only-copy); with
    /// text-only-copy an atomic value produces its lexical form as text. For nodes:
    /// <ul>
    /// <li>deep-skip: templates are applied to the children of a document node; every other node
    /// produces nothing.</li>
    /// <li>shallow-skip: templates are applied to the attributes and children of a document or element
    /// node; other nodes produce nothing.</li>
    /// <li>deep-copy: a deep copy that keeps type annotations.</li>
    /// <li>shallow-copy: an element is copied without content but with its base URI and namespaces,
    /// and the results of applying templates to its attributes and children become its content; for a
    /// document node the results are written into the document the output is building, if it builds
    /// one, otherwise into a new document node with the base URI of the source; any other node is
    /// copied shallowly.</li>
    /// <li>text-only-copy: templates are applied to the children of a document or element node, text
    /// and attribute nodes produce their string value as text, other nodes produce nothing.</li>
    /// </ul>
    /// </summary>
    public void ApplyBuiltIn(Mode mode, IXdmItem item, XsltContext ctx, List<ParamValue> @params, IXsltOutput @out)
    {
        OnNoMatch onNoMatch = mode.OnNoMatch;
        if (onNoMatch == OnNoMatch.Fail)
            throw new XPathException("XTDE0555", "No template rule matches the item and the mode " + mode + " has on-no-match='fail'");
        if (item is XdmArray array &&
            (onNoMatch == OnNoMatch.TextOnlyCopy || onNoMatch == OnNoMatch.ShallowSkip))
        {
            XdmSequence.Builder members = new XdmSequence.Builder();
            foreach (var member in array.Members())
                members.AddAll(member);
            ApplyTemplates(ctx, members.Build(), mode, @params, @out);
            return;
        }
        if (!(item is IXdmNode node))
        {
            // Atomic values and function items, including maps and arrays
            switch (onNoMatch)
            {
                case OnNoMatch.TextOnlyCopy:
                    if (item is XdmAtomic atomic)
                        @out.AppendText(atomic.Lexical);
                    break;
                case OnNoMatch.ShallowCopy:
                case OnNoMatch.DeepCopy:
                    @out.Append(item);
                    break;
                default:
                    break;
            }
            return;
        }
        XdmNodeKind kind = node.Kind;
        switch (onNoMatch)
        {
            case OnNoMatch.DeepSkip:
                if (kind == XdmNodeKind.Document)
                    ApplyToChildren(node, false, mode, ctx, @params, @out);
                break;
            case OnNoMatch.ShallowSkip:
                if (kind == XdmNodeKind.Document || kind == XdmNodeKind.Element)
                    ApplyToChildren(node, true, mode, ctx, @params, @out);
                break;
            case OnNoMatch.DeepCopy:
                // As xsl:copy-of with validation="preserve": annotations are kept
                @out.AppendNew(NodeCopier.CopyDeep(node, true, true));
                break;
            case OnNoMatch.ShallowCopy:
                if (kind == XdmNodeKind.Element)
                {
                    IXdmNode copy = NodeCopier.CopyShallow(node);
                    // Like xsl:copy, the copy keeps the base URI (base-uri-053)
                    string? @base = FnAccessor.GetBaseUri(node);
                    if (@base != null)
                        copy.BaseUri = @base;
                    CopyInScopeNamespaces(node, copy);
                    ContentOutput content = ContentOutput.CreateFor(copy, @out, true);
                    ApplyToChildren(node, true, mode, ctx, @params, content);
                    @out.AppendNew(content.Parent);
                }
                else
                    if (kind == XdmNodeKind.Document)
                    {
                        IXsltOutput? docOut = @out.DocumentContentOutput;
                        if (docOut != null)
                            ApplyToChildren(node, false, mode, ctx, @params, docOut);
                        else
                        {
                            IXdmNode doc = IXdmNode.CreateDocument();
                            string? @base = FnAccessor.GetBaseUri(node);
                            if (@base != null)
                                doc.BaseUri = @base;
                            ApplyToChildren(node, false, mode, ctx, @params, new ContentOutput(doc));
                            @out.AppendNew(doc);
                        }
                    }
                    else
                        @out.AppendNew(NodeCopier.CopyShallow(node));
                break;
            default:
                // text-only-copy
                if (kind == XdmNodeKind.Document || kind == XdmNodeKind.Element)
                    ApplyToChildren(node, false, mode, ctx, @params, @out);
                else
                    if (kind == XdmNodeKind.Text || kind == XdmNodeKind.Attribute)
                        @out.AppendText(node.StringValue);
                break;
        }
    }

    /// <summary>
    /// XSLT 3.0 section 6.6.3: typed="yes", "strict" and "lax" require the elements and attributes a
    /// mode processes to be typed (XTTE3100), typed="no" requires them to be untyped (XTTE3110).
    /// </summary>
    private static void CheckTypedMode(Mode mode, IXdmItem item)
    {
        string? typedText = mode.Typed;
        if (typedText == null || !(item is IXdmNode node) || (!node.IsElement && !node.IsAttribute))
            return;
        XdmQName? type = node.TypeAnnotation;
        bool typedFlag = type != null &&
            !(XdmConstants.NsXs.Equals(type.NamespaceUri) &&
            ("untyped".Equals(type.LocalName) || "untypedAtomic".Equals(type.LocalName)));
        switch (typedText)
        {
            case "yes" or "true" or "1" or "strict" or "lax":
                if (!typedFlag)
                    throw new XPathException("XTTE3100", "The mode is declared typed='" +
                        typedText +
                        "' but the node " +
                        node.Name!.LexicalName +
                        " is untyped");
                break;
            case "no" or "false" or "0":
                if (typedFlag)
                    throw new XPathException("XTTE3110", "The mode is declared typed='no' but the node " +
                        node.Name!.LexicalName +
                        " has a type annotation");
                break;
            default:
                break;
        }
    }

    /// <summary>
    /// xsl:apply-templates: process each item with the best matching rule of the mode, or the built-in
    /// rule, with its position and the size of the selection as focus. See
    /// IXsltOutput).
    /// </summary>
    public void ApplyTemplates(XsltContext caller, XdmSequence items, Mode mode, List<ParamValue> @params, IXsltOutput @out)
    {
        int size = items.Count;
        for (int i = 0; i < size; ++i)
            ApplyTemplates(caller, items.Get(i), i + 1, size, mode, @params, @out);
    }

    /// <summary>
    /// Apply templates to one item of a selection (also used for xsl:apply-templates over the records
    /// of a streamed document). The typed attribute of the mode is checked (XTTE3100/XTTE3110). With a
    /// matching rule, the rule runs with the item as focus, no local variables, and the caller's state
    /// with this rule as current rule and this mode as current mode. Otherwise (after a warning to the
    /// message listener if the mode has warning-on-no-match="yes") the built-in rule runs one nesting
    /// level deeper with the same focus and the current rule cleared, keeping the mode for its
    /// implicit xsl:apply-templates.
    /// </summary>
    public void ApplyTemplates(XsltContext caller, IXdmItem item, int position, int size, Mode mode, List<ParamValue> @params, IXsltOutput @out)
    {
        CheckTypedMode(mode, item);
        TemplateRule? rule = FindRule(mode, item, caller);
        if (rule != null)
            InvokeRule(rule, mode, caller, item, position, size, @params, @out);
        else
        {
            if (mode.IsWarningOnNoMatch)
                AddWarning(mode.Declaration, "No template rule matches the item in mode " +
                    mode.Name.EQName +
                    "; the built-in rule (on-no-match) is used");
            // The built-in rule runs with the focus on the item and keeps the mode. Optimisation: derived
            // in one step, as withoutFocusAndVariables ().withFocus (...).withState (...) would give it
            XsltContext ctx = caller.ForCall(item, position, size, caller.State.WithCurrentRule(null, mode), null);
            EnterDepth();
            try
            {
                ApplyBuiltIn(mode, item, ctx, @params, @out);
            }
            finally
            {
                LeaveDepth();
            }
        }
    }

    /// <summary>
    /// xsl:next-match and xsl:apply-imports (XSLT 3.0 section 6.8). Both work in the current mode (the
    /// default mode if none is set) on the context item, keeping its position and size. xsl:next-match
    /// looks for the next matching rule after the current rule in the sorted rule list;
    /// xsl:apply-imports looks for the best matching rule among the modules imported by the module of
    /// the current rule, i.e. with an import precedence from the lowest precedence of those modules up
    /// to just below that of the current template. If no rule is found the built-in rule of the mode
    /// runs, with the current rule cleared.
    /// </summary>
    public void ApplyNextMatch(XsltContext ctx, bool imports, List<ParamValue> @params, IXsltOutput @out)
    {
        XsltState state = ctx.State;
        TemplateRule? current = state.CurrentRule;
        if (current == null)
            throw new XPathException("XTDE0560", "xsl:" +
                (imports ? "apply-imports" : "next-match") +
                " is used while there is no current template rule");
        Mode mode = state.CurrentMode != null ? state.CurrentMode
            : this.sheet.GetOrCreateMode(this.sheet.DefaultModeName);
        IXdmItem? item = ctx.ContextItem;
        if (item == null)
            throw new XPathException("XTDE0560", "xsl:" +
                (imports ? "apply-imports" : "next-match") +
                " is used while the context item is absent");
        TemplateRule? next;
        if (imports)
        {
            Template template = current.Template;
            next = FindRuleImpl(mode, item, ctx, null, template.ImportLo, template.Precedence - 1);
        }
        else
            next = FindRuleImpl(mode, item, ctx, current, int.MinValue, int.MaxValue)!;
        if (next != null)
            InvokeRule(next, mode, ctx, item, ctx.Position, ctx.Size, @params, @out);
        else
        {
            EnterDepth();
            try
            {
                ApplyBuiltIn(mode, item, ctx.WithState(state.WithCurrentRule(null, mode)), @params, @out);
            }
            finally
            {
                LeaveDepth();
            }
        }
    }

    /// <summary>
    /// xsl:call-template (also the initial template). The template runs with the focus of the caller,
    /// no local variables, and the caller's state as prepared by <c>XsltState.ForTemplateCall</c>.
    /// With a trace listener the run is enclosed in its named template enter and leave calls; the
    /// leave call also happens when the template ends with an error.
    /// </summary>
    public void CallTemplate(XsltContext caller, Template template, List<ParamValue> @params, IXsltOutput @out)
    {
        string? visibility = template.Element.GetAttr("visibility");
        if (visibility != null && "abstract".Equals(visibility.JavaTrim()))
            throw new XPathException("XTDE3052", "The abstract template " + template.Name!.EQName + " was not overridden");
        XsltState state = caller.State.ForTemplateCall();
        IXsltTraceListener? trace = this.traceListener;
        if (trace == null)
            RunTemplate(template, caller, caller.ContextItem, caller.Position, caller.Size, state, @params, @out);
        else
        {
            XsltTraceTemplate info = CreateTraceTemplate(template, null, null);
            IXdmItem? item = caller.ContextItem;
            trace.OnNamedTemplateEnter(info, item);
            try
            {
                RunTemplate(template, caller, item, caller.Position, caller.Size, state, @params, @out);
            }
            finally
            {
                trace.OnNamedTemplateLeave(info, item);
            }
        }
    }

    /// <summary>
    /// Evaluate one named attribute set (XSLT 3.0 section 10.2.4): for each of its declarations in
    /// order, first the attribute sets it uses, then its own attribute instructions, evaluated with
    /// the focus of the caller but no local variables. A missing set raises XTSE0710, a set that is
    /// already being evaluated further up raises XTSE0720 (the recursion depth is bounded by the
    /// number of attribute sets), an abstract declaration raises XTDE3052.
    /// </summary>
    private void ApplyAttributeSet(XdmQName name, XsltContext ctx, IXsltOutput @out, List<XdmQName> active)
    {
        AttributeSet? set = this.sheet.GetAttributeSet(name);
        if (set == null)
            throw new XPathException("XTSE0710", "No attribute set named " + name.EQName);
        if (active.Contains(name))
            throw new XPathException("XTSE0720", "The attribute set " + name.EQName + " uses itself");
        active.Add(name);
        // Attribute sets are evaluated with the focus of the caller but no local
        // variables
        XsltContext setCtx = ctx.WithoutFocusAndVariables()
                                                                        .WithFocus(ctx.ContextItem, ctx.Position, ctx.Size);
        foreach (var decl in set.Decls())
        {
            string? visibility = decl.Element.GetAttr("visibility");
            if (visibility != null && "abstract".Equals(visibility.JavaTrim()))
                throw new XPathException("XTDE3052", "The abstract attribute set " + name.EQName + " was not overridden");
            foreach (var use in decl.Uses)
                ApplyAttributeSet(use, ctx, @out, active);
            decl.Body.Execute(setCtx, @out);
        }
        active.RemoveLast();
    }

    /// <summary>Add the attributes of attribute sets (use-attribute-sets).</summary>
    public void ApplyAttributeSets(List<XdmQName> names, XsltContext ctx, IXsltOutput @out)
    {
        List<XdmQName> active = new();
        foreach (var name in names)
            ApplyAttributeSet(name, ctx, @out, active);
    }

    /// <summary>
    /// The lookup key of an atomic key value, built so that values equal under <code>eq</code> map to
    /// equal keys. String-like values give the string prefixed with "S" or, with a collation, its
    /// collation key. Numeric values give their xs:double value with negative zero normalised to zero;
    /// NaN gives a unique object that is never searched for in a single-value lookup. Other values use
    /// <c>AtomicComparator.GetMapKey</c>.
    /// </summary>
    private static object GetKeyValue(XdmAtomic value, ICollation? collation)
    {
        if (value.IsStringLike)
        {
            string s = value.StringValue;
            return collation == null ? "S" + s : collation.GetCollationKey(s);
        }
        if (value.IsNumeric)
        {
            // eq promotes to xs:double when the types differ
            double d = value.GetAsDouble();
            if (double.IsNaN(d))
                return NanKey;
            return (d == 0 ? 0d : d);
        }
        return AtomicComparator.GetMapKey(value);
    }

    /// <summary>
    /// Add a node to the entry of a key in an index. A node that is already the last one in the entry
    /// (the same node with several equal key values) is not added twice.
    /// </summary>
    private static void AddToIndex(Dictionary<object, List<IXdmNode>> index, object key, IXdmNode node)
    {
        List<IXdmNode> list = index.ComputeIfAbsent(key, k => new());
        if (list.IsEmpty || list[^1] != node)
            list.Add(node);
    }

    private static bool IsBackwardsCompatibleKey(List<KeyDefinition> defs)
    {
        return !defs[0].IsComposite && defs.ContainsAny(d => d.IsXslt10);
    }


    private static object GetKeyValue(IXdmItem atom, ICollation? collation, bool asString)
    {
        XdmAtomic value = (XdmAtomic)atom;
        return GetKeyValue(asString ? XdmAtomic.String(Atomizer.GetStringValue(value)) : value, collation);
    }

    /// <summary>
    /// Add one node to a key index: for every xsl:key declaration whose match pattern matches the
    /// node, the key specifier (use attribute or content) is evaluated with the node as focus and
    /// atomised. With composite keys the whole sequence of values forms one key, otherwise each value
    /// is a key of its own, cast to xs:string first for a key in backwards compatible mode.
    /// </summary>
    private void IndexNode(IXdmNode node, List<KeyDefinition> defs, XsltContext useCtx, ICollation? collation, bool composite, bool asStrings, Dictionary<object, List<IXdmNode>> index)
    {
        foreach (var def in defs)
        {
            if (!def.Match.Matches(node, useCtx))
                continue;
            XsltContext focus = useCtx.WithFocus(node, 1, 1);
            XdmSequence values;
            if (def.Use != null)
                values = def.Use.Evaluate(focus);
            else
            {
                SequenceOutput @out = new SequenceOutput();
                def.Body!.Execute(focus, @out);
                values = @out.Sequence;
            }
            XdmSequence atoms = Atomizer.Atomize(values);
            if (composite)
            {
                List<object> key = new();
                foreach (var atom in atoms)
                    key.Add(GetKeyValue((XdmAtomic)atom, collation));
                AddToIndex(index, new ArrayKey(key.ToArray()), node);
            }
            else
                foreach (var atom in atoms)
                    AddToIndex(index, GetKeyValue(atom, collation, asStrings), node);
        }
    }

    /// <summary>
    /// The candidates of a key index from the name index of the document: if the match pattern of
    /// every declaration names the elements and attributes it can match
    /// (<c>XsltPattern.GetFinalNames</c>), the elements and
    /// attributes of these names, merged in document order. Every node the walk of the whole tree
    /// would find matching is among them, and they come in the order of the walk, so testing only
    /// these against the full patterns gives the same index.
    /// </summary>
    private static List<IXdmNode>? GetKeyCandidatesFromNames(List<KeyDefinition> defs, IXdmNode root)
    {
        if (root is not XdmDocumentNode doc || doc.IsStreamed)
            return null;
        List<XdmQName> elementNames = new();
        List<XdmQName> attributeNames = new();
        foreach (var def in defs)
        {
            PatternFinalNames? names = def.Match.Pattern.FinalNames;
            if (names == null)
                return null;
            foreach (var name in names.ElementNames)
                if (!elementNames.Contains(name))
                    elementNames.Add(name);
            foreach (var name in names.AttributeNames)
                if (!attributeNames.Contains(name))
                    attributeNames.Add(name);
        }
        // Distinct names give disjoint lists, each in document order
        List<IReadOnlyList<IXdmNode>> lists = new();
        foreach (var name in elementNames)
        {
            var nodes = doc.GetElementsByName(name);
            if (nodes == null)
                return null;
            if (!nodes.IsEmpty)
                lists.Add(nodes);
        }
        foreach (var name in attributeNames)
        {
            var nodes = doc.GetAttributesByName(name);
            if (nodes == null)
                return null;
            if (!nodes.IsEmpty)
                lists.Add(nodes);
        }
        if (lists.IsEmpty)
            return [];
        if (lists.Count == 1)
            return [..lists[0]];
        List<IXdmNode> ret = new();
        foreach (var nodes in lists)
            ret.AddAll(nodes);
        ret.Sort(static (a, b) => a.Order.CompareTo(b.Order));
        return ret;
    }

    /// <summary>Get the number of key indexes built from the name index.</summary>
    public static long KeyIndexFromNamesCount => Interlocked.Read(ref KeyIndexesFromNames);

    /// <summary>Get the number of key() calls that looked up the key themselves.</summary>
    public static long KeyFullLookupCount => Interlocked.Read(ref KeyFullLookups);

    /// <summary>
    /// The key name a key() call with this name as written and this static context resolved to, if it
    /// is one of the last two names resolved (see XdmQName)).
    /// A key name is resolved against the namespaces of the static context only, so the same text in the
    /// same static context always gives the same name.
    /// </summary>
    public XdmQName? GetRecentKeyName(string lexical, StaticContext sc)
    {
        KeyName? name0 = this.recentKeyName0;
        if (name0 != null && name0.StaticContext == sc && name0.Lexical.Equals(lexical))
            return name0.Name;
        KeyName? name1 = this.recentKeyName1;
        if (name1 != null && name1.StaticContext == sc && name1.Lexical.Equals(lexical))
            return name1.Name;
        return null;
    }

    /// <summary>Remember a key name resolved for a key() call, for StaticContext).</summary>
    public void SetRecentKeyName(string lexical, StaticContext sc, XdmQName name)
    {
        this.recentKeyName1 = this.recentKeyName0!;
        this.recentKeyName0 = new KeyName(lexical, sc, name);
    }

    /// <summary>
    /// Turn the node lists of a key index into the sequences that <code>key()</code> returns, each in
    /// document order without duplicates, so that a lookup of one value returns its sequence without
    /// copying or sorting it.
    /// </summary>
    private static Dictionary<object, XdmSequence> ToSequences(Dictionary<object, List<IXdmNode>> index)
    {
        Dictionary<object, XdmSequence> ret = new(index.Count);
        foreach (var entry in index.EntrySet())
            ret.Put(entry.Key, NodeSorter.SortAndDeduplicate(XdmSequence.Of(entry.Value)));
        return ret;
    }

    /// <summary>
    /// Build the index of a key over the whole tree below a root in document order. If the match
    /// patterns allow it, only the candidates from the name index of the document are tested
    /// (IXdmNode)); otherwise the tree is walked
    /// iteratively: every node, its attributes and, only if one of the match patterns mentions
    /// <code>namespace-node</code>, its namespace nodes. The collation and the composite setting are
    /// taken from the first declaration.
    /// </summary>
    private Dictionary<object, XdmSequence> BuildKeyIndex(List<KeyDefinition> defs, IXdmNode root, XsltContext ctx)
    {
        Dictionary<object, List<IXdmNode>> ret = new();
        string collationText = defs[0].Collation;
        ICollation? collation = CollationRegistry.CodepointUri.Equals(collationText) ? null
            : CollationRegistry.GetCollationOrThrow(collationText);
        bool composite = defs[0].IsComposite;
        bool asStrings = IsBackwardsCompatibleKey(defs);
        XsltContext useCtx = CreateRootContext().WithState(XsltState.Empty);
        // Optimisation: candidates from the document's name index where every match pattern ends in an
        // exact name, instead of a walk over the whole tree
        List<IXdmNode>? candidates = GetKeyCandidatesFromNames(defs, root);
        if (candidates != null)
        {
            Interlocked.Increment(ref KeyIndexesFromNames);
            foreach (var node in candidates)
                IndexNode(node, defs, useCtx, collation, composite, asStrings, ret);
            return ToSequences(ret);
        }
        bool namespaces = false;
        foreach (var def in defs)
            if (def.Match.Pattern.Source.Contains("namespace-node"))
                namespaces = true;
        Stack<IXdmNode> stack = new();
        stack.Push(root);
        while (!stack.IsEmpty)
        {
            IXdmNode node = stack.Pop();
            IndexNode(node, defs, useCtx, collation, composite, asStrings, ret);
            if (namespaces)
                foreach (var ns in node.GetNamespaceNodes())
                    IndexNode(ns, defs, useCtx, collation, composite, asStrings, ret);
            for (int i = 0; i < node.AttributeCount; ++i)
                IndexNode(node.GetAttributeAtIndex(i), defs, useCtx, collation, composite, asStrings, ret);
            for (int i = node.ChildCount - 1; i >= 0; --i)
                stack.Push(node.GetChildAtIndex(i));
        }
        return ToSequences(ret);
    }


    private KeyLookup? GetRecentKeyLookup(XdmQName name, IXdmNode root, StaticContext? callerSC)
    {
        KeyLookup? lookup0 = this.recentKeyLookup0;
        if (lookup0 != null && lookup0.Root == root && lookup0.StaticContext == callerSC && lookup0.Name.Equals(name))
            return lookup0;
        KeyLookup? lookup1 = this.recentKeyLookup1;
        if (lookup1 != null && lookup1.Root == root && lookup1.StaticContext == callerSC && lookup1.Name.Equals(name))
            return lookup1;
        return null;
    }

    /// <summary>
    /// The full lookup of a key() call: the xsl:key declarations of the name (in a multi-package
    /// stylesheet only those of the package of the caller), the check of the tree, the index (built on
    /// first use per key name, tree root and package, and kept for the run) and the settings of the
    /// first declaration.
    /// </summary>
    private KeyLookup LookupKey(XsltContext ctx, XdmQName name, IXdmNode root, StaticContext? callerSC)
    {
        Interlocked.Increment(ref KeyFullLookups);
        List<KeyDefinition>? defs = this.sheet.GetKey(name);
        PackageUnit? unit = null;
        if (defs != null && callerSC != null)
        {
            // Keys are local to a package
            PackageModel? packages = this.sheet.Packages;
            PackageUnit caller = packages!.GetUnitForScope(callerSC.FunctionLibrary);
            unit = caller;
            defs = defs.GetAll(x => packages.GetUnit(x.Element) == caller);
            if (defs.IsEmpty)
                defs = null;
        }
        if (defs == null)
            throw new XPathException("XTDE1260", "There is no key named " + name.EQName);
        // Building the index would read the whole document, of which a streamed
        // one holds only a part (go-xslt raises the same run-time error)
        if (root is XdmDocumentNode streamedDoc && streamedDoc.IsStreamed)
            throw new XPathException("XTSE3430", "The key " + name.EQName + " cannot be used over a document that is read as a stream");
        KeyIndexId id = new KeyIndexId(name, root, unit);
        Dictionary<object, XdmSequence>? index = this.keyIndexes.Get(id);
        if (index == null)
        {
            if (!this.keysInProgress.Add(name))
                throw new XPathException("XTDE0640", "The definition of the key " + name.EQName + " depends on itself");
            try
            {
                index = BuildKeyIndex(defs, root, ctx);
            }
            finally
            {
                this.keysInProgress.Remove(name);
            }
            this.keyIndexes.Put(id, index);
        }
        string collationText = defs[0].Collation;
        ICollation? collation = CollationRegistry.CodepointUri.Equals(collationText) ? null
            : CollationRegistry.GetCollationOrThrow(collationText);
        return new KeyLookup(name, root, callerSC, index, collation, defs[0].IsComposite, IsBackwardsCompatibleKey(defs));
    }

    /// <summary>
    /// fn:key (XSLT 3.0 section 20.2.2). In a multi-package stylesheet only the xsl:key declarations
    /// of the package of the calling expression are used. The index is built on first use per key
    /// name, tree root and package, and cached for the run. Values are atomised; with a non-composite
    /// key each value is looked up separately (NaN finds nothing; in backwards compatible mode,
    /// section 20.2.2, as its string value), with a composite key the whole sequence is one lookup
    /// key. The result is restricted to <code>aTop</code> and its descendants when it is not the root.
    /// </summary>
    public XdmSequence FindKeyNodes(XsltContext ctx, XdmQName name, XdmSequence values, IXdmNode top)
    {
        IXdmNode root = top.Root;
        // Only a multi-package stylesheet selects the declarations by the package of the caller
        StaticContext? callerSC = this.sheet.IsMultiPackage ? ctx.DynamicContext.StaticContext : null;
        // Optimisation: a call with the name and tree of one of the last two lookups (Muenchian
        // grouping calls one key over one tree per node) takes its index and settings without the
        // lookups of the declarations, the index and the collation
        KeyLookup? lookup = GetRecentKeyLookup(name, root, callerSC);
        if (lookup == null)
        {
            lookup = LookupKey(ctx, name, root, callerSC);
            this.recentKeyLookup1 = this.recentKeyLookup0;
            this.recentKeyLookup0 = lookup;
        }
        Dictionary<object, XdmSequence> index = lookup.Index;
        ICollation? collation = lookup.Collation;
        XdmSequence atoms = Atomizer.Atomize(values);
        XdmSequence? ret;
        if (lookup.Composite)
        {
            List<object> key = new();
            foreach (var atom in atoms)
                key.Add(GetKeyValue((XdmAtomic)atom, collation));
            ret = index.Get(new ArrayKey(key.ToArray()));
        }
        else
        {
            bool asStrings = lookup.AsStrings;
            if (atoms.Count == 1)
            {
                // Optimisation: the sequence of one value is returned as kept in the index, without a
                // copy and a sort per call (key('k', @a)[1] per node of a group was quadratic)
                object key = GetKeyValue(atoms.Get(0), collation, asStrings);
                ret = key == NanKey ? null : index.Get(key)!;
            }
            else
            {
                XdmSequence.Builder result = new XdmSequence.Builder();
                foreach (var atom in atoms)
                {
                    object key = GetKeyValue(atom, collation, asStrings);
                    XdmSequence? nodes = key == NanKey ? null : index.Get(key);
                    if (nodes != null)
                        foreach (var node in nodes)
                            result.Add(node);
                }
                ret = NodeSorter.SortAndDeduplicate(result.Build());
            }
        }
        if (ret == null)
            return XdmSequence.Empty;
        if (top != root)
        {
            XdmSequence.Builder filtered = new XdmSequence.Builder();
            foreach (var item in ret)
                for (IXdmNode? cur = (IXdmNode)item; cur != null; cur = cur.Parent)
                    if (cur == top)
                    {
                        filtered.Add(item);
                        break;
                    }
            ret = filtered.Build();
        }
        return ret;
    }

    /// <summary>
    /// Make <code>fn:doc</code> and <code>document()</code> return the source document itself for its
    /// document URI, instead of reading it a second time as another tree.
    /// </summary>
    public void RegisterSourceDocument(IXdmNode node)
    {
        string? docUri = node.DocumentUri;
        if (node.IsDocument && docUri != null && !docUri.IsEmpty)
            this.rootDyn.RunCache.PutIfAbsent("fn:doc#" + docUri, node);
    }

    /// <summary>Load a document for document() (cached per run together with fn:doc, whitespace stripped).</summary>
    public IXdmNode? GetDocument(XsltContext ctx, ResourceUri uri)
    {
        string uriText = uri.AbsoluteUri;
        string docUri = uriText;
        string? fragment = null;
        int hash = uriText.IndexOf('#');
        if (hash >= 0)
        {
            docUri = uriText[0..hash];
            fragment = uriText[(hash + 1)..];
        }
        IXdmNode? doc;
        string key = "fn:doc#" + docUri;
        Dictionary<string, object> cache = this.rootDyn.RunCache;
        if (cache.Get(key) is IXdmNode cached)
            doc = cached;
        else
        {
            // document('') and the URI of a stylesheet module give the module
            doc = docUri.IsEmpty ? sheet.PrincipalModule.SourceDocument : null;
            foreach (var module in this.sheet.Modules())
                if (docUri.Equals(module.Uri))
                {
                    doc = module.SourceDocument;
                    break;
                }
            if (doc != null)
                doc = StripWhitespace(doc);
            else
            {
                int hrefHash = uri.Href.IndexOf('#');
                string href = hrefHash >= 0 ? uri.Href[0..hrefHash] : uri.Href;
                doc = this.rootDyn.ResourceResolver.ResolveDocument(ResourceUri.Of(docUri, href, uri.BaseUri))!;
                if (doc == null)
                    throw new XPathException("FODC0002", "The document '" + docUri + "' cannot be retrieved");
            }
            cache.Put(key, doc);
        }
        if (fragment == null || fragment.IsEmpty)
            return doc;
        Stack<IXdmNode> stack = new();
        stack.Push(doc);
        while (!stack.IsEmpty)
        {
            IXdmNode cur = stack.Pop();
            if (cur.IsElement)
            {
                IXdmNode? xmlId = cur.GetAttribute(XdmConstants.NsXml, "id");
                if (xmlId != null && fragment.Equals(xmlId.Value!.JavaTrim()))
                    return cur;
                for (int i = 0; i < cur.AttributeCount; ++i)
                {
                    IXdmNode attr = cur.GetAttributeAtIndex(i);
                    if (attr.IdKind != XdmIdKind.None && fragment.Equals(attr.Value!.JavaTrim()))
                        return cur;
                }
            }
            for (int i = cur.ChildCount - 1; i >= 0; --i)
                stack.Push(cur.GetChildAtIndex(i));
        }
        return null;
    }

    /// <summary>
    /// Open a document for streamed processing with the resolver of the request, applying
    /// xsl:strip-space while it is read. Returns <c>null</c> if the document is to be read in full
    /// (no resolver that streams it, a fragment identifier, or a document the reader does not
    /// stream).
    /// </summary>
    /// <exception cref="XPathException">FODC0002 if the document cannot be read.</exception>
    public XdmStreamReader? OpenStreamedDocument(ResourceUri uri)
    {
        var absoluteUri = uri.AbsoluteUri;
        var resolver = this.request.Resolver;
        if (resolver == null || absoluteUri.Contains('#'))
            return null;
        var rules = this.sheet.SpaceRules;
        try
        {
            return resolver.OpenDocumentStream(uri, rules.IsNoStripping ? null : rules.IsStripped);
        }
        catch (XdmStreamUnsupportedException)
        {
            return null;
        }
        catch (Exception ex) when (ex is XmlException or IOException)
        {
            throw new XPathException("FODC0002", "The document '" + absoluteUri + "' cannot be retrieved: " + ex.Message);
        }
    }

    /// <summary>
    /// Record the message of an xsl:message or a failed xsl:assert and pass it to the message listener
    /// of the request, if there is one, right away.
    /// </summary>
    public void AddMessage(XsltMessageKind kind, string text, XdmSequence content, XdmQName? errorCode, AbstractXslNode? node)
    {
        XsltMessage message = new XsltMessage(kind, text, content, errorCode != null, errorCode, node != null ? node.Module.Uri : null, node != null ? node.Line : 0, node != null ? node.Column : 0);
        this.messages.Add(message);
        IXsltMessageListener? listener = this.request.MessageListener;
        if (listener != null)
            listener.OnMessage(message);
    }

    /// <summary>Check whether the request has a message listener.</summary>
    public bool HasMessageListener => this.request.MessageListener != null;

    /// <summary>
    /// Pass a processor warning to the message listener of the request; without a listener nothing
    /// happens. Warnings are not recorded.
    /// </summary>
    public void AddWarning(AbstractXslNode? node, string text)
    {
        IXsltMessageListener? listener = this.request.MessageListener;
        if (listener != null)
            listener.OnWarning(new XsltMessage(XsltMessageKind.Warning, text, XdmSequence.Empty, false, null, node != null ? node.Module.Uri : null, node != null ? node.Line : 0, node != null ? node.Column : 0));
    }

    /// <summary>Get the recorded messages.</summary>
    public List<XsltMessage> Messages => this.messages.Clone;

    /// <summary>Get the texts of the recorded messages.</summary>
    public List<string> MessageTexts => this.messages.GetAllMapped(m => m.Text);

    /// <summary>Record a secondary result.</summary>
    public void AddSecondaryResult(XsltTransformResult. SecondaryResult result)
    {
        this.secondaryResults.Add(result);
    }

    /// <summary>Get the secondary results (xsl:result-document) recorded so far.</summary>
    public List<XsltTransformResult.SecondaryResult> SecondaryResults => this.secondaryResults;

    /// <summary>Get a context in temporary output state.</summary>
    public static XsltContext WithTemporaryOutputState(XsltContext ctx)
    {
        return ctx.Get(CurrentOutputUri) == null ? ctx : ctx.With(CurrentOutputUri, null);
    }

    /// <summary>Check whether a context is in temporary output state.</summary>
    public static bool IsTemporaryOutputState(XsltContext ctx)
    {
        return ctx.Get(CurrentOutputUri) == null;
    }

    /// <summary>Set the output the principal result is written to.</summary>
    public void SetPrincipalOutput(IXsltOutput? @out)
    {
        this.principalOutput = @out;
    }

    /// <summary>Get the output of the principal result.</summary>
    public IXsltOutput? PrincipalOutput => this.principalOutput;

    /// <summary>Set the output definition of the principal result.</summary>
    public void SetPrincipalOutputDefinition(OutputDefinition? def)
    {
        this.principalOutputDefinition = def;
    }

    /// <summary>Get the replacement output definition of the principal result.</summary>
    public OutputDefinition? PrincipalOutputDefinition => this.principalOutputDefinition;

    /// <summary>
    /// Mark the principal result as complete (written by an xsl:result-document without href):
    /// anything written to it afterwards is XTDE1490.
    /// </summary>
    public void SealPrincipalOutput(int size)
    {
        this.principalSealedSize = size;
    }

    /// <summary>Get the size at which the principal output was sealed.</summary>
    public int PrincipalSealedSize => this.principalSealedSize;

    /// <summary>Get the stylesheet element of the principal module.</summary>
    public XslElement? PrincipalRoot => this.sheet.PrincipalModule.Root;
}
