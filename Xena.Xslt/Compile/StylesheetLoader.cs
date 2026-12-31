// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using System.Text;
using Xena.XPath;
using Xena.XPath.Ast;
using Xena.XPath.Context;
using Xena.XPath.Eval;
using Xena.XPath.Fn;
using Xena.XPath.Ops;
using Xena.XPath.Parser;
using Xena.XPath.Value;
using Xena.XPath.Xdm;
using Xena.XPath.Xdm.Schema;
using Xena.Xslt;
using Xena.Xslt.Fn;
using Xena.Xslt.Pkg;
using Xena.Xslt.Tree;

namespace Xena.Xslt.Compile;

/// <summary>
/// Loads the stylesheet modules and performs static processing (XSLT 3.0
/// sections 3.9 to 3.13): shadow attributes, use-when, static variables and
/// parameters, xsl:include and xsl:import, all in stylesheet tree order. Then
/// the modules are arranged by import precedence.
/// </summary>
internal sealed class StylesheetLoader
{
    /// <summary>
    /// The top-level declarations of one import precedence: the declarations of a
    /// module together with those of the modules it includes, in declaration
    /// order. <code>importLo</code> is the index of the lowest level that belongs
    /// to the module's import subtree (its own index if it imports nothing).
    /// </summary>
    public sealed record Level(List<XslElement> Declarations, int ImportLo)
    {}

    /// <summary>
    /// The deepest nesting the loader and the checks over the stylesheet tree
    /// accept: of elements within a module (counting the elements of the
    /// modules loaded from it) and of modules within xsl:include, xsl:import and
    /// xsl:use-package. Deeper input is rejected with XPDY0130 (an
    /// implementation limit) instead of exhausting the stack.
    /// </summary>
    public const int MaxDepth = 1000;

    private readonly XsltCompileOptions options;
    private readonly FunctionLibrary staticFunctions;
    private OrderedDictionary<XdmQName, XdmSequence> staticValues = new();
    private Dictionary<XslElement, XslModule> loadedModules = new();
    private readonly List<XslModule> allModules = new();
    private readonly List<string> loadStack = new();
    // Import precedence groups: a module and the modules it includes share one;
    // the stack holds the groups of the modules being loaded (import ancestors)
    private readonly List<object> groupStack = new();
    private Dictionary<XdmQName, object> staticGroups = new();
    private readonly PackageModel packages = new PackageModel();
    private Dictionary<XslElement, XslModule> usedPackages = new();
    // The packages being loaded, innermost last
    private readonly List<PackageUnit> packageStack = new();
    private PackageRegistry? registry;
    // "variable" or "param" per static name
    private Dictionary<XdmQName, string> staticKinds = new();
    // The nesting depth of _build, including the elements of loaded modules
    private int buildDepth;

    /// <summary>
    /// Create a loader. The function library for static expressions is a child
    /// of the shared default library with the XSLT functions allowed in static expressions,
    /// the extension functions registered by the user through
    /// <c>XsltExtensionRegistry.RegisterFunctions</c> and through
    /// <c>XsltCompileOptions.AddFunctionContributor</c>, and the system-property function of the claims of the options (streaming,
    /// backwards compatibility).
    /// </summary>
    public StylesheetLoader(XsltCompileOptions options)
    {
        this.options = options;
        this.staticFunctions = FunctionLibrary.Default.CreateChild();
        XsltFunctions.RegisterStatic(this.staticFunctions);
        // The extension functions of the user are visible to function-available in static expressions,
        // as at run time (they may also be called there)
        XsltExtensionRegistry.Instance.ContributeUserFunctions(this.staticFunctions);
        foreach (var contributor in options.FunctionContributors())
            contributor(this.staticFunctions);
        XsltFunctions.RegisterClaims(this.staticFunctions, options.IsStreamingClaim, options.IsBackwardsCompatibleClaim);
    }

    /// <summary>Get the values of the static variables and parameters.</summary>
    public OrderedDictionary<XdmQName, XdmSequence> StaticValues => this.staticValues;

    /// <summary>Get the packages of the compilation.</summary>
    public PackageModel Packages => this.packages;

    /// <summary>Get all loaded stylesheet modules.</summary>
    public List<XslModule> AllModules => this.allModules;

