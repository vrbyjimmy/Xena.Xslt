// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using Xena.XPath.Fn;
using Xena.XPath.Numerics;
using Xena.XPath.Xdm;

namespace Xena.Xslt.Tree;

/// <summary>
/// An element of a stylesheet module after static processing: shadow
/// attributes are expanded, elements excluded by use-when are gone. The
/// namespaces and the source location come from the parsed source element.
/// </summary>
public sealed class XslElement : AbstractXslNode
{
    /// <summary>XSLT 3.0 as a version number.</summary>
    public static readonly BigDecimal Version30 = BigDecimal.Parse("3.0");
    /// <summary>XSLT 2.0 as a version number.</summary>
    public static readonly BigDecimal Version20 = BigDecimal.Parse("2.0");

    private readonly IXdmNode source;
    private readonly XdmQName name;
    private OrderedDictionary<XdmQName, string> attrs = new();
    private readonly List<AbstractXslNode> children = new();
    // Lazily built and never changed afterwards (callers get a copy); volatile because xsl:evaluate and
    // createStaticContext read it from concurrent transformations of one compiled stylesheet. Two threads may both
    // build it, with the same content.
    private volatile OrderedDictionary<string, string> inScopeNamespaces;
    // Import precedence and the lowest precedence of the modules imported by the
    // module of this declaration; only set on top-level elements
    private int precedence;
    private int importLo;

    /// <summary>Constructor.</summary>
    public XslElement(XslModule module, IXdmNode source)
        : base(module)
    {
        this.source = source;
        this.name = source.Name;
    }

    /// <summary>Get the parsed source element of this element.</summary>
    public IXdmNode Source => this.source;

    /// <summary>Get the name of this element.</summary>
    public XdmQName Name => this.name;

    /// <summary>Get the local name of this element.</summary>
    public string LocalName => this.name.LocalName;

    /// <summary>Check whether this element is in the XSLT namespace.</summary>
    public bool IsInXslNamespace => XsltNames.NsXsl.Equals(this.name.NamespaceUri);

    /// <summary>Check whether this is the XSLT element with the given local name.</summary>
    public bool IsXsl(string localName)
    {
        return IsInXslNamespace && this.name.LocalName .Equals(localName);
    }

    public override int Line => this.source.Line;

    public override int Column => this.source.Column;

    /// <summary>Get the value of an attribute by its namespace URI and local name.</summary>
    public string? GetAttribute(string namespaceUri, string localName)
    {
        return this.attrs.Get(new XdmQName(namespaceUri, localName));
    }

    /// <summary>Get the value of an attribute in no namespace.</summary>
    public string? GetAttr(string localName)
    {
        return this.attrs.Get(new XdmQName("", localName));
    }

    /// <summary>Check whether an attribute in no namespace is present.</summary>
    public bool HasAttr(string localName)
    {
        return this.attrs.ContainsKey(new XdmQName("", localName));
    }

    /// <summary>Get the value of a standard attribute on this element.</summary>
    public string? GetStandardAttr(string localName)
    {
        return IsInXslNamespace ? GetAttr(localName) : GetAttribute(XsltNames.NsXsl, localName);
    }

    /// <summary>
    /// Get the value of a standard attribute, inherited from the nearest
    /// ancestor-or-self element that carries it.
    /// </summary>
    public string? GetInheritedStandardAttr(string localName)
    {
        for (XslElement cur = this; cur != null; cur = cur.Parent)
        {
            string s = cur.GetStandardAttr(localName);
            if (s != null)
                return s;
        }
        return null;
    }

    /// <summary>Find the element that carries a standard attribute.</summary>
    public XslElement? GetStandardAttrOwner(string localName)
    {
        for (XslElement cur = this; cur != null; cur = cur.Parent)
            if (cur.GetStandardAttr(localName) != null)
                return cur;
        return null;
    }

    /// <summary>Get all attributes of this element.</summary>
    public OrderedDictionary<XdmQName, string> AllAttributes => this.attrs.Clone;

    /// <summary>
    /// Set or replace an attribute. An existing attribute with the same expanded
    /// name keeps its position in the source order, a new one is appended.
    /// </summary>
    public void SetAttribute(XdmQName name, string value)
    {
        // Replace by expanded name, keeping the position
        foreach (var entry in this.attrs.EntrySet())
            if (entry.Key .Equals(name))
            {
                entry.SetValue(value);
                return;
            }
        this.attrs.Put(name, value);
    }

    /// <summary>Remove an attribute.</summary>
    public void RemoveAttribute(XdmQName name)
    {
        this.attrs.Remove(name);
    }

    /// <summary>Append a child at the end and make this element its parent.</summary>
    public void AppendChild(AbstractXslNode child)
    {
        child.SetParent(this);
        this.children.Add(child);
    }

    /// <summary>
    /// Remove the last child (an element excluded by use-when) and clear its
    /// parent. Fails on an element without children.
    /// </summary>
    public void RemoveLastChild()
    {
        AbstractXslNode child = this.children.RemoveLast();
        child.SetParent(null);
    }

    /// <summary>Get the children of this element.</summary>
    public List<AbstractXslNode> Children => this.children.Clone;

