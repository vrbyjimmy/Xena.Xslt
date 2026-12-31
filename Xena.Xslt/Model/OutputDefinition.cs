// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using Xena.XPath.Numerics;
using Xena.XPath.Serialize;
using Xena.XPath.Xdm;
using Xena.Xslt;
using Xena.Xslt.Pkg;
using Xena.Xslt.Tree;

namespace Xena.Xslt.Model;

/// <summary>
/// An output definition: the merged xsl:output declarations of one name (XSLT
/// 3.0 section 26). Each attribute takes the value of the declaration with the
/// highest import precedence that specifies it; two declarations of the same
/// precedence with different values are XTSE1560. cdata-section-elements,
/// suppress-indentation and use-character-maps accumulate.
/// </summary>
internal sealed class OutputDefinition
{
    /// <summary>All serialization attributes of xsl:output (unmodifiable, shared by all threads).</summary>
    public static readonly List<string> Attributes = ["method",
        "allow-duplicate-names",
        "build-tree",
        "byte-order-mark",
        "cdata-section-elements",
        "doctype-public",
        "doctype-system",
        "encoding",
        "escape-uri-attributes",
        "html-version",
        "include-content-type",
        "indent",
        "item-separator",
        "json-node-output-method",
        "media-type",
        "normalization-form",
        "omit-xml-declaration",
        "standalone",
        "suppress-indentation",
        "undeclare-prefixes",
        "use-character-maps",
        "version"];

    private readonly XdmQName? name;
    private OrderedDictionary<string, string> values = new();
    private Dictionary<string, int> precedences = new();
    private OrderedDictionary<string, XsltException> conflicts = new();
    private readonly List<XdmQName> cdataSectionElements = new();
    private readonly List<XdmQName> suppressIndentation = new();
    private readonly List<XdmQName> useCharacterMaps = new();
    private Dictionary<int, string> inlineCharacterMap = new();

    /// <summary>Create an output definition without any values.</summary>
    public OutputDefinition(XdmQName? name)
    {
        this.name = name;
    }

    /// <summary>Create a copy of this output definition.</summary>
    public OutputDefinition Clone
    {
        get
        {
            OutputDefinition ret = new OutputDefinition(this.name);
            ret.values.PutAll(this.values);
            ret.precedences.PutAll(this.precedences);
            ret.conflicts.PutAll(this.conflicts);
            ret.cdataSectionElements.AddAll(this.cdataSectionElements);
            ret.suppressIndentation.AddAll(this.suppressIndentation);
            ret.useCharacterMaps.AddAll(this.useCharacterMaps);
            ret.inlineCharacterMap.PutAll(this.inlineCharacterMap);
            return ret;
        }
    }

    /// <summary>Get the name of the output definition.</summary>
    public XdmQName? Name => this.name;

    /// <summary>
    /// Resolve a whitespace-separated list of lexical QNames or EQNames against
    /// the namespaces of the element.
    /// </summary>
    private static List<XdmQName> ResolveNames(XslElement el, string attr, string value, bool defaultNamespace)
    {
        List<XdmQName> ret = new();
        foreach (var token in XsltNames.Tokenize(value))
        {
            XdmQName? name = el.ResolveQName(token, defaultNamespace);
            if (name == null)
                throw XsltException.At(el, "XTSE0280", "'" + token + "' in " + attr + " is not a valid QName with a bound prefix");
            ret.Add(name);
        }
        return ret;
    }

    /// <summary>
    /// Merge one xsl:output declaration (or the attributes of
    /// xsl:result-document evaluated at run time, merged with a precedence above
    /// all declarations). cdata-section-elements and suppress-indentation add
    /// their resolved element names, use-character-maps adds the names
    /// qualified for the package of the element, regardless of precedence. Every
    /// other attribute is trimmed (except item-separator, doctype-public and
    /// doctype-system, which are kept as given) and replaces the stored value
    /// unless that came from a higher precedence. A prefixed method name is
    /// resolved and stored as an EQName. Attributes not in .ATTRIBUTES
    /// are ignored.
    ///
    /// A different value at the same precedence as the stored one is a conflict
    /// (XTSE1560), unless a declaration of higher precedence specifies the
    /// attribute (XSLT 3.0 section 26). The conflict is therefore only noted and
    /// dropped when a higher precedence value is merged;
    /// <c>CheckConflicts</c> raises it once all declarations are merged.
    /// </summary>
    public void Merge(XslElement el, int precedence, Dictionary<string, string> attrs)
    {
        foreach (var attr in Attributes)
        {
            string? value = attrs.Get(attr);
            if (value == null)
                continue;
            switch (attr)
            {
                case "cdata-section-elements":
                    this.cdataSectionElements.AddAll(ResolveNames(el, attr, value, true));
                    continue;
                case "suppress-indentation":
                    this.suppressIndentation.AddAll(ResolveNames(el, attr, value, true));
                    continue;
                case "use-character-maps":
                    foreach (var name in ResolveNames(el, attr, value, false))
                        this.useCharacterMaps.Add(PackageModel.Qualify(el, name));
                    continue;
                default:
                    break;
            }
            int? prev = this.precedences.Get(attr);
            if (prev != null && prev.Value > precedence)
                continue;
            string norm = value;
            if (!"item-separator".Equals(attr) && !"doctype-public".Equals(attr) && !"doctype-system".Equals(attr))
                norm = value.JavaTrim();
            if ("method".Equals(attr) && norm.IndexOf(':') > 0 && !norm.StartsWith("Q{", StringComparison.Ordinal))
            {
                XdmQName? method = el.ResolveQName(norm, false);
                if (method == null)
                    throw XsltException.At(el, "XTSE1570", "The output method '" + norm + "' has an unbound prefix");
                norm = method.EQName;
            }
            if (prev != null && prev.Value == precedence)
            {
                if (!this.values.Get(attr)!.Equals(norm) && !this.conflicts.ContainsKey(attr))
                    this.conflicts.Put(attr, XsltException.At(el, "XTSE1560", "Conflicting values '" +
                        this.values.Get(attr) +
                        "' and '" +
                        norm +
                        "' for xsl:output/@" +
                        attr));
                // The first value stays until a higher precedence replaces it
                continue;
            }
            this.conflicts.Remove(attr);
            this.values.Put(attr, norm);
            this.precedences.Put(attr, (precedence));
        }
    }

