// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using System.Xml;
using Xena.XPath;
using Xena.XPath.Context;
using Xena.XPath.Serialize;
using Xena.XPath.Value;
using Xena.XPath.Xdm;
using Xena.XPath.Xdm.Schema;
using Xena.Xslt;
using Xena.Xslt.Pkg;
using Xena.Xslt.Runtime;
using Xena.Xslt.Tree;

namespace Xena.Xslt.Schema;

/// <summary>
/// xsl:import-schema (XSLT 3.0 section 3.15), the static half of
/// schema-awareness: the declarations of all modules are compiled into one
/// schema set before any expression is parsed, so that the type and
/// declaration names of expressions, patterns and <code>as</code> attributes
/// resolve against it. A port of go-xslt's <code>decl_import_schema.go</code>.
/// </summary>
internal sealed class SchemaImportCompiler
{
    private static readonly string NsXml = XdmConstants.NsXml;

    /// <summary>
    /// The four attributes of the XML namespace, which this processor knows
    /// without a schema location (XSLT 3.0 section 3.15 allows components to be
    /// known "implicitly from knowledge of the namespace").
    /// </summary>
    private static readonly string XmlNamespaceSchema = "<xs:schema xmlns:xs='http://www.w3.org/2001/XMLSchema' targetNamespace='" +
        NsXml +
        "'>" +
        "<xs:attribute name='lang'><xs:simpleType><xs:union memberTypes='xs:language'>" +
        "<xs:simpleType><xs:restriction base='xs:string'><xs:enumeration value=''/></xs:restriction></xs:simpleType>" +
        "</xs:union></xs:simpleType></xs:attribute>" +
        "<xs:attribute name='space'><xs:simpleType><xs:restriction base='xs:NCName'>" +
        "<xs:enumeration value='default'/><xs:enumeration value='preserve'/>" +
        "</xs:restriction></xs:simpleType></xs:attribute>" +
        "<xs:attribute name='base' type='xs:anyURI'/>" +
        "<xs:attribute name='id' type='xs:ID'/>" +
        "</xs:schema>";

    private sealed record Decl(XdmSchemaSource Source, int Precedence)
    {}

    /// <summary>The top-level children of xs:schema that must precede all others.</summary>
    private static readonly string[] CompositionElements = { "include", "import", "redefine", "override" };

    private static readonly SchemaImportCompiler Instance = new SchemaImportCompiler();

    private SchemaImportCompiler()
    {}

