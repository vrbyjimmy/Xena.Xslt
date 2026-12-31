// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using Xena.XPath.Numerics;
using Xena.XPath.Collation;
using Xena.XPath.Xdm;
using Xena.Xslt;
using Xena.Xslt.Tree;

namespace Xena.Xslt.Compile;

/// <summary>
/// Static validation of stylesheet elements (a port of go-xslt's validate.go):
/// allowed and required attributes (XTSE0090, XTSE0010), attribute values
/// (XTSE0020, XTSE0110, XTSE0280, ...), content models and positions (XTSE0010,
/// XTSE0260, ...). Unknown XSLT elements under forwards-compatible processing
/// are skipped with their content.
/// </summary>
public sealed class ElementValidator
{
    /// <summary>Per XSLT element: the attributes whose value must be an EQName.</summary>
    private static Dictionary<string, HashSet<string>> QnameAttrs = new();
    /// <summary>Per XSLT element: the attributes whose value must be an XSLT boolean.</summary>
    private static Dictionary<string, HashSet<string>> BoolAttrs = new();
    /// <summary>
    /// Per XSLT element: the boolean attributes that are attribute value
    /// templates; only checked when the value contains no curly bracket.
    /// </summary>
    private static Dictionary<string, HashSet<string>> BoolAvtAttrs = new();
    /// <summary>
    /// Per XSLT element where a select attribute excludes content: the error code
    /// (a String) and the set of XSLT child element local names that are
    /// still allowed next to select.
    /// </summary>
    private static Dictionary<string, object[]> SelectExclusive = new();
    /// <summary>
    /// The XSLT elements whose name attribute must not be in a reserved namespace
    /// (XTSE0080, XSLT 3.0 section 5.1.3).
    /// </summary>
    private static readonly HashSet<string> ReservedNsNames = ["template", "mode", "attribute-set", "key", "decimal-format", "variable", "param", "function", "output", "character-map", "accumulator"];
    /// <summary>The attributes in the XSLT namespace allowed on a literal result element.</summary>
    private static readonly HashSet<string> LreXslAttrs = ["version", "exclude-result-prefixes", "extension-element-prefixes", "xpath-default-namespace", "expand-text", "default-collation", "use-when", "default-validation", "default-mode", "use-attribute-sets", "type", "validation", "inherit-namespaces"];
    /// <summary>The XSLT elements allowed as children of xsl:stylesheet (unmodifiable, shared by all threads).</summary>
    public static readonly HashSet<string> TopLevelDeclarations = ["accumulator",
        "attribute-set",
        "character-map",
        "decimal-format",
        "function",
        "global-context-item",
        "import",
        "import-schema",
        "include",
        "key",
        "mode",
        "namespace-alias",
        "output",
        "param",
        "preserve-space",
        "strip-space",
        "template",
        "variable",
        "use-package",
        "expose"];
    /// <summary>
    /// Per XSLT element: the local names of the XSLT elements it may appear in.
    /// Elements not listed may appear wherever their parent's content model
    /// allows them.
    /// </summary>
    private static Dictionary<string, HashSet<string>> AllowedParents = new();
    /// <summary>The attributes of xsl:decimal-format whose value is a single character.</summary>
    private static readonly HashSet<string> OneCharAttrs = ["decimal-separator", "grouping-separator", "percent", "per-mille", "zero-digit", "digit", "pattern-separator", "exponent-separator"];
    /// <summary>
    /// XSLT elements that may follow xsl:break or xsl:next-iteration without
    /// taking away its tail position, as they are no instructions of the
    /// enclosing sequence constructor.
    /// </summary>
    private static readonly HashSet<string> NonInstructionSiblings = ["fallback", "param", "on-completion", "sort", "with-param", "catch"];