    /// <summary>
    /// Create the static context for a static expression (XSLT 3.0 section 9.7)
    /// on an element: its namespaces and base URI, the static function library,
    /// the static variables declared so far and no decimal formats.
    /// </summary>
    private StaticContext CreateStaticContext(XslElement el)
    {
        StaticContext ret = StaticContexts.Create(el, this.staticFunctions, this.staticValues.KeySet(), null, null);
        // Static expressions of a schema-aware stylesheet see the built-in types
        // (the imported schemas are not known yet); this also makes
        // system-property('xsl:is-schema-aware') report "yes"
        if (this.options.IsSchemaAware && XdmSchemaSupport.IsAvailable)
            ret.SetSchemaSet(XdmSchemaSupport.GetBuiltinSchemaSet());
        return ret;
    }


    private IResourceResolver GetResolver()
    {
        IResourceResolver? ret = this.options.Resolver;
        return ret != null ? ret : new FileResourceResolver(this.options.IsLoadExternalEntities);
    }

    /// <summary>
    /// Evaluate an expression in the static context of an element (use-when,
    /// static variables, shadow attributes).
    /// </summary>
    private XdmSequence EvaluateStatic(XslElement el, string exprText)
    {
        try
        {
            StaticContext sc = CreateStaticContext(el);
            IExpr expr = XPathParser.Parse(exprText, sc);
            DynamicContext dc = new DynamicContext(sc);
            dc.SetResourceResolver(GetResolver());
            // fn:transform in a static expression inherits the options (see XsltTransformHandler)
            dc.SetHost(this.options);
            foreach (var entry in this.staticValues.EntrySet())
                dc = dc.WithVariable(entry.Key, entry.Value);
            return XPathEvaluator.Evaluate(expr, dc);
        }
        catch (XPathException ex) when (XsltException.NeedsLocation(ex, el))
        {
            throw XsltException.Locate(ex, el);
        }
    }

    /// <summary>
    /// Evaluate an attribute value template statically, as needed for a shadow
    /// attribute (XSLT 3.0 section 3.13.2): each expression part is evaluated
    /// with String), its result atomized and
    /// the string values joined with single spaces; fixed parts are copied.
    /// </summary>
    private string EvaluateStaticAvt(XslElement el, string value)
    {
        List<object> parts;
        try
        {
            parts = AvtParser.Split(value);
        }
        catch (XPathException ex) when (XsltException.NeedsLocation(ex, el))
        {
            throw XsltException.Locate(ex, el);
        }
        StringBuilder sb = new StringBuilder();
        foreach (var part in parts)
            if (part is AvtParser.ExprPart expr)
            {
                bool first = true;
                foreach (var item in Atomizer.Atomize(EvaluateStatic(el, expr.Text)))
                {
                    if (!first)
                        sb.Append(' ');
                    sb.Append(Atomizer.GetStringValue(item));
                    first = false;
                }
            }
            else
                sb.Append((string)part);
        return sb.ToString();
    }

    /// <summary>
    /// Replace the shadow attributes of an XSLT element (XSLT 3.0 section
    /// 3.13.2): each attribute in no namespace whose local name starts with an
    /// underscore and has at least one more character is evaluated as a static
    /// attribute value template, removed, and its value set on the attribute
    /// named without the underscore (overwriting one that is present). Literal
    /// result elements are left alone.
    /// </summary>
    private void ExpandShadowAttributes(XslElement el)
    {
        bool xsl = el.IsInXslNamespace;
        foreach (var entry in el.AllAttributes.EntrySet())
        {
            XdmQName name = entry.Key;
            string local = name.LocalName;
            if (local.Length < 2 || local[0] != '_')
                continue;
            XdmQName target;
            // Shadow attributes exist on XSLT elements only; xsl:_name on a literal
            // result element is an error reported by the validator (XTSE0805)
            if (xsl && name.NamespaceUri.IsEmpty)
                target = new XdmQName("", local[1..]);
            else
                continue;
            string value = EvaluateStaticAvt(el, entry.Value);
            el.RemoveAttribute(name);
            el.SetAttribute(target, value);
        }
    }