    /// <summary>
    /// Parse a schema document (its inline text, else the local file its
    /// system ID names) and read the <code>targetNamespace</code> attribute of
    /// the document element.
    /// </summary>
    private static string? GetTargetNamespace(XdmSchemaSource source)
    {
        try
        {
            IXdmNode doc = source.Text != null ? XdmParser.Parse(source.Text, true)
                : XmlParsing.ParseFile(source.SystemId!);
            foreach (var child in doc.GetAllChildren())
                if (child.IsElement)
                {
                    IXdmNode? tns = child.GetAttribute("", "targetNamespace");
                    return tns == null ? "" : tns.Value!.JavaTrim();
                }
            return null;
        }
        catch (Exception ex) when (ex is XmlException or UriFormatException or ArgumentException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// Look up a schema the host registered in the compile options for a
    /// namespace. A host schema with an explicit namespace matches by that
    /// namespace; one without is parsed to compare its target namespace. The
    /// first match in registration order wins.
    /// </summary>
    private static XdmSchemaSource? GetHostSchema(XsltCompileOptions options, string @namespace) => GetHostSchema(options.HostSchemas(), @namespace);

    /// <summary>Look up a host schema for a namespace among the given ones, the first match in registration order.</summary>
    /// <param name="hostSchemas">The host schemas.</param>
    /// <param name="namespace">The namespace, "" for no namespace.</param>
    /// <returns>A source referring to the host schema by system ID, or <c>null</c>.</returns>
    internal static XdmSchemaSource? GetHostSchema(IEnumerable<XsltCompileOptions.HostSchema> hostSchemas, string @namespace)
    {
        foreach (var host in hostSchemas)
        {
            XdmSchemaSource source = new XdmSchemaSource(host.SystemId, null);
            if (host.Namespace != null ? host.Namespace.Equals(@namespace)
                                                                          : @namespace.Equals(GetTargetNamespace(source)))
                return source;
        }
        return null;
    }


    private static string GetImportedNamespace(XslElement el, XslElement? inline)
    {
        string? ns = el.GetAttr("namespace");
        if (ns != null)
            return ns.JavaTrim();
        if (inline != null)
        {
            string? tns = inline.GetAttr("targetNamespace");
            if (tns != null)
                return tns.JavaTrim();
        }
        return "";
    }

    /// <summary>
    /// Serialise an inline xs:schema element (without XML declaration) so that
    /// the schema processor can read it like a schema document. The copy
    /// declares every namespace in scope on the stylesheet element, so prefixes
    /// used in QName-valued attributes stay resolvable.
    /// </summary>
    private static string SerializeInline(XslElement inline)
    {
        // The copy declares all namespaces in scope, so that QName-valued
        // attributes of the schema keep their prefixes
        IXdmNode copy = NodeCopier.CopyDeep(inline.Source, true);
        SerializationParams @params = new SerializationParams();
        @params.SetOmitXmlDeclaration(true);
        return XdmSerializer.Serialize(XdmSequence.Of(copy), @params);
    }

    /// <summary>
    /// Read the schema document a <code>schema-location</code> names: through
    /// the resolver of the compile options if there is one (as text, so that the
    /// schema processor does not read it again), otherwise from the local file
    /// if <c>XsltCompileOptions.IsReadLocalSchemaFiles</c> allows it. The
    /// network is only used if the resolver does.
    /// </summary>
    private static XdmSchemaSource? ReadLocation(ResourceUri uri, XsltCompileOptions options)
    {
        string uriText = uri.AbsoluteUri;
        IResourceResolver? resolver = options.Resolver;
        if (resolver != null)
        {
            try
            {
                IXdmNode? doc = resolver.ResolveDocument(uri);
                if (doc == null)
                    return null;
                SerializationParams @params = new SerializationParams();
                @params.SetOmitXmlDeclaration(true);
                return new XdmSchemaSource(uriText, XdmSerializer.Serialize(XdmSequence.Of(doc), @params));
            }
            catch (XPathException)
            {
                // A resolver that refuses: unavailable, like a missing file
                return null;
            }
        }
        if (!options.IsReadLocalSchemaFiles)
            return null;
        try
        {
            // No network access: only local files are read
            return uriText.StartsWith("file:", StringComparison.Ordinal) && File.Exists(new Uri(uriText).LocalPath) ? new XdmSchemaSource(uriText, null)
                                                                                                                                                                                    : null;
        }
        catch (Exception ex) when (ex is UriFormatException || ex is ArgumentException)
        {
            return null;
        }
    }

    /// <summary>
    /// Determine the schema document of one xsl:import-schema declaration
    /// (XSLT 3.0 section 3.15), in this order:
    /// <ul>
    /// <li>an inline xs:schema child, serialised, with the element's static
    /// base URI as system ID;</li>
    /// <li>without (or with a blank) <code>schema-location</code>: a host
    /// schema for the namespace, else the built-in schema of the XML namespace
    /// for that namespace, else nothing;</li>
    /// <li>otherwise the location resolved against the static base URI, read
    /// by XsltCompileOptions). A location that
    /// cannot be read is only a hint and falls back to
    /// a host schema; one whose target namespace differs from the imported
    /// namespace also falls back to a host schema before it is an error.</li>
    /// </ul>
    /// </summary>
    private static XdmSchemaSource? GetSource(XslElement el, XsltCompileOptions options)
    {
        string? ns = el.GetAttr("namespace");
        if (ns != null && ns.JavaTrim().IsEmpty)
            throw XsltException.At(el, "XTSE0020", "The namespace attribute of xsl:import-schema must not be a zero-length string");
        XslElement? inline = null;
        foreach (var child in el.Children)
            if (child is XslElement childEl)
            {
                if (!childEl.Name.IsSameName(XdmConstants.NsXs, "schema") || inline != null)
                    throw XsltException.At(childEl, "XTSE0010", "Only a single xs:schema element is allowed in xsl:import-schema");
                inline = childEl;
            }
        string? location = el.GetAttr("schema-location");
        string @namespace = GetImportedNamespace(el, inline);
        if (inline != null)
        {
            if (location != null)
                throw XsltException.At(el, "XTSE0215", "xsl:import-schema with an inline xs:schema must not have a schema-location");
            string? inlineTns = inline.GetAttr("targetNamespace");
            if (ns != null && (inlineTns == null || !inlineTns.JavaTrim().Equals(ns.JavaTrim(), StringComparison.Ordinal)))
                throw XsltException.At(el, "XTSE0215", "The namespace attribute conflicts with the target namespace of the inline schema");
            return new XdmSchemaSource(el.StaticBaseUri, SerializeInline(inline));
        }
        if (location == null || location.IsBlank)
        {
            XdmSchemaSource? host = GetHostSchema(options, @namespace);
            if (host != null)
                return host;
            if (NsXml.Equals(@namespace))
                return new XdmSchemaSource(null, XmlNamespaceSchema);
            // A namespace-only declaration without a schema document is not an
            // error in itself
            return null;
        }
        string uri = location.JavaTrim();
        string? @base = el.StaticBaseUri;
        try
        {
            if (@base != null)
                uri = new Uri(new Uri(@base), uri).ToString();
        }
        catch (Exception ex) when (ex is UriFormatException || ex is ArgumentException)
        {
            // keep it as written
        }
        XdmSchemaSource? source = ReadLocation(ResourceUri.Of(uri, location.JavaTrim(), @base), options);
        string? tns = source != null ? GetTargetNamespace(source) : null;
        if (tns == null)
        {
            // The location is a hint: one that leads nowhere contributes nothing,
            // but the host may know the namespace
            return GetHostSchema(options, @namespace);
        }
        if (!tns.Equals(@namespace))
        {
            XdmSchemaSource? host = GetHostSchema(options, @namespace);
            if (host != null)
                return host;
            throw XsltException.At(el, "XTSE0220", "xsl:import-schema names namespace '" +
                @namespace +
                                                                                    "' but " +
                                                                                        location +
                                                                                        " has target namespace '" +
                                                                                        tns +
                                                                                        "'");
        }
        return source;
    }

    private static bool IsComposition(IXdmNode node)
    {
        foreach (var localName in CompositionElements)
            if (node.Name!.IsSameName(XdmConstants.NsXs, localName))
                return true;
        return false;
    }


    private static string GetFormDefault(IXdmNode root, string attrText)
    {
        IXdmNode? attr = root.GetAttribute("", attrText);
        return attr == null ? "unqualified" : attr.Value!.JavaTrim();
    }

    /// <summary>
    /// Give every local element (or attribute) declaration below a top-level
    /// child of a schema document that has neither a <code>ref</code> nor a
    /// <code>form</code> attribute an explicit <code>form</code>, so that it
    /// keeps the form default of its own schema document when it is moved into
    /// a document with another default. A declaration is local unless its
    /// parent is xs:schema, xs:redefine or xs:override. The walk is iterative.
    /// </summary>
    private static void SetLocalForms(IXdmNode topLevel, string localName, string form)
    {
        Stack<IXdmNode> stack = new();
        foreach (var child in topLevel.GetAllChildren())
            if (child.IsElement)
                stack.Push(child);
        while (!stack.IsEmpty)
        {
            IXdmNode node = stack.Pop();
            if (node.Name!.IsSameName(XdmConstants.NsXs, localName) &&
                node.GetAttribute("", "ref") == null &&
                node.GetAttribute("", "form") == null)
                node.AddAttribute(NodeCopier.CreateAttribute(new XdmQName("form"), form));
            foreach (var child in node.GetAllChildren())
                if (child.IsElement)
                    stack.Push(child);
        }
    }

    /// <summary>
    /// Copy a top-level child of a schema document for the merged document. If
    /// the element or attribute form default of its schema document differs
    /// from that of the merged document, the local declarations below it get
    /// an explicit <code>form</code> (see ._setLocalForms). Top-level
    /// xs:redefine and xs:override hold top-level declarations, so their
    /// children are treated like top-level children.
    /// </summary>
    private static IXdmNode CopyTopLevel(IXdmNode child, IXdmNode root, IXdmNode merged)
    {
        IXdmNode copy = NodeCopier.CopyDeep(child, true);
        bool container = copy.Name!.IsSameName(XdmConstants.NsXs, "redefine") ||
            copy.Name.IsSameName(XdmConstants.NsXs, "override");
        foreach (var kind in new string[] { "element", "attribute" })
        {
            string attr = kind + "FormDefault";
            string form = GetFormDefault(root, attr);
            if (!form.Equals(GetFormDefault(merged, attr)))
            {
                if (container)
                {
                    foreach (var grandChild in copy.GetAllChildren())
                        if (grandChild.IsElement)
                            SetLocalForms(grandChild, kind, form);
                }
                else
                    SetLocalForms(copy, kind, form);
            }
        }
        return copy;
    }

    /// <summary>
    /// Of several schema documents for the same target namespace a schema
    /// processor reads only the first (the namespace is then known). Inline
    /// schemas of the same target namespace (e.g. no-namespace schemas of
    /// different packages) are therefore merged into one document.
    ///
    /// The merged document is a shallow copy of the first schema's root with its
    /// namespaces and attributes; the namespaces of the following roots are
    /// declared on it where the prefix is still free. The xs:include,
    /// xs:import, xs:redefine and xs:override children of all roots come first
    /// (XML Schema requires them before the declarations), followed by the
    /// other element children of all roots, each group in order. A local
    /// declaration of a following root whose <code>elementFormDefault</code> or
    /// <code>attributeFormDefault</code> differs from the first root's gets an
    /// explicit <code>form</code> (see ._copyTopLevel). Other attributes
    /// of the following roots (<code>blockDefault</code>,
    /// <code>finalDefault</code>, <code>defaultAttributes</code>,
    /// <code>xpathDefaultNamespace</code>) are not taken over. The merged
    /// source replaces the group in the list at the position of its first
    /// member and keeps that member's system ID. Sources read from a location
    /// are never merged; a parse error leaves the list as it is for the
    /// schema processor to report.
    /// </summary>
    private static void MergeInlineSchemas(List<XdmSchemaSource> sources)
    {
        OrderedDictionary<string, List<XdmSchemaSource>> byNamespace = new();
        foreach (var source in sources)
            if (source.Text != null)
            {
                string? tns = GetTargetNamespace(source);
                if (tns != null)
                    byNamespace.ComputeIfAbsent(tns, k => new()).Add(source);
            }
        foreach (var group in byNamespace.Values)
            if (group.Count > 1)
                try
                {
                    IXdmNode? merged = null;
                    List<IXdmNode> compositions = new();
                    List<IXdmNode> others = new();
                    foreach (var source in group)
                    {
                        IXdmNode? root = null;
                        foreach (var child in XdmParser.Parse(source.Text!, true).GetAllChildren())
                            if (child.IsElement)
                                root = child;
                        if (root == null)
                            return;
                        if (merged == null)
                        {
                            merged = NodeCopier.CopyShallow(root);
                            NodeCopier.CopyNamespaces(root, merged, true);
                            foreach (var attr in root.GetAllAttributes())
                                merged.AddAttribute(NodeCopier.CreateAttribute(attr.Name!, attr.Value!));
                        }
                        else
                            foreach (var ns in root.GetInScopeNamespaces().EntrySet())
                                if (!merged.DeclaredNamespaces.ContainsKey(ns.Key) && !"xml".Equals(ns.Key))
                                    merged.DeclareNamespace(ns.Key, ns.Value);
                        foreach (var child in root.GetAllChildren())
                            if (child.IsElement)
                                (IsComposition(child) ? compositions : others).Add(CopyTopLevel(child, root, merged));
                    }
                    foreach (var child in compositions)
                        merged!.AppendChild(child);
                    foreach (var child in others)
                        merged!.AppendChild(child);
                    SerializationParams @params = new SerializationParams();
                    @params.SetOmitXmlDeclaration(true);
                    XdmSchemaSource @new = new XdmSchemaSource(group[0].SystemId, XdmSerializer.Serialize(XdmSequence.Of(merged!), @params));
                    int index = sources.IndexOf(group[0]);
                    sources.RemoveAll(group.Contains);
                    sources.Insert(Math.Min(index, sources.Count), @new);
                }
                catch (XmlException)
                {
                    // Leave it to the schema processor to report
                }
    }

    /// <summary>
    /// Compile the schema of a schema-aware stylesheet. The declarations are
    /// grouped by package (by identity) and imported namespace; within a group
    /// only those with the highest import precedence are used (XSLT 3.0 section
    /// 3.15), and
    /// the same document (same inline text or same system ID) contributes only
    /// once. Inline schemas of one target namespace are merged before the
    /// whole set is compiled together.
    /// </summary>
    public static IXdmSchemaSet Compile(IEnumerable<XslElement> declarations, PackageModel packages, XsltCompileOptions options)
    {
        // Section 3.15: of several declarations for the same namespace only those
        // with the highest import precedence are used (per package)
        // Grouped by package unit (by identity), then by imported namespace
        Dictionary<PackageUnit, OrderedDictionary<string, List<Decl>>> byUnit = new();
        List<List<Decl>> groups = new();
        XslElement? first = null;
        foreach (var el in declarations)
        {
            if (!el.IsXsl("import-schema"))
                continue;
            if (first == null)
                first = el;
            XdmSchemaSource? source = GetSource(el, options);
            if (source == null)
                continue;
            XslElement? inline = null;
            foreach (var child in el.ElementChildren)
                inline = child;
            OrderedDictionary<string, List<Decl>> byNamespace = byUnit.ComputeIfAbsent(packages.GetUnit(el), k => new());
            byNamespace.ComputeIfAbsent(GetImportedNamespace(el, inline), k => {
                List<Decl> group = new();
                groups.Add(group);
                return group;
            }).Add(new Decl(source, el.Precedence));
        }
        List<XdmSchemaSource> sources = new();
        HashSet<string> seen = new();
        foreach (var decls in groups)
        {
            int top = int.MinValue;
            foreach (var decl in decls)
                top = Math.Max(top, decl.Precedence);
            foreach (var decl in decls)
            {
                if (decl.Precedence != top)
                    continue;
                XdmSchemaSource source = decl.Source;
                // The same document imported twice contributes its components once
                if (seen.Add(source.Text != null ? "T" + source.Text : "U" + source.SystemId))
                    sources.Add(source);
            }
        }
        if (sources.IsEmpty)
            return XdmSchemaSupport.GetBuiltinSchemaSet();
        MergeInlineSchemas(sources);
        try
        {
            return XdmSchemaSupport.Compile(sources, options.IsReadLocalSchemaFiles);
        }
        catch (XdmSchemaException ex)
        {
            throw XsltException.At(first, "XTSE0220", "The imported schema is not valid: " + ex.Message);
        }
    }
}
