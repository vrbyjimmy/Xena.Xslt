// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using Xena.XPath.Xdm;
using Xena.XPath.Xdm.Schema;
using Xena.Xslt.Model;
using Xena.Xslt.Tree;

namespace Xena.Xslt.Runtime;

/// <summary>
/// Removes whitespace text nodes from source documents according to
/// xsl:strip-space and xsl:preserve-space (XSLT 3.0 section 4.4.2). Since the
/// tree model cannot remove nodes, a stripped copy is built (iteratively) when
/// anything must be stripped.
/// </summary>
internal sealed class WhitespaceStripper
{
    private static readonly WhitespaceStripper Instance = new WhitespaceStripper();

    private WhitespaceStripper()
    {}

    /// <summary>
    /// One element (or the root) still to copy: its source node, the copy its
    /// attributes and children are appended to, and whether xml:space="preserve"
    /// is inherited from its ancestors.
    /// </summary>
    private sealed record Job(IXdmNode Source, IXdmNode Target, bool Preserve)
    {}

    private static bool IsPreserve(IXdmNode element, bool inherited)
    {
        IXdmNode? space = element.GetAttribute(XdmConstants.NsXml, "space");
        if (space == null)
            return inherited;
        string s = space.Value!.JavaTrim();
        if ("preserve".Equals(s))
            return true;
        if ("default".Equals(s))
            return false;
        return inherited;
    }

    private static bool HasSimpleContentType(IXdmNode element)
    {
        XdmSchemaType? schemaType = element.SchemaType;
        if (schemaType == null)
            return element.TypeAnnotation != null && !element.TypeAnnotation.IsSameName(XdmConstants.NsXs, "anyType");
        IXdmTypeDefinition? def = schemaType.Definition;
        if (def != null)
            return def.ContentType == XdmContentType.Simple;
        return schemaType.IsSimple || schemaType.AtomicBase != null;
    }

    private static bool IsStrippedImpl(IXdmNode text, bool preserve, SpaceRules rules)
    {
        IXdmNode? parent = text.Parent;
        return !preserve &&
            parent != null &&
            parent.IsElement &&
            XsltNames.IsWhitespaceOnly(text.Value) &&
            !HasSimpleContentType(parent) &&
            rules.IsStripped(parent.Name!);
    }

    /// <summary>
    /// Walk the tree (iteratively, carrying the inherited xml:space setting per
    /// element) until the first text node that the space rules
    /// would remove.
    /// </summary>
    private static bool NeedsStripping(IXdmNode root, SpaceRules rules)
    {
        Stack<IXdmNode> stack = new();
        Stack<bool> preserve = new();
        stack.Push(root);
        preserve.Push(false);
        while (!stack.IsEmpty)
        {
            IXdmNode cur = stack.Pop();
            bool preserveFlag = preserve.Pop();
            if (cur.IsElement)
                preserveFlag = IsPreserve(cur, preserveFlag);
            for (int i = 0; i < cur.ChildCount; ++i)
            {
                IXdmNode child = cur.GetChildAtIndex(i);
                if (child.IsText)
                {
                    if (IsStrippedImpl(child, preserveFlag, rules))
                        return true;
                }
                else
                    if (child.IsElement)
                    {
                        stack.Push(child);
                        preserve.Push((preserveFlag));
                    }
            }
        }
        return false;
    }

    /// <summary>
    /// Copy one node without its children and attributes, keeping what the
    /// stripped tree must still report for it: location (attributes and text
    /// nodes report the one of their copied parent), type annotation, schema
    /// type, nilled property, ID kind, base URI and, for an element, its own
    /// namespace declarations.
    /// </summary>
    private static IXdmNode CopyNode(IXdmNode src)
    {
        IXdmNode ret;
        // An element is created with its location, so that a located copy stays
        // as small as its source. Attribute and text copies always get a copied
        // parent, whose location they report, so they need none of their own
        if (src.IsElement)
            ret = IXdmNode.CreateElement(src.Name!, src.Line, src.Column);
        else
            if (src.IsText)
                ret = IXdmNode.CreateText(src.Value!);
            else
                if (src.IsAttribute)
                    ret = NodeCopier.CreateAttribute(src.Name!, src.Value!);
                else
                {
                    ret = NodeCopier.CopyShallow(src);
                    ret.SetLocation(src.Line, src.Column);
                }
        ret.TypeAnnotation = src.TypeAnnotation;
        ret.SchemaType = src.SchemaType;
        ret.IsNilled = src.IsNilled;
        ret.IdKind = src.IdKind;
        ret.BaseUri = src.BaseUri;
        if (src.IsElement)
            NodeCopier.CopyNamespaces(src, ret, false);
        return ret;
    }

    /// <summary>
    /// Strip the whitespace text nodes of a tree. Only a document or element
    /// root can be stripped, and only if a scan finds a text node to remove;
    /// otherwise the input is returned unchanged. The copy is built
    /// iteratively: an element root also gets all its in-scope namespaces, a
    /// document root keeps its document URI and unparsed entities, attributes
    /// and all other children are copied one by one (keeping type annotations,
    /// base URIs and locations), and the copy is numbered in document order. xml:space attributes are kept.
    /// </summary>
    public static IXdmNode Strip(IXdmNode root, SpaceRules rules)
    {
        if (!(root.IsDocument || root.IsElement) || !NeedsStripping(root, rules))
            return root;
        IXdmNode ret = CopyNode(root);
        if (root.IsElement)
            NodeCopier.CopyNamespaces(root, ret, true);
        ret.DocumentUri = root.DocumentUri;
        if (root.IsDocument)
            foreach (var name in root.GetAllUnparsedEntityNames())
            {
                string?[]? entity = root.GetUnparsedEntity(name);
                ret.AddUnparsedEntity(name, entity![0]!, entity[1]);
            }
        Stack<Job> stack = new();
        stack.Push(new Job(root, ret, false));
        while (!stack.IsEmpty)
        {
            Job job = stack.Pop();
            IXdmNode src = job.Source;
            bool preserve = src.IsElement ? IsPreserve(src, job.Preserve) : job.Preserve;
            for (int i = 0; i < src.AttributeCount; ++i)
                job.Target.AddAttribute(CopyNode(src.GetAttributeAtIndex(i)));
            for (int i = 0; i < src.ChildCount; ++i)
            {
                IXdmNode child = src.GetChildAtIndex(i);
                if (child.IsText && IsStrippedImpl(child, preserve, rules))
                    continue;
                IXdmNode copy = CopyNode(child);
                job.Target.AppendChild(copy);
                if (child.IsElement)
                    stack.Push(new Job(child, copy, preserve));
            }
        }
        ret.AssignDocumentOrder();
        return ret;
    }
}
