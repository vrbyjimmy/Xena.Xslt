// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using System.Numerics;
using Xena.XPath;
using Xena.XPath.Context;
using Xena.XPath.Eval;
using Xena.XPath.Fn;
using Xena.XPath.Ops;
using Xena.XPath.Value;
using Xena.XPath.Xdm;
using Xena.Xslt.Compile;
using Xena.Xslt.Runtime;
using Xena.Xslt.Schema;
using Xena.Xslt.Tree;

namespace Xena.Xslt.Fn;

/// <summary>
/// The functions XSLT 3.0 adds to XPath (section 20, a port of go-xslt's
/// functions.go): system-property, function-available, element-available,
/// type-available, available-system-properties (also in static expressions),
/// and at run time current, key, document, regex-group, current-output-uri,
/// unparsed-entity-uri/-public-id, copy-of, snapshot and stream-available.
/// </summary>
internal sealed class XsltFunctions
{
    /// <summary>The system properties in the XSLT namespace.</summary>
    private static readonly string[] SystemProperties = { "version",
        "vendor",
        "vendor-url",
        "product-name",
        "product-version",
        "is-schema-aware",
        "supports-serialization",
        "supports-backwards-compatibility",
        "supports-namespace-axis",
        "supports-streaming",
        "supports-dynamic-evaluation",
        "supports-higher-order-functions",
        "xpath-version",
        "xsd-version" };

    private static readonly string Ns = XdmConstants.NsFn;

    private static readonly XsltFunctions Instance = new XsltFunctions();

    private XsltFunctions()
    {}

    /// <summary>Resolve a lexical QName or EQName argument against the static context.</summary>
    private static XdmQName? ResolveName(StaticContext sc, string name, string defaultNamespace)
    {
        string s = XsltNames.TrimXmlWhitespace(name);
        if (s.StartsWith("Q{", StringComparison.Ordinal))
        {
            if (!XsltNames.IsEQName(s))
                return null;
            int close = s.IndexOf('}');
            return new XdmQName(s[2..close], s[(close + 1)..]);
        }
        if (!XsltNames.IsLexicalQName(s))
            return null;
        int n = s.IndexOf(':');
        if (n < 0)
            return new XdmQName(defaultNamespace, s);
        string prefix = s[0..n];
        string? uri = "xml".Equals(prefix) ? XdmConstants.NsXml : sc.GetNamespaceUri(prefix);
        if (uri == null)
            return null;
        return new XdmQName(uri, s[(n + 1)..], prefix);
    }


    private static string GetString(XdmSequence seq)
    {
        return seq.IsEmpty ? "" : ((XdmAtomic)seq.Get(0)).StringValue;
    }

    /// <summary>
    /// Get the value of a system property in the XSLT namespace
    /// (fn:system-property).
    /// </summary>
    public static string GetSystemProperty(string localName)
    {
        return (localName) switch
        {
            "version" => "3.0",
                "vendor" => "Xena",
                "product-name" => "Xena.Xslt",
                "vendor-url" => "https://github.com/vrbyjimmy/Xena.Xslt",
                "product-version" => "1.0",
                "is-schema-aware" or "supports-backwards-compatibility" or "supports-streaming" or "supports-dynamic-evaluation" => XsltExtensionRegistry.Instance
                .IsSystemPropertyYes(localName) ? "yes"
                : "no",
                "supports-serialization" or "supports-namespace-axis" or "supports-higher-order-functions" => "yes",
                "xpath-version" => "3.1",
                "xsd-version" => XsdVersionId(StaticContext.DefaultXsdVersion),
                _ => "",
        };
    }

