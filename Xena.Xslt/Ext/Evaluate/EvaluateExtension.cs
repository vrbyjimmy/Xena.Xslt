// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using Xena.XPath;
using Xena.XPath.Ast;
using Xena.XPath.Context;
using Xena.XPath.Eval;
using Xena.XPath.Fn;
using Xena.XPath.Parser;
using Xena.XPath.Value;
using Xena.XPath.Xdm;
using Xena.Xslt.Compile;
using Xena.Xslt.Instr;
using Xena.Xslt.Model;
using Xena.Xslt.Runtime;
using Xena.Xslt.Tree;

namespace Xena.Xslt.Ext.Evaluate;

/// <summary>
/// xsl:evaluate (XSLT 3.0 section 10.4): an XPath expression constructed at run
/// time is compiled and evaluated. Its static context has the namespaces of the
/// instruction (or of the namespace-context node), only the variables supplied
/// by xsl:with-param and with-params, and the functions of the stylesheet
/// without the XSLT functions that depend on the context of the stylesheet and
/// without non-public stylesheet functions. Every static error of the target
/// expression is the dynamic error XTDE3160.
/// </summary>
public sealed class EvaluateExtension : IXsltExtension
{
    /// <summary>Extension data key: the function library of dynamic expressions.</summary>
    private static readonly object KeyLibrary = new object();

    /// <summary>
    /// XSLT functions that are not in the static context of a dynamic expression
    /// (XSLT 3.0 section 10.4.1).
    /// </summary>
    private static readonly HashSet<string> ExcludedFunctions = ["current", "current-group", "current-grouping-key", "current-merge-group", "current-merge-key", "current-output-uri", "regex-group", "system-property", "element-available", "function-available", "type-available", "unparsed-entity-uri", "unparsed-entity-public-id"];

    /// <summary>Create the extension. Instantiated by reflection when the XsltExtensionRegistry is built.</summary>
    public EvaluateExtension()
    {}

    /// <summary>
    /// Check whether a stylesheet function may be called from a dynamic
    /// expression (XSLT 3.0 section 10.4.1): only functions with visibility
    /// public or final are in its static context.
    /// </summary>
    private static bool IsPublic(UserFunction func)
    {
        string? s = func.Visibility;
        return "public".Equals(s) || "final".Equals(s);
    }

    /// <summary>
    /// Build the function library of dynamic expressions from the library of
    /// the stylesheet: start with a child of the shared default XPath library and add every
    /// function of the stylesheet library that is not already there by name and
    /// arity, except the context-dependent XSLT functions of
    /// .EXCLUDED_FUNCTIONS (in the fn namespace) and stylesheet
    /// functions that are not public or final.
    /// </summary>
    private static FunctionLibrary CreateLibrary(FunctionLibrary sheetLib)
    {
        FunctionLibrary ret = FunctionLibrary.Default .CreateChild();
        foreach (var def in sheetLib.AllFunctions)
        {
            XdmQName name = def.Name;
            if (ret.GetFunction(name, def.Arity) != null)
                continue;
            if (XdmConstants.NsFn.Equals(name.NamespaceUri) && ExcludedFunctions.Contains(name.LocalName))
                continue;
            if (def.Impl.Target is UserFunction func && !IsPublic(func))
                continue;
            ret.RegisterParsed(name, def.ParamTypes, def.ReturnType, def.Impl, def.IsFocusDependent);
        }
        return ret.Freeze();
    }

