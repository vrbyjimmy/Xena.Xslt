// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using System.Globalization;
using Xena.XPath.Xdm;
using Xena.Xslt;
using Xena.Xslt.Model;
using Xena.Xslt.Tree;

namespace Xena.Xslt.Compile;

/// <summary>
/// The static rules of xsl:expose in a package (XSLT 3.0 section 3.5.3.1):
/// XTSE0020 for invalid names, XTSE3020 for a name that matches no component,
/// XTSE3010/XTSE3025 for visibilities that conflict with the declaration.
/// Exposed modes are recorded; the package machinery itself is not
/// implemented.
/// </summary>
internal sealed class ExposeChecker
{
    /// <summary>A component of the package.</summary>
    private sealed record Component(string Kind, XdmQName Name, int Arity, string? DeclaredVisibility)
    {}

    private static readonly ExposeChecker Instance = new ExposeChecker();

    private ExposeChecker()
    {}


    private static string? Vis(XslElement el)
    {
        string? s = el.GetAttr("visibility");
        return s == null ? null : s.JavaTrim();
    }

    /// <summary>
    /// Collect the named components of the compiled package that xsl:expose
    /// can refer to: named templates, stylesheet functions (with arity),
    /// attribute sets (visibility of their first declaration), global variables
    /// and parameters, and named modes. The arity is -1 for all but functions.
    /// </summary>
    private static List<Component> GetComponents(CompiledStylesheet sheet)
    {
        List<Component> ret = new();
        foreach (var template in sheet.Templates())
            if (template.Name != null)
                ret.Add(new Component("template", template.Name, -1, Vis(template.Element)));
        foreach (var func in sheet.Functions())
            ret.Add(new Component("function", func.Name, func.Arity, func.Visibility));
        foreach (var set in sheet.AttributeSets().Values)
            ret.Add(new Component("attribute-set", set.Name, -1, Vis(set.Decls()[0].Element)));
        foreach (var var in sheet.Globals().Values)
            ret.Add(new Component("variable", var.Name, -1, Vis(var.Element)));
        foreach (var mode in sheet.Modes().Values)
            if (!mode.IsUnnamed)
                ret.Add(new Component("mode", mode.Name, -1, mode.Visibility));
        return ret;
    }