    /// <summary>
    /// fn:system-property (XSLT 3.0 section 20.4.4). The argument is resolved as
    /// a QName or EQName (an unprefixed name is in no namespace). A property in
    /// the XSLT namespace gets its value from .getSystemProperty, with
    /// three overrides that depend on the stylesheet: is-schema-aware is "yes"
    /// exactly when the static context has a schema set, xsd-version is the XSD
    /// version of the built-in datatypes of the static context (the native schema
    /// provider still compiles imported schemas as XSD 1.1),
    /// supports-streaming is "yes" when the stylesheet was compiled with the
    /// streaming claim, and supports-backwards-compatibility is "yes" when it
    /// was compiled with the backwards compatibility claim (section 20.4.4: the
    /// processor offers the XSLT 1.0 compatibility feature). Any other name gives
    /// the empty string.
    /// </summary>
    private static XdmSequence SystemPropertyImpl(DynamicContext ctx, List<XdmSequence> args, bool streamingClaim, bool backwardsCompatibleClaim)
    {
        string nameText = GetString(args.Get(0));
        XdmQName? name = ResolveName(ctx.StaticContext, nameText, "");
        if (name == null)
            throw new XPathException("XTDE1390", "'" + nameText + "' is not a valid QName with a bound prefix");
        string value = XsltNames.NsXsl.Equals(name.NamespaceUri) ? GetSystemProperty(name.LocalName) : "";
        // Schema-awareness is a property of the stylesheet: its static contexts
        // carry the in-scope schema definitions
        if (XsltNames.NsXsl.Equals(name.NamespaceUri) && "is-schema-aware".Equals(name.LocalName))
            value = ctx.StaticContext.SchemaSet != null ? "yes" : "no";
        // The XSD version of the built-in datatypes is the one of the static
        // context (schemas compiled by the schema provider may use another one)
        if (XsltNames.NsXsl.Equals(name.NamespaceUri) && "xsd-version".Equals(name.LocalName))
            value = XsdVersionId(ctx.StaticContext.XsdVersion);
        // So is the streaming claim (XsltCompileOptions.SetStreamingClaim)
        if (streamingClaim && XsltNames.NsXsl.Equals(name.NamespaceUri) && "supports-streaming".Equals(name.LocalName))
            value = "yes";
        // And the backwards compatibility claim
        // (XsltCompileOptions.setBackwardsCompatibleClaim)
        if (backwardsCompatibleClaim &&
            XsltNames.NsXsl.Equals(name.NamespaceUri) &&
            "supports-backwards-compatibility".Equals(name.LocalName))
            value = "yes";
        return XdmSequence.Of(XdmAtomic.String(value));
    }

    /// <summary>
    /// fn:function-available (XSLT 3.0 section 24.1.1). An unprefixed name is in
    /// the default function namespace. With an arity argument the function is
    /// looked up by name and arity in the function library of the static
    /// context (a negative arity or one of 10000 or more is never available);
    /// without it, any arity counts.
    /// </summary>
    private static XdmSequence FunctionAvailable(DynamicContext ctx, List<XdmSequence> args)
    {
        string nameText = GetString(args.Get(0));
        StaticContext sc = ctx.StaticContext;
        XdmQName? name = ResolveName(sc, nameText, sc.DefaultFunctionNamespace);
        if (name == null)
            throw new XPathException("XTDE1400", "'" + nameText + "' is not a valid QName with a bound prefix");
        FunctionLibrary lib = sc.FunctionLibrary;
        bool ret;
        if (args.Count > 1)
        {
            long arity = ClampToLong(((XdmAtomic)args.Get(1).Get(0)).BigIntegerValue);
            ret = arity >= 0 && arity < 10_000 && lib.GetFunction(name, (int)arity) != null;
        }
        else
            ret = lib.ContainsName(name);
        return XdmSequence.Of(XdmAtomic.Bool(ret));
    }

