// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using Xena.XPath;
using Xena.XPath.Value;
using Xena.XPath.Xdm;

namespace Xena.Xslt.Runtime;

/// <summary>
/// Builds the children (and for elements the attributes and namespaces) of an
/// element or document node by the rules for constructing complex content (XSLT
/// 3.0 section 5.7.1): atomic values become text, adjacent atomic values are
/// separated by a space, arrays are flattened, document nodes are replaced by
/// their children, adjacent text is merged and zero-length text dropped,
/// existing nodes are copied, new nodes adopted. Attributes and namespaces
/// after children are XTDE0410, in a document node XTDE0420, function items
/// and maps XTDE0450.
/// </summary>
public sealed class ContentOutput : IXsltOutput
{
    private IXdmNode parent;
    private readonly bool document;
    private bool hasChildren;
    private bool lastAtomic;
    private IXdmNode? lastText;
    // Set for the nodes of a principal result that is written while it is built
    private readonly ResultDrain? drain;

    /// <summary>
    /// Start filling a node without a result drain. Existing children count as
    /// content.
    /// </summary>
    public ContentOutput(IXdmNode parent)
        : this(parent, null)
    {
    }

    /// <summary>
    /// Start filling a node. Existing children count as content, so attributes
    /// and namespaces can no longer be added (XTDE0410) and a trailing text child
    /// is extended by further text.
    /// </summary>
    internal ContentOutput(IXdmNode parent, ResultDrain? drain)
    {
        ValueEnforcer.IsTrue(parent.IsElement || parent.IsDocument, "Parent must be an element or document");
        this.parent = parent;
        this.document = parent.IsDocument;
        int children = parent.ChildCount;
        this.hasChildren = children > 0;
        if (children > 0 && parent.GetChildAtIndex(children - 1).IsText)
            this.lastText = parent.GetChildAtIndex(children - 1);
        this.drain = drain;
    }

    /// <summary>Get the node being filled.</summary>
    public IXdmNode Parent => this.parent;

    /// <summary>
    /// Add text content: an empty string adds nothing, otherwise it is appended
    /// to the last text child built here (merging adjacent text) or becomes a new
    /// text child.
    /// </summary>
    private void AddText(string s)
    {
        if (s.IsEmpty)
            return;
        if (this.lastText != null)
        {
            // Joined when the value is read, not on every piece
            ((XdmTextNode)this.lastText).AppendValue(s);
        }
        else
        {
            IXdmNode text = IXdmNode.CreateText(s);
            this.parent.AppendChild(text);
            this.lastText = text;
        }
        this.hasChildren = true;
    }

    private void CheckAttributeOrNamespace(string what)
    {
        if (this.document)
            throw new XPathException("XTDE0420", "A " + what + " node cannot be added to a document node");
        if (this.hasChildren)
            throw new XPathException("XTDE0410", "A " + what + " node cannot be added to an element after its children");
    }

    /// <summary>
    /// Attach an attribute to the element (after the checks of
    /// ._checkAttributeOrNamespace(String)). An existing attribute with
    /// the same expanded name is overwritten in place: it takes the new value and
    /// annotations and keeps its own name and position. Otherwise the name may
    /// get another prefix by NamespaceFixup.getAttributeNameFor when its
    /// prefix is bound differently on the element. A new, parentless attribute
    /// whose name needs no change is adopted as it is, except for
    /// <code>xml:id</code>; in all other cases a copy is attached (an
    /// <code>xml:id</code> copy is whitespace normalised and an ID) that keeps the
    /// type annotation of the original.
    /// </summary>
    private void AddAttributeImpl(IXdmNode attr, bool @new)
    {
        CheckAttributeOrNamespace("attribute");
        XdmQName? name = attr.Name;
        IXdmNode? existing = this.parent.GetAttribute(name!.NamespaceUri, name.LocalName);
        if (existing != null)
        {
            // A later attribute of the same name replaces the earlier one
            existing.SetValue(attr.Value!);
            NodeCopier.CopyAnnotation(attr, existing);
            return;
        }
        XdmQName @fixed = NamespaceFixup.GetAttributeNameFor(this.parent, name);
        if (@new && @fixed == name && attr.Parent == null && !name.IsSameName(XdmConstants.NsXml, "id"))
            this.parent.AddAttribute(attr);
        else
        {
            // A copy keeps the type annotation; the validation of the constructing
            // instruction decides about it (schema-awareness)
            IXdmNode copy = NodeCopier.CreateAttribute(@fixed, attr.Value!);
            NodeCopier.CopyAnnotation(attr, copy);
            this.parent.AddAttribute(copy);
        }
    }