    /// <summary>
    /// Check every xsl:expose of the package and record its effect on modes and
    /// named templates. Each token of <code>names</code> is either
    /// <code>*</code>, <code>*:local</code>, <code>prefix:*</code>,
    /// <code>Q{uri}*</code> or an EQName (no-namespace default), optionally
    /// followed by <code>#arity</code>; the arity restricts an exact name only.
    /// For each matching component of the requested kind:
    /// <ul>
    /// <li>exposing as abstract fails with XTSE3025 for a wildcard, a mode or a
    /// component without declared visibility, and with XTSE3010 if the
    /// declared visibility is not abstract;</li>
    /// <li>exposing an explicitly named component that is declared abstract
    /// with another visibility fails with XTSE3010;</li>
    /// <li>public or final exposure adds a mode or template to the exposed
    /// ones, explicitly named private exposure to the private ones.</li>
    /// </ul>
    /// The checks against the declared visibility are a simplification of the
    /// table in XSLT 3.0 section 3.5.3.1: only the abstract cases are
    /// reported.
    /// </summary>
    public static void Check(CompileContext ctx, List<XslElement> exposes)
    {
        CompiledStylesheet sheet = ctx.Stylesheet;
        List<Component> components = GetComponents(sheet);
        foreach (var el in exposes)
        {
            string component = el.GetAttr("component")!.JavaTrim();
            string visibility = el.GetAttr("visibility")!.JavaTrim();
            switch (component)
            {
                case "template" or "function" or "attribute-set" or "variable" or "mode" or "*":
                    break;
                default:
                    throw XsltException.At(el, "XTSE0020", "component='" + component + "' is not allowed on xsl:expose");
            }
            switch (visibility)
            {
                case "public" or "private" or "final" or "abstract":
                    break;
                default:
                    throw XsltException.At(el, "XTSE0020", "visibility='" + visibility + "' is not allowed on xsl:expose");
            }
            foreach (var token in XsltNames.Tokenize(el.GetAttr("names")!))
            {
                string name = token;
                int arity = -1;
                int hash = name.LastIndexOf('#');
                if (hash > 0 && !name.EndsWith("}", StringComparison.Ordinal))
                {
                    try
                    {
                        arity = int.Parse(name[(hash + 1)..], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
                    }
                    catch (Exception ex) when (ex is FormatException or OverflowException)
                    {
                        throw XsltException.At(el, "XTSE0020", "'" + token + "' is not a valid component name");
                    }
                    name = name[0..hash];
                }
                if (name.StartsWith("#", StringComparison.Ordinal))
                    throw XsltException.At(el, "XTSE0020", "'" + token + "' is not a valid component name");
                bool all = "*".Equals(name);
                bool wildcard = all;
                string? wildUri = null;
                string? wildLocal = null;
                XdmQName? exact = null;
                if (!all)
                    if (name.StartsWith("*:", StringComparison.Ordinal))
                    {
                        wildcard = true;
                        wildLocal = name[2..];
                    }
                    else
                        if (name.EndsWith(":*", StringComparison.Ordinal) && !name.StartsWith("Q{", StringComparison.Ordinal))
                        {
                            wildcard = true;
                            wildUri = el.LookupNamespaceUri(name[0..(name.Length - 2)])!;
                            if (wildUri == null)
                                throw XsltException.At(el, "XTSE0020", "The prefix of '" + token + "' is not bound");
                        }
                        else
                            if (name.StartsWith("Q{", StringComparison.Ordinal) && name.EndsWith("}*", StringComparison.Ordinal))
                            {
                                wildcard = true;
                                wildUri = name[2..(name.Length - 2)];
                            }
                            else
                            {
                                exact = el.ResolveQName(name, false)!;
                                if (exact == null)
                                    throw XsltException.At(el, "XTSE0020", "'" + token + "' is not a valid component name");
                            }
                if ("*".Equals(component) && !wildcard)
                    throw XsltException.At(el, "XTSE3022", "xsl:expose with component='*' requires a wildcard name, not '" + token + "'");
                if ("function".Equals(component) && !wildcard && arity < 0)
                    throw XsltException.At(el, "XTSE3020", "A function name in xsl:expose needs an arity");
                bool found = false;
                foreach (var comp in components)
                {
                    if (!"*".Equals(component) && !component.Equals(comp.Kind))
                        continue;
                    XdmQName compName = comp.Name;
                    bool match = all ||
                        (exact != null && exact.Equals(compName) && (arity < 0 || arity == comp.Arity)) ||
                        (wildUri != null && wildUri.Equals(compName.NamespaceUri)) ||
                        (wildLocal != null && wildLocal.Equals(compName.LocalName));
                    if (!match)
                        continue;
                    found = true;
                    string? declared = comp.DeclaredVisibility;
                    if ("abstract".Equals(visibility))
                    {
                        if (wildcard || "mode".Equals(comp.Kind) || declared == null)
                            throw XsltException.At(el, "XTSE3025", "xsl:expose cannot make " + comp.Kind + " " + compName.EQName + " abstract");
                        if (!"abstract".Equals(declared))
                            throw XsltException.At(el, "XTSE3010", "xsl:expose conflicts with the declared visibility of " + compName.EQName);
                    }
                    else
                        if ("abstract".Equals(declared) && !wildcard)
                            throw XsltException.At(el, "XTSE3010", "xsl:expose conflicts with the declared visibility of " + compName.EQName);
                    if ("mode".Equals(comp.Kind) && "private".Equals(visibility) && !wildcard)
                        sheet.PrivateModes().Add(compName);
                    if ("mode".Equals(comp.Kind) && ("public".Equals(visibility) || "final".Equals(visibility)))
                        sheet.ExposedModes().Add(compName);
                    if ("template".Equals(comp.Kind) && ("public".Equals(visibility) || "final".Equals(visibility)))
                        sheet.ExposedTemplates().Add(compName);
                    if ("template".Equals(comp.Kind) && "private".Equals(visibility) && !wildcard)
                        sheet.PrivateTemplates().Add(compName);
                }
                if (!found && !wildcard)
                    throw XsltException.At(el, "XTSE3020", "xsl:expose names '" + token + "', which matches no " + component + " of the package");
            }
        }
    }
}