    static ElementValidator()
    {
        foreach (var s in new string[] { "template", "call-template", "variable", "param", "with-param", "attribute-set", "key", "function", "character-map", "accumulator", "decimal-format", "mode" })
            QnameAttrs.Put(s, ["name"]);
        BoolAttrs.Put("param", ["required", "tunnel", "static"]);
        BoolAttrs.Put("with-param", ["tunnel"]);
        BoolAttrs.Put("variable", ["static"]);
        BoolAttrs.Put("copy-of", ["copy-namespaces", "copy-accumulators"]);
        BoolAttrs.Put("text", ["disable-output-escaping"]);
        BoolAttrs.Put("value-of", ["disable-output-escaping"]);
        BoolAttrs.Put("copy", ["copy-namespaces", "inherit-namespaces"]);
        BoolAttrs.Put("element", ["inherit-namespaces"]);
        BoolAttrs.Put("key", ["composite"]);
        BoolAttrs.Put("for-each-group", ["composite"]);
        BoolAttrs.Put("output", ["indent", "omit-xml-declaration", "byte-order-mark", "escape-uri-attributes", "include-content-type", "undeclare-prefixes", "allow-duplicate-names", "build-tree"]);
        BoolAttrs.Put("mode", ["streamable", "warning-on-no-match", "warning-on-multiple-match"]);
        BoolAttrs.Put("attribute-set", ["streamable"]);
        BoolAttrs.Put("function", ["override", "override-extension-function", "cache", "identity-sensitive"]);
        BoolAvtAttrs.Put("message", ["terminate"]);
        BoolAvtAttrs.Put("assert", ["terminate"]);
        BoolAvtAttrs.Put("sort", ["stable"]);

        SelectExclusive.Put("attribute", new object[] { "XTSE0840", new HashSet<string>() });
        SelectExclusive.Put("value-of", new object[] { "XTSE0870", new HashSet<string>() });
        SelectExclusive.Put("processing-instruction", new object[] { "XTSE0880", new HashSet<string>() });
        SelectExclusive.Put("comment", new object[] { "XTSE0940", new HashSet<string>() });
        SelectExclusive.Put("namespace", new object[] { "XTSE0910", new HashSet<string> { "fallback" } });
        SelectExclusive.Put("sort", new object[] { "XTSE1015", new HashSet<string>() });
        SelectExclusive.Put("perform-sort", new object[] { "XTSE1040", new HashSet<string> { "sort", "fallback" } });
        SelectExclusive.Put("break", new object[] { "XTSE3125", new HashSet<string>() });
        SelectExclusive.Put("on-completion", new object[] { "XTSE3125", new HashSet<string>() });
        SelectExclusive.Put("try", new object[] { "XTSE3140", new HashSet<string> { "catch", "fallback" } });
        SelectExclusive.Put("catch", new object[] { "XTSE3150", new HashSet<string>() });
        SelectExclusive.Put("sequence", new object[] { "XTSE3185", new HashSet<string> { "fallback" } });
        SelectExclusive.Put("merge-key", new object[] { "XTSE3200", new HashSet<string>() });

        string[] top = { "stylesheet", "transform", "package" };
        AllowedParents.Put("sort", ["for-each", "for-each-group", "apply-templates", "perform-sort"]);
        AllowedParents.Put("with-param", ["apply-templates", "call-template", "apply-imports", "next-match", "next-iteration", "evaluate"]);
        AllowedParents.Put("param", ["stylesheet", "transform", "package", "template", "function", "iterate", "override"]);
        AllowedParents.Put("when", ["choose"]);
        AllowedParents.Put("otherwise", ["choose"]);
        AllowedParents.Put("matching-substring", ["analyze-string"]);
        AllowedParents.Put("non-matching-substring", ["analyze-string"]);
        AllowedParents.Put("output-character", ["character-map"]);
        AllowedParents.Put("merge-source", ["merge"]);
        AllowedParents.Put("merge-action", ["merge"]);
        AllowedParents.Put("merge-key", ["merge-source"]);
        AllowedParents.Put("accumulator-rule", ["accumulator"]);
        AllowedParents.Put("catch", ["try"]);
        AllowedParents.Put("on-completion", ["iterate"]);
        AllowedParents.Put("context-item", ["template"]);
        AllowedParents.Put("function", ["stylesheet", "transform", "package", "override"]);
        AllowedParents.Put("attribute-set", ["stylesheet", "transform", "package", "override"]);
        AllowedParents.Put("accept", ["use-package"]);
        AllowedParents.Put("expose", ["package"]);
        AllowedParents.Put("override", ["use-package"]);
        foreach (var s in new string[] { "key", "character-map", "decimal-format", "namespace-alias", "strip-space", "preserve-space", "output", "accumulator", "import", "include", "mode", "global-context-item", "import-schema" })
            AllowedParents.Put(s, new(top));
    }

    private static readonly ElementValidator Instance = new ElementValidator();

    private ElementValidator()
    {}

    private static void CheckBoolean(XslElement el, string name, string value)
    {
        if (!XsltNames.IsXsltBooleanLexical(value))
            throw XsltException.At(el, "XTSE0020", name + "='" + value + "' is not an XSLT boolean");
    }

    /// <summary>
    /// Check that the prefix of a lexical QName is bound on the element. An
    /// unprefixed name or an EQName (<code>Q{...}local</code>) is not checked.
    /// </summary>
    private static void CheckPrefixBound(XslElement el, string qName)
    {
        string s = qName.JavaTrim();
        int n = s.IndexOf(':');
        if (n <= 0 || s.StartsWith("Q{", StringComparison.Ordinal))
            return;
        if (el.LookupNamespaceUri(s[0..n]) == null)
            throw XsltException.At(el, "XTSE0280", "The prefix in '" + s + "' has no namespace binding");
    }

    /// <summary>
    /// Check the tokens of [xsl:]exclude-result-prefixes (XSLT 3.0 section
    /// 11.1.3): <code>#all</code> is always fine, <code>#default</code> needs a
    /// default namespace, every other token must be a bound prefix.
    /// </summary>
    private static void CheckExcludeResultPrefixes(XslElement el, string value)
    {
        foreach (var token in XsltNames.Tokenize(value))
        {
            if ("#all".Equals(token))
                continue;
            if ("#default".Equals(token))
            {
                if (el.LookupNamespaceUri("") == null)
                    throw XsltException.At(el, "XTSE0809", "#default in exclude-result-prefixes, but there is no default namespace");
                continue;
            }
            if (el.LookupNamespaceUri(token) == null)
                throw XsltException.At(el, "XTSE0808", "The prefix '" + token + "' in exclude-result-prefixes is not bound");
        }
    }

    private static bool IsLastInstruction(XslElement parent, XslElement child)
    {
        bool seen = false;
        foreach (var node in parent.Children)
        {
            if (node == child)
            {
                seen = true;
                continue;
            }
            if (!seen)
                continue;
            if (node is XslElement el)
            {
                if (el.IsInXslNamespace && NonInstructionSiblings.Contains(el.LocalName))
                    continue;
                return false;
            }
            if (node is XslText text && !text.IsWhitespaceOnly)
                return false;
        }
        return seen;
    }

    private static bool HasIterateAncestor(XslElement el)
    {
        for (XslElement? cur = el.Parent!; cur != null; cur = cur.Parent)
            if (cur.IsXsl("iterate"))
                return true;
        return false;
    }

