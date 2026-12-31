// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using System.Globalization;
using Xena.XPath.Numerics;
using Xena.XPath.Xdm;
using Xena.Xslt;
using Xena.Xslt.Compile;
using Xena.Xslt.Model;
using Xena.Xslt.Tree;

namespace Xena.Xslt.Pkg;

/// <summary>
/// The static rules of packages that work on the declarations themselves
/// (XSLT 3.0 section 3.5): the component model of a package, xsl:expose,
/// xsl:accept and xsl:override. Execution is flattened (a used package's
/// modules join the module list below the using package), so these rules need
/// their own view of which components a package declares and exposes.
/// </summary>
public sealed class PackageChecks
{
    /// <summary>
    /// The result of xsl:expose for one package: the effective visibility per
    /// declaring element, and per name for the modes that exist only through
    /// the mode attribute of template rules (they have no declaration).
    /// </summary>
    public sealed record Exposure(Dictionary<XslElement, string> ByElement, Dictionary<XdmQName, string> ImplicitModes)
    {}

    /// <summary>
    /// One checked xsl:expose: its component kind ("*" for all), visibility and
    /// the tokens of its names attribute.
    /// </summary>
    private sealed record ExposeRule(XslElement Element, string Kind, string Visibility, List<string> Tokens)
    {}

    private static readonly HashSet<string> ComponentDecls = ["template", "function", "variable", "param", "attribute-set", "mode"];

    private static readonly PackageChecks Instance = new PackageChecks();

    private PackageChecks()
    {}

    private static string AttrImpl(XslElement el, string name, string @default)
    {
        string? s = el.GetAttr(name);
        return s == null ? @default : s;
    }

    /// <summary>Get the visibility a declaration states in its visibility attribute.</summary>
    public static string GetDeclaredVisibility(XslElement el)
    {
        string? s = el.GetAttr("visibility");
        if (s != null && !s.JavaTrim().IsEmpty)
            return s.JavaTrim();
        return "private";
    }

    /// <summary>
    /// Build the component a top-level element declares. xsl:param becomes a
    /// "variable" that is always public, the unnamed mode (xsl:mode without
    /// name) is always private, and a function's arity is its number of
    /// xsl:param children. Otherwise the visibility is
    /// .getDeclaredVisibility(XslElement).
    /// </summary>
    public static PackageComponent? GetComponent(XslElement el)
    {
        if (!el.IsInXslNamespace || !ComponentDecls.Contains(el.LocalName))
            return null;
        string local = el.LocalName;
        string kind = "param".Equals(local) ? "variable" : local;
        string? nameText = el.GetAttr("name");
        XdmQName? name = null;
        if (nameText == null)
        {
            if (!"mode".Equals(local))
                return null;
        }
        else
        {
            name = el.ResolveQName(nameText.JavaTrim(), false)!;
            if (name == null)
                return null;
        }
        int arity = 0;
        if ("function".Equals(kind))
            arity = el.GetXslChildren("param").Count;
        string vis = GetDeclaredVisibility(el);
        if ("mode".Equals(local) && name == null)
            vis = "private";
        if ("param".Equals(local))
            vis = "public";
        return new PackageComponent(kind, name, arity, vis, el);
    }

    /// <summary>
    /// Check whether a visibility makes a component visible to using packages
    /// (public, final or abstract).
    /// </summary>
    public static bool IsExposed(string visibility)
    {
        return "public".Equals(visibility) || "final".Equals(visibility) || "abstract".Equals(visibility);
    }

    private static bool IsWildcardToken(string token)
    {
        return token.IndexOf('*') >= 0;
    }