    /// <summary>
    /// Namespace fixup: a namespace node claims the prefix of the element name, so
    /// the element gets another prefix. It has no children yet (namespaces come
    /// before them), so it is rebuilt with its attributes and namespaces. The
    /// new prefix is the old one (or "ns" for the default namespace) followed by
    /// "_" and the first number whose prefix is not declared on the element; the
    /// old prefix's declaration is dropped and the new one declared. Attribute
    /// copies lose their type annotations; the base URI is carried over.
    /// </summary>
    private void RenameElementPrefix()
    {
        XdmQName? old = this.parent.Name;
        var declared = this.parent.GetDeclaredNamespaces();
        string @base = old!.Prefix .IsEmpty ? "ns" : old.Prefix;
        int n = 0;
        string newText;
        do
        {
            newText = @base + "_" + n++;
        } while (declared.ContainsKey(newText));
        IXdmNode @new = IXdmNode.CreateElement(new XdmQName(old.NamespaceUri, old.LocalName, newText));
        foreach (var entry in declared)
            if (!entry.Key .Equals(old.Prefix))
                @new.DeclareNamespace(entry.Key, entry.Value);
        @new.DeclareNamespace(newText, old.NamespaceUri);
        for (int i = 0; i < this.parent.AttributeCount; ++i)
        {
            IXdmNode attr = this.parent.GetAttributeAtIndex(i);
            @new.AddAttribute(NodeCopier.CreateAttribute(attr.Name!, attr.Value!));
        }
        @new.BaseUri = this.parent.BaseUri;
        this.parent = @new;
    }

    /// <summary>
    /// Add a namespace node to the element as a namespace declaration (after the
    /// checks of ._checkAttributeOrNamespace(String)). The
    /// <code>xml</code> binding to its own URI is ignored. If the prefix of the
    /// element name is bound to another URI by the new node, the element is
    /// renamed by ._renameElementPrefix().
    /// </summary>
    private void AddNamespace(IXdmNode ns)
    {
        CheckAttributeOrNamespace("namespace");
        string prefix = ns.Name == null ? "" : ns.Name .LocalName;
        string? uri = ns.Value;
        if ("xml".Equals(prefix) && XdmConstants.NsXml.Equals(uri))
            return;
        XdmQName? elName = this.parent.Name;
        if (prefix.IsEmpty && !elName!.HasNamespace && !uri!.IsEmpty)
            throw new XPathException("XTDE0440", "A default namespace node cannot be added to the element " +
                elName.LexicalName +
                ", which is in no namespace");
        string? own = this.parent.GetDeclaredNamespaceUri(prefix);
        if (own != null && !own.IsEmpty && !own.Equals(uri))
            throw new XPathException("XTDE0430", "Two namespace nodes for prefix '" + prefix + "' with different URIs");
        if (elName!.Prefix .Equals(prefix) && !elName.NamespaceUri .Equals(uri))
            RenameElementPrefix();
        this.parent.DeclareNamespace(prefix, uri!);
    }

    /// <summary>
    /// Add a node as content: a document node is replaced by its children (each
    /// copied) and passes its unparsed entities on; attributes and namespaces are
    /// attached; text is merged with adjacent text, except that text with
    /// disable-output-escaping stays a node of its own (zero-length text is
    /// dropped either way). Any other node is adopted if it is new and
    /// parentless, otherwise deep copied with namespaces and annotations; an
    /// element loses its explicit base URI so that it follows from the new
    /// position.
    /// </summary>
    private void AppendNode(IXdmNode node, bool @new)
    {
        switch (node.Kind)
        {
            case XdmNodeKind.Document:
            {
                NodeCopier.CopyUnparsedEntities(node, this.parent);
                int children = node.ChildCount;
                for (int i = 0; i < children; ++i)
                    AppendNode(node.GetChildAtIndex(i), false);
                break;
            }
            case XdmNodeKind.Attribute:
                AddAttributeImpl(node, @new);
                break;
            case XdmNodeKind.Namespace:
                AddNamespace(node);
                break;
            case XdmNodeKind.Text:
                if (node.DisableOutputEscaping)
                {
                    // Kept as a node of its own, so that the flag is not merged away
                    if (!node.Value! .IsEmpty)
                    {
                        IXdmNode text = IXdmNode.CreateText(node.Value!);
                        text.DisableOutputEscaping = true;
                        this.parent.AppendChild(text);
                        this.lastText = null;
                        this.hasChildren = true;
                    }
                }
                else
                    AddText(node.Value!);
                break;
            default:
            {
                IXdmNode child = @new && node.Parent == null ? node : NodeCopier.CopyDeep(node, true, true);
                // As content its base URI follows from its new position
                if (child.IsElement)
                    child.BaseUri = null;
                this.parent.AppendChild(child);
                this.lastText = null;
                this.hasChildren = true;
                break;
            }
        }
    }