    /// <summary>
    /// Check the position of xsl:break or xsl:next-iteration (XSLT 3.0 section
    /// 7.2): it must be in a tail position of the body of an xsl:iterate. Walking
    /// up from the element, it must be the last instruction of each parent (see
    /// XslElement)), and the walk may
    /// pass through xsl:if, xsl:try and xsl:catch, and through
    /// xsl:when/xsl:otherwise to their xsl:choose, until it reaches the
    /// xsl:iterate; these are the constructs of the spec's definition of tail
    /// position. For
    /// xsl:next-iteration every xsl:with-param must name a parameter declared
    /// on that xsl:iterate.
    /// </summary>
    private static void CheckIterateExit(XslElement el)
    {
        XslElement? iterate = null;
        XslElement cur = el;
        while (true)
        {
            XslElement? parent = cur.Parent;
            if (parent == null)
                break;
            if (!IsLastInstruction(parent, cur))
            {
                if (HasIterateAncestor(el))
                    throw XsltException.At(el, "XTSE3120", "xsl:" + el.LocalName + " must be the last instruction in its sequence constructor");
                throw XsltException.At(el, "XTSE0010", "xsl:" + el.LocalName + " must appear within xsl:iterate");
            }
            if (parent.IsInXslNamespace)
            {
                string local = parent.LocalName;
                if ("iterate".Equals(local))
                {
                    iterate = parent;
                    break;
                }
                if ("if".Equals(local) || "try".Equals(local) || "catch".Equals(local))
                {
                    cur = parent;
                    continue;
                }
                if (("when".Equals(local) || "otherwise".Equals(local)) &&
                    parent.Parent != null &&
                    parent.Parent .IsXsl("choose"))
                {
                    cur = parent.Parent;
                    continue;
                }
            }
            break;
        }
        if (iterate == null)
        {
            if (HasIterateAncestor(el))
                throw XsltException.At(el, "XTSE3120", "xsl:" + el.LocalName + " is not in a permitted position within xsl:iterate");
            throw XsltException.At(el, "XTSE0010", "xsl:" + el.LocalName + " must appear within xsl:iterate");
        }
        if (!el.IsXsl("next-iteration"))
            return;
        HashSet<XdmQName> declared = new();
        foreach (var param in iterate.GetXslChildren("param"))
        {
            string? name = param.GetAttr("name");
            if (name != null)
                declared.Add(param.ResolveQName(name, false)!);
        }
        foreach (var withParam in el.GetXslChildren("with-param"))
        {
            string? name = withParam.GetAttr("name");
            if (name != null && !declared.Contains(withParam.ResolveQName(name, false)!))
                throw XsltException.At(withParam, "XTSE3130", "xsl:next-iteration/xsl:with-param '" + name + "' matches no parameter of the enclosing xsl:iterate");
        }
    }

    /// <summary>
    /// Check the mode attribute of xsl:template (XSLT 3.0 section 6.6.2): a
    /// non-empty whitespace-separated list without duplicates of EQNames with
    /// bound prefixes, <code>#default</code>, <code>#unnamed</code>, or
    /// <code>#all</code> alone.
    /// </summary>
    private static void ValidateModeList(XslElement el, string mode)
    {
        string[] tokens = XsltNames.Tokenize(mode);
        if (tokens.Length == 0)
            throw XsltException.At(el, "XTSE0550", "Empty mode list");
        HashSet<string> seen = new();
        foreach (var token in tokens)
        {
            if (!seen.Add(token))
                throw XsltException.At(el, "XTSE0550", "Duplicate mode '" + token + "'");
            if ("#all".Equals(token))
            {
                if (tokens.Length > 1)
                    throw XsltException.At(el, "XTSE0550", "#all must be the only mode");
            }
            else
                if (!"#default".Equals(token) && !"#unnamed".Equals(token))
                {
                    if (!XsltNames.IsEQName(token))
                        throw XsltException.At(el, "XTSE0550", "The mode '" + token + "' is not a valid QName");
                    CheckPrefixBound(el, token);
                }
        }
    }

    private static bool IsValidationOk(string s)
    {
        return "strip".Equals(s) || "preserve".Equals(s) || "lax".Equals(s);
    }

    /// <summary>
    /// The validation attributes of a schema-aware processor: validation takes
    /// strict, lax, preserve and strip; default-validation only preserve and
    /// strip (XSLT 3.0 section 3.15); validation and type are mutually exclusive
    /// (XTSE1505).
    /// </summary>
    private static void CheckSchemaAwareValidation(XslElement el, string? validation, string? defVal, bool hasType)
    {
        if (validation != null)
        {
            string s = validation.JavaTrim();
            if (!IsValidationOk(s) && !"strict".Equals(s))
                throw XsltException.At(el, "XTSE0020", "validation='" + validation + "' is not a valid value");
            if (hasType)
                throw XsltException.At(el, "XTSE1505", "The type and validation attributes are mutually exclusive");
        }
        if (defVal != null)
        {
            string s = defVal.JavaTrim();
            if (!"strip".Equals(s) && !"preserve".Equals(s))
                throw XsltException.At(el, "XTSE0020", "default-validation='" + defVal + "' is not permitted; the only values are preserve and strip");
        }
    }