    /// <summary>
    /// Create the static context of the target expression (XSLT 3.0 section
    /// 10.4.1). It starts from the static context of the xsl:evaluate element
    /// with the reduced function library built at compile time (or the full
    /// stylesheet library if that is missing), the given variables, and the
    /// default decimal formats. If a namespace-context node is given, all
    /// namespaces except <code>xml</code> are replaced by the in-scope
    /// namespaces of that node, and its default namespace (or none) becomes the
    /// default element namespace. A non-<code>null</code> base URI replaces the
    /// static base URI.
    /// </summary>
    private static StaticContext CreateStaticContext(XsltContext ctx, XslElement el, IXdmNode? namespaceNode, string? baseUri, IEnumerable<XdmQName> variables)
    {
        CompiledStylesheet sheet = ctx.Engine .Stylesheet;
        FunctionLibrary? lib = (FunctionLibrary)sheet.GetExtensionData(KeyLibrary)!;
        StaticContext ret = StaticContexts.Create(el, lib != null ? lib : sheet.FunctionLibrary, variables, null, null);
        if (namespaceNode != null)
        {
            ret.RemoveAllNamespacesExceptXml();
            string @default = "";
            foreach (var entry in namespaceNode.GetInScopeNamespaces() .EntrySet())
                if (entry.Key .IsEmpty)
                    @default = entry.Value;
                else
                    if (!"xml".Equals(entry.Key))
                        ret.DeclareNamespace(entry.Key, entry.Value);
            ret.SetDefaultElementNamespace(@default);
        }
        if (baseUri != null)
            ret.SetBaseUri(baseUri);
        return ret;
    }