    /// <summary>
    /// fn:element-available (XSLT 3.0 section 24.2.2). An unprefixed name is in
    /// the default namespace in scope (xmlns). Only names in the XSLT namespace
    /// can be available: every element known to XsltElementSpecs
    /// (declarations and other non-instructions included) except
    /// xsl:import-schema when the stylesheet is not schema-aware, and every
    /// instruction or declaration registered by an extension.
    /// </summary>
    private static XdmSequence ElementAvailable(DynamicContext ctx, List<XdmSequence> args)
    {
        string nameText = GetString(args.Get(0));
        StaticContext sc = ctx.StaticContext;
        // XSLT 3.0 section 24.2.2: an unprefixed name is in the default namespace
        // in scope (xmlns), not in the default element namespace
        XdmQName? name = ResolveName(sc, nameText, sc.InScopeDefaultNamespace);
        if (name == null)
            throw new XPathException("XTDE1440", "'" + nameText + "' is not a valid QName with a bound prefix");
        // Every XSLT element is available (catalog-006 checks all names used in
        // the suite, xsl:transform and xsl:when included), except
        // xsl:import-schema, as this processor is not schema-aware
        string local = name.LocalName;
        bool schemaAware = sc.SchemaSet != null;
        bool ret = XsltNames.NsXsl.Equals(name.NamespaceUri) &&
            ((XsltElementSpecs.IsKnown(local) && (schemaAware || !"import-schema".Equals(local))) ||
            XsltExtensionRegistry.Instance.IsImplemented(local));
        return XdmSequence.Of(XdmAtomic.Bool(ret));
    }

    /// <summary>
    /// fn:type-available (XSLT 3.0 section 24.1.4). An unprefixed name is in the
    /// default element/type namespace. In the XML Schema namespace, the built-in
    /// atomic types (not the internal numeric and error pseudo types) and
    /// xs:anyType, xs:anySimpleType, xs:untyped, xs:NMTOKENS, xs:ENTITIES and
    /// xs:IDREFS are available. A name in any other namespace is available if
    /// the stylesheet is schema-aware and its imported schemas define a type of
    /// that name.
    /// </summary>
    private static XdmSequence TypeAvailable(DynamicContext ctx, List<XdmSequence> args)
    {
        string nameText = GetString(args.Get(0));
        StaticContext sc = ctx.StaticContext;
        XdmQName? name = ResolveName(sc, nameText, sc.DefaultElementNamespace);
        if (name == null)
            throw new XPathException("XTDE1428", "'" + nameText + "' is not a valid QName with a bound prefix");
        bool ret = false;
        if (XdmConstants.NsXs.Equals(name.NamespaceUri))
            switch (name.LocalName)
            {
                case "anyType" or "anySimpleType" or "untyped" or "NMTOKENS" or "ENTITIES" or "IDREFS":
                    ret = true;
                    break;
                default:
                    AtomicType? type = AtomicType.GetFromLocalName(name.LocalName);
                    ret = type != null && type != AtomicType.Numeric && type != AtomicType.Error;
                    break;
            }
        else
            if (sc.SchemaSet != null)
            {
                // A type of the imported schemas
                ret = sc.SchemaSet.GetTypeDefinition(name) != null;
            }
        return XdmSequence.Of(XdmAtomic.Bool(ret));
    }

    /// <summary>fn:available-system-properties (XSLT 3.0 section 20.4.5).</summary>
    private static XdmSequence AvailableSystemProperties(DynamicContext ctx, List<XdmSequence> args)
    {
        List<IXdmItem> ret = new();
        foreach (var s in SystemProperties)
            ret.Add(XdmAtomic.QName(new XdmQName(XsltNames.NsXsl, s, "xsl")));
        return XdmSequence.Of(ret);
    }

    /// <summary>
    /// Register the functions available in static expressions (use-when, static
    /// variables, shadow attributes).
    /// </summary>
    public static void RegisterStatic(FunctionLibrary lib)
    {
        lib.Register(Ns, "system-property", "(xs:string) as xs:string", (rtCtx, fnArgs) => SystemPropertyImpl(rtCtx, fnArgs, false, false));
        lib.Register(Ns, "function-available", "(xs:string) as xs:boolean", XsltFunctions.FunctionAvailable);
        lib.Register(Ns, "function-available", "(xs:string, xs:integer) as xs:boolean", XsltFunctions.FunctionAvailable);
        lib.Register(Ns, "element-available", "(xs:string) as xs:boolean", XsltFunctions.ElementAvailable);
        lib.Register(Ns, "type-available", "(xs:string) as xs:boolean", XsltFunctions.TypeAvailable);
        lib.Register(Ns, "available-system-properties", "() as xs:QName*", XsltFunctions.AvailableSystemProperties);
        // Extension functions of EXSLT - Common, also visible to function-available
        ExsltCommon.Register(lib);
    }

