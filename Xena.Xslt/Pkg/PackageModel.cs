// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using System.Globalization;
using Xena.XPath.Xdm;
using Xena.Xslt;
using Xena.Xslt.Tree;

namespace Xena.Xslt.Pkg;

/// <summary>
/// The packages of one compilation (XSLT 3.0 section 3.5). Execution is
/// flattened: a used package's modules join the module list below the using
/// package, like an imported module, and the declarations of xsl:override join
/// the using package. What the flattening loses is kept here: which package
/// each module belongs to, and which used-package components are hidden from
/// the code of each package. The hiding is applied where names are resolved.
/// </summary>
public sealed class PackageModel
{
    /// <summary>
    /// What one xsl:use-package makes of the used package's components, as
    /// symbolic names: <code>hidden</code> from the using package,
    /// <code>visible</code> to it, accepted as <code>abstracts</code>, and those
    /// whose visibility an xsl:accept <code>stated</code>.
    /// </summary>
    private sealed record UsedVisibility(HashSet<string> Hidden, HashSet<string> Visible, HashSet<string> Abstracts, HashSet<string> Stated)
    {}

    private readonly List<PackageUnit> units = new();
    private Dictionary<XslModule, PackageUnit> byModule = new();
    private Dictionary<string, List<PackageComponent>> exports = new();
    private readonly HashSet<string> acceptedExplicit = new();
    private Dictionary<XslElement, PackageChecks.Exposure?> exposures = new();
    private Dictionary<object, PackageUnit> scopes = new();

    /// <summary>
    /// Create an empty package model; the units are added with
    /// boolean).
    /// </summary>
    public PackageModel()
    {}

    /// <summary>Create a new unit and add it to the packages of this model.</summary>
    public PackageUnit CreateUnit(string key, bool principal)
    {
        PackageUnit ret = new PackageUnit(key, principal);
        this.units.Add(ret);
        return ret;
    }

    /// <summary>
    /// Add a module to a package and remember which package it belongs to. A
    /// module of a library package gets the index of its unit as package
    /// qualifier (see XdmQName)); modules of the
    /// principal package keep the empty qualifier.
    /// </summary>
    public void AddModule(PackageUnit unit, XslModule module)
    {
        if (!unit.IsPrincipal)
            module.SetPackageQualifier(units.IndexOf(unit).ToString(CultureInfo.InvariantCulture));
        unit.Modules().Add(module);
        this.byModule.Put(module, unit);
    }

    /// <summary>
    /// Record an object that identifies the package of an expression at run
    /// time (its function library).
    /// </summary>
    public void RegisterScope(object scope, PackageUnit unit)
    {
        this.scopes.Put(scope, unit);
    }

    /// <summary>Get the package of an expression from the object registered for it.</summary>
    public PackageUnit GetUnitForScope(object? scope)
    {
        PackageUnit? ret = scope == null ? null : this.scopes.Get(scope);
        return ret != null ? ret : Principal;
    }


    private static XdmQName QualifyImpl(string qualifier, XdmQName name)
    {
        if (qualifier.IsEmpty)
            return name;
        return new XdmQName(name.NamespaceUri + "\u001F" + qualifier, name.LocalName, name.Prefix);
    }

    /// <summary>
    /// Qualify the name of a package-local declaration (named xsl:output,
    /// xsl:character-map) or of a reference to one with the package it is
    /// written in, so that equal names in different packages differ.
    /// </summary>
    public static XdmQName Qualify(AbstractXslNode node, XdmQName name)
    {
        return QualifyImpl(node.Module .PackageQualifier, name);
    }

    /// <summary>
    /// Like XdmQName) for a name used at run time by an
    /// expression.
    /// </summary>
    public XdmQName QualifyForScope(object? scope, XdmQName name)
    {
        XslModule? module = GetUnitForScope(scope).PackageModule;
        return module == null ? name : QualifyImpl(module.PackageQualifier, name);
    }

    /// <summary>Get all packages of the compilation.</summary>
    public List<PackageUnit> Units => this.units;

    /// <summary>Get the principal package, the first unit created.</summary>
    public PackageUnit Principal => this.units.FirstOrNull!;

    /// <summary>Check whether the compilation uses library packages.</summary>
    public bool IsMultiPackage => this.units.Count > 1;