    /// <summary>
    /// Add one item that is not an array. An atomic value becomes its lexical
    /// form as text, preceded by a single space if the previous item was atomic
    /// as well; a node goes to boolean) as an
    /// existing node (copied).
    /// </summary>
    private void AppendFlat(IXdmItem item)
    {
        if (item is XdmAtomic atomic)
        {
            if (this.lastAtomic)
                AddText(" ");
            AddText(atomic.Lexical);
            this.lastAtomic = true;
            return;
        }
        if (item is IXdmNode node)
        {
            this.lastAtomic = false;
            AppendNode(node, false);
            return;
        }
        throw new XPathException("XTDE0450", "A function item or map cannot be added to the content of a node");
    }

    /// <summary>
    /// Push the items of all members of an array onto a stack so that they are
    /// popped in array order.
    /// </summary>
    private static void PushMembers(XdmArray array, Stack<IXdmItem> stack)
    {
        for (int i = array.Count - 1; i >= 0; --i)
        {
            XdmSequence member = array.Get(i);
            for (int j = member.Count - 1; j >= 0; --j)
                stack.Push(member.Get(j));
        }
    }

    /// <summary>
    /// The drain wrote the last child, which was text: text appended later
    /// starts a new node.
    /// </summary>
    internal void ForgetLastText()
    {
        this.lastText = null;
    }

    /// <summary>
    /// Add an existing item; an array is flattened (nested arrays as well) with
    /// an explicit stack and its items added one by one.
    /// </summary>
    private void AppendImpl(IXdmItem item)
    {
        if (item is XdmArray array)
        {
            // Arrays are flattened, iteratively for nested arrays
            Stack<IXdmItem> stack = new();
            PushMembers(array, stack);
            while (!stack.IsEmpty)
            {
                IXdmItem cur = stack.Pop();
                if (cur is XdmArray nested)
                    PushMembers(nested, stack);
                else
                    AppendFlat(cur);
            }
            return;
        }
        AppendFlat(item);
    }

    /// <summary>
    /// {@inheritDoc}
    ///
    /// In a drained principal result the item is first offered to
    /// IXdmItem), which may drop
    /// it after a SENR0001 error, and the drain writes completed content
    /// afterwards.
    /// </summary>
    public void Append(IXdmItem item)
    {
        if (this.drain == null)
            AppendImpl(item);
        else
            if (this.drain.BeforeAppend(this, item))
            {
                AppendImpl(item);
                this.drain.AfterAppend(this);
            }
    }

    /// <summary>
    /// {@inheritDoc}
    ///
    /// The node ends a run of atomic values (no separating space). The drain is
    /// involved as in .append(IXdmItem).
    /// </summary>
    public void AppendNew(IXdmNode node)
    {
        if (this.drain != null && !this.drain.BeforeAppend(this, node))
            return;
        this.lastAtomic = false;
        AppendNode(node, true);
        if (this.drain != null)
            this.drain.AfterAppend(this);
    }

    /// <summary>
    /// Append new attributes, as .appendNew(IXdmNode) does for each of them in order, for the
    /// literal attributes of a literal result element. The caller guarantees what makes the result the
    /// same as that of the attribute by attribute path: the attributes were just constructed, are
    /// parentless, are in no namespace and without a prefix (no namespace fixup can rename them, none
    /// is <code>xml:id</code>), and have distinct names. If the element already has attributes (one of
    /// the same name would be replaced in place), each attribute takes that path.
    /// </summary>
    public void AppendNewAttributes(IXdmNode[] attributes)
    {
        if (attributes.Length == 0)
            return;
        if (this.document || this.hasChildren || this.parent.AttributeCount > 0)
        {
            foreach (var attr in attributes)
                AppendNew(attr);
            return;
        }
        // Optimisation: no search for an attribute of the same name, no namespace fixup and one array
        // for all of them; the drain does nothing for attributes but its order checks, which one call
        // for all of them passes as each of them would
        if (this.drain != null && !this.drain.BeforeAppend(this, attributes[0]))
            return;
        this.lastAtomic = false;
        this.parent.AddAttributes(attributes);
        if (this.drain != null)
            this.drain.AfterAppend(this);
    }