    /// <summary>
    /// Raise the first conflict noted by
    /// ICommonsMap) that no declaration of a
    /// higher precedence resolved.
    /// </summary>
    public void CheckConflicts()
    {
        if (this.conflicts.IsNotEmpty)
            throw this.conflicts.FirstValue!;
    }

    /// <summary>Get the merged value of one attribute.</summary>
    public string? GetValue(string attr)
    {
        return this.values.Get(attr);
    }

    /// <summary>Get the merged value of the method attribute.</summary>
    public string? Method => this.values.Get("method");

    /// <summary>
    /// Add a character mapping given inline (in a serialization parameter
    /// document).
    /// </summary>
    public void AddInlineCharacterMapping(int codePoint, string replacement)
    {
        this.inlineCharacterMap.Put((codePoint), replacement);
    }

    /// <summary>
    /// Parse one name of a name list given through the API: an EQName
    /// <code>Q{uri}local</code>, the Clark form <code>{uri}local</code>, or a
    /// local name in no namespace.
    /// </summary>
    private static XdmQName ParseExpandedName(string token)
    {
        string s = token;
        if (s.StartsWith("Q{", StringComparison.Ordinal))
            s = s[1..];
        if (s.StartsWith("{", StringComparison.Ordinal))
        {
            int end = s.IndexOf('}');
            if (end < 0 || end == s.Length - 1)
                throw new ArgumentException("'" + token + "' is not an expanded name");
            return new XdmQName(s[1..end], s[(end + 1)..]);
        }
        if (s.IndexOf(':') >= 0 || s.IsEmpty)
            throw new ArgumentException("'" + token + "' is not an expanded name or a local name");
        return new XdmQName(s);
    }

    /// <summary>
    /// Create a copy of this definition with serialization parameters supplied
    /// by the calling application (XSLT 3.0 section 26.1), which take
    /// precedence over all declarations. Every value replaces the stored one
    /// and is trimmed like a declared value (except item-separator,
    /// doctype-public and doctype-system). cdata-section-elements and
    /// suppress-indentation replace the declared lists with the
    /// whitespace-separated names given, each an EQName
    /// (<code>Q{uri}local</code>), a Clark name (<code>{uri}local</code>) or a
    /// local name in no namespace (there are no namespace declarations to
    /// resolve a prefix against). A method of the form <code>{uri}local</code>
    /// becomes the EQName <code>Q{uri}local</code>.
    /// </summary>
    public OutputDefinition GetWithOverrides(IReadOnlyDictionary<string, string> overrides)
    {
        if (overrides.Count == 0)
            return this;
        OutputDefinition ret = Clone;
        foreach (var entry in overrides)
        {
            string attr = entry.Key;
            string value = entry.Value;
            if (!Attributes.Contains(attr))
                throw new ArgumentException("'" + attr + "' is not a serialization parameter of xsl:output");
            switch (attr)
            {
                case "use-character-maps":
                    throw new ArgumentException("use-character-maps cannot be supplied by the API");
                case "cdata-section-elements":
                case "suppress-indentation":
                {
                    List<XdmQName> list = "cdata-section-elements".Equals(attr) ? ret.cdataSectionElements
                        : ret.suppressIndentation;
                    list.Clear();
                    foreach (var token in XsltNames.Tokenize(value))
                        list.Add(ParseExpandedName(token));
                    break;
                }
                default:
                {
                    string norm = value;
                    if (!"item-separator".Equals(attr) && !"doctype-public".Equals(attr) && !"doctype-system".Equals(attr))
                        norm = value.JavaTrim();
                    if ("method".Equals(attr) && norm.StartsWith("{", StringComparison.Ordinal))
                        norm = ParseExpandedName(norm).EQName;
                    ret.values.Put(attr, norm);
                    ret.precedences.Put(attr, (int.MaxValue));
                    ret.conflicts.Remove(attr);
                    break;
                }
            }
        }
        return ret;
    }