    /// <summary>Get the package a stylesheet node is written in.</summary>
    public PackageUnit GetUnit(AbstractXslNode node)
    {
        PackageUnit? ret = this.byModule.Get(node.Module);
        return ret != null ? ret : Principal;
    }

    /// <summary>Check whether a stylesheet node is written in the principal package.</summary>
    public bool IsInPrincipal(AbstractXslNode node)
    {
        return GetUnit(node).IsPrincipal;
    }

    /// <summary>
    /// Check whether a component of a used package is hidden from the code at a
    /// node. Always <code>false</code> with only one package.
    /// </summary>
    public bool IsHidden(AbstractXslNode node, string symbolicName)
    {
        return IsMultiPackage && GetUnit(node).Hidden().Contains(symbolicName);
    }

    /// <summary>
    /// Check whether the principal package accepted a component with an explicit
    /// xsl:accept.
    /// </summary>
    public bool IsAcceptedExplicitly(string symbolicName)
    {
        return this.acceptedExplicit.Contains(symbolicName);
    }

    /// <summary>Check whether a declaration is a child of xsl:override.</summary>
    public static bool IsOverride(XslElement el)
    {
        return el.Parent != null && el.Parent .IsXsl("override");
    }


    private static List<XslElement> GetTopLevelElements(PackageUnit unit)
    {
        List<XslElement> ret = new();
        foreach (var module in unit.Modules())
            if (module.Root != null && !module.IsSimplified)
                ret.AddAll(module.Root .ElementChildren);
        return ret;
    }

    /// <summary>Get the exposure of the xsl:expose elements of a package.</summary>
    public PackageChecks. Exposure? GetExposure(XslElement root)
    {
        if (!this.exposures.ContainsKey(root))
            this.exposures.Put(root, root.IsXsl("package") ? PackageChecks.GetExposure(root, GetTopLevelElements(GetUnit(root))) : null);
        return this.exposures.Get(root);
    }

    /// <summary>
    /// The components a package exposes to a using package: its own public,
    /// final and abstract components (after xsl:expose), declared in any of its
    /// modules (of several declarations with one symbolic name the one with the
    /// highest import precedence), plus those it accepts from the packages it
    /// uses with an exposed visibility (under the visibility of that
    /// xsl:accept). xsl:param counts as a public variable. The result is cached
    /// by package key, so two uses of one package share it.
    /// </summary>
    public List<PackageComponent> GetExports(PackageUnit unit)
    {
        List<PackageComponent>? cached = this.exports.Get(unit.Key);
        if (cached != null)
            return cached;
        XslElement? root = unit.Root;
        List<PackageComponent> ret = new();
        if (root != null)
        {
            PackageChecks.Exposure? exposure = GetExposure(root);
            Dictionary<string, XslElement> ownWinners = new();
            List<XslElement> all = GetTopLevelElements(unit);
            foreach (var child in all)
            {
                PackageComponent? comp = PackageChecks.GetComponent(child);
                if (comp != null)
                {
                    XslElement? prev = ownWinners.Get(comp.SymbolicName);
                    if (prev == null || prev.Precedence < child.Precedence)
                        ownWinners.Put(comp.SymbolicName, child);
                }
            }
            foreach (var child in all)
            {
                if (child.IsXsl("use-package"))
                {
                    PackageUnit? used = null;
                    foreach (var use in unit.Uses())
                        if (use.Element == child)
                            used = use.Used;
                    if (used == null)
                        continue;
                    List<PackageComponent> sub = GetExports(used);
                    foreach (var accept in child.GetXslChildren("accept"))
                    {
                        string vis = accept.GetAttr("visibility") == null ? "" : accept.GetAttr("visibility")!.JavaTrim();
                        if (!PackageChecks.IsExposed(vis))
                            continue;
                        foreach (var subComp in sub)
                            if (PackageChecks.AcceptMatches(accept, subComp))
                                ret.Add(subComp.WithVisibility(vis));
                    }
                    continue;
                }
                PackageComponent? comp = PackageChecks.GetComponent(child);
                if (comp == null || ownWinners.Get(comp.SymbolicName) != child)
                    continue;
                if (exposure != null && exposure.ByElement .ContainsKey(child))
                    comp = comp.WithVisibility(exposure.ByElement .Get(child)!);
                if (PackageChecks.IsExposed(comp.Visibility))
                    ret.Add(comp);
            }
        }
        this.exports.Put(unit.Key, ret);
        return ret;
    }