    /// <summary>
    /// Conditional element inclusion (XSLT 3.0 section 3.13.1): evaluate the
    /// [xsl:]use-when attribute of the element statically and take its effective
    /// boolean value. An evaluation error of an unknown XSLT element in forwards
    /// compatible mode excludes the element instead of being raised.
    /// </summary>
    private bool IsUseWhenFalse(XslElement el)
    {
        string? useWhen = el.GetStandardAttr("use-when");
        if (useWhen == null)
            return false;
        try
        {
            return !Atomizer.GetEffectiveBooleanValue(EvaluateStatic(el, useWhen));
        }
        catch (XPathException)
        {
            // An unknown XSLT element under forwards-compatible processing whose
            // use-when cannot be evaluated is simply excluded
            if (el.IsInXslNamespace && el.IsForwardsCompatible && !XsltElementSpecs.IsKnown(el.LocalName))
                return true;
            throw;
        }
    }

    private static bool HasContent(IXdmNode src)
    {
        int n = src.ChildCount;
        for (int i = 0; i < n; ++i)
        {
            IXdmNode child = src.GetChildAtIndex(i);
            if (child.IsElement || (child.IsText && !XsltNames.IsWhitespaceOnly(child.Value)))
                return true;
        }
        return false;
    }

    /// <summary>
    /// Process a static xsl:variable or xsl:param (XSLT 3.0 section 9.6) when it
    /// is met in tree order, so later static expressions can refer to it. The
    /// value is the externally supplied static parameter value (xsl:param only),
    /// else the value of the select expression, else the empty sequence if an
    /// <code>as</code> attribute is present, otherwise a zero-length string; it is
    /// then converted to the <code>as</code> type with the function conversion
    /// rules (error XTTE0590). A second declaration of the same name is resolved
    /// by import precedence: if the earlier one belongs to a module that imports
    /// the current one (its group is still on the stack), the earlier value
    /// stays; if it belongs to the same precedence group the new value replaces
    /// it; otherwise both must agree in kind and be deep-equal, and the new
    /// value takes over.
    /// </summary>
    private void ProcessStaticDeclaration(XslElement el)
    {
        XdmQName? name = el.ResolveQName(el.GetAttr("name") == null ? "" : el.GetAttr("name"!)!, false);
        if (name == null)
            throw XsltException.At(el, "XTSE0020", "The name of a static variable is not a valid QName");
        if (!el.HasAttr("select") && HasContent(el.Source))
            throw XsltException.At(el, "XTSE0010", "A static xsl:" + el.LocalName + " must not have content");
        XdmSequence? value = null;
        if (el.IsXsl("param"))
            value = this.options.StaticParams().Get(name)!;
        if (value == null)
        {
            string? select = el.GetAttr("select");
            if (select != null)
                value = EvaluateStatic(el, select);
            else
            {
                if (el.IsXsl("param") && XsltNames.IsXsltTrue(el.GetAttr("required")))
                    throw XsltException.At(el, "XTDE0050", "No value was supplied for the required static parameter $" + name.EQName);
                value = el.HasAttr("as") ? XdmSequence.Empty : XdmSequence.Of(XdmAtomic.String(""));
            }
        }
        string? @as = el.GetAttr("as");
        if (@as != null)
        {
            try
            {
                StaticContext sc = CreateStaticContext(el);
                SeqType type = XPathParser.ParseSequenceType(@as, sc);
                value = SequenceTypeMatcher.Convert(value, type, new DynamicContext(sc), "XTTE0590");
            }
            catch (XPathException ex) when (XsltException.NeedsLocation(ex, el))
            {
                throw XsltException.Locate(ex, el);
            }
        }
        object? group = this.groupStack.IsEmpty ? null : this.groupStack[^1];
        object? prevGroup = this.staticGroups.Get(name);
        if (prevGroup != null || this.staticValues.ContainsKey(name))
        {
            // An earlier declaration of an importing module has the higher import
            // precedence and stays in effect
            if (prevGroup != group && this.groupStack.Contains(prevGroup!))
                return;
            // An earlier declaration with lower import precedence must agree, in
            // kind (variable or param) as well as in value
            if (prevGroup != group)
            {
                bool same;
                try
                {
                    same = el.LocalName.Equals(this.staticKinds.Get(name)) &&
                        AtomicComparator.DeepEqual(this.staticValues.Get(name)!, value, null, new DynamicContext(CreateStaticContext(el)));
                }
                catch (XPathException)
                {
                    same = false;
                }
                if (!same)
                    throw XsltException.At(el, "XTSE3450", "The static variable $" + name.EQName + " is inconsistent with a declaration of lower import precedence");
            }
        }
        this.staticValues.Put(name, value);
        this.staticGroups.Put(name, group!);
        this.staticKinds.Put(name, el.LocalName);
    }