    private static int ParseArity(string s)
    {
        if (s.IsEmpty || s.Length > 9)
            return -1;
        for (int i = 0; i < s.Length; ++i)
            if (s[i] < '0' || s[i] > '9')
                return -1;
        return int.Parse(s, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Match one token of xsl:accept/@names or xsl:expose/@names: "*",
    /// "prefix:*", "*:local", "Q{uri}*", an EQName, and for a function an exact
    /// name followed by "#" and the arity. For a function, a "#" suffix that is
    /// a valid arity must equal the component's arity and is then removed; a
    /// function token without it matches every arity. "*" also matches the
    /// unnamed mode, every other token never does.
    /// </summary>
    public static bool TokenMatches(XslElement el, string tokenIn, PackageComponent comp)
    {
        string token = tokenIn;
        XdmQName? name = comp.Name;
        if ("function".Equals(comp.Kind))
        {
            int hash = token.LastIndexOf('#');
            if (hash >= 0)
            {
                int arity = ParseArity(token[(hash + 1)..]);
                if (arity >= 0)
                {
                    if (arity != comp.Arity)
                        return false;
                    token = token[0..hash];
                }
            }
        }
        if ("*".Equals(token))
            return true;
        if (name == null)
            return false;
        if (token.StartsWith("Q{", StringComparison.Ordinal) && token.EndsWith("}*", StringComparison.Ordinal))
            return name.NamespaceUri .Equals(token[2..(token.Length - 2)].JavaTrim());
        if (token.EndsWith(":*", StringComparison.Ordinal))
        {
            string? uri = el.LookupNamespaceUri(token[0..(token.Length - 2)]);
            return uri != null && name.NamespaceUri .Equals(uri);
        }
        if (token.StartsWith("*:", StringComparison.Ordinal))
            return name.LocalName .Equals(token[2..]);
        XdmQName? tok = el.ResolveQName(token, false);
        return tok != null && tok.Equals(name);
    }

    private static bool KindMatches(XslElement accept, PackageComponent comp)
    {
        string kinds = AttrImpl(accept, "component", "").JavaTrim();
        if ("*".Equals(kinds))
            return true;
        foreach (var kind in XsltNames.Tokenize(kinds))
            if (kind.Equals(comp.Kind) || "*".Equals(kind))
                return true;
        return false;
    }

    /// <summary>Check whether an xsl:accept element selects a component.</summary>
    public static bool AcceptMatches(XslElement accept, PackageComponent comp)
    {
        if (!KindMatches(accept, comp))
            return false;
        foreach (var token in XsltNames.Tokenize(AttrImpl(accept, "names", "")))
            if (TokenMatches(accept, token, comp))
                return true;
        return false;
    }

    /// <summary>
    /// The visibility a used package's exported component ends up with under the
    /// xsl:accept children of an xsl:use-package: an accept naming the component
    /// explicitly beats a partial wildcard, which beats "*", and the last of
    /// equals wins. An abstract component may only be accepted as abstract;
    /// otherwise it becomes hidden.
    /// </summary>
    public static string GetAcceptedVisibility(XslElement use, PackageComponent comp)
    {
        string @explicit = "";
        string partial = "";
        string all = "";
        foreach (var accept in use.GetXslChildren("accept"))
        {
            string vis = AttrImpl(accept, "visibility", "").JavaTrim();
            if (!AcceptMatches(accept, comp))
                continue;
            int @class = 2;
            foreach (var token in XsltNames.Tokenize(AttrImpl(accept, "names", "")))
            {
                if (!TokenMatches(accept, token, comp))
                    continue;
                if ("*".Equals(token))
                    continue;
                if (IsWildcardToken(token))
                    @class = Math.Min(@class, 1);
                else
                    @class = 0;
            }
            if (@class == 0)
                @explicit = vis;
            else
                if (@class == 1)
                    partial = vis;
                else
                    all = vis;
        }
        string ret = @explicit;
        if (ret.IsEmpty)
            ret = partial;
        if (ret.IsEmpty)
            ret = all;
        if ("abstract".Equals(comp.Visibility) && !"abstract".Equals(ret))
            return "hidden";
        return ret;
    }

    /// <summary>
    /// Check whether an xsl:use-package states the visibility of a component in
    /// one of its xsl:accept children.
    /// </summary>
    public static bool IsAcceptStated(XslElement use, PackageComponent comp)
    {
        foreach (var accept in use.GetXslChildren("accept"))
            if (AcceptMatches(accept, comp))
                return true;
        return false;
    }

    /// <summary>
    /// The consistency table of XSLT 3.0 section 3.5.3.1 between an explicit
    /// exposed visibility and a declared visibility (XTSE3010 when not
    /// permitted).
    /// </summary>
    private static bool IsExposePermitted(string exposed, string declared)
    {
        return (exposed) switch
        {
            "public" => "public".Equals(declared),
                "private" => "public".Equals(declared) || "private".Equals(declared) || "final".Equals(declared),
                "final" => "public".Equals(declared) || "final".Equals(declared),
                "abstract" => "abstract".Equals(declared),
                _ => false,
        };
    }

    /// <summary>
    /// Whether one token of an xsl:expose selects a component. Beyond
    /// PackageComponent), the kind of
    /// the rule must fit, a non-wildcard token for a function must carry
    /// "#arity", and a non-wildcard token for any other kind must not.
    /// </summary>
    private static bool ExposeMatches(ExposeRule rule, string token, PackageComponent comp)
    {
        if (!"*".Equals(rule.Kind) && !rule.Kind .Equals(comp.Kind))
            return false;
        bool wildcard = IsWildcardToken(token);
        if (!wildcard && "function".Equals(comp.Kind) && token.IndexOf('#') < 0)
            return false;
        if (!wildcard && !"function".Equals(comp.Kind) && token.IndexOf('#') >= 0)
            return false;
        return TokenMatches(rule.Element, token, comp);
    }

    /// <summary>
    /// The effective visibility of the components a package manifest declares
    /// under its xsl:expose elements (XSLT 3.0 section 3.5.3.1): the last
    /// xsl:expose naming the component explicitly, else its own visibility,
    /// else the last partial wildcard, else the last "*", else private.
    ///
    /// The components considered are the top-level named declarations of all
    /// modules of the package (not xsl:param, not the unnamed mode; of several
    /// declarations with one symbolic name the one with the highest import
    /// precedence) plus a private mode for every mode name a template rule uses
    /// without an xsl:mode declaration.
    /// </summary>
    public static Exposure? GetExposure(XslElement root, IEnumerable<XslElement> decls)
    {
        List<XslElement> exposes = root.GetXslChildren("expose");
        if (exposes.IsEmpty)
            return null;
        OrderedDictionary<string, PackageComponent> winners = new();
        foreach (var child in decls)
        {
            if (!child.IsInXslNamespace || child.IsXsl("param"))
                continue;
            PackageComponent? comp = GetComponent(child);
            if (comp == null || ("mode".Equals(comp.Kind) && comp.Name == null))
                continue;
            PackageComponent? prev = winners.Get(comp.SymbolicName);
            if (prev == null || prev.Element!.Precedence < child.Precedence)
                winners.Put(comp.SymbolicName, comp);
        }
        List<PackageComponent> comps = new(winners.Values);
        // Modes used only by template rules are components too
        HashSet<XdmQName> declaredModes = new();
        foreach (var comp in comps)
            if ("mode".Equals(comp.Kind))
                declaredModes.Add(comp.Name!);
        HashSet<XdmQName> @implicit = new();
        foreach (var child in decls)
        {
            if (!child.IsXsl("template"))
                continue;
            string? mode = child.GetAttr("mode");
            if (mode == null)
                continue;
            foreach (var token in XsltNames.Tokenize(mode))
            {
                if (token.StartsWith("#", StringComparison.Ordinal))
                    continue;
                XdmQName? name = child.ResolveQName(token, false);
                if (name != null && !declaredModes.Contains(name) && @implicit.Add(name))
                    comps.Add(new PackageComponent("mode", name, 0, "private", null));
            }
        }

        List<ExposeRule> rules = new();
        foreach (var ex in exposes)
        {
            string kind = AttrImpl(ex, "component", "").JavaTrim();
            string vis = AttrImpl(ex, "visibility", "").JavaTrim();
            switch (kind)
            {
                case "template" or "function" or "attribute-set" or "variable" or "mode" or "*":
                    break;
                default:
                    throw XsltException.At(ex, "XTSE0020", "component='" + kind + "' is not allowed on xsl:expose");
            }
            switch (vis)
            {
                case "public" or "private" or "final" or "abstract":
                    break;
                default:
                    throw XsltException.At(ex, "XTSE0020", "visibility='" + vis + "' is not allowed on xsl:expose");
            }
            List<string> tokens = new();
            foreach (var token in XsltNames.Tokenize(AttrImpl(ex, "names", "")))
            {
                if (token.StartsWith("#", StringComparison.Ordinal))
                    throw XsltException.At(ex, "XTSE0020", "'" + token + "' is not a valid name in xsl:expose/@names");
                int colon = token.IndexOf(':');
                if (colon > 0 && !token.StartsWith("Q{", StringComparison.Ordinal) && !token.StartsWith("*:", StringComparison.Ordinal))
                    if (ex.LookupNamespaceUri(token[0..colon]) == null)
                        throw XsltException.At(ex, "XTSE0020", "The prefix of '" + token + "' in xsl:expose/@names is not bound");
                if ("*".Equals(kind) && !IsWildcardToken(token))
                    throw XsltException.At(ex, "XTSE3022", "xsl:expose with component='*' requires a wildcard name, not '" + token + "'");
                tokens.Add(token);
            }
            rules.Add(new ExposeRule(ex, kind, vis, tokens));
        }

        // XTSE3020: an explicit name must select a component
        foreach (var rule in rules)
            foreach (var token in rule.Tokens)
            {
                if (IsWildcardToken(token))
                    continue;
                bool found = false;
                foreach (var comp in comps)
                    if (ExposeMatches(rule, token, comp))
                    {
                        found = true;
                        break;
                    }
                if (!found)
                    throw XsltException.At(rule.Element, "XTSE3020", "xsl:expose names '" + token + "', which matches no " + ("*".Equals(rule.Kind) ? "component" : rule.Kind) + " in the package");
            }

        Dictionary<XslElement, string> byElement = new();
        Dictionary<XdmQName, string> implicitOut = new();
        foreach (var comp in comps)
        {
            string @explicit = "";
            string partial = "";
            string all = "";
            foreach (var rule in rules)
                foreach (var token in rule.Tokens)
                {
                    if (!ExposeMatches(rule, token, comp))
                        continue;
                    if ("*".Equals(token))
                        all = rule.Visibility;
                    else
                        if (IsWildcardToken(token))
                            partial = rule.Visibility;
                        else
                            @explicit = rule.Visibility;
                }
            XslElement? decl = comp.Element;
            string declared = decl == null || decl.GetAttr("visibility") == null ? "" : decl.GetAttr("visibility")!.JavaTrim();
            if (!@explicit.IsEmpty && !declared.IsEmpty && !IsExposePermitted(@explicit, declared))
                throw XsltException.At(decl, "XTSE3010", "xsl:expose makes the " + comp.Label + " " + @explicit + ", which is inconsistent with its declared visibility '" + declared + "'");
            string vis = "private";
            if (!@explicit.IsEmpty)
                vis = @explicit;
            else
                if (!declared.IsEmpty)
                    vis = declared;
                else
                    if (!partial.IsEmpty)
                        vis = partial;
                    else
                        if (!all.IsEmpty)
                            vis = all;
            if ("abstract".Equals(vis) && !"abstract".Equals(declared))
                throw XsltException.At(decl != null ? decl : root, "XTSE3025", "xsl:expose cannot make the " + comp.Label + " abstract; it was not declared with visibility='abstract'");
            if (decl == null)
                implicitOut.Put(comp.Name!, vis);
            else
                byElement.Put(decl, vis);
        }
        return new Exposure(byElement, implicitOut);
    }

    private static bool IsVisibilityCompatible(string declared, string accepted)
    {
        if (accepted.IsEmpty)
            return true;
        // The table of section 3.5.3.2
        return (declared) switch
        {
            "public" => "public".Equals(accepted) ||
                "private".Equals(accepted) ||
                "final".Equals(accepted) ||
                "hidden".Equals(accepted),
                "abstract" => "abstract".Equals(accepted) || "hidden".Equals(accepted),
                "final" => "private".Equals(accepted) || "final".Equals(accepted) || "hidden".Equals(accepted),
                _ => false,
        };
    }

    /// <summary>
    /// XTSE3460 (XSLT 3.0 section 6.8): a template rule in xsl:override must not
    /// contain xsl:apply-imports anywhere below it. Walks the element tree with
    /// an explicit stack.
    /// </summary>
    private static void CheckNoApplyImports(XslElement decl)
    {
        List<XslElement> stack = new(decl.ElementChildren);
        while (stack.IsNotEmpty)
        {
            XslElement cur = stack.RemoveLast();
            if (cur.IsXsl("apply-imports"))
                throw XsltException.At(cur, "XTSE3460", "xsl:apply-imports is not allowed in a template rule declared in xsl:override");
            stack.AddAll(cur.ElementChildren);
        }
    }

    /// <summary>
    /// XTSE3440 (XSLT 3.0 section 6.6.2): a template rule in xsl:override must
    /// belong to a named mode. Without a mode attribute the default mode in
    /// scope must not be the unnamed mode; "#all" and "#unnamed" are never
    /// allowed, and "#default" only if the default mode is named.
    /// </summary>
    private static void CheckOverrideRuleMode(XslElement decl)
    {
        string? mode = decl.GetAttr("mode");
        bool defaultUnnamed = Mode.Unnamed.Equals(StylesheetCompiler.GetDefaultMode(decl));
        if (mode == null)
        {
            if (defaultUnnamed)
                throw XsltException.At(decl, "XTSE3440", "A template rule in xsl:override must specify a named mode");
            return;
        }
        foreach (var token in XsltNames.Tokenize(mode))
            switch (token)
            {
                case "#all" or "#unnamed":
                    throw XsltException.At(decl, "XTSE3440", "mode='" + token + "' is not allowed on a template rule in xsl:override");
                case "#default":
                    if (defaultUnnamed)
                        throw XsltException.At(decl, "XTSE3440", "mode='#default' in xsl:override resolves to the unnamed mode");
                    break;
                default:
                    break;
            }
    }


    private static string NormType(string? s)
    {
        if (s == null)
            return "";
        return string.Join(" ", XsltNames.Tokenize(s));
    }


    private static List<string> TypeNameTokens(string type)
    {
        List<string> ret = new();
        int i = 0;
        int n = type.Length;
        while (i < n)
        {
            int c = type.CodePointAt(i);
            if (XmlNames.IsNCNameStartChar(c))
            {
                int j = i;
                while (j < n)
                {
                    int d = type.CodePointAt(j);
                    if (XmlNames.IsNameChar(d))
                        j += Arith.CharCount(d);
                    else
                        break;
                }
                if (j >= n || type[j] != '(')
                    ret.Add(type[i..j]);
                i = j;
                continue;
            }
            i += Arith.CharCount(c);
        }
        return ret;
    }

    private static bool BothBuiltinTypes(string a, string b)
    {
        foreach (var type in new string[] { a, b })
            foreach (var tok in TypeNameTokens(type))
                if (!tok.StartsWith("xs:", StringComparison.Ordinal))
                    return false;
        return true;
    }

    /// <summary>
    /// Find a named xs:simpleType in the inline schemas of the stylesheet
    /// module: from the module root, xs:simpleType children are searched in
    /// every element named import-schema or schema (in any namespace) reached
    /// from the root. Only the local name is compared; the target namespace is
    /// not looked at.
    /// </summary>
    private static XslElement? FindSimpleType(XslElement start, string local)
    {
        XslElement top = start;
        while (top.Parent != null)
            top = top.Parent;
        List<XslElement> stack = [top];
        while (stack.IsNotEmpty)
        {
            XslElement cur = stack.RemoveLast();
            foreach (var child in cur.ElementChildren)
            {
                if (XdmConstants.NsXs.Equals(child.Name .NamespaceUri) &&
                    "simpleType".Equals(child.LocalName) &&
                    local.Equals(child.GetAttr("name")))
                    return child;
                if ("import-schema".Equals(child.LocalName) || "schema".Equals(child.LocalName))
                    stack.Add(child);
            }
        }
        return null;
    }

    /// <summary>
    /// Flatten a union type of an inline schema into its built-in member types:
    /// the memberTypes of its xs:union, with non-"xs:" members expanded
    /// recursively (at most 8 levels). Anonymous member types are not seen.
    /// </summary>
    private static List<string>? InlineUnionMembers(XslElement el, string name, int depth)
    {
        if (depth > 8)
            return null;
        int colon = name.IndexOf(':');
        XslElement? decl = FindSimpleType(el, colon >= 0 ? name[(colon + 1)..] : name);
        if (decl == null)
            return null;
        foreach (var child in decl.ElementChildren)
            if (XdmConstants.NsXs.Equals(child.Name .NamespaceUri) && "union".Equals(child.LocalName))
            {
                List<string> ret = new();
                foreach (var member in XsltNames.Tokenize(AttrImpl(child, "memberTypes", "")))
                {
                    if (member.StartsWith("xs:", StringComparison.Ordinal))
                    {
                        ret.Add(member);
                        continue;
                    }
                    List<string>? sub = InlineUnionMembers(el, member, depth + 1);
                    if (sub == null)
                        return null;
                    ret.AddAll(sub);
                }
                return ret.IsEmpty ? null : ret;
            }
        return null;
    }

    /// <summary>
    /// Reduce a SequenceType to a comparable key: a single "xs:" type stays as
    /// it is, a single name of an inline union type becomes
    /// "union(m1,m2,...)" with the sorted built-in members; the occurrence
    /// indicator is kept at the end.
    /// </summary>
    private static string? ResolveTypeSet(XslElement el, string typeIn)
    {
        string type = typeIn.JavaTrim();
        string occ = "";
        if (!type.IsEmpty && "?*+".IndexOf(type[type.Length - 1], StringComparison.Ordinal) >= 0)
        {
            occ = type[(type.Length - 1)..];
            type = type[0..(type.Length - 1)].JavaTrim();
        }
        if (type.StartsWith("xs:", StringComparison.Ordinal))
            return type + occ;
        foreach (var c in "() |,".ToCharArray())
            if (type.IndexOf(c, StringComparison.Ordinal) >= 0)
                return null;
        List<string>? members = InlineUnionMembers(el, type, 0);
        if (members == null)
            return null;
        members.Sort(string.CompareOrdinal);
        return "union(" + string.Join(",", members) + ")" + occ;
    }

    /// <summary>
    /// Used for the as attribute of an overriding component (callers only ask
    /// for textually different types). Two built-in types always differ;
    /// otherwise they differ only if both resolve with
    /// String) and the keys are different,
    /// so an unresolvable type is given the benefit of the doubt.
    /// </summary>
    private static bool TypesDiffer(XslElement a, string aText, XslElement b, string bText)
    {
        if (BothBuiltinTypes(aText, bText))
            return true;
        string? ra = ResolveTypeSet(a, aText);
        string? rb = ResolveTypeSet(b, bText);
        return ra != null && rb != null && !ra.Equals(rb);
    }

    /// <summary>
    /// Used for the parameter types of an overriding function (callers only ask
    /// for textually different types). Two built-in types are never the same;
    /// otherwise they are the same only if both resolve with
    /// String) to the same key, e.g. a
    /// union type and an equivalent union declared under another name.
    /// </summary>
    private static bool TypesSame(XslElement a, string aText, XslElement b, string bText)
    {
        if (BothBuiltinTypes(aText, bText))
            return false;
        string? ra = ResolveTypeSet(a, aText);
        string? rb = ResolveTypeSet(b, bText);
        return ra != null && rb != null && ra.Equals(rb);
    }


    private static string NewEachTime(XslElement el)
    {
        return (AttrImpl(el, "new-each-time", "maybe").JavaTrim()) switch
        {
            "yes" or "true" or "1" => "yes",
                "no" or "false" or "0" => "no",
                _ => "maybe",
        };
    }

    private static bool Flag(XslElement el, string attr)
    {
        string? s = el.GetAttr(attr);
        return s != null && XsltNames.IsXsltTrue(s.JavaTrim());
    }


    private static Dictionary<XdmQName, XslElement> TemplateParams(XslElement template)
    {
        Dictionary<XdmQName, XslElement> ret = new();
        foreach (var param in template.GetXslChildren("param"))
        {
            XdmQName? name = param.ResolveQName(AttrImpl(param, "name", ""), false);
            if (name != null)
                ret.Put(name, param);
        }
        return ret;
    }


    private static string TemplateParamType(XslElement param)
    {
        string? s = param.GetAttr("as");
        return s == null ? "item()*" : NormType(s);
    }


    private static string[] ContextItem(XslElement template)
    {
        string use = "optional";
        string @as = "item()";
        foreach (var ci in template.GetXslChildren("context-item"))
        {
            if (ci.GetAttr("use") != null)
                use = ci.GetAttr("use")!.JavaTrim();
            if (ci.GetAttr("as") != null)
                @as = NormType(ci.GetAttr("as"));
        }
        return new string[] { use, @as.Replace(" ", "") };
    }

    /// <summary>
    /// The template part of XTSE3070 (XSLT 3.0 section 3.5.3.3). Every parameter
    /// of the overridden template must exist in the overriding one with the same
    /// tunnel, required and textually equal (normalised) type; only a missing
    /// tunnel parameter is tolerated. The overriding template must not add a
    /// required parameter, and its xsl:context-item must agree in use and as.
    /// </summary>
    private static void CheckTemplateOverrideSignature(XslElement decl, PackageComponent target)
    {
        XslElement? old = target.Element;
        string name = target.Name == null ? "" : target.Name .EQName;
        Dictionary<XdmQName, XslElement> newParams = TemplateParams(decl);
        Dictionary<XdmQName, XslElement> oldParams = TemplateParams(old!);
        foreach (var entry in oldParams.EntrySet())
        {
            XslElement op = entry.Value;
            XslElement? np = newParams.Get(entry.Key);
            if (np == null && Flag(op, "tunnel"))
                continue;
            if (np == null)
                throw XsltException.At(decl, "XTSE3070", "The overriding template " + name + " lacks the parameter $" + entry.Key .EQName + " of the overridden template");
            if (Flag(np, "tunnel") != Flag(op, "tunnel"))
                throw XsltException.At(np, "XTSE3070", "Parameter $" + entry.Key .EQName + " of the overriding template differs in tunnel");
            if (!TemplateParamType(np).Equals(TemplateParamType(op)))
                throw XsltException.At(np, "XTSE3070", "Parameter $" + entry.Key .EQName + " of the overriding template has a different type");
            if (Flag(np, "required") != Flag(op, "required"))
                throw XsltException.At(np, "XTSE3070", "Parameter $" + entry.Key .EQName + " of the overriding template differs in required");
        }
        foreach (var entry in newParams.EntrySet())
            if (!oldParams.ContainsKey(entry.Key) && Flag(entry.Value, "required"))
                throw XsltException.At(entry.Value, "XTSE3070", "The overriding template " + name + " adds a required parameter");
        string[] newCI = ContextItem(decl);
        string[] oldCI = ContextItem(old!);
        if (!newCI[0].Equals(oldCI[0]) || !newCI[1].Equals(oldCI[1]))
            throw XsltException.At(decl, "XTSE3070", "The overriding template " + name + " declares a different context item");
    }

    /// <summary>
    /// XTSE3070 (XSLT 3.0 section 3.5.3.3): the overriding component must be
    /// type-compatible with the overridden one. Checked are: the as attribute
    /// when both have one and String) says they differ; for a template the parameters and
    /// context item; for a function new-each-time, the arity and each parameter
    /// type when both are given and not String). A target without declaration (an implicit mode) is
    /// not checked.
    /// </summary>
    private static void CheckOverrideSignature(XslElement decl, PackageComponent target)
    {
        XslElement? old = target.Element;
        if (old == null)
            return;
        string a = NormType(decl.GetAttr("as"));
        string b = NormType(old.GetAttr("as"));
        if (!a.Equals(b) && !a.IsEmpty && !b.IsEmpty && TypesDiffer(decl, a, old, b))
            throw XsltException.At(decl, "XTSE3070", "The overriding " + target.Label + " declares as='" + a + "' but the overridden one declares as='" + b + "'");
        if (decl.IsXsl("template"))
        {
            CheckTemplateOverrideSignature(decl, target);
            return;
        }
        if (!decl.IsXsl("function"))
            return;
        if (!NewEachTime(decl).Equals(NewEachTime(old)))
            throw XsltException.At(decl, "XTSE3070", "The overriding " + target.Label + " differs in new-each-time");
        List<XslElement> pa = decl.GetXslChildren("param");
        List<XslElement> pb = old.GetXslChildren("param");
        if (pa.Count != pb.Count)
            throw XsltException.At(decl, "XTSE3070", "The overriding " + target.Label + " has a different arity");
        for (int i = 0; i < pa.Count; ++i)
        {
            string paText = NormType(pa.Get(i).GetAttr("as"));
            string pbText = NormType(pb.Get(i).GetAttr("as"));
            if (!paText.Equals(pbText) && !paText.IsEmpty && !pbText.IsEmpty && !TypesSame(pa.Get(i), paText, pb.Get(i), pbText))
                throw XsltException.At(decl, "XTSE3070", "The overriding " + target.Label + " declares parameter " + (i + 1) + " as '" + paText + "' but the overridden one as '" + pbText + "'");
        }
    }

    /// <summary>
    /// Check one declaration inside xsl:override (XSLT 3.0 section 3.5.3.3). A
    /// template rule without a name is checked for its mode (XTSE3440), every
    /// named mode it uses must be public or abstract in the used package
    /// (XTSE3060), and it must not use xsl:apply-imports (XTSE3460). A named
    /// component must exist in the manifest (XTSE3058), be public or abstract
    /// there (XTSE3060) and match its signature (XTSE3070); it is then recorded
    /// as overridden. Other elements are ignored.
    /// </summary>
    private static void CheckOverrideDecl(XslElement decl, Dictionary<string, PackageComponent> byName, HashSet<string> overridden)
    {
        bool hasName = decl.HasAttr("name");
        if (decl.IsXsl("template") && decl.HasAttr("match") && !hasName)
        {
            CheckOverrideRuleMode(decl);
            string? modeText = decl.GetAttr("mode");
            if (modeText != null)
                foreach (var token in XsltNames.Tokenize(modeText))
                {
                    if (token.StartsWith("#", StringComparison.Ordinal))
                        continue;
                    XdmQName? mode = decl.ResolveQName(token, false);
                    PackageComponent? modeTarget = byName.Get(PackageComponent.GetSymbolicName("mode", mode, 0));
                    if (modeTarget == null || (!"public".Equals(modeTarget.Visibility) && !"abstract".Equals(modeTarget.Visibility)))
                        throw XsltException.At(decl, "XTSE3060", "The mode '" + token + "' cannot be overridden: it is not public or abstract in the used package");
                }
            CheckNoApplyImports(decl);
            return;
        }
        if (!hasName)
            return;
        PackageComponent? comp = GetComponent(decl);
        if (comp == null)
            return;
        string sym = comp.SymbolicName;
        PackageComponent? target = byName.Get(sym);
        if (target == null)
            throw XsltException.At(decl, "XTSE3058", "xsl:override declares the " + comp.Label + ", which is not a component of the used package");
        if (!"public".Equals(target.Visibility) && !"abstract".Equals(target.Visibility))
            throw XsltException.At(decl, "XTSE3060", "The " + comp.Label + " has visibility '" + target.Visibility + "' in the used package and cannot be overridden");
        overridden.Add(sym);
        CheckOverrideSignature(decl, target);
        CheckNoApplyImports(decl);
    }

    /// <summary>
    /// The static rules of one xsl:use-package against the manifest of the
    /// package it uses: xsl:override (XTSE3058, XTSE3060, XTSE3070, XTSE3440,
    /// XTSE3460), xsl:accept (XTSE3030, XTSE3040, XTSE3051) and homonymous
    /// components accepted from two packages (XTSE3050).
    /// </summary>
    public static void CheckUsePackage(XslElement use, string usedKey, List<PackageComponent> exports, Dictionary<string, string> accepted)
    {
        Dictionary<string, PackageComponent> byName = new();
        foreach (var comp in exports)
            byName.Put(comp.SymbolicName, comp);

        HashSet<string> overridden = new();
        foreach (var @override in use.GetXslChildren("override"))
            foreach (var decl in @override.ElementChildren)
                if (decl.IsInXslNamespace)
                    CheckOverrideDecl(decl, byName, overridden);

        foreach (var accept in use.GetXslChildren("accept"))
        {
            string vis = AttrImpl(accept, "visibility", "").JavaTrim();
            bool allWild = true;
            bool matchedAny = false;
            foreach (var token in XsltNames.Tokenize(AttrImpl(accept, "names", "")))
            {
                if (IsWildcardToken(token))
                {
                    foreach (var comp in exports)
                        if (AcceptMatches(accept, comp))
                        {
                            matchedAny = true;
                            break;
                        }
                    continue;
                }
                allWild = false;
                foreach (var comp in exports)
                {
                    if (!TokenMatches(accept, token, comp) || !KindMatches(accept, comp))
                        continue;
                    matchedAny = true;
                    if (overridden.Contains(comp.SymbolicName))
                        throw XsltException.At(accept, "XTSE3051", "xsl:accept names '" + token + "', a component overridden by the same xsl:use-package");
                    if (!IsVisibilityCompatible(comp.Visibility, vis))
                        throw XsltException.At(accept, "XTSE3040", "Cannot accept the " + comp.Label + " (visibility " + comp.Visibility + ") with visibility '" + vis + "'");
                }
            }
            if (!matchedAny && !allWild)
                throw XsltException.At(accept, "XTSE3030", "xsl:accept matches no component of the used package");
        }

        foreach (var comp in exports)
        {
            string sym = comp.SymbolicName;
            if ("hidden".Equals(GetAcceptedVisibility(use, comp)))
                continue;
            string? prev = accepted.Get(sym);
            if (prev != null && !prev.Equals(usedKey))
                throw XsltException.At(use, "XTSE3050", "The " + comp.Label + " is accepted from more than one used package");
            accepted.Put(sym, usedKey);
        }
    }

    /// <summary>
    /// XTSE3080 for the components a top-level package declares itself: no
    /// top-level named component other than xsl:param may have
    /// visibility="abstract".
    /// </summary>
    public static void CheckOwnAbstract(IEnumerable<XslElement> roots)
    {
        foreach (var root in roots)
            foreach (var child in root.ElementChildren)
            {
                PackageComponent? comp = GetComponent(child);
                if (comp != null && !child.IsXsl("param"))
                {
                    string? vis = child.GetAttr("visibility");
                    if (vis != null && "abstract".Equals(vis.JavaTrim()))
                        throw XsltException.At(child, "XTSE3080", "A top-level package cannot declare the abstract " + comp.Label);
                }
            }
    }

    /// <summary>Get the outermost element of the module a stylesheet node belongs to.</summary>
    public static XslElement GetModuleRoot(AbstractXslNode node)
    {
        XslElement? ret = node is XslElement el ? el : node.Parent;
        while (ret!.Parent != null)
            ret = ret.Parent;
        return ret;
    }
}