    /// <summary>
    /// {@inheritDoc}
    ///
    /// The text is merged with adjacent text (an empty string adds nothing) and
    /// ends a run of atomic values. The drain is involved as in
    /// .append(IXdmItem).
    /// </summary>
    public void AppendText(string text)
    {
        if (this.drain != null && !this.drain.BeforeAppend(this, null))
            return;
        this.lastAtomic = false;
        AddText(text);
        if (this.drain != null)
            this.drain.AfterAppend(this);
    }

    /// <summary>
    /// The content of a document node written to the enclosing content instead:
    /// attributes and namespaces in it are errors, and it separates adjacent
    /// atomic values.
    /// </summary>
    private sealed class DocumentContent : IXsltOutput
    {
        private readonly ContentOutput outer;
        private bool atomic;

        internal DocumentContent(ContentOutput outer)
        {
            this.outer = outer;
        }

        internal ContentOutput Outer => this.outer;

        /// <summary>
        /// Append to the enclosing content, with the atomic-value spacing of this
        /// document node rather than of the enclosing content: an atomic value is
        /// separated by a space only from a directly preceding atomic value of the
        /// same document content, and after it the enclosing content does not
        /// count as following an atomic value.
        /// </summary>
        public void Append(IXdmItem item)
        {
            if (item is IXdmNode node && (node.IsAttribute || node.Kind == XdmNodeKind.Namespace))
                throw new XPathException("XTDE0420", "An attribute or namespace node cannot be added to a document node");
            this.outer.lastAtomic = this.atomic;
            this.outer.Append(item);
            this.atomic = this.outer.lastAtomic;
            this.outer.lastAtomic = false;
        }

        public void AppendNew(IXdmNode node)
        {
            if (node.IsAttribute || node.Kind == XdmNodeKind.Namespace)
                throw new XPathException("XTDE0420", "An attribute or namespace node cannot be added to a document node");
            this.atomic = false;
            this.outer.AppendNew(node);
        }

        public void AppendText(string text)
        {
            this.atomic = false;
            this.outer.AppendText(text);
        }
    }

    /// <summary>
    /// {@inheritDoc}
    ///
    /// Always possible here: the returned output writes into this content, and a
    /// following atomic value is not separated from one before the document
    /// node.
    /// </summary>
    public IXsltOutput? DocumentContentOutput
    {
        get
        {
            // The content of the document node replaces it
            this.lastAtomic = false;
            return new DocumentContent(this);
        }
    }

    /// <summary>
    /// Create the output for the content of a new element that an instruction
    /// appends to a target output with IXsltOutput.appendNew(IXdmNode)
    /// once it is complete, with nothing else appended to that target in
    /// between. If the target is part of a principal result that is written
    /// while it is built (ResultDrain), the element is written while it
    /// is built as well, provided <code>bDrainable</code> says that the
    /// instruction does not change the content after it was added (as
    /// inherit-namespaces="no" and validation do).
    /// </summary>
    public static ContentOutput CreateFor(IXdmNode element, IXsltOutput target, bool drainable)
    {
        if (drainable)
        {
            ContentOutput? parent = null;
            if (target is ContentOutput content)
                parent = content;
            else
                if (target is DocumentContent docContent)
                    parent = docContent.Outer;
            if (parent != null && parent.drain != null)
            {
                ContentOutput? ret = parent.drain.OpenElement(parent, element);
                if (ret != null)
                    return ret;
            }
        }
        return new ContentOutput(element);
    }

    /// <summary>
    /// Finish the tree rooted at the parent: namespace fixup and document order
    /// (via NamespaceFixup.finish(IXdmNode)). Call this only for a tree root (document nodes, parentless elements kept
    /// as items).
    /// </summary>
    public void FinishTree()
    {
        NamespaceFixup.Finish(this.parent);
    }
}
