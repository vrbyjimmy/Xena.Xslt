// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using Xena.XPath;
using Xena.XPath.Ast;
using Xena.XPath.Context;
using Xena.XPath.Fn;
using Xena.XPath.Numerics;
using Xena.XPath.Parser;
using Xena.XPath.Pattern;
using Xena.XPath.Xdm;
using Xena.Xslt;
using Xena.Xslt.Instr;
using Xena.Xslt.Model;
using Xena.Xslt.Tree;

namespace Xena.Xslt.Compile;

/// <summary>
/// The context in which stylesheet elements are compiled: the stylesheet being
/// built and the local variables in scope. Immutable; a construct that brings
/// variables into scope for its content compiles the content with
/// <c>WithVariable</c>. This is the main API for instruction
/// compilers.
/// </summary>
internal sealed class CompileContext
{
    /// <summary>
    /// One local variable binding in a singly linked list of the local variables
    /// in scope, innermost first, with the slot of the declaration in the frame
    /// layout of the body (all bindings of one list share one layout). Shared
    /// between contexts, never changed.
    /// </summary>
    internal sealed record Scope(XdmQName Name, VariableSlot Slot, Scope? Next)
    {}

    private readonly StylesheetCompiler compiler;
    private readonly Scope? scope;
    private readonly XdmQName? hiddenGlobal;

    /// <summary>
    /// Create a context without a hidden global variable; used by
    /// StylesheetCompiler with a <code>null</code> scope for the global
    /// context.
    /// </summary>
    internal CompileContext(StylesheetCompiler compiler, Scope? scope)
        : this(compiler, scope, null)
    {
    }

    private CompileContext(StylesheetCompiler compiler, Scope? scope, XdmQName? hiddenGlobal)
    {
        this.compiler = compiler;
        this.scope = scope;
        this.hiddenGlobal = hiddenGlobal;
    }

    /// <summary>Create a context in which a global variable is hidden.</summary>
    public CompileContext WithoutGlobalVariable(XdmQName name)
    {
        return new CompileContext(this.compiler, this.scope, name);
    }

    /// <summary>Get the compiler of this context.</summary>
    public StylesheetCompiler Compiler => this.compiler;

    /// <summary>Get the stylesheet being compiled.</summary>
    public CompiledStylesheet Stylesheet => this.compiler.Stylesheet;

    /// <summary>Get the function library of the stylesheet being compiled.</summary>
    public FunctionLibrary FunctionLibrary => this.compiler.Stylesheet.FunctionLibrary;

    /// <summary>
    /// Bring a local variable into scope. It gets its own slot in the frame
    /// layout of the body (a new layout for the first local variable of a body),
    /// which the run-time binding must use (see <c>GetVariableSlot</c>
    /// and XsltContext.withSlotValue).
    /// </summary>
    public CompileContext WithVariable(XdmQName name)
    {
        VariableFrameLayout layout = this.scope == null ? new VariableFrameLayout() : this.scope.Slot.Layout;
        return new CompileContext(this.compiler, new Scope(name, layout.AllocateSlot(name), this.scope), this.hiddenGlobal);
    }

    /// <summary>Look up the slot of a local variable in scope.</summary>
    public VariableSlot? GetVariableSlot(XdmQName name)
    {
        for (Scope? cur = this.scope; cur != null; cur = cur.Next)
            if (cur.Name.Equals(name))
                return cur.Slot;
        return null;
    }

    /// <summary>Look up the slot of a local variable that must be in scope.</summary>
    public VariableSlot GetVariableSlotOrThrow(XdmQName name)
    {
        VariableSlot? ret = GetVariableSlot(name);
        if (ret == null)
            throw new InvalidOperationException("The variable $" + name.EQName + " is not in scope");
        return ret;
    }

    /// <summary>Create a context without local variables.</summary>
    public CompileContext WithGlobalScopeOnly()
    {
        return this.scope == null ? this : new CompileContext(this.compiler, null, this.hiddenGlobal);
    }

    /// <summary>
    /// The names of all variables in scope: the global variable names of the
    /// compiler in their order, without the global hidden by
    /// <c>WithoutGlobalVariable</c>, followed by the local variables
    /// from the innermost outwards. A local with the same name as a global does
    /// not add a second entry. Package visibility is not applied here (see
    /// <c>CreateStaticContext</c>).
    /// </summary>
    public HashSet<XdmQName> VariablesInScope
    {
        get
        {
            HashSet<XdmQName> ret = new(this.compiler.GlobalVariableNames);
            if (this.hiddenGlobal != null)
                ret.Remove(this.hiddenGlobal);
            for (Scope? cur = this.scope; cur != null; cur = cur.Next)
                ret.Add(cur.Name);
            return ret;
        }
    }

