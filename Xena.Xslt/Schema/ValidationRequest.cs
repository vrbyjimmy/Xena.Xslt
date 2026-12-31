// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using Xena.XPath;
using Xena.XPath.Xdm;
using Xena.XPath.Xdm.Schema;
using Xena.Xslt;
using Xena.Xslt.Compile;
using Xena.Xslt.Tree;

namespace Xena.Xslt.Schema;

/// <summary>
/// The compiled <code>[xsl:]validation</code> / <code>[xsl:]type</code> request
/// of one node constructing instruction (XSLT 3.0 section 25.4), the run-time
/// half of schema-awareness: it gives constructed nodes their type annotations.
/// A port of go-xslt's <code>schema_validation.go</code>; the validation itself
/// is done by the schema set (the native validator).
///
/// EKind) returns
/// <code>null</code> for a basic processor, so a stylesheet that does not claim
/// schema-awareness runs exactly as before.
/// </summary>
internal sealed class ValidationRequest
{
    /// <summary>The effective validation mode.</summary>
    public enum Mode
    {
        /// <summary>validation="strip": type annotations are removed.</summary>
        Strip,
        /// <summary>validation="preserve": type annotations are kept.</summary>
        Preserve,
        /// <summary>validation="strict": the result is validated strictly.</summary>
        Strict,
        /// <summary>validation="lax": the result is validated laxly.</summary>
        Lax
    }

    /// <summary>
    /// The construct the request is written on: "preserve" means something
    /// different for each.
    /// </summary>
    public enum Kind
    {
        /// <summary>xsl:element and literal result elements</summary>
        Element,
        /// <summary>xsl:attribute</summary>
        Attribute,
        /// <summary>xsl:copy</summary>
        Copy,
        /// <summary>xsl:copy-of</summary>
        CopyOf,
        /// <summary>xsl:document, xsl:result-document</summary>
        Document,
        /// <summary>xsl:source-document, xsl:merge-source: no request without attributes</summary>
        SourceDocument
    }

    private static readonly XdmQName AnyType = new XdmQName(XdmConstants.NsXs, "anyType", "xs");
    private static readonly XdmQName UntypedAtomic = new XdmQName(XdmConstants.NsXs, "untypedAtomic", "xs");

    private readonly Mode mode;
    private readonly IXdmTypeDefinition? type;
    // xs:untyped or xs:untypedAtomic as [xsl:]type (no type definitions)
    private readonly string? specialType;
    private readonly Kind kind;
    private readonly IXdmSchemaSet schemaSet;
    private readonly HostSchemaSets? hostSchemaSets;

    private ValidationRequest(Mode mode, IXdmTypeDefinition? type, string? specialType, Kind kind, IXdmSchemaSet schemaSet, HostSchemaSets? hostSchemaSets)
    {
        this.mode = mode;
        this.type = type;
        this.specialType = specialType;
        this.kind = kind;
        this.schemaSet = schemaSet;
        this.hostSchemaSets = hostSchemaSets;
    }

    /// <summary>
    /// Resolve the value of a <code>[xsl:]type</code> attribute. A
    /// URIQualifiedName is taken as written; an unprefixed name is in the
    /// namespace of the inherited <code>[xsl:]xpath-default-namespace</code>
    /// (no namespace without one), the default namespace for elements and
    /// types; a prefixed name uses the namespaces in scope on the element.
    /// </summary>
    private static XdmQName ResolveTypeName(XslElement el, string type)
    {
        string lexical = type.JavaTrim();
        if (lexical.StartsWith("Q{", StringComparison.Ordinal))
        {
            int n = lexical.IndexOf('}');
            if (n > 0 && XsltNames.IsNCName(lexical[(n + 1)..]))
                return new XdmQName(lexical[2..n].JavaTrim(), lexical[(n + 1)..]);
            throw XsltException.At(el, "XTSE1520", "type='" + type + "' is not a valid QName");
        }
        if (!XsltNames.IsLexicalQName(lexical))
            throw XsltException.At(el, "XTSE1520", "type='" + type + "' is not a valid QName");
        int colon = lexical.IndexOf(':');
        if (colon < 0)
        {
            // An unprefixed type name is in the default namespace for elements and
            // types
            string? @default = el.GetInheritedStandardAttr("xpath-default-namespace");
            return new XdmQName(@default == null ? "" : @default.JavaTrim(), lexical);
        }
        string prefix = lexical[0..colon];
        string? uri = el.LookupNamespaceUri(prefix);
        if (uri == null)
            throw XsltException.At(el, "XTSE0280", "The prefix '" + prefix + "' of type '" + type + "' is not bound");
        return new XdmQName(uri, lexical[(colon + 1)..], prefix);
    }