    /// <summary>
    /// Work out what one xsl:use-package hides from and shows to the using
    /// package. An exported component is visible unless its accepted visibility
    /// is "hidden" (see PackageComponent)). Hidden as well are: the used package's own
    /// declarations it does not export (except xsl:param and the unnamed mode);
    /// what it accepts from its own used packages without exporting it, unless
    /// an exposed xsl:override in that use replaces it (xsl:param excepted); and
    /// whatever is already hidden from the used package and not exported by it.
    /// </summary>
    private UsedVisibility GetUsedVisibility(PackageUnit. Use use)
    {
        List<PackageComponent> exports = GetExports(use.Used);
        UsedVisibility ret = new UsedVisibility(new(), new(), new(), new());
        HashSet<string> exported = new();
        foreach (var comp in exports)
        {
            string sym = comp.SymbolicName;
            exported.Add(sym);
            ret.Visible .Add(sym);
            if (PackageChecks.IsAcceptStated(use.Element, comp))
                ret.Stated .Add(sym);
            string final = PackageChecks.GetAcceptedVisibility(use.Element, comp);
            if ("abstract".Equals(final))
                ret.Abstracts .Add(sym);
            if ("hidden".Equals(final))
            {
                ret.Visible .Remove(sym);
                ret.Hidden.Add(sym);
            }
        }
        // Everything the used package declares in any module but does not export
        // is hidden
        foreach (var child in GetTopLevelElements(use.Used))
        {
            if (child.IsXsl("param"))
                continue;
            PackageComponent? comp = PackageChecks.GetComponent(child);
            if (comp == null || ("mode".Equals(comp.Kind) && comp.Name == null))
                continue;
            if (!exported.Contains(comp.SymbolicName))
                ret.Hidden.Add(comp.SymbolicName);
        }
        // So is what the used package accepts from its own used packages without
        // exposing it (section 3.5.3.2: accepted as private there), and what is
        // hidden from the used package itself
        // (an overriding component with an exposed visibility replaces it)
        foreach (var subUse in use.Used .Uses())
        {
            HashSet<string> overridden = new();
            foreach (var @override in subUse.Element.GetXslChildren("override"))
                foreach (var decl in @override.ElementChildren)
                {
                    PackageComponent? comp = PackageChecks.GetComponent(decl);
                    if (comp != null && PackageChecks.IsExposed(comp.Visibility))
                        overridden.Add(comp.SymbolicName);
                }
            foreach (var comp in GetExports(subUse.Used))
                if (!"variable".Equals(comp.Kind) || comp.Element == null || !comp.Element.IsXsl("param"))
                    if (!exported.Contains(comp.SymbolicName) && !overridden.Contains(comp.SymbolicName))
                        ret.Hidden.Add(comp.SymbolicName);
        }
        foreach (var sym in use.Used .Hidden())
            if (!exported.Contains(sym))
                ret.Hidden.Add(sym);
        return ret;
    }

    /// <summary>
    /// A component of a used package that a using package accepts as hidden
    /// while another package it uses makes a homonym visible: a reference in the
    /// using package means the visible one (section 3.5.3.2), so this one must
    /// not take the place of the flattened component.
    /// </summary>
    public bool IsShadowedByVisibleHomonym(XslElement decl, PackageComponent comp)
    {
        if (!IsMultiPackage)
            return false;
        PackageUnit owner = GetUnit(decl);
        string sym = comp.SymbolicName;
        foreach (var user in this.units)
            foreach (var use in user.Uses())
                if (use.Used == owner && "hidden".Equals(PackageChecks.GetAcceptedVisibility(use.Element, comp)))
                    foreach (var other in user.Uses())
                        if (other.Used != owner)
                            foreach (var exported in GetExports(other.Used))
                                if (exported.SymbolicName .Equals(sym) &&
                                    !"hidden".Equals(PackageChecks.GetAcceptedVisibility(other.Element, exported)))
                                    return true;
        return false;
    }