    /// <summary>
    /// Get the XSLT context behind a dynamic context, for the functions that
    /// need the running transformation.
    /// </summary>
    private static XsltContext Xslt(DynamicContext ctx, string function)
    {
        XsltContext? ret = XsltContext.Of(ctx);
        if (ret == null)
            throw new XPathException("XPST0017", "The function " + function + "() is only available during a transformation");
        return ret;
    }

    /// <summary>
    /// fn:key (XSLT 3.0 section 20.2.2). The key name is resolved as a QName or
    /// EQName (an unprefixed name is in no namespace). The tree searched is
    /// that of the third argument, of which only the descendants-or-self are
    /// returned, or with two arguments the whole tree of the context node. The
    /// lookup itself, including the error for an undeclared key, is done by
    /// Engine.findKeyNodes.
    /// </summary>
    private static XdmSequence Key(DynamicContext ctx, List<XdmSequence> args)
    {
        XsltContext xCtx = Xslt(ctx, "key");
        string nameText = GetString(args.Get(0));
        StaticContext sc = ctx.StaticContext;
        Engine engine = xCtx.Engine;
        // Optimisation: the name of one of the last key() calls in the same static context (a literal
        // name, called per node) is not resolved again
        XdmQName? name = engine.GetRecentKeyName(nameText, sc);
        if (name == null)
        {
            name = ResolveName(sc, nameText, "")!;
            if (name == null)
                throw new XPathException("XTDE1260", "'" + nameText + "' is not a valid key name");
            engine.SetRecentKeyName(nameText, sc, name);
        }
        IXdmNode top;
        if (args.Count > 2)
        {
            top = (IXdmNode)args.Get(2).Get(0);
            if (!top.Root.IsDocument)
                throw new XPathException("XTDE1270", "The third argument of key() is not in a tree rooted at a document node");
        }
        else
        {
            if (!(ctx.ContextItem is IXdmNode node))
                throw new XPathException(ctx.ContextItem == null ? "XTDE1270" : "XPTY0004", "key() with two arguments requires a node as context item");
            top = node.Root;
            if (!top.IsDocument)
                throw new XPathException("XTDE1270", "key() with two arguments requires the context node to be in a tree rooted at a document node");
        }
        return engine.FindKeyNodes(xCtx, name, args.Get(1), top);
    }

    /// <summary>
    /// fn:document (XSLT 3.0 section 20.1). Each item of the first argument
    /// gives URI references: a node is atomized and each atomic value is one
    /// reference, resolved against the base URI of that node; any other item
    /// is one reference, resolved against the static base URI. A second
    /// argument replaces these bases with its base URI. A reference is trimmed
    /// and converted from an IRI; an absolute reference is used as it is, a
    /// relative one is resolved when the base is absolute (and used as it is
    /// with a relative base). Each URI is loaded through the
    /// document cache of the engine (so repeated calls return the same node);
    /// a fragment identifier that selects nothing contributes no node. The
    /// result is in document order without duplicates.
    /// </summary>
    private static XdmSequence DocumentImpl(DynamicContext ctx, List<XdmSequence> args)
    {
        XsltContext xCtx = Xslt(ctx, "document");
        Engine engine = xCtx.Engine;
        bool fixedBaseFlag = args.Count > 1;
        string? fixedBaseText = fixedBaseFlag ? FnAccessor.GetBaseUri((IXdmNode)args.Get(1).Get(0)) : null;
        XdmSequence.Builder result = new XdmSequence.Builder();
        foreach (var item in args.Get(0))
        {
            string? @base;
            List<string> refs = new();
            if (item is IXdmNode node)
            {
                @base = fixedBaseFlag ? fixedBaseText : FnAccessor.GetBaseUri(node);
                foreach (var atom in Atomizer.Atomize(XdmSequence.Of(node)))
                    refs.Add(Atomizer.GetStringValue(atom));
            }
            else
            {
                @base = fixedBaseFlag ? fixedBaseText : ctx.StaticContext.BaseUri!;
                refs.Add(Atomizer.GetStringValue(item));
            }
            foreach (var @ref in refs)
            {
                string trimmed = FnUri.IriToUri(@ref.JavaTrim());
                if (@base == null && FnUri.IsValidUriReference(trimmed) && !FnUri.IsAbsoluteUri(trimmed))
                    throw new XPathException("XTDE1162", "The relative URI reference '" + trimmed + "' in document() has no base URI");
                string uri;
                try
                {
                    uri = @base != null && FnUri.IsAbsoluteUri(@base) ? FnUri.ResolveUri(trimmed, @base) : trimmed;
                }
                catch (XPathException)
                {
                    throw new XPathException("FODC0005", "Invalid URI '" + trimmed + "' in document()");
                }
                IXdmNode? doc = engine.GetDocument(xCtx, ResourceUri.Of(uri, trimmed, @base));
                if (doc != null)
                    result.Add(doc);
            }
        }
        return NodeSorter.SortAndDeduplicate(result.Build());
    }