    /// <summary>
    /// Find the first element in document order (depth-first, with an explicit
    /// stack) whose <code>xml:id</code> or <code>id</code> attribute, trimmed,
    /// equals the ID; used for a fragment identifier in the href of xsl:include
    /// or xsl:import (XSLT 3.0 section 3.12).
    /// </summary>
    private static IXdmNode? FindById(IXdmNode root, string idText)
    {
        List<IXdmNode> stack = new();
        stack.Add(root);
        while (!stack.IsEmpty)
        {
            IXdmNode cur = stack.RemoveLast();
            if (cur.IsElement)
            {
                IXdmNode? xmlId = cur.GetAttribute(XdmConstants.NsXml, "id");
                IXdmNode? id = cur.GetAttribute("", "id");
                if ((xmlId != null && idText.Equals(xmlId.Value!.JavaTrim())) || (id != null && idText.Equals(id.Value!.JavaTrim())))
                    return cur;
            }
            for (int i = cur.ChildCount - 1; i >= 0; --i)
                stack.Add(cur.GetChildAtIndex(i));
        }
        return null;
    }


    private static IXdmNode? GetDocumentElement(IXdmNode doc)
    {
        if (doc.IsElement)
            return doc;
        int n = doc.ChildCount;
        for (int i = 0; i < n; ++i)
            if (doc.GetChildAtIndex(i).IsElement)
                return doc.GetChildAtIndex(i);
        return null;
    }


    private static string StripFragment(string s)
    {
        int n = s.IndexOf('#');
        return n < 0 ? s : s[0..n];
    }

    /// <summary>
    /// Load the module referenced by an xsl:include or xsl:import (XSLT 3.0
    /// sections 3.11.1 to 3.11.3). The href is resolved against the static base
    /// URI of the element when that is absolute; a fragment identifier selects
    /// the element with that ID (an embedded module, section 3.12). An empty URI,
    /// or one equal to the base URI without its fragment, refers to the
    /// document of the including module itself. The referenced element must be
    /// an XSLT element other than xsl:package, or the outermost element of a
    /// simplified stylesheet (with xsl:version). An xsl:import starts a new
    /// import precedence group, an xsl:include joins the group of the including
    /// module; the module is loaded recursively with
    /// boolean).
    /// </summary>
    private XslModule LoadReferencedModule(XslElement includeEl)
    {
        string? href = includeEl.GetAttr("href");
        if (href == null)
            throw XsltException.At(includeEl, "XTSE0010", "xsl:" + includeEl.LocalName + " requires an href attribute");
        string uri;
        string? @base = includeEl.StaticBaseUri;
        try
        {
            uri = @base != null && FnUri.IsAbsoluteUri(@base) ? FnUri.ResolveUri(href.JavaTrim(), @base) : href.JavaTrim();
        }
        catch (XPathException ex)
        {
            throw XsltException.At(includeEl, "XTSE0165", "Invalid href '" + href + "': " + ex.Message);
        }
        string? fragment = null;
        int hash = uri.IndexOf('#');
        if (hash >= 0)
        {
            fragment = uri[(hash + 1)..];
            uri = uri[0..hash];
        }
        string key = uri + (fragment == null ? "" : "#" + fragment);
        if (this.loadStack.Contains(key))
            throw XsltException.At(includeEl, includeEl.IsXsl("import") ? "XTSE0210" : "XTSE0180", "The stylesheet module '" + key + "' includes or imports itself");
        IXdmNode? doc;
        if (uri.IsEmpty || (@base != null && uri.Equals(StripFragment(@base))))
            doc = includeEl.Module.SourceDocument;
        else
        {
            try
            {
                doc = GetResolver().ResolveStylesheetModule(ResourceUri.Of(uri, StripFragment(href.JavaTrim()), @base));
            }
            catch (XPathException ex)
            {
                // A resolver that fails (e.g. one that refuses the URI): not
                // retrievable either, with its reason
                throw XsltException.At(includeEl, "XTSE0165", "The stylesheet module '" + uri + "' cannot be retrieved: " + ex.Message, ex);
            }
            if (doc == null)
                throw XsltException.At(includeEl, "XTSE0165", "The stylesheet module '" + uri + "' cannot be retrieved");
            if (doc.DocumentUri == null && doc.IsDocument)
                doc.DocumentUri = uri;
        }
        IXdmNode? root;
        if (fragment != null)
        {
            root = FindById(doc, fragment);
            if (root == null)
                throw XsltException.At(includeEl, "XTSE0165", "No element with ID '" + fragment + "' in '" + uri + "'");
        }
        else
            root = GetDocumentElement(doc)!;
        if (root == null)
            throw XsltException.At(includeEl, "XTSE0165", "The stylesheet module '" + uri + "' has no document element");
        if (XsltNames.NsXsl.Equals(root.Name!.NamespaceUri) && "package".Equals(root.Name.LocalName))
            throw XsltException.At(includeEl, "XTSE0165", "'" + uri + "' is an xsl:package, which cannot be the target of xsl:" + includeEl.LocalName);
        // Section 3.11.1: a resource that is neither an XSLT element nor a
        // simplified stylesheet module does not contain a stylesheet module
        if (!XsltNames.NsXsl.Equals(root.Name.NamespaceUri) &&
            root.GetAttribute(XsltNames.NsXsl, "version") == null)
            throw XsltException.At(includeEl, "XTSE0165", "'" + uri + "' does not contain a stylesheet module");
        this.loadStack.Add(key);
        this.groupStack.Add(includeEl.IsXsl("import") || this.groupStack.IsEmpty ? new object() : this.groupStack[^1]);
        try
        {
            return LoadModule(root, uri, false);
        }
        finally
        {
            this.loadStack.RemoveLast();
            this.groupStack.RemoveLast();
        }
    }