    /// <summary>
    /// Validate the attributes in the XSLT namespace of a literal result element
    /// (XSLT 3.0 section 11.1). Without schema-awareness xsl:type and
    /// validation values other than strip, preserve and lax are rejected; with it
    /// they are checked by
    /// boolean).
    /// An xsl:version must be a decimal number (one below 2.0 is handled when
    /// the element is evaluated, see
    /// XslElement)).
    /// Unless in forwards compatible mode, only the attributes
    /// of .LRE_XSL_ATTRS may be in the XSLT namespace. The prefixes of
    /// xsl:exclude-result-prefixes and xsl:extension-element-prefixes must be
    /// bound, xsl:inherit-namespaces and xsl:expand-text must be booleans.
    /// </summary>
    private static void ValidateLiteralResultElement(XslElement el, bool schemaAware)
    {
        if (schemaAware)
            CheckSchemaAwareValidation(el, el.GetAttribute(XsltNames.NsXsl, "validation"), el.GetAttribute(XsltNames.NsXsl, "default-validation"), el.GetAttribute(XsltNames.NsXsl, "type") != null);
        else
        {
            if (el.GetAttribute(XsltNames.NsXsl, "type") != null)
                throw XsltException.At(el, "XTSE1660", "xsl:type requires a schema-aware processor");
            string? validation = el.GetAttribute(XsltNames.NsXsl, "validation");
            if (validation != null && !IsValidationOk(validation.JavaTrim()))
                throw XsltException.At(el, "XTSE1660", "xsl:validation='" + validation + "' requires a schema-aware processor");
            string? defVal = el.GetAttribute(XsltNames.NsXsl, "default-validation");
            if (defVal != null && !IsValidationOk(defVal.JavaTrim()))
                throw XsltException.At(el, "XTSE1660", "xsl:default-validation='" + defVal + "' requires a schema-aware processor");
        }
        string? version = el.GetAttribute(XsltNames.NsXsl, "version");
        if (version != null)
        {
            string s = version.JavaTrim();
            if (!XsltNames.IsDecimalLexical(s))
                throw XsltException.At(el, "XTSE0110", "xsl:version='" + version + "' is not a valid number");
        }
        foreach (var name in el.AllAttributes .KeySet())
            if (XsltNames.NsXsl.Equals(name.NamespaceUri) &&
                !LreXslAttrs.Contains(name.LocalName) &&
                !el.IsForwardsCompatible)
                throw XsltException.At(el, "XTSE0805", "xsl:" + name.LocalName + " is not allowed on a literal result element");
        string? exclude = el.GetAttribute(XsltNames.NsXsl, "exclude-result-prefixes");
        if (exclude != null)
            CheckExcludeResultPrefixes(el, exclude);
        string? ext = el.GetAttribute(XsltNames.NsXsl, "extension-element-prefixes");
        if (ext != null)
            foreach (var token in XsltNames.Tokenize(ext))
                if (el.LookupNamespaceUri("#default".Equals(token) ? "" : token) == null)
                    throw XsltException.At(el, "XTSE1430", "The prefix '" + token + "' in extension-element-prefixes is not bound");
        string? inherit = el.GetAttribute(XsltNames.NsXsl, "inherit-namespaces");
        if (inherit != null)
            CheckBoolean(el, "xsl:inherit-namespaces", inherit);
        string? expand = el.GetAttribute(XsltNames.NsXsl, "expand-text");
        if (expand != null)
            CheckBoolean(el, "xsl:expand-text", expand);
    }

    /// <summary>
    /// Check that all children named <code>sFirst</code> come before the rest
    /// of the content; whitespace-only text is ignored, and so is xsl:context-item
    /// in an xsl:template.
    /// </summary>
    private static void CheckSortFirst(XslElement el, string first, string code)
    {
        bool seenBody = false;
        foreach (var node in el.Children)
        {
            if (node is XslText text)
            {
                if (!text.IsWhitespaceOnly)
                    seenBody = true;
                continue;
            }
            XslElement child = (XslElement)node;
            if (child.IsXsl(first))
            {
                if (seenBody)
                    throw XsltException.At(el, code, "xsl:" + first + " must come first in xsl:" + el.LocalName);
                continue;
            }
            if (child.IsXsl("context-item") && el.IsXsl("template"))
                continue;
            seenBody = true;
        }
    }

    private static bool IsEmptyContent(XslElement el)
    {
        foreach (var node in el.Children)
            if (node is XslElement || !((XslText)node).IsWhitespaceOnly)
                return false;
        return true;
    }

    /// <summary>Check that an optional attribute, trimmed, has one of the allowed values.</summary>
    private static void CheckVocabulary(XslElement el, string attr, params string[] allowed)
    {
        string? v = el.GetAttr(attr);
        if (v == null)
            return;
        string s = v.JavaTrim();
        foreach (var a in allowed)
            if (a.Equals(s))
                return;
        throw XsltException.At(el, "XTSE0020", attr + "='" + s + "' is not allowed on xsl:" + el.LocalName);
    }