    /// <summary>
    /// fn:regex-group (XSLT 3.0 section 17.2): the captured substring of group
    /// n of the current xsl:analyze-string match; group 0 is the whole match.
    /// </summary>
    private static XdmSequence RegexGroup(DynamicContext ctx, List<XdmSequence> args)
    {
        XsltContext? xCtx = XsltContext.Of(ctx);
        string[]? groups = xCtx == null ? null : xCtx.State.RegexGroups;
        long n = ClampToLong(((XdmAtomic)args.Get(0).Get(0)).BigIntegerValue);
        if (groups == null || n < 0 || n >= groups.Length || groups[(int)n] == null)
            return XdmSequence.Of(XdmAtomic.String(""));
        return XdmSequence.Of(XdmAtomic.String(groups[(int)n]));
    }

    /// <summary>
    /// fn:current-output-uri (XSLT 3.0 section 25.3.1): the absolute URI of the
    /// result being written, as set by xsl:result-document or the transformation
    /// start.
    /// </summary>
    private static XdmSequence CurrentOutputUriImpl(DynamicContext ctx, List<XdmSequence> args)
    {
        XsltContext? xCtx = XsltContext.Of(ctx);
        if (xCtx == null)
            return XdmSequence.Empty;
        string uri = xCtx.Get(Engine.CurrentOutputUri);
        return uri == null || uri.IsEmpty ? XdmSequence.Empty : XdmSequence.Of(XdmAtomic.AnyUri(uri));
    }

    /// <summary>
    /// fn:unparsed-entity-uri and fn:unparsed-entity-public-id (XSLT 3.0
    /// sections 20.4.2 and 20.4.3): look up an unparsed entity declared in the
    /// DTD of the document that contains the given node (or the context node).
    /// </summary>
    private static XdmSequence UnparsedEntityImpl(DynamicContext ctx, List<XdmSequence> args, bool publicId)
    {
        string code = publicId ? "XTDE1380" : "XTDE1370";
        IXdmNode node;
        if (args.Count > 1)
            node = (IXdmNode)args.Get(1).Get(0);
        else
        {
            IXdmItem? ctxItem = ctx.ContextItem;
            if (ctxItem == null)
                throw new XPathException(code, "The function requires a context node, but the context item is absent");
            if (!(ctxItem is IXdmNode ctxNode))
                throw new XPathException("XPTY0004", "The function requires a node as context item");
            node = ctxNode;
        }
        IXdmNode root = node.Root;
        if (!root.IsDocument)
            throw new XPathException(code, "The node is not in a tree rooted at a document node");
        string?[]? entity = root.GetUnparsedEntity(GetString(args.Get(0)));
        if (entity == null)
            return XdmSequence.Of(publicId ? XdmAtomic.String("") : XdmAtomic.AnyUri(""));
        if (publicId)
            return XdmSequence.Of(XdmAtomic.String(entity[1] == null ? "" : entity[1]!));
        return XdmSequence.Of(XdmAtomic.AnyUri(entity[0]!));
    }