    /// <summary>Check whether an element is processed with XSLT 1.0 behaviour.</summary>
    public bool IsXslt10Behaviour(XslElement el)
    {
        return this.compiler.IsXslt10Behaviour(el);
    }

    /// <summary>
    /// Report the XPath 3.0/3.1 constructs of the expressions on an element of
    /// version 2.0 (at least 2.0, below 3.0) to the compile warning listener, if
    /// <c>XsltCompileOptions.IsWarnOnNewerLanguage</c> is on. A parse-time
    /// setting of the static context only.
    /// </summary>
    private void SetXPath20Check(StaticContext staticCtx, XslElement el)
    {
        XsltCompileOptions options = this.compiler.Options;
        IXsltCompileWarningListener? listener = options.CompileWarningListener;
        if (listener == null || !options.IsWarnOnNewerLanguage)
            return;
        BigDecimal version = el.EffectiveVersion;
        if (version.CompareTo(XslElement.Version20) < 0 || version.CompareTo(XslElement.Version30) >= 0)
            return;
        staticCtx.SetXPath20WarningListener(warning => listener.OnWarning(new XsltCompileWarning("XPath 2.0 is promised by version " +
            version.ToPlainString() +
            ", but " +
            warning.Message +
            " in '" +
            warning.Expression +
            "' on " +
            el.Name.EQName, el.Module.Uri, el.Line, el.Column, warning)));
    }

    /// <summary>
    /// Create the XPath static context for expressions on an element: the
    /// variables of <c>GetVariablesInScope</c>, minus the globals that the
    /// package of the element cannot see when several packages are compiled
    /// together (XSLT 3.0 section 3.5), the function library and the decimal
    /// formats that apply to the element's declaration or package, its
    /// namespaces and base URI (via StaticContexts), and the schema set of
    /// the stylesheet. For an element processed with XSLT 1.0 behaviour (see
    /// <c>IsXslt10Behaviour</c>) XPath 1.0 compatibility mode is on
    /// (XSLT 3.0 section 5.3.1) and unknown functions outside the standard
    /// function namespace are bound to the fallback error function, which raises
    /// XTDE1425 when called (section 3.9.1).
    /// </summary>
    public StaticContext CreateStaticContext(XslElement el)
    {
        StaticContext ret;
        if (this.compiler.Packages != null && this.compiler.Packages.IsMultiPackage)
        {
            // Each package sees its own subset of the globals
            HashSet<XdmQName> variables = VariablesInScope;
            variables.RemoveIf(x => this.compiler.IsGlobalVariableHidden(el, x));
            ret = StaticContexts.Create(el, this.compiler.GetFunctionLibraryFor(el), variables, this.compiler.GetDefaultDecimalFormat(el), this.compiler.GetDecimalFormats(el));
        }
        else
        {
            // The locals are declared one by one, the globals as the set all static
            // contexts share instead of a copy per expression (a stylesheet with
            // hundreds of globals and thousands of expressions spent most of its
            // compilation copying them)
            List<XdmQName> locals = new();
            for (Scope? cur = this.scope; cur != null; cur = cur.Next)
                locals.Add(cur.Name);
            ret = StaticContexts.Create(el, this.compiler.GetFunctionLibraryFor(el), locals, this.compiler.GetDefaultDecimalFormat(el), this.compiler.GetDecimalFormats(el));
            ret.DeclareSharedVariables(this.compiler.GlobalVariableNameSnapshot, this.hiddenGlobal);
        }
        // The locals are bound by slot; innermost first, so that a shadowing one
        // wins
        for (Scope? cur = this.scope; cur != null; cur = cur.Next)
            ret.DeclareFrameVariable(cur.Slot);
        ret.SetSchemaSet(this.compiler.Stylesheet.SchemaSet);
        if (IsXslt10Behaviour(el))
            ret.SetXPath10Compatibility(true).SetUnknownFunctionErrorCode("XTDE1425");
        SetXPath20Check(ret, el);
        // A later change of a run-time field drops the identity again
        ret.InternRunTimeIdentity(this.compiler.RunTimeIdentities);
        return ret;
    }