    private static List<XslElement> GetOwnDeclarations(PackageUnit unit)
    {
        List<XslElement> ret = new();
        foreach (var module in unit.Modules())
            if (module.Root != null && !module.IsSimplified)
                foreach (var child in module.Root .ElementChildren)
                {
                    if (child.IsXsl("use-package"))
                    {
                        foreach (var @override in child.GetXslChildren("override"))
                            ret.AddAll(@override.ElementChildren);
                        continue;
                    }
                    ret.Add(child);
                }
        return ret;
    }

    /// <summary>
    /// Apply the package-level rules for one using package and record what it
    /// cannot see. For the principal package: every component accepted as
    /// abstract must be overridden by an own declaration (XTSE3080), and the
    /// symbolic names some xsl:accept stated are remembered for
    /// .isAcceptedExplicitly(String). For every package: a declaration
    /// outside xsl:override (xsl:param excepted) with the symbolic name of a
    /// visible accepted component, or a template rule naming a visible accepted
    /// mode, is XTSE3050. Finally every name hidden by one use is added to
    /// PackageUnit.hidden(), unless another use makes it visible or the
    /// package declares it itself.
    /// </summary>
    private void FinishHidden(PackageUnit unit, List<UsedVisibility> infos)
    {
        List<XslElement> own = GetOwnDeclarations(unit);
        HashSet<string> ownDeclared = new();
        foreach (var el in own)
        {
            PackageComponent? comp = PackageChecks.GetComponent(el);
            if (comp != null)
                ownDeclared.Add(comp.SymbolicName);
        }
        HashSet<string> visible = new();
        foreach (var info in infos)
            visible.AddAll(info.Visible);
        if (unit.IsPrincipal)
        {
            // XTSE3080: a top-level package cannot contain an abstract component
            foreach (var info in infos)
                foreach (var sym in info.Abstracts)
                    if (!ownDeclared.Contains(sym))
                        throw XsltException.At(unit.Root, "XTSE3080", "A top-level package cannot contain the abstract component " + sym);
            foreach (var info in infos)
                this.acceptedExplicit.AddAll(info.Stated);
        }
        // XTSE3050: an accepted component may only be replaced with xsl:override
        foreach (var el in own)
        {
            if (IsOverride(el))
                continue;
            PackageComponent? comp = PackageChecks.GetComponent(el);
            if (comp != null && !el.IsXsl("param") && visible.Contains(comp.SymbolicName))
                throw XsltException.At(el, "XTSE3050", "The " + comp.Label + " is accepted from a used package and cannot be redeclared outside xsl:override");
            if (el.IsXsl("template") && el.HasAttr("match") && el.GetAttr("mode") != null)
                foreach (var token in XsltNames.Tokenize(el.GetAttr("mode")!))
                {
                    if (token.StartsWith("#", StringComparison.Ordinal))
                        continue;
                    XdmQName? mode = el.ResolveQName(token, false);
                    if (mode != null && visible.Contains(PackageComponent.GetSymbolicName("mode", mode, 0)))
                        throw XsltException.At(el, "XTSE3050", "The mode '" + token + "' comes from a used package; template rules are added to it with xsl:override");
                }
        }
        foreach (var info in infos)
            foreach (var sym in info.Hidden)
                if (!visible.Contains(sym) && !ownDeclared.Contains(sym))
                    unit.Hidden().Add(sym);
    }

    /// <summary>
    /// Apply the static rules of xsl:use-package, xsl:accept and xsl:override to
    /// every package that uses others, and compute for each the used-package
    /// components its code cannot see (PackageUnit.hidden()). Units are
    /// processed in reverse creation order, so a used package (loaded after its
    /// user) is finished before the package using it.
    /// </summary>
    public void Analyse()
    {
        // Used packages first, so that their own hiding is known
        for (int i = this.units.Count - 1; i >= 0; --i)
        {
            PackageUnit unit = this.units.Get(i);
            if (unit.Uses().IsEmpty)
                continue;
            Dictionary<string, string> accepted = new();
            List<UsedVisibility> infos = new();
            foreach (var use in unit.Uses())
            {
                PackageChecks.CheckUsePackage(use.Element, use.Used .Key, GetExports(use.Used), accepted);
                infos.Add(GetUsedVisibility(use));
            }
            FinishHidden(unit, infos);
        }
    }
}