    /// <summary>
    /// fn:copy-of (XSLT 3.0 section 18.3): every node of the input (or of the
    /// context item without an argument) is replaced by a deep copy that keeps
    /// namespaces and type annotations and becomes the root of a new tree with
    /// fixed-up namespaces and fresh document order; other items are returned
    /// unchanged. Copying an attribute checks XTTE0950 first.
    /// </summary>
    private static XdmSequence CopyOf(DynamicContext ctx, List<XdmSequence> args)
    {
        XdmSequence input;
        if (args.IsEmpty)
        {
            if (ctx.ContextItem == null)
                throw new XPathException("XPDY0002", "The context item is absent");
            input = XdmSequence.Of(ctx.ContextItem);
        }
        else
            input = args.Get(0);
        XdmSequence.Builder ret = new XdmSequence.Builder();
        foreach (var item in input)
            if (item is IXdmNode node)
            {
                if (node.IsAttribute)
                    ValidationRequest.CheckPreserveCopy(node, true);
                IXdmNode copy = NodeCopier.CopyDeep(node, true, true);
                NamespaceFixup.Finish(copy);
                ret.Add(copy);
            }
            else
                ret.Add(item);
        return ret.Build();
    }

    /// <summary>
    /// Snapshot one node (XSLT 3.0 section 18.4): the node is copied deeply and
    /// its ancestors shallowly (each with its attributes and namespaces, the
    /// document node with its unparsed entities), so that the copy keeps its
    /// ancestry. For an attribute or namespace node, its parent element is
    /// copied without children but with all its attributes and namespaces and
    /// its base URI, and the matching attribute (by name) or namespace node (by
    /// name and value) of that copy is returned. A parentless node is simply
    /// copied deeply. The new tree gets fixed-up namespaces and fresh document
    /// order.
    /// </summary>
    private static IXdmNode SnapshotNode(IXdmNode node)
    {
        // Copy the ancestors shallowly (with their attributes and namespaces) and
        // the node deeply; return the copy of the node
        List<IXdmNode> ancestors = new();
        IXdmNode? start = node.IsAttribute || node.Kind == XdmNodeKind.Namespace ? node.Parent
            : node;
        if (start == null)
        {
            IXdmNode ret = NodeCopier.CopyDeep(node, true, true);
            NamespaceFixup.Finish(ret);
            return ret;
        }
        for (IXdmNode? cur = start.Parent!; cur != null; cur = cur.Parent)
            ancestors.Insert(0, cur);
        IXdmNode? parentCopy = null;
        IXdmNode? root = null;
        foreach (var anc in ancestors)
        {
            IXdmNode copy = NodeCopier.CopyShallow(anc);
            // The copied document node keeps the unparsed entities, as with a deep
            // copy
            NodeCopier.CopyUnparsedEntities(anc, copy);
            if (anc.IsElement)
            {
                NodeCopier.CopyNamespaces(anc, copy, parentCopy == null);
                for (int i = 0; i < anc.AttributeCount; ++i)
                    copy.AddAttribute(NodeCopier.CopyShallow(anc.GetAttributeAtIndex(i)));
            }
            if (parentCopy != null)
                parentCopy.AppendChild(copy);
            else
                root = copy;
            parentCopy = copy;
        }
        IXdmNode startCopy;
        if (start == node)
            startCopy = NodeCopier.CopyDeep(start, true, true);
        else
        {
            // An attribute or namespace node is grafted to a copy of its parent
            // that has the parent's attributes and namespaces, but no children
            startCopy = NodeCopier.CopyShallow(start);
            NodeCopier.CopyNamespaces(start, startCopy, parentCopy == null);
            for (int i = 0; i < start.AttributeCount; ++i)
                startCopy.AddAttribute(NodeCopier.CopyShallow(start.GetAttributeAtIndex(i)));
            string? @base = FnAccessor.GetBaseUri(start);
            if (@base != null)
                startCopy.BaseUri = @base;
        }
        if (parentCopy != null)
            parentCopy.AppendChild(startCopy);
        else
            root = startCopy;
        NamespaceFixup.Finish(root);
        if (start == node)
            return startCopy;
        if (node.IsAttribute)
            return startCopy.GetAttribute(node.Name!.NamespaceUri, node.Name.LocalName)!;
        foreach (var ns in startCopy.GetNamespaceNodes())
            if (ns.StringValue.Equals(node.StringValue) && Equals(ns.Name, node.Name))
                return ns;
        return startCopy;
    }