    /// <summary>
    /// Compile xsl:evaluate (XSLT 3.0 section 10.4) and mark the stylesheet as
    /// needing the dynamic function library (built by the compile finisher in
    /// .register). At run time:
    /// <ol>
    /// <li>the xpath expression is evaluated to a string (items joined with a
    /// space);</li>
    /// <li>schema-aware must be yes/no (or the boolean synonyms), otherwise
    /// XTDE0030;</li>
    /// <li>the variables are the xsl:with-param values, overridden by the
    /// entries of the with-params map; a with-params value that is not a single
    /// map, or a key that is not an <code>xs:QName</code>, raises XTTE3165;</li>
    /// <li>namespace-context must select exactly one node, otherwise
    /// XTTE3170;</li>
    /// <li>base-uri is resolved against the static base URI of the
    /// instruction;</li>
    /// <li>the target expression is parsed with the static context of
    /// ._createStaticContext, including the schema components of the
    /// stylesheet if schema-aware is yes; any parse or static error becomes
    /// XTDE3160;</li>
    /// <li>context-item selecting more than one item raises XTTE3210; an empty
    /// result or no attribute leaves the focus absent;</li>
    /// <li>the expression is evaluated with only that focus, no current item
    /// and only the supplied variables;
    /// the result is converted to the as type by the function conversion rules,
    /// a failure being reported as XPTY0004, and appended to the output.</li>
    /// </ol>
    /// </summary>
    private static IInstruction CompileEvaluate(CompileContext ctx, XslElement el)
    {
        XPathExpr xPath = ctx.CompileRequiredExpression(el, "xpath");
        XPathExpr? contextItem = ctx.CompileOptionalExpression(el, "context-item");
        XPathExpr? namespaceContext = ctx.CompileOptionalExpression(el, "namespace-context");
        XPathExpr? withParams = ctx.CompileOptionalExpression(el, "with-params");
        Avt? baseUri = ctx.CompileOptionalAvt(el, "base-uri");
        Avt? schemaAware = ctx.CompileOptionalAvt(el, "schema-aware");
        string? asText = el.GetAttr("as");
        SeqType? @as = asText == null ? null : ctx.CompileSequenceType(el, asText);
        List<VariableDef> @params = ctx.CompileWithParams(el);
        ctx.Stylesheet .PutExtensionData(KeyLibrary, true);
        return new CompiledInstruction(el, (rtCtx, rtOut) => {
            string exprText = xPath.EvaluateString(rtCtx, " ");
            bool schemaAwareFlag = false;
            if (schemaAware != null)
            {
                string s = schemaAware.Evaluate(rtCtx);
                if (!XsltNames.IsXsltBooleanLexical(s))
                    throw new XPathException("XTDE0030", "schema-aware='" + s + "' is not yes or no");
                schemaAwareFlag = XsltNames.IsXsltTrue(s);
            }
            // The variables of the target expression; with-params wins
            OrderedDictionary<XdmQName, XdmSequence> vars = new();
            foreach (var param in ParamValue.Evaluate(@params, rtCtx))
                vars.Put(param.Name, param.Value()!);
            if (withParams != null)
            {
                XdmSequence mapSeq = withParams.Evaluate(rtCtx);
                if (mapSeq.Count != 1 || !(mapSeq.Get(0) is XdmMap map))
                    throw new XPathException("XTTE3165", "The with-params attribute of xsl:evaluate must be a map");
                foreach (var entry in map.Entries())
                {
                    XdmAtomic key = entry.Key;
                    if (key.Type != AtomicType.QName)
                        throw new XPathException("XTTE3165", "The keys of the with-params map of xsl:evaluate must be xs:QName values");
                    vars.Put((XdmQName)key.Value, entry.Value);
                }
            }
            // The namespace context
            IXdmNode? namespaceNode = null;
            if (namespaceContext != null)
            {
                XdmSequence ns = namespaceContext.Evaluate(rtCtx);
                if (ns.Count != 1 || !(ns.Get(0) is IXdmNode node))
                    throw new XPathException("XTTE3170", "The namespace-context attribute of xsl:evaluate must select a single node");
                namespaceNode = node;
            }
            string? baseUriText = null;
            if (baseUri != null)
            {
                string? @static = el.StaticBaseUri;
                string s = baseUri.Evaluate(rtCtx);
                baseUriText = @static == null ? s : FnUri.ResolveUri(s, @static);
            }
            // Compile the target expression
            StaticContext sc = CreateStaticContext(rtCtx, el, namespaceNode, baseUriText, vars.KeySet());
            // schema-aware="yes": the schema components of the stylesheet are in
            // scope (XSLT 3.0 section 10.4.1)
            if (schemaAwareFlag)
                sc.SetSchemaSet(rtCtx.Engine .Stylesheet .SchemaSet);
            IExpr expr;
            try
            {
                expr = XPathParser.Parse(exprText, sc);
            }
            catch (XPathException ex)
            {
                throw new XPathException("XTDE3160", "The xsl:evaluate expression '" + exprText + "' has a static error: " + ex.Message, ex);
            }
            // The focus
            IXdmItem? focus = null;
            if (contextItem != null)
            {
                XdmSequence items = contextItem.Evaluate(rtCtx);
                if (items.Count > 1)
                    throw new XPathException("XTTE3210", "The context-item attribute of xsl:evaluate selects " + items.Count + " items");
                if (!items.IsEmpty)
                    focus = items.Get(0);
            }
            DynamicContext dyn = rtCtx.DynamicContext
                .WithoutFocusAndVariables()
                                                                    .WithFocus(focus, focus == null ? 0 : 1, focus == null ? 0 : 1)
                                                                    .WithCurrentItem(null)
                                                                    .WithStaticContext(sc);
            foreach (var entry in vars.EntrySet())
                dyn = dyn.WithVariable(entry.Key, entry.Value);
            XdmSequence result = XPathEvaluator.Evaluate(expr, dyn);
            if (@as != null)
                result = SequenceTypeMatcher.Convert(result, @as, dyn, "XPTY0004");
            rtOut.AppendAll(result);
        });
    }

    public void Register(XsltExtensionRegistry registry)
    {
        registry.RegisterInstruction("evaluate", EvaluateExtension.CompileEvaluate);
        registry.RegisterSystemPropertyYes("supports-dynamic-evaluation");
        registry.RegisterCompileFinisher(ctx => {
            CompiledStylesheet sheet = ctx.Stylesheet;
            if (sheet.GetExtensionData(KeyLibrary) != null)
                sheet.PutExtensionData(KeyLibrary, CreateLibrary(sheet.FunctionLibrary));
        });
    }
}