    /// <summary>Get the number of children of this element.</summary>
    public int ChildCount => this.children.Count;

    /// <summary>Get the element children of this element.</summary>
    public List<XslElement> ElementChildren
    {
        get
        {
            List<XslElement> ret = new();
            foreach (var child in this.children)
                if (child is XslElement el)
                    ret.Add(el);
            return ret;
        }
    }

    /// <summary>Get the XSLT element children with the given local name.</summary>
    public List<XslElement> GetXslChildren(string localName)
    {
        List<XslElement> ret = new();
        foreach (var child in this.children)
            if (child is XslElement el && el.IsXsl(localName))
                ret.Add(el);
        return ret;
    }

    /// <summary>Look up the namespace URI bound to a prefix on this element.</summary>
    public string? LookupNamespaceUri(string prefix)
    {
        return this.source.LookupNamespaceUri(prefix);
    }

    /// <summary>Get the in-scope namespaces of this element.</summary>
    public OrderedDictionary<string, string> InScopeNamespaces
    {
        get
        {
            OrderedDictionary<string, string> ret = this.inScopeNamespaces;
            if (ret == null)
                this.inScopeNamespaces = ret = this.source.GetInScopeNamespaces();
            return ret.Clone;
        }
    }

    /// <summary>Get the static base URI of this element.</summary>
    public string? StaticBaseUri => FnAccessor.GetBaseUri(this.source);

    /// <summary>
    /// The effective version (XSLT 3.0 section 3.9): the decimal value of the
    /// [xsl:]version attribute of this element or of the nearest ancestor that
    /// has one. The version attribute of an xsl:output element names the version
    /// of the output method and is not taken into account, so for xsl:output the
    /// lookup starts at its parent.
    /// </summary>
    public BigDecimal EffectiveVersion
    {
        get
        {
            XslElement start = IsXsl("output") ? Parent : this;
            string s = start == null ? null : start.GetInheritedStandardAttr("version");
            if (s != null)
            {
                string trimmed = s.Trim();
                if (XsltNames.IsDecimalLexical(trimmed))
                    return BigDecimal.Parse(trimmed);
            }
            return Version30;
        }
    }

    /// <summary>
    /// Whether this element asks for XSLT 1.0 behaviour (XSLT 3.0 section 3.9.1):
    /// its effective version is below 2.0. Section 3.9 defines XSLT 1.0 behaviour
    /// for the value 1.0 and leaves any other value below 3.0 to the
    /// implementation; every value below 2.0 (such as 0.5, 1.1 or 1.9) is
    /// treated like 1.0 here, every value from 2.0 up to 3.0 like 3.0. Whether
    /// the behaviour is applied or XTDE0160 raised depends on the backwards
    /// compatibility claim of the compilation.
    /// </summary>
    public bool IsXslt10Version => EffectiveVersion .CompareTo(Version20) < 0;

    /// <summary>Check whether forwards-compatible processing is enabled for this element.</summary>
    public bool IsForwardsCompatible => EffectiveVersion .CompareTo(Version30) > 0;

    /// <summary>Resolve a lexical QName or EQName written in an attribute of this element.</summary>
    public XdmQName? ResolveQName(string lexical, bool useDefaultNamespace)
    {
        string s = lexical.Trim();
        if (s.StartsWith("Q{", StringComparison.Ordinal))
        {
            if (!XsltNames.IsEQName(s))
                return null;
            int n = s.IndexOf('}');
            return new XdmQName(s[2..n].Trim(), s[n + 1..]);
        }
        if (!XsltNames.IsLexicalQName(s))
            return null;
        int n = s.IndexOf(':');
        if (n < 0)
        {
            string uri = "";
            if (useDefaultNamespace)
            {
                string @default = LookupNamespaceUri("");
                if (@default != null)
                    uri = @default;
            }
            return new XdmQName(uri, s, "");
        }
        string prefix = s[0..n];
        string uri = LookupNamespaceUri(prefix);
        if (uri == null)
            return null;
        return new XdmQName(uri, s[n + 1..], prefix);
    }

    /// <summary>Get the import precedence of this top-level declaration.</summary>
    public int Precedence => this.precedence;

    /// <summary>
    /// Get the lowest import precedence of the modules imported by the module of
    /// this top-level declaration.
    /// </summary>
    public int ImportLo => this.importLo;

    /// <summary>
    /// Record the import precedence of a top-level declaration (XSLT 3.0
    /// section 3.11.3) together with the lowest precedence of the modules its
    /// module imports, so that the range <code>[importLo, precedence)</code>
    /// identifies the template rules xsl:apply-imports may reach from it
    /// (section 6.8).
    /// </summary>
    public void SetPrecedence(int precedence, int importLo)
    {
        this.precedence = precedence;
        this.importLo = importLo;
    }

    /// <summary>Get the top-level element this element is in.</summary>
    public XslElement TopLevelElement
    {
        get
        {
            XslElement ret = this;
            while (ret.Parent != null && ret.Parent .Parent != null)
                ret = ret.Parent;
            return ret;
        }
    }

    public override string ToString()
    {
        return "<" + this.name.LexicalName + ">";
    }
}
