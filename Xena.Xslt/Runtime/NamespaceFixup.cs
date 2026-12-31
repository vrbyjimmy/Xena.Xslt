// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using Xena.XPath.Xdm;

namespace Xena.Xslt.Runtime;

/// <summary>
/// Namespace fixup of constructed trees (XSLT 3.0 section 5.7.3): every element
/// gets the namespace declarations its own name and the names of its attributes
/// need, unless an ancestor already provides the same binding. It runs once on
/// a finished tree, so the bindings of all ancestors are known. Afterwards the
/// nodes of the tree are numbered in document order.
/// </summary>
public sealed class NamespaceFixup
{
    private static readonly NamespaceFixup Instance = new NamespaceFixup();

    private NamespaceFixup()
    {}

    private static bool IsBound(IXdmNode element, string prefix, string uri)
    {
        string cur = element.LookupNamespaceUri(prefix);
        return cur == null ? uri.IsEmpty : cur.Equals(uri);
    }

    /// <summary>
    /// Declare on the element what its own name and its prefixed namespaced
    /// attribute names need and what is not already in scope with the same URI.
    /// The <code>xml</code> prefix is never declared. A prefix the element
    /// already declares with a non-empty URI is left alone; an empty
    /// declaration (an undeclaration, e.g. from
    /// .applyNoInherit(IXdmNode)) is replaced. An element in no
    /// namespace whose default namespace is inherited gets
    /// <code>xmlns=""</code>.
    /// </summary>
    private static void FixElementImpl(IXdmNode element)
    {
        XdmQName name = element.Name;
        string prefix = name.Prefix;
        string uri = name.NamespaceUri;
        if (!"xml".Equals(prefix) && !IsBound(element, prefix, uri))
        {
            // Only declare if the element does not declare this prefix itself with
            // another URI (that conflict was rejected when the namespace was added)
            string own = element.GetDeclaredNamespaceUri(prefix);
            if (own == null || own.IsEmpty)
                element.DeclareNamespace(prefix, uri);
        }
        int attrs = element.AttributeCount;
        for (int i = 0; i < attrs; ++i)
        {
            XdmQName attrName = element.GetAttributeAtIndex(i).Name;
            if (attrName.HasNamespace &&
                attrName.HasPrefix &&
                !"xml".Equals(attrName.Prefix) &&
                !IsBound(element, attrName.Prefix, attrName.NamespaceUri) &&
                (element.GetDeclaredNamespaceUri(attrName.Prefix) == null ||
                element.GetDeclaredNamespaceUri(attrName.Prefix).IsEmpty))
                element.DeclareNamespace(attrName.Prefix, attrName.NamespaceUri);
        }
    }

    private static bool Conflicts(IXdmNode element, Dictionary<string, string> declared, string prefix, string uri)
    {
        string own = declared.Get(prefix);
        if (own != null && !own.Equals(uri))
            return true;
        XdmQName elName = element.Name;
        if (elName.Prefix .Equals(prefix) && !elName.NamespaceUri .Equals(uri))
            return true;
        // Another attribute with this prefix and a different URI
        int attrs = element.AttributeCount;
        for (int i = 0; i < attrs; ++i)
        {
            XdmQName other = element.GetAttributeAtIndex(i).Name;
            if (other.Prefix .Equals(prefix) && !other.NamespaceUri .Equals(uri))
                return true;
        }
        return false;
    }

