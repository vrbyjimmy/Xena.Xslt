// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using Xena.XPath.Fn;
using Xena.XPath.Xdm;

namespace Xena.Xslt.Runtime;

/// <summary>
/// Copies nodes the way xsl:copy-of does: deep, without type annotations,
/// iteratively (the depth of a tree never threatens the Java stack).
/// </summary>
public sealed class NodeCopier
{
    private static readonly NodeCopier Instance = new NodeCopier();

    private NodeCopier()
    {}

    private sealed record Job(IXdmNode Source, IXdmNode Target)
    {}

    /// <summary>
    /// Create an attribute node; an <code>xml:id</code> attribute is an ID
    /// (XDM 3.1 section 6.3.3) with its value whitespace normalized.
    /// </summary>
    public static IXdmNode CreateAttribute(XdmQName name, string value)
    {
        if (name.IsSameName(XdmConstants.NsXml, "id"))
        {
            IXdmNode ret = IXdmNode.CreateAttribute(name, value.JavaTrim().ReplaceAll("[ \\t\\r\\n]+", " "));
            ret.IdKind = XdmIdKind.Id;
            return ret;
        }
        return IXdmNode.CreateAttribute(name, value);
    }

    /// <summary>
    /// Copy one node without its children (and without its attributes). The copy
    /// has the same kind, name and string value, no type annotation and no base
    /// URI; an attribute goes through
    /// String), a namespace node without a
    /// name becomes the default namespace binding (empty prefix).
    /// </summary>
    public static IXdmNode CopyShallow(IXdmNode node)
    {
        return node.Kind switch
        {
            XdmNodeKind.Document => IXdmNode.CreateDocument(),
            XdmNodeKind.Element => IXdmNode.CreateElement(node.Name!),
            XdmNodeKind.Attribute => CreateAttribute(node.Name!, node.Value!),
            XdmNodeKind.Text => IXdmNode.CreateText(node.Value!),
            XdmNodeKind.Comment => IXdmNode.CreateComment(node.Value!),
            XdmNodeKind.ProcessingInstruction => IXdmNode.CreateProcessingInstruction(node.Name!.LocalName, node.Value!),
            XdmNodeKind.Namespace => IXdmNode.CreateNamespace(node.Name == null ? "" : node.Name.LocalName, node.Value!),
            _ => throw new InvalidOperationException("Unknown node kind " + node.Kind),
        };
    }

    /// <summary>
    /// Declare the namespaces of a source element on its copy. The
    /// <code>xml</code> prefix is never declared. In the all-in-scope mode a
    /// binding to the empty URI is skipped; with the declarations only, an
    /// undeclaration (<code>xmlns=""</code>) is copied as such.
    /// </summary>
    public static void CopyNamespaces(IXdmNode source, IXdmNode copy, bool allInScope)
    {
        // Most elements declare nothing: no copy of an empty map for them
        if (!allInScope && !source.HasDeclaredNamespaces)
            return;
        if (allInScope)
        {
            // Optimisation: without a declaration on the element or an ancestor only the xml namespace is
            // in scope, which is never declared; the walk reads the declarations and builds no map
            IXdmNode? declaring = source;
            while (declaring != null && !declaring.HasDeclaredNamespaces)
                declaring = declaring.Parent;
            if (declaring == null)
                return;
        }
        IReadOnlyDictionary<string, string> namespaces = allInScope ? source.GetInScopeNamespaces()
            : source.DeclaredNamespaces;
        foreach (var entry in namespaces)
            if (!"xml".Equals(entry.Key) && !(allInScope && entry.Value .IsEmpty))
                copy.DeclareNamespace(entry.Key, entry.Value);
    }

    /// <summary>Copy the unparsed entities of a document node to another document node.</summary>
    public static void CopyUnparsedEntities(IXdmNode source, IXdmNode target)
    {
        if (!source.IsDocument || !target.IsDocument)
            return;
        foreach (var name in source.GetAllUnparsedEntityNames())
        {
            string?[]? entity = source.GetUnparsedEntity(name);
            target.AddUnparsedEntity(name, entity![0]!, entity[1]);
        }
    }