    /// <summary>
    /// Load the package named by an xsl:use-package (XSLT 3.0 section 3.5.2)
    /// through the PackageRegistry (created on first use) as a new
    /// package unit with its own import precedence group, and record the use on
    /// the using package (the innermost one being loaded).
    /// </summary>
    private XslModule LoadUsedPackage(XslElement useEl)
    {
        if (this.registry == null)
            this.registry = new PackageRegistry(this.options);
        PackageRegistry.ResolvedPackage resolved = this.registry.Resolve(useEl);
        foreach (var active in this.packageStack)
            if (active.Key.Equals(resolved.Key))
                throw XsltException.At(useEl, "XTSE3005", "The package '" + resolved.Name + "' is used recursively");
        PackageUnit @using = this.packageStack[^1];
        PackageUnit unit = this.packages.CreateUnit(resolved.Key, false);
        this.packageStack.Add(unit);
        this.groupStack.Add(new object());
        try
        {
            XslModule ret = LoadModule(resolved.Root, resolved.BaseUri, false);
            @using.Uses().Add(new PackageUnit.Use(useEl, unit));
            return ret;
        }
        finally
        {
            this.packageStack.RemoveLast();
            this.groupStack.RemoveLast();
        }
    }

    /// <summary>
    /// Build the processed element for a source element; <code>null</code> if
    /// use-when excludes it. The attributes are copied, the element is appended
    /// to its parent, its shadow attributes are expanded and its use-when is
    /// evaluated (an excluded element is removed again with its whole subtree,
    /// which is never built). On a top-level XSLT element a static variable or
    /// parameter is processed, and an xsl:include, xsl:import or xsl:use-package
    /// loads its target module at once, so all static processing happens in
    /// stylesheet tree order. The children are built last.
    /// </summary>
    private XslElement? Build(XslModule module, IXdmNode src, XslElement? parent, bool topLevel)
    {
        XslElement el = new XslElement(module, src);
        if (this.buildDepth >= MaxDepth)
            throw XsltException.At(el, "XPDY0130", "The stylesheet is nested more than " + MaxDepth + " levels deep");
        this.buildDepth++;
        try
        {
            int attrs = src.AttributeCount;
            for (int i = 0; i < attrs; ++i)
            {
                IXdmNode attr = src.GetAttributeAtIndex(i);
                el.SetAttribute(attr.Name!, attr.Value!);
            }
            if (parent != null)
                parent.AppendChild(el);
            ExpandShadowAttributes(el);
            if (IsUseWhenFalse(el))
            {
                if (parent != null)
                    parent.RemoveLastChild();
                return null;
            }
            if (topLevel && el.IsInXslNamespace)
            {
                if ((el.IsXsl("param") || el.IsXsl("variable")) && XsltNames.IsXsltTrue(el.GetAttr("static")))
                    ProcessStaticDeclaration(el);
                else
                    if (el.IsXsl("include") || el.IsXsl("import"))
                        this.loadedModules.Put(el, LoadReferencedModule(el));
                    else
                        if (el.IsXsl("use-package"))
                            this.usedPackages.Put(el, LoadUsedPackage(el));
            }
            BuildChildren(module, src, el);
            return el;
        }
        finally
        {
            this.buildDepth--;
        }
    }