    /// <summary>
    /// Compile the validation request of an instruction (XSLT 3.0 section
    /// 25.4.1). A <code>type</code> attribute (in no namespace on an XSLT
    /// element, in the XSLT namespace on a literal result element) wins over
    /// <code>validation</code>: <code>xs:untyped</code> and
    /// <code>xs:untypedAtomic</code> become special requests, any other name
    /// must resolve to a type definition of the in-scope schema. Without
    /// <code>type</code>, a <code>validation</code> value of strict, lax or
    /// preserve selects that mode and any other value strip (the two
    /// attributes together and invalid values are rejected by
    /// ElementValidator). Without either, the
    /// inherited <code>[xsl:]default-validation</code> applies: preserve if it
    /// says so, else strip; it does not apply to xsl:source-document.
    /// </summary>
    public static ValidationRequest? Compile(CompileContext ctx, XslElement el, Kind kind)
    {
        IXdmSchemaSet? schemaSet = ctx.Stylesheet.SchemaSet;
        if (schemaSet == null)
            return null;
        var hostSchemaSets = ctx.Stylesheet.HostSchemaSets;
        string? validation = el.IsInXslNamespace ? el.GetAttr("validation") : el.GetAttribute(XsltNames.NsXsl, "validation");
        string? typeText = el.IsInXslNamespace ? el.GetAttr("type") : el.GetAttribute(XsltNames.NsXsl, "type");
        if (typeText != null)
        {
            XdmQName name = ResolveTypeName(el, typeText);
            if (name.IsSameName(XdmConstants.NsXs, "untyped") || name.IsSameName(XdmConstants.NsXs, "untypedAtomic"))
                return new ValidationRequest(Mode.Strip, null, name.LocalName, kind, schemaSet, hostSchemaSets);
            IXdmTypeDefinition? type = schemaSet.GetTypeDefinition(name);
            if (type == null)
                throw XsltException.At(el, "XTSE1520", "type='" + typeText + "' names no type definition in the in-scope schema components");
            if (kind == Kind.Attribute && type.IsComplex)
                throw XsltException.At(el, "XTSE1530", "The type attribute of xsl:attribute must not refer to a complex type");
            // A parentless attribute cannot be validated against a
            // namespace-sensitive type
            if (kind == Kind.Attribute && type.IsNamespaceSensitive)
                throw XsltException.At(el, "XTTE1545", "type='" + typeText + "' is namespace-sensitive and cannot validate a parentless attribute");
            return new ValidationRequest(Mode.Strip, type, null, kind, schemaSet, hostSchemaSets);
        }
        if (validation != null)
        {
            Mode validationMode = validation.JavaTrim() switch
            {
                "strict" => Mode.Strict,
                    "lax" => Mode.Lax,
                    "preserve" => Mode.Preserve,
                    _ => Mode.Strip,
            };
            return new ValidationRequest(validationMode, null, null, kind, schemaSet, hostSchemaSets);
        }
        // default-validation does not apply to xsl:source-document
        if (kind == Kind.SourceDocument)
            return null;
        string? @default = el.GetInheritedStandardAttr("default-validation");
        Mode mode = @default != null && "preserve".Equals(@default.JavaTrim()) ? Mode.Preserve : Mode.Strip;
        return new ValidationRequest(mode, null, null, kind, schemaSet, hostSchemaSets);
    }

    /// <summary>Check whether this is a plain preserve request.</summary>
    public bool IsPreserve => this.mode == Mode.Preserve && this.type == null && this.specialType == null;