    /// <summary>
    /// Get the name under which an attribute can be added to an element without a
    /// namespace conflict.
    /// </summary>
    public static XdmQName GetAttributeNameFor(IXdmNode element, XdmQName name)
    {
        if (!name.HasNamespace)
            return name.HasPrefix ? new XdmQName("", name.LocalName, "") : name;
        string uri = name.NamespaceUri;
        if (XdmConstants.NsXml.Equals(uri))
            return "xml".Equals(name.Prefix) ? name : new XdmQName(uri, name.LocalName, "xml");
        Dictionary<string, string> declared = element.DeclaredNamespaces;
        string prefix = name.Prefix;
        if (!prefix.IsEmpty && !Conflicts(element, declared, prefix, uri))
            return name;
        // Reuse a prefix declared for the URI on the element, else make one up
        foreach (var entry in declared.EntrySet())
            if (!entry.Key .IsEmpty && entry.Value .Equals(uri))
                return new XdmQName(uri, name.LocalName, entry.Key);
        string @base = prefix.IsEmpty ? "ns" : prefix;
        int n = 0;
        string @new;
        do
        {
            @new = @base + "_" + n++;
        } while (Conflicts(element, declared, @new, uri));
        element.DeclareNamespace(@new, uri);
        return new XdmQName(uri, name.LocalName, @new);
    }

    /// <summary>
    /// inherit-namespaces="no" (XSLT 3.0 section 11.1.3): the element children of
    /// a new element do not inherit its namespaces. Every namespace the element
    /// declares and a child does not declare itself is undeclared on the child;
    /// the fixup declares again what the child's names need.
    /// </summary>
    public static void ApplyNoInherit(IXdmNode element)
    {
        Dictionary<string, string> declared = element.DeclaredNamespaces;
        // The binding of the element's own name is a namespace node of it too
        if (!declared.ContainsKey(element.Name .Prefix) && !"xml".Equals(element.Name .Prefix))
            declared.Put(element.Name .Prefix, element.Name .NamespaceUri);
        for (int i = 0; i < element.ChildCount; ++i)
        {
            IXdmNode child = element.GetChildAtIndex(i);
            if (!child.IsElement)
                continue;
            foreach (var entry in declared.EntrySet())
                if (!entry.Value .IsEmpty && child.GetDeclaredNamespaceUri(entry.Key) == null)
                    child.DeclareNamespace(entry.Key, "");
        }
    }

    /// <summary>
    /// Fix the namespaces of one element, as .finish(IXdmNode) does for
    /// every element of a tree: the names of the element and its attributes are
    /// declared where they are not bound.
    /// </summary>
    internal static void FixElement(IXdmNode element)
    {
        FixElementImpl(element);
    }

    /// <summary>Fix the namespaces of every element of a tree without numbering it.</summary>
    internal static void FixNamespaces(IXdmNode root)
    {
        if (root.IsElement || root.IsDocument)
        {
            if (root.IsElement)
                FixElementImpl(root);
            int rootChildren = root.ChildCount;
            int firstElement = -1;
            for (int i = 0; i < rootChildren; ++i)
                if (root.GetChildAtIndex(i).IsElement)
                {
                    firstElement = i;
                    break;
                }
            // Optimisation: a root without element children (the temporary tree of a variable whose
            // content is text) needs no stack
            if (firstElement < 0)
                return;
            Stack<IXdmNode> stack = new();
            for (int i = rootChildren - 1; i >= firstElement; --i)
            {
                IXdmNode child = root.GetChildAtIndex(i);
                if (child.IsElement)
                    stack.Push(child);
            }
            while (!stack.IsEmpty)
            {
                IXdmNode cur = stack.Pop();
                if (cur.IsElement)
                    FixElementImpl(cur);
                int children = cur.ChildCount;
                for (int i = children - 1; i >= 0; --i)
                {
                    IXdmNode child = cur.GetChildAtIndex(i);
                    if (child.IsElement)
                        stack.Push(child);
                }
            }
        }
    }

    /// <summary>Fix the namespaces of a finished tree and number it in document order.</summary>
    public static void Finish(IXdmNode? root)
    {
        if (root == null)
            return;
        if (root.Parent != null)
        {
            // Not the root: the numbering covers the whole tree, the fixup only this subtree
            FixNamespaces(root);
            root.AssignDocumentOrder();
            return;
        }
        // Optimisation: the fixup in the numbering walk, in the same pre-order as fixNamespaces, so
        // that the tree is walked once (the second walk over a large result missed the cache)
        root.AssignDocumentOrder(NamespaceFixup.FixElementImpl);
    }
}