    /// <summary>
    /// Validate one XSLT element (not its descendants). In this order:
    /// <ul>
    /// <li>version must be a number (XTSE0110), expand-text a boolean; the
    /// validation, default-validation and type attributes are checked for the
    /// schema-awareness of the processor (XTSE1660 without it; the type attribute
    /// of xsl:function is not meant here); default-collation must name at least
    /// one supported collation (XTSE0125);</li>
    /// <li>xsl:break and xsl:next-iteration are checked by
    /// ._checkIterateExit(XslElement);</li>
    /// <li>the parent must be one of .ALLOWED_PARENTS (XTSE0010); under
    /// a literal result element only xsl:sort and xsl:with-param pass this
    /// check;</li>
    /// <li>for an element known to XsltElementSpecs: attributes in no
    /// namespace must be defined for it or standard attributes unless in
    /// forwards compatible mode, and attributes in the XSLT namespace are never
    /// allowed (XTSE0090); required attributes must be present (XTSE0010);</li>
    /// <li>the rules of single elements: xsl:template needs match or name, mode
    /// and priority only with match, visibility only with name (XTSE0500), and a
    /// valid mode list; QName attributes (XTSE0020, XTSE0280); names in a reserved
    /// namespace (XTSE0080, except xsl:initial-template) and unprefixed function
    /// names (XTSE0740); boolean attributes; single characters of
    /// xsl:decimal-format; as and use of xsl:global-context-item and
    /// xsl:context-item (XTSE3088, XTSE3089); standalone, html-version and
    /// method of xsl:output (XTSE1570); the vocabularies of xsl:mode; the mode
    /// of xsl:apply-templates;</li>
    /// <li>the content model: text with xml:space="preserve" or an element in an
    /// element that must be empty (XTSE0260, or XTSE0010 for a non-XSLT child),
    /// an XSLT child not allowed (XTSE0010, skipped for unknown elements in
    /// forwards compatible mode), non-whitespace text where none is allowed
    /// (XTSE0010), content next to select where select excludes it (the code of
    /// .SELECT_EXCLUSIVE);</li>
    /// <li>xsl:param: no tunnel on a stylesheet or function parameter, function
    /// parameters always required and without default value (XTSE0760), no
    /// select on a required parameter; static variables and parameters only at
    /// top level (XTSE0090) and private; xsl:function new-each-time and
    /// agreeing override attributes; prefixes of exclude-result-prefixes and
    /// extension-element-prefixes (XTSE0808, XTSE0809, XTSE1430, XTSE0800);</li>
    /// <li>xsl:number value excludes select, count, from and level (XTSE0975);
    /// xsl:for-each-group has exactly one grouping attribute (XTSE1080);
    /// xsl:analyze-string child order and at least one substring branch
    /// (XTSE1130); xsl:choose has at least one xsl:when before at most one
    /// xsl:otherwise; xsl:fork has xsl:sequence children or one
    /// xsl:for-each-group; xsl:sort and xsl:param come first;</li>
    /// <li>only the first xsl:sort has stable (XTSE1017); xsl:with-param
    /// (XTSE0670) and xsl:param (XTSE0580) children have distinct names.</li>
    /// </ul>
    /// </summary>
    private static void ValidateXslElement(XslElement el, bool schemaAware)
    {
        string local = el.LocalName;
        string? version = el.GetAttr("version");
        if (version != null && !XsltNames.IsDecimalLexical(version.JavaTrim()))
            throw XsltException.At(el, "XTSE0110", "version='" + version + "' is not a valid number");
        string? defVal = el.GetAttr("default-validation");
        string? expand = el.GetAttr("expand-text");
        if (expand != null)
            CheckBoolean(el, "expand-text", expand);
        string? validation = el.GetAttr("validation");
        if (schemaAware)
            CheckSchemaAwareValidation(el, validation, defVal, el.HasAttr("type") && !"function".Equals(local));
        else
        {
            if (defVal != null && !IsValidationOk(defVal.JavaTrim()))
                throw XsltException.At(el, "XTSE1660", "default-validation='" + defVal + "' requires a schema-aware processor");
            if (validation != null && "strict".Equals(validation.JavaTrim()))
                throw XsltException.At(el, "XTSE1660", "validation='strict' requires a schema-aware processor");
            if (el.HasAttr("type") && !"function".Equals(local))
                throw XsltException.At(el, "XTSE1660", "The type attribute requires a schema-aware processor");
        }
        string? defColl = el.GetAttr("default-collation");
        if (defColl != null)
        {
            bool found = false;
            foreach (var token in XsltNames.Tokenize(defColl))
                if (CollationRegistry.GetCollation(CollationRegistry.ResolveUri(token, el.StaticBaseUri)) != null)
                {
                    found = true;
                    break;
                }
            if (!found)
                throw XsltException.At(el, "XTSE0125", "default-collation='" + defColl + "' names no supported collation");
        }
        if ("break".Equals(local) || "next-iteration".Equals(local))
            CheckIterateExit(el);

        HashSet<string>? parents = AllowedParents.Get(local);
        XslElement? parent = el.Parent;
        if (parents != null && parent != null)
        {
            if (parent.IsInXslNamespace && !parents.Contains(parent.LocalName))
                throw XsltException.At(el, "XTSE0010", "xsl:" + local + " is not allowed inside xsl:" + parent.LocalName);
            if (!parent.IsInXslNamespace && !"sort".Equals(local) && !"with-param".Equals(local))
                throw XsltException.At(el, "XTSE0010", "xsl:" + local + " is not allowed inside a literal result element");
        }

        XsltElementSpecs.Spec? spec = XsltElementSpecs.GetSpec(local);
        if (spec == null)
            return;
        foreach (var name in el.AllAttributes .KeySet())
        {
            if (name.NamespaceUri .IsEmpty)
            {
                string attr = name.LocalName;
                if (spec.Attrs .Contains(attr) ||
                    XsltElementSpecs.StandardAttributes.Contains(attr) ||
                    el.IsForwardsCompatible)
                    continue;
                throw XsltException.At(el, "XTSE0090", "The attribute '" + attr + "' is not allowed on xsl:" + local);
            }
            if (XsltNames.NsXsl.Equals(name.NamespaceUri))
                throw XsltException.At(el, "XTSE0090", "The attribute xsl:" + name.LocalName + " is not allowed on xsl:" + local);
        }
        foreach (var req in spec.Required)
            if (!el.HasAttr(req))
                throw XsltException.At(el, "XTSE0010", "xsl:" + local + " requires the attribute " + req);

        if ("template".Equals(local))
        {
            bool match = el.HasAttr("match");
            bool nameFlag = el.HasAttr("name");
            if (!match && !nameFlag)
                throw XsltException.At(el, "XTSE0500", "xsl:template requires a match or name attribute");
            if (!match && (el.HasAttr("mode") || el.HasAttr("priority")))
                throw XsltException.At(el, "XTSE0500", "mode and priority require a match attribute");
            if (el.HasAttr("mode"))
                ValidateModeList(el, el.GetAttr("mode")!);
            if (!nameFlag && el.HasAttr("visibility"))
                throw XsltException.At(el, "XTSE0500", "A template without a name cannot have a visibility");
        }

        HashSet<string>? qNames = QnameAttrs.Get(local);
        if (qNames != null)
            foreach (var attr in qNames)
            {
                string? v = el.GetAttr(attr);
                if (v != null)
                {
                    if (!XsltNames.IsEQName(v.JavaTrim()))
                        throw XsltException.At(el, "XTSE0020", attr + "='" + v + "' is not a valid QName");
                    CheckPrefixBound(el, v);
                }
            }
        if (ReservedNsNames.Contains(local))
        {
            string? nameText = el.GetAttr("name");
            if (nameText != null && !nameText.IsEmpty)
            {
                XdmQName? name = el.ResolveQName(nameText, false);
                if (name != null)
                {
                    bool initial = "template".Equals(local) &&
                        XsltNames.NsXsl.Equals(name.NamespaceUri) &&
                        "initial-template".Equals(name.LocalName);
                    if (!initial && (XsltNames.NsXsl.Equals(name.NamespaceUri) ||
                        XdmConstants.NsXml.Equals(name.NamespaceUri) ||
                        ("function".Equals(local) && XsltNames.IsReservedNamespace(name.NamespaceUri))))
                        throw XsltException.At(el, "XTSE0080", "'" + nameText + "' uses a reserved namespace");
                    if ("function".Equals(local) && name.NamespaceUri .IsEmpty)
                        throw XsltException.At(el, "XTSE0740", "A stylesheet function must have a prefixed name");
                }
            }
        }
        HashSet<string>? bools = BoolAttrs.Get(local);
        if (bools != null)
            foreach (var attr in bools)
            {
                string? v = el.GetAttr(attr);
                if (v != null)
                    CheckBoolean(el, attr, v);
            }
        HashSet<string>? boolAvts = BoolAvtAttrs.Get(local);
        if (boolAvts != null)
            foreach (var attr in boolAvts)
            {
                string? v = el.GetAttr(attr);
                if (v != null && v.IndexOf('{') < 0 && v.IndexOf('}') < 0)
                    CheckBoolean(el, attr, v);
            }
        if ("decimal-format".Equals(local))
            foreach (var entry in el.AllAttributes .EntrySet())
                if (entry.Key .NamespaceUri .IsEmpty &&
                    OneCharAttrs.Contains(entry.Key .LocalName) &&
                    Arith.CodePointCount(entry.Value) != 1)
                    throw XsltException.At(el, "XTSE0020", "xsl:decimal-format/@" + entry.Key .LocalName + " must be a single character");
        if ("global-context-item".Equals(local) || "context-item".Equals(local))
        {
            string? @as = el.GetAttr("as");
            if (@as != null && !@as.JavaTrim().IsEmpty && "?*+".IndexOf(@as.JavaTrim() [@as.JavaTrim().Length - 1], StringComparison.Ordinal) >= 0)
                throw XsltException.At(el, "XTSE0020", "as='" + @as + "' must be an item type without occurrence indicator");
            string? use = el.GetAttr("use");
            if (use != null && !"required".Equals(use.JavaTrim()) && !"optional".Equals(use.JavaTrim()) && !"absent".Equals(use.JavaTrim()))
                throw XsltException.At(el, "XTSE0020", "use='" + use + "' is not allowed on xsl:global-context-item");
            if (el.HasAttr("as") && use != null && "absent".Equals(use.JavaTrim()))
                throw XsltException.At(el, "context-item".Equals(local) ? "XTSE3088" : "XTSE3089", "use='absent' cannot be combined with an as attribute");
        }
        if ("output".Equals(local))
        {
            string? standalone = el.GetAttr("standalone");
            if (standalone != null && !XsltNames.IsXsltBooleanLexical(standalone) && !"omit".Equals(standalone.JavaTrim()))
                throw XsltException.At(el, "XTSE0020", "standalone='" + standalone + "' is not allowed");
            string? htmlVersion = el.GetAttr("html-version");
            if (htmlVersion != null && !XsltNames.IsDecimalLexical(htmlVersion.JavaTrim()))
                throw XsltException.At(el, "XTSE0020", "html-version='" + htmlVersion + "' is not a number");
            string? method = el.GetAttr("method");
            if (method != null)
            {
                string s = method.JavaTrim();
                if (!XsltNames.IsEQName(s))
                    throw XsltException.At(el, "XTSE1570", "method='" + method + "' is not a valid QName");
                if (s.IndexOf(':') < 0 && !s.StartsWith("Q{", StringComparison.Ordinal))
                    switch (s)
                    {
                        case "xml" or "html" or "xhtml" or "text" or "json" or "adaptive":
                            break;
                        default:
                            throw XsltException.At(el, "XTSE1570", "method='" + method + "' is not a known output method");
                    }
            }
        }
        if ("mode".Equals(local))
        {
            CheckVocabulary(el, "on-no-match", "deep-copy", "shallow-copy", "deep-skip", "shallow-skip", "text-only-copy", "fail");
            CheckVocabulary(el, "on-multiple-match", "use-last", "fail");
            CheckVocabulary(el, "typed", "yes", "no", "true", "false", "1", "0", "lax", "strict", "unspecified");
            CheckVocabulary(el, "visibility", "public", "private", "final", "abstract");
            if (!el.HasAttr("name") && el.HasAttr("visibility") && !"private".Equals(el.GetAttr("visibility")!.JavaTrim()))
                throw XsltException.At(el, "XTSE0020", "The unnamed mode can only be private");
        }
        if ("apply-templates".Equals(local) && el.HasAttr("mode"))
        {
            string m = el.GetAttr("mode")!.JavaTrim();
            if (!"#current".Equals(m) && !"#default".Equals(m) && !"#unnamed".Equals(m))
            {
                if (!XsltNames.IsEQName(m))
                    throw XsltException.At(el, "XTSE0020", "mode='" + m + "' is not a valid mode name");
                CheckPrefixBound(el, m);
            }
        }

        // Content model
        HashSet<string>? children = spec.Children;
        if (children != null)
            foreach (var node in el.Children)
            {
                if (node is XslText text)
                {
                    if (children.IsEmpty && !"text".Equals(local) && !text.Value .IsEmpty && text.IsXmlSpacePreserve)
                        throw XsltException.At(el, "XTSE0260", "xsl:" + local + " must be empty");
                    continue;
                }
                XslElement child = (XslElement)node;
                if (children.IsEmpty)
                    throw XsltException.At(el, child.IsInXslNamespace ? "XTSE0260" : "XTSE0010", "xsl:" + local + " must be empty");
                if (!child.IsInXslNamespace || !children.Contains(child.LocalName))
                {
                    if (child.IsInXslNamespace && child.IsForwardsCompatible && !XsltElementSpecs.IsKnown(child.LocalName))
                        continue;
                    throw XsltException.At(child, "XTSE0010", "<" + child.Name .LexicalName + "> is not allowed inside xsl:" + local);
                }
            }
        if (spec.NoText)
            foreach (var node in el.Children)
                if (node is XslText text && !text.IsWhitespaceOnly)
                    throw XsltException.At(el, "XTSE0010", "Text is not allowed inside xsl:" + local);

        object[]? excl = SelectExclusive.Get(local);
        if (excl != null && el.HasAttr("select"))
        {
            HashSet<string> allowed = (HashSet<string>)excl[1];
            foreach (var node in el.Children)
            {
                bool bad = node is XslText text ? !text.IsWhitespaceOnly
                    : !((XslElement)node).IsInXslNamespace ||
                    !allowed.Contains(((XslElement)node).LocalName);
                if (bad)
                    throw XsltException.At(el, (string)excl[0], "xsl:" + local + " must have empty content when select is present");
            }
        }

        if ("param".Equals(local))
        {
            string? tunnel = el.GetAttr("tunnel");
            if (tunnel != null && XsltNames.IsXsltTrue(tunnel) && parent != null && parent.IsInXslNamespace)
            {
                string p = parent.LocalName;
                if ("stylesheet".Equals(p) || "transform".Equals(p) || "package".Equals(p) || "function".Equals(p))
                    throw XsltException.At(el, "XTSE0020", "A tunnel parameter is not allowed on xsl:" + p);
            }
            string? required = el.GetAttr("required");
            if (required != null && !XsltNames.IsXsltTrue(required) && parent != null && parent.IsXsl("function"))
                throw XsltException.At(el, "XTSE0020", "A parameter of xsl:function is always required");
            if (required != null && XsltNames.IsXsltTrue(required) && el.HasAttr("select"))
                throw XsltException.At(el, "XTSE0010", "A required parameter cannot have a select attribute");
            if (parent != null && parent.IsXsl("function") && (el.HasAttr("select") || !IsEmptyContent(el)))
                throw XsltException.At(el, "XTSE0760", "A parameter of xsl:function cannot have a default value");
        }
        if ("param".Equals(local) || "variable".Equals(local))
        {
            string? @static = el.GetAttr("static");
            if (@static != null && XsltNames.IsXsltTrue(@static))
            {
                bool top = parent != null &&
                    parent.IsInXslNamespace &&
                    ("stylesheet".Equals(parent.LocalName) ||
                    "transform".Equals(parent.LocalName) ||
                    "package".Equals(parent.LocalName) ||
                    "override".Equals(parent.LocalName));
                if (!top)
                    throw XsltException.At(el, "XTSE0090", "static='yes' is only allowed on a top-level xsl:" + local);
                string? vis = el.GetAttr("visibility");
                if (vis != null && !"private".Equals(vis.JavaTrim()))
                    throw XsltException.At(el, "XTSE0020", "A static variable must be private");
            }
        }
        if ("function".Equals(local))
        {
            string? net = el.GetAttr("new-each-time");
            if (net != null && !"yes".Equals(net) && !"no".Equals(net) && !"maybe".Equals(net))
                throw XsltException.At(el, "XTSE0020", "new-each-time='" + net + "' is not yes, no or maybe");
            string? ov = el.GetAttr("override");
            string? ovExt = el.GetAttr("override-extension-function");
            if (ov != null && ovExt != null && XsltNames.IsXsltTrue(ov) != XsltNames.IsXsltTrue(ovExt))
                throw XsltException.At(el, "XTSE0020", "override and override-extension-function conflict");
        }
        string? exclude = el.GetAttr("exclude-result-prefixes");
        if (exclude != null)
            CheckExcludeResultPrefixes(el, exclude);
        string? ext = el.GetAttr("extension-element-prefixes");
        if (ext != null)
            foreach (var token in XsltNames.Tokenize(ext))
            {
                if ("#all".Equals(token))
                    continue;
                string? uri = el.LookupNamespaceUri("#default".Equals(token) ? "" : token);
                if (uri == null)
                    throw XsltException.At(el, "XTSE1430", "The prefix '" + token + "' in extension-element-prefixes is not bound");
                if (XsltNames.IsReservedNamespace(uri))
                    throw XsltException.At(el, "XTSE0800", "The prefix '" + token + "' in extension-element-prefixes names a reserved namespace");
            }

        switch (local)
        {
            case "number":
                if (el.HasAttr("value"))
                    foreach (var s in new string[] { "select", "count", "from", "level" })
                        if (el.HasAttr(s))
                            throw XsltException.At(el, "XTSE0975", "The value attribute of xsl:number excludes " + s);
                break;
            case "for-each-group":
            {
                int n = 0;
                foreach (var s in new string[] { "group-by", "group-adjacent", "group-starting-with", "group-ending-with" })
                    if (el.HasAttr(s))
                        n++;
                if (n != 1)
                    throw XsltException.At(el, "XTSE1080", "xsl:for-each-group requires exactly one grouping attribute");
                CheckSortFirst(el, "sort", "XTSE0010");
                break;
            }
            case "analyze-string":
            {
                int state = 0;
                bool any = false;
                foreach (var child in el.ElementChildren)
                    switch (child.LocalName)
                    {
                        case "matching-substring":
                            if (state > 0)
                                throw XsltException.At(el, "XTSE0010", "xsl:matching-substring must come first");
                            any = true;
                            state = 1;
                            break;
                        case "non-matching-substring":
                            if (state > 1)
                                throw XsltException.At(el, "XTSE0010", "xsl:non-matching-substring must precede xsl:fallback");
                            any = true;
                            state = 2;
                            break;
                        default:
                            state = 2;
                            break;
                    }
                if (!any)
                    throw XsltException.At(el, "XTSE1130", "xsl:analyze-string requires xsl:matching-substring or xsl:non-matching-substring");
                break;
            }
            case "choose":
            {
                bool when = false;
                bool otherwise = false;
                foreach (var child in el.ElementChildren)
                    if (child.IsXsl("when"))
                    {
                        if (otherwise)
                            throw XsltException.At(el, "XTSE0010", "xsl:when must precede xsl:otherwise");
                        when = true;
                    }
                    else
                        if (child.IsXsl("otherwise"))
                        {
                            if (otherwise)
                                throw XsltException.At(el, "XTSE0010", "xsl:choose allows at most one xsl:otherwise");
                            otherwise = true;
                        }
                if (!when)
                    throw XsltException.At(el, "XTSE0010", "xsl:choose requires at least one xsl:when");
                break;
            }
            case "fork":
            {
                // Either xsl:sequence children or a single xsl:for-each-group, each
                // with xsl:fallback around (section 17)
                int sequences = 0;
                int groups = 0;
                foreach (var child in el.ElementChildren)
                    if (child.IsXsl("sequence"))
                        sequences++;
                    else
                        if (child.IsXsl("for-each-group"))
                            groups++;
                if (groups > 1 || (groups == 1 && sequences > 0))
                    throw XsltException.At(el, "XTSE0010", "xsl:fork contains either xsl:sequence children or a single xsl:for-each-group");
                break;
            }
            case "template":
            case "function":
                CheckSortFirst(el, "param", "XTSE0010");
                break;
            case "for-each":
            case "perform-sort":
                CheckSortFirst(el, "sort", "XTSE0010");
                break;
            default:
                break;
        }

        // Only the first xsl:sort may have a stable attribute (XTSE1017)
        List<XslElement> sorts = el.GetXslChildren("sort");
        for (int i = 1; i < sorts.Count; ++i)
            if (sorts.Get(i).HasAttr("stable"))
                throw XsltException.At(sorts.Get(i), "XTSE1017", "Only the first xsl:sort may have a stable attribute");

        // Duplicate with-param (XTSE0670) and param (XTSE0580) names
        HashSet<XdmQName> withParams = new();
        HashSet<XdmQName> @params = new();
        foreach (var child in el.ElementChildren)
        {
            if (!child.IsXsl("with-param") && !child.IsXsl("param"))
                continue;
            string? nameText = child.GetAttr("name");
            XdmQName? name = nameText == null ? null : child.ResolveQName(nameText, false);
            if (name == null)
                continue;
            if (child.IsXsl("with-param") ? !withParams.Add(name) : !@params.Add(name))
                throw XsltException.At(child, child.IsXsl("with-param") ? "XTSE0670" : "XTSE0580", "Duplicate xsl:" + child.LocalName + " '" + nameText + "'");
        }
    }