    /// <summary>Check whether this is a plain strip request.</summary>
    public bool IsStrip => this.mode == Mode.Strip && this.type == null && this.specialType == null;

    /// <summary>Check whether this request validates.</summary>
    public bool IsValidating => this.mode == Mode.Strict || this.mode == Mode.Lax || this.type != null;

    /// <summary>
    /// Strip: every element of the subtree becomes <code>xs:untyped</code>,
    /// every attribute <code>xs:untypedAtomic</code>, nothing is nilled. The ID
    /// properties stay. The subtree is walked iteratively with an explicit
    /// stack; clearing the schema type and type annotation is what makes a node
    /// untyped.
    /// </summary>
    public static void StripAnnotations(IXdmNode node)
    {
        Stack<IXdmNode> stack = new();
        stack.Push(node);
        while (!stack.IsEmpty)
        {
            IXdmNode cur = stack.Pop();
            if (cur.IsElement || cur.IsAttribute)
            {
                cur.SchemaType = null;
                cur.TypeAnnotation = null;
                cur.IsNilled = false;
            }
            foreach (var attr in cur.GetAllAttributes())
            {
                attr.SchemaType = null;
                attr.TypeAnnotation = null;
            }
            for (int i = cur.ChildCount - 1; i >= 0; --i)
                stack.Push(cur.GetChildAtIndex(i));
        }
    }

    /// <summary>Check whether the typed value of a node is namespace-sensitive.</summary>
    public static bool IsNamespaceSensitive(IXdmNode node)
    {
        XdmSchemaType? schemaType = node.SchemaType;
        if (schemaType == null)
            return false;
        IXdmTypeDefinition? def = schemaType.Definition;
        if (def != null)
            return def.IsNamespaceSensitive;
        XdmQName? @base = schemaType.AtomicBase;
        return @base != null && ("QName".Equals(@base.LocalName) || "NOTATION".Equals(@base.LocalName));
    }

    /// <summary>Check whether a subtree has namespace-sensitive content.</summary>
    public static bool HasNamespaceSensitiveContent(IXdmNode node)
    {
        Stack<IXdmNode> stack = new();
        stack.Push(node);
        while (!stack.IsEmpty)
        {
            IXdmNode cur = stack.Pop();
            if ((cur.IsElement || cur.IsAttribute) && IsNamespaceSensitive(cur))
                return true;
            foreach (var attr in cur.GetAllAttributes())
                if (IsNamespaceSensitive(attr))
                    return true;
            for (int i = cur.ChildCount - 1; i >= 0; --i)
                stack.Push(cur.GetChildAtIndex(i));
        }
        return false;
    }

    /// <summary>
    /// XTTE0950: copying with validation="preserve" must not separate
    /// namespace-sensitive content from its namespaces (XSLT 3.0 section
    /// 11.9.1). An attribute fails if it is namespace-sensitive itself, as it
    /// is copied without its parent element; any other node fails only with
    /// <code>copy-namespaces="no"</code> and namespace-sensitive content
    /// anywhere in its subtree.
    /// </summary>
    public static void CheckPreserveCopy(IXdmNode node, bool copyNamespaces)
    {
        if (node.IsAttribute ? IsNamespaceSensitive(node) : !copyNamespaces && HasNamespaceSensitiveContent(node))
            throw new XPathException("XTTE0950", "A node with namespace-sensitive content cannot be copied with validation='preserve' " +
                (node.IsAttribute ? "without its parent element" : "and copy-namespaces='no'"));
    }

    /// <summary>
    /// Annotate an element as <code>xs:anyType</code> (not nilled) without
    /// touching its content; a no-op for other node kinds.
    /// </summary>
    private static void SetAnyType(IXdmNode node)
    {
        if (!node.IsElement)
            return;
        node.SchemaType = null;
        node.TypeAnnotation = AnyType;
        node.IsNilled = false;
    }