    /// <summary>Get a copy of all merged attribute values.</summary>
    public OrderedDictionary<string, string> AllValues => this.values.Clone;

    /// <summary>Get a copy of the cdata-section-elements names.</summary>
    public List<XdmQName> CdataSectionElements => this.cdataSectionElements.Clone;

    /// <summary>Get a copy of the suppress-indentation names.</summary>
    public List<XdmQName> SuppressIndentation => this.suppressIndentation.Clone;

    /// <summary>Get a copy of the use-character-maps names.</summary>
    public List<XdmQName> UseCharacterMaps => this.useCharacterMaps.Clone;

    /// <summary>Check whether a result tree is built for the given method.</summary>
    public bool IsBuildTree(string method)
    {
        string? s = this.values.Get("build-tree");
        if (s != null)
            return XsltNames.IsXsltTrue(s);
        return !SerializationParams.MethodJson.Equals(method) && !SerializationParams.MethodAdaptive.Equals(method);
    }

    /// <summary>
    /// Build the serialisation parameters for one result. They start with the
    /// given method, omit-xml-declaration="no" and, for the html and xhtml
    /// methods, indent="yes"; then every stored attribute is applied: boolean values via
    /// the XSLT yes/no forms, a zero-length doctype-public or doctype-system
    /// counts as absent, an html-version that is not a decimal number is
    /// ignored, item-separator "#absent" means none, standalone "omit" means
    /// omit. method and build-tree are not applied here, use-character-maps
    /// neither. The inline character mappings, cdata-section-elements and
    /// suppress-indentation are added last.
    /// </summary>
    public SerializationParams CreateSerializationParams(string method)
    {
        SerializationParams ret = new SerializationParams();
        ret.SetMethod(method);
        ret.SetOmitXmlDeclaration(false);
        // XSLT 3.0 section 26.1: indent defaults to yes for html and xhtml
        if (SerializationParams.MethodHtml.Equals(method) || SerializationParams.MethodXhtml.Equals(method))
            ret.SetIndent(true);
        foreach (var entry in this.values.EntrySet())
        {
            string v = entry.Value;
            switch (entry.Key)
            {
                case "allow-duplicate-names" : ret.SetAllowDuplicateNames(XsltNames.IsXsltTrue(v));
break;
                case "byte-order-mark" : ret.SetByteOrderMark(XsltNames.IsXsltTrue(v));
break;
                // A zero-length string is the same as omitting the attribute
                case "doctype-public" : ret.SetDoctypePublic(v.IsEmpty ? null : v);
break;
                case "doctype-system" : ret.SetDoctypeSystem(v.IsEmpty ? null : v);
break;
                case "encoding" : ret.SetEncoding(v);
break;
                case "escape-uri-attributes" : ret.SetEscapeUriAttributes(XsltNames.IsXsltTrue(v));
break;
                case "html-version" :
                {
                    try
                    {
                        ret.SetHtmlVersion(BigDecimal.Parse(v));
                    }
                    catch (Exception ex) when (ex is FormatException or OverflowException)
                    {
                        // ignore an invalid version
                    }
                }
break;
                case "include-content-type" : ret.SetIncludeContentType(XsltNames.IsXsltTrue(v));
break;
                case "indent" : ret.SetIndent(XsltNames.IsXsltTrue(v));
break;
                case "item-separator" : ret.SetItemSeparator("#absent".Equals(v) ? null : v);
break;
                case "json-node-output-method" : ret.SetJsonNodeOutputMethod(v);
break;
                case "media-type" : ret.SetMediaType(v);
break;
                case "normalization-form" : ret.SetNormalizationForm(v);
break;
                case "omit-xml-declaration" : ret.SetOmitXmlDeclaration(XsltNames.IsXsltTrue(v));
break;
                case "standalone" : ret.SetStandalone("omit".Equals(v) ? SerializationParams.StandaloneOmit
                                                                                                                                      : XsltNames.IsXsltTrue(v) ? SerializationParams.StandaloneYes
                                                                                                                                          : SerializationParams.StandaloneNo);
break;
                case "undeclare-prefixes" : ret.SetUndeclarePrefixes(XsltNames.IsXsltTrue(v));
break;
                case "version" : ret.SetVersion(v);
break;
                default :
                {
                    // method and build-tree handled elsewhere
                }
break;
            }
        }
        foreach (var entry in this.inlineCharacterMap.EntrySet())
            ret.AddCharacterMapping(entry.Key , entry.Value);
        foreach (var name in this.cdataSectionElements)
            ret.AddCdataSectionElement(name);
        foreach (var name in this.suppressIndentation)
            ret.AddSuppressIndentation(name);
        return ret;
    }
}