    private static bool IsStylesheetRoot(XslElement el)
    {
        return el.IsXsl("stylesheet") || el.IsXsl("transform") || el.IsXsl("package");
    }

    /// <summary>
    /// Validate a module tree for a processor without schema-awareness; see
    /// boolean).
    /// </summary>
    public static void ValidateTree(XslElement el)
    {
        ValidateTree(el, false);
    }

    /// <summary>The recursion of boolean).</summary>
    private static void ValidateTreeRecursive(XslElement el, bool schemaAware, int depth)
    {
        if (depth >= StylesheetLoader.MaxDepth)
            throw XsltException.At(el, "XPDY0130", "The stylesheet is nested more than " + StylesheetLoader.MaxDepth + " levels deep");
        if (el.IsInXslNamespace && el.IsForwardsCompatible && !XsltElementSpecs.IsKnown(el.LocalName))
            return;
        if (el.IsInXslNamespace)
            ValidateXslElement(el, schemaAware);
        else
            ValidateLiteralResultElement(el, schemaAware);
        // An inline schema is not part of the stylesheet
        if (schemaAware && el.IsXsl("import-schema"))
            return;
        bool sheet = IsStylesheetRoot(el);
        foreach (var node in el.Children)
        {
            if (node is XslText text)
            {
                if (sheet && !text.IsWhitespaceOnly)
                    throw XsltException.At(el, "XTSE0120", "Text is not allowed at the top level of a stylesheet");
                continue;
            }
            XslElement child = (XslElement)node;
            if (sheet && child.IsInXslNamespace && !TopLevelDeclarations.Contains(child.LocalName) && child.IsForwardsCompatible)
                continue;
            ValidateTreeRecursive(child, schemaAware, depth + 1);
        }
    }

    /// <summary>
    /// Validate a module tree: each XSLT element with
    /// boolean), each literal result
    /// element with boolean),
    /// then its children recursively. An unknown XSLT element in forwards
    /// compatible mode is skipped with its content, and so is an unknown
    /// top-level child of the stylesheet element in forwards compatible mode.
    /// With schema-awareness the content of xsl:import-schema (an inline schema)
    /// is not validated. The recursion depth follows the nesting depth of the
    /// stylesheet and is limited to StylesheetLoader.MAX_DEPTH.
    /// </summary>
    public static void ValidateTree(XslElement el, bool schemaAware)
    {
        ValidateTreeRecursive(el, schemaAware, 0);
    }
}