    /// <summary>
    /// Apply <code>validation="preserve"</code>, whose meaning depends on the
    /// construct (XSLT 3.0 section 25.4.1.1): a new element (xsl:element,
    /// literal result element) and an element made by xsl:copy are annotated
    /// <code>xs:anyType</code> while their content keeps its annotations; an
    /// attribute made by xsl:attribute is stripped (xs:untypedAtomic); a node
    /// copied by xsl:copy (attribute) or xsl:copy-of and document nodes keep
    /// all annotations.
    /// </summary>
    private void ApplyPreserve(IXdmNode node)
    {
        switch (this.kind)
        {
            case Kind.Element:
                // The new element is xs:anyType, its content keeps its annotations
                SetAnyType(node);
                break;
            case Kind.Attribute:
                StripAnnotations(node);
                break;
            case Kind.Copy:
                // xsl:copy does not copy the content, so the element cannot keep its
                // type; a copied attribute keeps its annotation
                SetAnyType(node);
                break;
            default:
                // xsl:copy-of and documents keep all annotations
                break;
        }
    }


    private static IXdmNode? GetTarget(IXdmNode node)
    {
        if (node.IsElement || node.IsAttribute)
            return node;
        if (!node.IsDocument)
            return null;
        IXdmNode? ret = null;
        foreach (var child in node.GetAllChildren())
            if (child.IsElement)
            {
                if (ret != null)
                    return null;
                ret = child;
            }
            else
                if (child.IsText && !child.Value!.IsEmpty)
                    return null;
        return ret;
    }

    /// <summary>
    /// Build the prefix resolver used to validate namespace-sensitive values
    /// (xs:QName, xs:NOTATION) of an attribute. <code>xml</code> is always
    /// bound; the empty prefix resolves to the default namespace of the element
    /// or to "" (no namespace) if there is none; other prefixes use the
    /// namespaces in scope on the element. Without an element only the empty
    /// prefix resolves (to no namespace).
    /// </summary>
    private static Func<string, string> GetNamespaceResolver(IXdmNode? element)
    {
        return prefix => {
            if (element == null)
                return prefix.IsEmpty ? "" : null!;
            if ("xml".Equals(prefix))
                return XdmConstants.NsXml;
            string? uri = element.LookupNamespaceUri(prefix);
            return (uri == null && prefix.IsEmpty ? "" : uri)!;
        };
    }

    /// <summary>
    /// Validate an attribute value against a simple type and annotate it. The
    /// schema type records the declared type and, for a single token of a
    /// union type, the member type that matched. The is-id and is-idrefs
    /// properties follow the type: a single token derived from xs:ID makes it
    /// an ID, a token derived from xs:IDREF makes it an IDREF (single token,
    /// not a list type) or IDREFS (otherwise); the ID kind is left unchanged
    /// when no such token occurs.
    /// </summary>
    private static void ValidateAttributeValue(IXdmNode attr, IXdmTypeDefinition type)
    {
        List<XdmTypedToken> tokens = type.Validate(attr.Value!, GetNamespaceResolver(attr.Parent));
        IXdmTypeDefinition valueType = tokens.Count == 1 && type.MemberTypes.IsNotEmpty ? tokens.Get(0).Type
                                                                                                                                                                                                                : type;
        attr.TypeAnnotation = null;
        attr.SchemaType = XdmSchemaType.Of(type, valueType);
        // The is-id and is-idrefs properties follow the type
        XdmIdKind iDKind = XdmIdKind.None;
        foreach (var token in tokens)
            switch (token.BuiltinType.LocalName)
            {
                case "ID":
                    if (tokens.Count == 1)
                        iDKind = XdmIdKind.Id;
                    break;
                case "IDREF":
                    iDKind = tokens.Count == 1 && type.Variety != XdmSimpleVariety.List ? XdmIdKind.IdRef : XdmIdKind.IdRefs;
                    break;
                default:
                    break;
            }
        if (iDKind != XdmIdKind.None)
            attr.IdKind = iDKind;
    }


    private static string Describe(IXdmNode node)
    {
        return node.Name != null ? node.Name.EQName : node.Kind.ToString();
    }