    /// <summary>
    /// fn:snapshot (XSLT 3.0 section 18.4): every node of the input (or of the
    /// context item without an argument) is replaced by its snapshot (see
    /// ._snapshotNode); other items are returned unchanged.
    /// </summary>
    private static XdmSequence Snapshot(DynamicContext ctx, List<XdmSequence> args)
    {
        XdmSequence input;
        if (args.IsEmpty)
        {
            if (ctx.ContextItem == null)
                throw new XPathException("XPDY0002", "The context item is absent");
            input = XdmSequence.Of(ctx.ContextItem);
        }
        else
            input = args.Get(0);
        XdmSequence.Builder ret = new XdmSequence.Builder();
        foreach (var item in input)
            ret.Add(item is IXdmNode node ? SnapshotNode(node) : item);
        return ret.Build();
    }

    private static int SkipDoctype(string s, int start)
    {
        int depth = 0;
        for (int i = start; i < s.Length; ++i)
            switch (s[i])
            {
                case '[':
                    depth++;
                    break;
                case ']':
                    depth--;
                    break;
                case '>':
                    if (depth <= 0)
                        return i + 1;
                    break;
                default:
                    break;
            }
        return -1;
    }

    /// <summary>
    /// Whether the text, after its XML prolog (BOM, whitespace, XML declaration,
    /// processing instructions, comments and a DOCTYPE declaration with any
    /// internal subset), begins with an element start tag. Only the prolog is
    /// inspected: whether the rest of the document is well-formed is exactly what
    /// a streaming processor cannot know up front.
    /// </summary>
    private static bool StartsWithXmlElement(string text)
    {
        string s = text.StartsWith("﻿", StringComparison.Ordinal) ? text[1..] : text;
        int i = 0;
        while (true)
        {
            while (i < s.Length && (s[i] == ' ' || s[i] == '\t' || s[i] == '\n' || s[i] == '\r'))
                i++;
            if (i >= s.Length || s[i] != '<')
                return false;
            if (s.StartsWithAt("<?", i))
            {
                int j = s.IndexOf("?>", i, StringComparison.Ordinal);
                if (j < 0)
                    return false;
                i = j + 2;
            }
            else
                if (s.StartsWithAt("<!--", i))
                {
                    int j = s.IndexOf("-->", i + 4, StringComparison.Ordinal);
                    if (j < 0)
                        return false;
                    i = j + 3;
                }
                else
                    if (s.StartsWithAt("<!DOCTYPE", i))
                    {
                        i = SkipDoctype(s, i);
                        if (i < 0)
                            return false;
                    }
                    else
                    {
                        if (i + 1 >= s.Length)
                            return false;
                        char c = s[i + 1];
                        return c == '_' || c == ':' || (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || c >= 0x80;
                    }
        }
    }

    /// <summary>
    /// fn:stream-available (XSLT 3.0 section 18.1.3): true when the resource can
    /// be retrieved and begins as well-formed XML. A truncated document or one
    /// with two top-level elements still starts streamably; a missing file, a
    /// non-XML file or one that is nothing but a DTD does not.
    /// </summary>
    private static XdmSequence StreamAvailable(DynamicContext ctx, List<XdmSequence> args)
    {
        if (args.Get(0).IsEmpty)
            return XdmSequence.Of(XdmAtomic.Bool(false));
        string href = Atomizer.GetStringValue(args.Get(0).Get(0));
        if (href.IsEmpty || !FnUri.IsValidUriReference(href))
            return XdmSequence.Of(XdmAtomic.Bool(false));
        string uri;
        if (FnUri.IsAbsoluteUri(href))
            uri = href;
        else
        {
            string? @base = ctx.StaticContext.BaseUri;
            if (@base == null || !FnUri.IsAbsoluteUri(@base))
                return XdmSequence.Of(XdmAtomic.Bool(false));
            uri = FnUri.ResolveUri(href, @base);
        }
        string? text;
        try
        {
            text = ctx.ResourceResolver
                .ResolveText(ResourceUri.Of(uri, href, ctx.StaticContext.BaseUri), null);
        }
        catch (XPathException)
        {
            text = null;
        }
        return XdmSequence.Of(XdmAtomic.Bool(text != null && StartsWithXmlElement(text)));
    }

    /// <summary>
    /// Replace <code>system-property</code> in a library that already has the
    /// static functions by one for a stylesheet compiled with the streaming
    /// claim or the backwards compatibility claim:
    /// <code>system-property('xsl:supports-streaming')</code> resp.
    /// <code>system-property('xsl:supports-backwards-compatibility')</code> then
    /// reports "yes". Without any claim the library is not changed.
    /// </summary>
    public static void RegisterClaims(FunctionLibrary lib, bool streamingClaim, bool backwardsCompatibleClaim)
    {
        if (streamingClaim || backwardsCompatibleClaim)
            lib.Register(Ns, "system-property", "(xs:string) as xs:string", (rtCtx, fnArgs) => SystemPropertyImpl(rtCtx, fnArgs, streamingClaim, backwardsCompatibleClaim));
    }

    /// <summary>
    /// Register the XSLT functions available during a transformation (including
    /// the static ones).
    /// </summary>
    public static void RegisterRuntime(FunctionLibrary lib)
    {
        RegisterStatic(lib);
        lib.Register(Ns, "current", "() as item()", FnContext.XsltCurrent, true);
        lib.Register(Ns, "key", "(xs:string, xs:anyAtomicType*) as node()*", XsltFunctions.Key, true);
        lib.Register(Ns, "key", "(xs:string, xs:anyAtomicType*, node()) as node()*", XsltFunctions.Key);
        lib.Register(Ns, "document", "(item()*) as node()*", XsltFunctions.DocumentImpl);
        lib.Register(Ns, "document", "(item()*, node()) as node()*", XsltFunctions.DocumentImpl);
        // A dynamic call (regex-group#1) has no captured substrings (XSLT 3.0
        // section 5.3.4), whatever xsl:analyze-string encloses the call
        lib.Register(Ns, "regex-group", "(xs:integer) as xs:string", XsltFunctions.RegexGroup, false, (rtCtx, fnArgs) => XdmSequence.Of(XdmAtomic.String("")));
        lib.Register(Ns, "current-output-uri", "() as xs:anyURI?", XsltFunctions.CurrentOutputUriImpl, true);
        lib.Register(Ns, "unparsed-entity-uri", "(xs:string) as xs:anyURI", (rtCtx, fnArgs) => UnparsedEntityImpl(rtCtx, fnArgs, false), true);
        lib.Register(Ns, "unparsed-entity-uri", "(xs:string, node()) as xs:anyURI", (rtCtx, fnArgs) => UnparsedEntityImpl(rtCtx, fnArgs, false));
        lib.Register(Ns, "unparsed-entity-public-id", "(xs:string) as xs:string", (rtCtx, fnArgs) => UnparsedEntityImpl(rtCtx, fnArgs, true), true);
        lib.Register(Ns, "unparsed-entity-public-id", "(xs:string, node()) as xs:string", (rtCtx, fnArgs) => UnparsedEntityImpl(rtCtx, fnArgs, true));
        lib.Register(Ns, "copy-of", "() as item()*", XsltFunctions.CopyOf, true);
        lib.Register(Ns, "copy-of", "(item()*) as item()*", XsltFunctions.CopyOf);
        lib.Register(Ns, "snapshot", "() as item()*", XsltFunctions.Snapshot, true);
        lib.Register(Ns, "snapshot", "(item()*) as item()*", XsltFunctions.Snapshot);
        lib.Register(Ns, "stream-available", "(xs:string?) as xs:boolean", XsltFunctions.StreamAvailable);
    }

    /// <summary>The version of XML Schema as system-property('xsl:xsd-version') reports it.</summary>
    private static string XsdVersionId(XsdVersion version) => version == XsdVersion.V11 ? "1.1" : "1.0";

    /// <summary>A whole number limited to the range of long.</summary>
    private static long ClampToLong(BigInteger value) => (long)BigInteger.Clamp(value, long.MinValue, long.MaxValue);
}