    /// <summary>
    /// Build the children of an element: adjacent text nodes are merged into one
    /// XslText located at the first of them, elements are built with
    /// boolean), comments and
    /// processing instructions are dropped. Children of the outermost XSLT
    /// element of a module that is not simplified are top-level.
    /// </summary>
    private void BuildChildren(XslModule module, IXdmNode src, XslElement el)
    {
        bool childrenTopLevel = el.Parent == null && el.IsInXslNamespace && !module.IsSimplified;
        StringBuilder text = new StringBuilder();
        int textLine = 0;
        int textColumn = 0;
        int children = src.ChildCount;
        for (int i = 0; i < children; ++i)
        {
            IXdmNode child = src.GetChildAtIndex(i);
            XdmNodeKind kind = child.Kind;
            if (kind == XdmNodeKind.Text)
            {
                if (text.Length == 0)
                {
                    textLine = child.Line;
                    textColumn = child.Column;
                }
                text.Append(child.Value);
            }
            else
                if (kind == XdmNodeKind.Element)
                {
                    if (text.Length > 0)
                    {
                        el.AppendChild(new XslText(module, text.ToString(), textLine, textColumn));
                        text.Length = 0;
                    }
                    Build(module, child, el, childrenTopLevel);
                }
        }
        if (text.Length > 0)
            el.AppendChild(new XslText(module, text.ToString(), textLine, textColumn));
    }

    /// <summary>
    /// Load one module from its outermost element and build its processed tree,
    /// including all modules and packages it references. For the principal
    /// module the first import precedence group and the principal package unit
    /// are started. The outermost element must be xsl:stylesheet, xsl:transform
    /// or xsl:package, or a literal result element with xsl:version (a
    /// simplified stylesheet, XSLT 3.0 section 3.8). If use-when on the
    /// outermost element is false, the module keeps the element but none of its
    /// children (XSLT 3.0 section 3.13.1); this is not checked for a simplified
    /// principal module.
    /// </summary>
    public XslModule LoadModule(IXdmNode rootSrc, string? uri, bool principal)
    {
        XslModule module = new XslModule(uri, rootSrc.Root);
        this.allModules.Add(module);
        if (principal)
        {
            this.groupStack.Add(new object());
            this.packageStack.Add(this.packages.CreateUnit(uri != null ? uri : "#principal", true));
        }
        this.packages.AddModule(this.packageStack[^1], module);
        XdmQName? rootName = rootSrc.Name;
        if (!XsltNames.NsXsl.Equals(rootName!.NamespaceUri))
        {
            if (rootSrc.GetAttribute(XsltNames.NsXsl, "version") == null)
            {
                XslElement tmp = new XslElement(module, rootSrc);
                throw XsltException.At(tmp, "XTSE0150", "A simplified stylesheet requires an xsl:version attribute");
            }
            module.SetSimplified(true);
        }
        else
        {
            string local = rootName.LocalName;
            if (!"stylesheet".Equals(local) && !"transform".Equals(local) && !"package".Equals(local))
            {
                XslElement tmp = new XslElement(module, rootSrc);
                throw XsltException.At(tmp, "XTSE0010", "The outermost element of a stylesheet module must be xsl:stylesheet");
            }
        }
        XslElement root = new XslElement(module, rootSrc);
        int attrs = rootSrc.AttributeCount;
        for (int i = 0; i < attrs; ++i)
        {
            IXdmNode attr = rootSrc.GetAttributeAtIndex(i);
            root.SetAttribute(attr.Name!, attr.Value!);
        }
        module.SetRoot(root);
        ExpandShadowAttributes(root);
        // Section 3.13.1: use-when false on the outermost element excludes all its
        // children (but not the element or its attributes) - on the principal
        // module too
        if ((!principal || !module.IsSimplified) && IsUseWhenFalse(root))
            return module;
        BuildChildren(module, rootSrc, root);
        return module;
    }