    /// <summary>
    /// Lax assessment of an element that has neither a top-level declaration
    /// nor an <code>xsi:type</code> (XSLT 3.0 section 25.4.1.1, which makes the
    /// recursive checking that XML Schema leaves optional mandatory): the
    /// element's validity is not known, so it is annotated
    /// <code>xs:anyType</code>; each of its attributes is validated against its
    /// top-level declaration, or annotated <code>xs:untypedAtomic</code> if
    /// there is none; each child element is validated by the schema set if it
    /// has a top-level declaration or an <code>xsi:type</code>, and is
    /// otherwise assessed laxly in the same way. The walk is iterative.
    /// Document-level constraints are not checked across the laxly assessed
    /// children.
    /// </summary>
    private void AssessLax(IXdmNode element)
    {
        Stack<IXdmNode> stack = new();
        stack.Push(element);
        while (!stack.IsEmpty)
        {
            IXdmNode cur = stack.Pop();
            SetAnyType(cur);
            foreach (var attr in cur.GetAllAttributes())
            {
                IXdmAttributeDeclaration? decl = this.schemaSet.GetAttributeDeclaration(attr.Name!);
                if (decl != null)
                    ValidateAttributeValue(attr, decl.TypeDefinition);
                else
                    StripAnnotations(attr);
            }
            foreach (var child in cur.GetAllChildren())
                if (child.IsElement)
                {
                    if (this.schemaSet.GetElementDeclaration(child.Name!) != null ||
                        child.GetAttribute(XdmConstants.NsXsi, "type") != null)
                        this.schemaSet.ValidateElement(child, null, false);
                    else
                        stack.Push(child);
                }
        }
    }

    /// <summary>
    /// The schema set of the host schema for the namespace of an element or attribute without a top-level declaration in the
    /// in-scope schema components (XSLT 3.0 section 25.4.1.1 lets additional schema components be located "from knowledge of
    /// the namespace"), or <c>null</c> if the host offers none.
    /// </summary>
    private IXdmSchemaSet? GetHostSchemaSet(IXdmNode target) => this.hostSchemaSets?.GetSchemaSet(target.Name!.NamespaceUri);

    /// <summary>
    /// Strict or lax validation (XSLT 3.0 section 25.4.1.1) of the constructed
    /// node, or of the single element child of a constructed document node
    /// (section 25.4.2). An attribute is validated against its top-level
    /// attribute declaration. An element is validated against its top-level
    /// element declaration or its <code>xsi:type</code> by the schema set. If
    /// neither exists, the declaration is taken from the host schema of its
    /// namespace (<see cref="HostSchemaSets"/>); without one strict fails; lax annotates an attribute
    /// <code>xs:untypedAtomic</code> and assesses an element laxly (see
    /// ._assessLax). Other node kinds are left alone.
    /// </summary>
    private void ValidateImpl(IXdmNode node, bool documentLevel)
    {
        IXdmNode? target = GetTarget(node);
        if (target == null)
        {
            if (node.IsDocument)
                throw new XPathException("XTTE1550", "A validated document node must have exactly one element child and no text nodes");
            return;
        }
        bool strict = this.mode == Mode.Strict;
        try
        {
            if (target.IsAttribute)
            {
                IXdmAttributeDeclaration? attrDecl = this.schemaSet.GetAttributeDeclaration(target.Name!);
                if (attrDecl == null)
                {
                    var hostDecl = this.GetHostSchemaSet(target)?.GetAttributeDeclaration(target.Name!);
                    if (hostDecl != null)
                    {
                        ValidateAttributeValue(target, hostDecl.TypeDefinition);
                        return;
                    }
                    if (strict)
                        throw new XPathException("XTTE1512", "No top-level declaration for the attribute " + Describe(target));
                    // Lax: the validity is not known
                    StripAnnotations(target);
                    return;
                }
                ValidateAttributeValue(target, attrDecl.TypeDefinition);
                return;
            }
            IXdmElementDeclaration? decl = this.schemaSet.GetElementDeclaration(target.Name!);
            if (decl == null && target.GetAttribute(XdmConstants.NsXsi, "type") == null)
            {
                var host = this.GetHostSchemaSet(target);
                if (host?.GetElementDeclaration(target.Name!) != null)
                {
                    host.ValidateElement(target, null, documentLevel);
                    return;
                }
                if (strict)
                    throw new XPathException("XTTE1512", "No top-level declaration for the element " + Describe(target));
                // Lax without a declaration: the attributes and children are assessed
                AssessLax(target);
                return;
            }
            this.schemaSet.ValidateElement(target, null, documentLevel);
        }
        catch (XdmValidationException ex)
        {
            if (ex.IsDocumentConstraint)
                throw new XPathException("XTTE1555", "Document-level constraints are not satisfied: " + ex.Message);
            throw new XPathException(strict ? "XTTE1510" : "XTTE1515", ex.Message);
        }
    }