    /// <summary>
    /// Compile an XPath expression written on an element with a new static
    /// context from <c>CreateStaticContext</c>, for a text value
    /// template without XPath 1.0 compatibility mode and without the fallback
    /// error function. When the compiler collects a StreamabilityIndex,
    /// the parsed expression is recorded in it.
    /// </summary>
    private XPathExpr CompileExpressionImpl(XslElement el, XdmQName? attrName, string exprText, bool textValueTemplate)
    {
        try
        {
            StaticContext sc = CreateStaticContext(el);
            if (textValueTemplate)
                sc.SetXPath10Compatibility(false).SetUnknownFunctionErrorCode(null).InternRunTimeIdentity(this.compiler.RunTimeIdentities);
            IExpr expr = XPathParser.Parse(exprText, sc);
            this.compiler.StreamabilityIndex?.AddExpression(el, exprText, expr);
            XPathExpr ret = new XPathExpr(exprText, expr, sc, el, attrName);
            this.compiler.NoteCompiledExpression(ret);
            return ret;
        }
        catch (XPathException ex) when (XsltException.NeedsLocation(ex, el))
        {
            throw XsltException.Locate(ex, el);
        }
    }

    /// <summary>
    /// Compile an XPath expression written on an element with a new static
    /// context from <c>CreateStaticContext</c>. When the compiler
    /// collects a StreamabilityIndex, the parsed expression is recorded in
    /// it for the streamability check at the end of compilation.
    /// </summary>
    public XPathExpr CompileExpression(XslElement el, string attr, string expr)
    {
        return CompileExpressionImpl(el, new XdmQName(attr), expr, false);
    }

    /// <summary>Compile the expression of a required attribute.</summary>
    public XPathExpr CompileRequiredExpression(XslElement el, string attr)
    {
        string? s = el.GetAttr(attr);
        if (s == null)
            throw XsltException.At(el, "XTSE0010", "xsl:" + el.LocalName + " requires the attribute " + attr);
        return CompileExpression(el, attr, s);
    }

    /// <summary>Compile the expression of an optional attribute.</summary>
    public XPathExpr? CompileOptionalExpression(XslElement el, string attr)
    {
        string? s = el.GetAttr(attr);
        return s == null ? null : CompileExpression(el, attr, s);
    }

    /// <summary>
    /// Split the template text into fixed text and expression parts with
    /// <c>AvtParser.Split</c> and compile each expression part with
    /// String); fixed text parts
    /// are kept as strings.
    /// </summary>
    private Avt CompileAvtImpl(XslElement el, XdmQName? attrName, string text, bool tvt)
    {
        List<object> parts;
        try
        {
            parts = AvtParser.Split(text);
        }
        catch (XPathException ex) when (XsltException.NeedsLocation(ex, el))
        {
            throw XsltException.Locate(ex, el);
        }
        List<object> compiled = new();
        foreach (var part in parts)
            if (part is AvtParser.ExprPart expr)
                compiled.Add(CompileExpressionImpl(el, attrName, expr.Text, tvt));
            else
                compiled.Add(part);
        return new Avt(compiled, tvt);
    }

    /// <summary>Compile an attribute value template.</summary>
    public Avt CompileAvt(XslElement el, XdmQName attrName, string text)
    {
        return CompileAvtImpl(el, attrName, text, false);
    }

    /// <summary>Compile an attribute value template of an attribute without namespace.</summary>
    public Avt CompileAvt(XslElement el, string attr, string text)
    {
        return CompileAvt(el, new XdmQName(attr), text);
    }

    /// <summary>Compile a text value template (XSLT 3.0 section 5.6.2).</summary>
    public Avt CompileTextValueTemplate(XslElement el, string text)
    {
        return CompileAvtImpl(el, null, text, true);
    }

    /// <summary>Compile the attribute value template of an optional attribute.</summary>
    public Avt? CompileOptionalAvt(XslElement el, string attr)
    {
        string? s = el.GetAttr(attr);
        return s == null ? null : CompileAvt(el, attr, s);
    }

    /// <summary>
    /// Compile a pattern (XSLT 3.0 section 5.5); only global variables are in
    /// scope, as a pattern cannot see local variables. When the compiler
    /// collects a StreamabilityIndex, the parsed pattern is recorded in
    /// it.
    /// </summary>
    public CompiledPattern CompilePattern(XslElement el, string patternText)
    {
        try
        {
            StaticContext sc = WithGlobalScopeOnly().CreateStaticContext(el);
            XsltPattern pattern = XsltPatternParser.Parse(patternText, sc);
            this.compiler.StreamabilityIndex?.AddPattern(el, patternText, pattern);
            return new CompiledPattern(pattern, sc);
        }
        catch (XPathException ex) when (XsltException.NeedsLocation(ex, el))
        {
            throw XsltException.Locate(ex, el);
        }
    }

    /// <summary>Parse a sequence type written on an element.</summary>
    public SeqType CompileSequenceType(XslElement el, string type)
    {
        try
        {
            SeqType ret = XPathParser.ParseSequenceType(type, CreateStaticContext(el));
            this.compiler.StreamabilityIndex?.AddSequenceType(el, type, ret);
            return ret;
        }
        catch (XPathException ex) when (XsltException.NeedsLocation(ex, el))
        {
            throw XsltException.Locate(ex, el);
        }
    }