    /// <summary>
    /// Copy the schema-related properties (type annotation, nilled, ID kind) of an
    /// element or attribute. The schema type object is always copied (possibly as
    /// <code>null</code>); only when there is none is the plain type annotation
    /// name copied instead. An ID kind other than
    /// EIDKind.NONE is carried over, a source without one leaves the ID
    /// kind of the target unchanged (so the <code>xml:id</code> kind set by
    /// String) survives).
    /// </summary>
    public static void CopyAnnotation(IXdmNode source, IXdmNode target)
    {
        target.SchemaType = source.SchemaType;
        if (source.SchemaType == null)
            target.TypeAnnotation = source.TypeAnnotation;
        target.IsNilled = source.IsNilled;
        // The is-id and is-idrefs properties go with the copy (also under
        // validation="strip")
        if (source.IdKind != XdmIdKind.None)
            target.IdKind = source.IdKind;
    }

    /// <summary>
    /// Deep copy of a node without type annotations; the same as
    /// boolean) with
    /// <code>bCopyAnnotations</code> <code>false</code>.
    /// </summary>
    public static IXdmNode CopyDeep(IXdmNode node, bool copyNamespaces)
    {
        return CopyDeep(node, copyNamespaces, false);
    }

    /// <summary>
    /// Deep copy of a node (XSLT 3.0 section 11.9.2, the deep copy of
    /// xsl:copy-of). The root copy is made by .copyShallow(IXdmNode);
    /// a document or element root keeps the base URI of the original unless the
    /// element carries its own <code>xml:base</code>. Attributes, text, comment,
    /// processing instruction and namespace nodes are returned without further
    /// work. For a document or element the subtree is copied with an explicit
    /// stack (no recursion): every source node's attributes are recreated via
    /// String) (so <code>xml:id</code> stays an
    /// ID) and its children appended in order; descendant elements are queued
    /// for their own attributes and children. With namespace copying the root
    /// element gets all its in-scope namespaces (except an empty default) and
    /// each descendant element only its own declarations. A document root also
    /// takes over the unparsed entities.
    /// </summary>
    public static IXdmNode CopyDeep(IXdmNode node, bool copyNamespaces, bool copyAnnotations)
    {
        IXdmNode ret = CopyShallow(node);
        if (copyAnnotations && (node.IsElement || node.IsAttribute))
            CopyAnnotation(node, ret);
        // The copy keeps the base URI of the original, unless it has an xml:base
        // attribute of its own
        if (node.IsDocument || (node.IsElement && node.GetAttribute(XdmConstants.NsXml, "base") == null))
        {
            string? @base = FnAccessor.GetBaseUri(node);
            if (@base != null)
                ret.BaseUri = @base;
        }
        if (!node.IsDocument && !node.IsElement)
            return ret;
        if (node.IsElement && copyNamespaces)
            CopyNamespaces(node, ret, true);
        CopyUnparsedEntities(node, ret);
        Stack<Job> stack = new();
        stack.Push(new Job(node, ret));
        while (!stack.IsEmpty)
        {
            Job job = stack.Pop();
            IXdmNode src = job.Source;
            IXdmNode dst = job.Target;
            int attrs = src.AttributeCount;
            if (attrs > 0)
            {
                // Optimisation: the copies go into the element with one array for all of them instead of
                // one per attribute; the attributes of the source have distinct names, so the copy needs
                // no duplicate check either way
                IXdmNode[] attrCopies = new IXdmNode[attrs];
                for (int i = 0; i < attrs; ++i)
                {
                    IXdmNode attr = src.GetAttributeAtIndex(i);
                    IXdmNode attrCopy = CreateAttribute(attr.Name!, attr.Value!);
                    if (copyAnnotations)
                        CopyAnnotation(attr, attrCopy);
                    attrCopies[i] = attrCopy;
                }
                dst.AddAttributes(attrCopies);
            }
            int children = src.ChildCount;
            for (int i = 0; i < children; ++i)
            {
                IXdmNode child = src.GetChildAtIndex(i);
                IXdmNode childCopy = CopyShallow(child);
                dst.AppendChild(childCopy);
                if (child.IsElement)
                {
                    if (copyAnnotations)
                        CopyAnnotation(child, childCopy);
                    if (copyNamespaces)
                        CopyNamespaces(child, childCopy, false);
                    stack.Push(new Job(child, childCopy));
                }
            }
        }
        return ret;
    }
}