    /// <summary>
    /// Validation against the type named by <code>[xsl:]type</code> (XSLT 3.0
    /// section 25.4.1.2). <code>xs:untyped</code> strips all annotations;
    /// <code>xs:untypedAtomic</code> strips them too and annotates an element
    /// <code>xs:untypedAtomic</code>, failing for an element with element
    /// children. Any other type validates the attribute value or element
    /// (for a document node: its single element child) through the schema
    /// set.
    /// </summary>
    private void ValidateAgainstType(IXdmNode node, bool documentLevel)
    {
        if ("untyped".Equals(this.specialType))
        {
            StripAnnotations(node);
            return;
        }
        if ("untypedAtomic".Equals(this.specialType))
        {
            // As xs:string, annotated xs:untypedAtomic; element children fail
            if (node.IsElement)
                foreach (var child in node.GetAllChildren())
                    if (child.IsElement)
                        throw new XPathException("XTTE1540", "An element with element children cannot be validated against xs:untypedAtomic");
            StripAnnotations(node);
            if (node.IsElement)
                node.TypeAnnotation = UntypedAtomic;
            return;
        }
        IXdmNode? target = GetTarget(node);
        if (target == null)
        {
            if (node.IsDocument)
                throw new XPathException("XTTE1550", "A validated document node must have exactly one element child and no text nodes");
            return;
        }
        try
        {
            if (target.IsAttribute)
            {
                if (this.type!.IsComplex)
                    throw new XPathException("XTTE1535", "The type attribute refers to a complex type, but an attribute node is validated");
                if (target.Parent == null && this.type.IsNamespaceSensitive)
                    throw new XPathException("XTTE1545", "A parentless attribute cannot be validated against a namespace-sensitive type");
                ValidateAttributeValue(target, this.type);
                return;
            }
            this.schemaSet.ValidateElement(target, this.type, documentLevel);
        }
        catch (XdmValidationException ex)
        {
            if (ex.IsDocumentConstraint)
                throw new XPathException("XTTE1555", "Document-level constraints are not satisfied: " + ex.Message);
            throw new XPathException("XTTE1540", ex.Message);
        }
    }

    /// <summary>
    /// Apply the request to the node the instruction has just constructed (or
    /// copied). Child nodes are validated before their parents, so the request of
    /// the parent overrides those of its content, as section 25.4.1 requires.
    /// Document-level constraints are checked for a document node and for the
    /// requests of xsl:document, xsl:result-document, xsl:source-document and
    /// xsl:merge-source. A type request validates against the type; otherwise
    /// strict and lax validate, preserve applies the per-construct rules, and
    /// strip removes all annotations of the subtree.
    /// </summary>
    public void Apply(IXdmNode node)
    {
        bool documentLevel = node.IsDocument || this.kind == Kind.Document || this.kind == Kind.SourceDocument;
        if (this.type != null || this.specialType != null)
            ValidateAgainstType(node, documentLevel);
        else
            switch (this.mode)
            {
                case Mode.Strict:
                case Mode.Lax:
                    ValidateImpl(node, documentLevel);
                    break;
                case Mode.Preserve:
                    ApplyPreserve(node);
                    break;
                default:
                    StripAnnotations(node);
                    break;
            }
    }

    public override string ToString()
    {
        return "ValidationRequest[" + this.mode + ", " + this.kind + (this.type != null ? ", " + this.type : "") + "]";
    }
}