    private bool ContainsUsePackage(XslModule module, int depth)
    {
        if (module.Root == null || module.IsSimplified)
            return false;
        if (depth >= MaxDepth)
            throw XsltException.At(module.Root, "XPDY0130", "The modules are nested more than " + MaxDepth + " levels deep");
        foreach (var child in module.Root.ElementChildren)
        {
            if (child.IsXsl("use-package"))
                return true;
            XslModule? sub = this.loadedModules.Get(child);
            if (sub != null && child.IsXsl("include") && ContainsUsePackage(sub, depth + 1))
                return true;
        }
        return false;
    }

    /// <summary>
    /// Collect the import precedence levels of a module recursively, lowest
    /// precedence first (XSLT 3.0 section 3.11.3). The levels of each imported
    /// module come before the module's own level, in import order; an included
    /// module contributes its imported levels likewise, while its own
    /// declarations are merged into the including module's level at the point
    /// of the xsl:include. A used package is placed like an imported module, and
    /// the declarations inside its xsl:override elements join the using
    /// module's level. The <code>importLo</code> of sub-levels is shifted by the
    /// number of levels before them.
    /// </summary>
    private List<Level> Gather(XslModule module, int depth)
    {
        if (depth >= MaxDepth)
            throw XsltException.At(module.Root, "XPDY0130", "The modules are nested more than " + MaxDepth + " levels deep");
        List<Level> ret = new();
        List<XslElement> own = new();
        if (module.IsSimplified)
            own.Add(module.Root!);
        else
            foreach (var child in module.Root!.ElementChildren)
            {
                XslModule? used = this.usedPackages.Get(child);
                if (used != null)
                {
                    // A used package sits below the using package, like an imported
                    // module; the declarations of xsl:override join the using package
                    int levelBase = ret.Count;
                    foreach (var level in Gather(used, depth + 1))
                        ret.Add(new Level(level.Declarations, level.ImportLo + levelBase));
                    foreach (var @override in child.GetXslChildren("override"))
                        own.AddAll(@override.ElementChildren);
                    continue;
                }
                XslModule? sub = this.loadedModules.Get(child);
                if (sub == null)
                {
                    own.Add(child);
                    continue;
                }
                List<Level> subLevels = Gather(sub, depth + 1);
                int @base = ret.Count;
                List<Level> rebased = new();
                foreach (var level in subLevels)
                    rebased.Add(new Level(level.Declarations, level.ImportLo + @base));
                if (child.IsXsl("import"))
                {
                    if (ContainsUsePackage(sub, 0))
                        throw XsltException.At(child, "XTSE3008", "The module imported here contains an xsl:use-package; use xsl:include to bring one in");
                    ret.AddAll(rebased);
                }
                else
                {
                    ret.AddAll(rebased.SubList(0, rebased.Count - 1));
                    own.AddAll(rebased[^1].Declarations);
                }
            }
        ret.Add(new Level(own, 0));
        return ret;
    }

    /// <summary>
    /// Arrange the declarations of all modules by import precedence and assign
    /// the precedence to each top-level element. A declaration inside
    /// xsl:override passes its precedence on to the xsl:override and its
    /// xsl:use-package parent.
    /// </summary>
    public List<Level> ArrangeByPrecedence(XslModule principal)
    {
        List<Level> ret = Gather(principal, 0);
        for (int i = 0; i < ret.Count; ++i)
            foreach (var decl in ret.Get(i).Declarations)
            {
                decl.SetPrecedence(i, ret.Get(i).ImportLo);
                if (PackageModel.IsOverride(decl))
                {
                    // xsl:override and xsl:use-package take the precedence of the
                    // overriding declarations
                    decl.Parent!.SetPrecedence(i, ret.Get(i).ImportLo);
                    decl.Parent.Parent!.SetPrecedence(i, ret.Get(i).ImportLo);
                }
            }
        return ret;
    }
}