    /// <summary>Resolve a QName-valued attribute.</summary>
    public XdmQName? ResolveQNameAttr(XslElement el, string attr, bool useDefaultNamespace)
    {
        string? s = el.GetAttr(attr);
        if (s == null)
            return null;
        return ResolveQName(el, s, useDefaultNamespace);
    }

    /// <summary>
    /// Resolve a lexical QName or EQName (leading and trailing whitespace is
    /// ignored) against the in-scope namespaces of an element.
    /// </summary>
    public XdmQName ResolveQName(XslElement el, string lexical, bool useDefaultNamespace)
    {
        string s = lexical.JavaTrim();
        if (!XsltNames.IsEQName(s))
            throw XsltException.At(el, "XTSE0020", "'" + lexical + "' is not a valid QName");
        XdmQName? ret = el.ResolveQName(s, useDefaultNamespace);
        if (ret == null)
            throw XsltException.At(el, "XTSE0280", "The prefix of '" + lexical + "' is not bound");
        return ret;
    }

    /// <summary>
    /// Text value templates (XSLT 3.0 section 5.6.2): for an element the lookup
    /// starts at the element itself, for a text node at its parent; a node
    /// without a parent element never expands text.
    /// </summary>
    public static bool IsExpandText(AbstractXslNode node)
    {
        XslElement? start = node is XslElement el ? el : node.Parent;
        if (start == null)
            return false;
        string? s = start.GetInheritedStandardAttr("expand-text");
        return s != null && XsltNames.IsXsltTrue(s);
    }

    /// <summary>Compile a sequence constructor.</summary>
    public SequenceConstructor CompileSequenceConstructor(XslElement parent, List<AbstractXslNode> children)
    {
        return CoreInstructions.CompileSequenceConstructor(this, parent, children);
    }

    /// <summary>
    /// Compile the content of an element, leaving out xsl:param, xsl:sort and
    /// xsl:with-param children, and xsl:context-item children of xsl:template
    /// (under any other parent an xsl:context-item is compiled like other
    /// content).
    /// </summary>
    public SequenceConstructor CompileContent(XslElement el)
    {
        List<AbstractXslNode> children = new();
        foreach (var node in el.Children)
        {
            if (node is XslElement child && child.IsInXslNamespace)
            {
                string local = child.LocalName;
                if ("param".Equals(local) ||
                    "sort".Equals(local) ||
                    "with-param".Equals(local) ||
                    ("context-item".Equals(local) && el.IsXsl("template")))
                    continue;
            }
            children.Add(node);
        }
        return CompileSequenceConstructor(el, children);
    }

    /// <summary>
    /// Compile an xsl:variable or xsl:param and collect the expressions it compiles (for
    /// FunctionPurity.decideInvariantVariables).
    /// </summary>
    public VariableDef CompileVariableCollecting(XslElement el, VariableKind kind, List<XPathExpr> exprs)
    {
        return this.compiler.CompileCollecting(exprs, () => CompileVariable(el, kind));
    }

    /// <summary>
    /// Note a compiled local variable for the decision at the end of the compilation whether its
    /// value is the same within a transformation.
    /// </summary>
    public void RegisterLocalVariable(LocalVariable variable)
    {
        this.compiler.RegisterLocalVariable(variable);
    }

    /// <summary>
    /// Compile an instruction element (XSLT instruction, extension instruction or
    /// literal result element).
    /// </summary>
    public IInstruction? CompileInstruction(XslElement el)
    {
        return CoreInstructions.CompileInstruction(this, el);
    }

    /// <summary>Compile xsl:variable, xsl:param or xsl:with-param.</summary>
    public VariableDef CompileVariable(XslElement el, VariableKind kind)
    {
        return CoreInstructions.CompileVariable(this, el, kind);
    }

    /// <summary>Compile the xsl:with-param children of an instruction.</summary>
    public List<VariableDef> CompileWithParams(XslElement el)
    {
        List<VariableDef> ret = new();
        foreach (var child in el.GetXslChildren("with-param"))
            ret.Add(CompileVariable(child, VariableKind.WithParam));
        return ret;
    }

    /// <summary>Compile the xsl:sort children of an instruction.</summary>
    public List<SortKeyDef> CompileSortKeys(XslElement el)
    {
        List<SortKeyDef> ret = new();
        foreach (var child in el.GetXslChildren("sort"))
            ret.Add(SortKeyDef.Compile(this, child));
        return ret;
    }
}
