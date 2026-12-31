// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using Xena.XPath.Serialize;
using Xena.XPath.Xdm;
using Xena.Xslt;
using Xena.Xslt.Compile;
using Xena.Xslt.Model;
using Xena.Xslt.Pkg;
using Xena.Xslt.Tree;

namespace Xena.Xslt.Ext.CharacterMap;

/// <summary>
/// xsl:character-map and xsl:output-character (XSLT 3.0 section 26.1), and the use-character-maps
/// attribute of xsl:output and xsl:result-document: the declarations are collected per stylesheet
/// (the highest import precedence wins, XTSE1580 for two of the same name and precedence),
/// references are checked after compilation (XTSE1590 for an unknown map, XTSE1600 for a circular
/// use-character-maps chain), and the merged mapping is handed to the serializer through an output
/// customizer.
/// </summary>
internal sealed class CharacterMapExtension : IXsltExtension
{
    /// <summary>The key of the character maps in the extension data of a stylesheet.</summary>
    private static readonly object DataKey = new object();

    /// <summary>One compiled xsl:character-map.</summary>
    private sealed record CharacterMap(XslElement Element, int Precedence, List<XdmQName> Uses, OrderedDictionary<int, string> Mappings)
    {}

    /// <summary>Create the extension. Instantiated by reflection when the XsltExtensionRegistry is built.</summary>
    public CharacterMapExtension()
    {}

    /// <summary>
    /// Get the character maps of a stylesheet from its extension data, creating and storing an empty
    /// map on first access.
    /// </summary>
    private static Dictionary<XdmQName, CharacterMap> GetMaps(CompiledStylesheet sheet)
    {
        object? data = sheet.GetExtensionData(DataKey);
        if (data == null)
        {
            data = new Dictionary<XdmQName, CharacterMap>();
            sheet.PutExtensionData(DataKey, data);
        }
        return (Dictionary<XdmQName, CharacterMap>)data;
    }

    /// <summary>
    /// Resolve the whitespace-separated names of a use-character-maps attribute against the in-scope
    /// namespaces of the element (an unprefixed name is in no namespace) and qualify each with the
    /// package of the element.
    /// </summary>
    private static List<XdmQName> ResolveNames(XslElement el, string? value)
    {
        List<XdmQName> ret = new();
        if (value != null)
            foreach (var token in XsltNames.Tokenize(value))
            {
                XdmQName? name = el.ResolveQName(token, false);
                if (name == null)
                    throw XsltException.At(el, "XTSE0280", "'" + token + "' in use-character-maps is not a valid QName with a bound prefix");
                ret.Add(PackageModel.Qualify(el, name));
            }
        return ret;
    }

    /// <summary>
    /// Compile one xsl:character-map declaration (XSLT 3.0 section 26.1) into the per-stylesheet
    /// table. A declaration of the same name with the same import precedence as an already registered
    /// one raises XTSE1580; one with a lower precedence is ignored; one with a higher precedence
    /// replaces the registered one. Every xsl:output-character child must have a character attribute
    /// of exactly one code point (XTSE0020 otherwise); its string (empty if absent) becomes the
    /// replacement, a later child for the same character replacing an earlier one. Unknown and
    /// circular references are only checked in ._finish.
    /// </summary>
    private static void CompileCharacterMap(CompileContext ctx, XslElement el)
    {
        XdmQName name = PackageModel.Qualify(el, ctx.ResolveQNameAttr(el, "name", false)!);
        Dictionary<XdmQName, CharacterMap> maps = GetMaps(ctx.Stylesheet);
        CharacterMap? prev = maps.Get(name);
        if (prev != null && prev.Precedence == el.Precedence)
            throw XsltException.At(el, "XTSE1580", "There are two xsl:character-map declarations named " +
                name.EQName +
                " with the same import precedence");
        if (prev != null && prev.Precedence > el.Precedence)
            return;
        OrderedDictionary<int, string> mappings = new();
        foreach (var child in el.GetXslChildren("output-character"))
        {
            string? @char = child.GetAttr("character");
            string? @string = child.GetAttr("string");
            if (@char == null || @char.CodePointCount(0, @char.Length) != 1)
                throw XsltException.At(child, "XTSE0020", "The character attribute of xsl:output-character must be a single character");
            mappings.Put((@char.CodePointAt(0)), @string == null ? "" : @string);
        }
        maps.Put(name, new CharacterMap(el, el.Precedence, ResolveNames(el, el.GetAttr("use-character-maps")), mappings));
    }

    /// <summary>
    /// XTSE1600: a character map must not use itself, directly or indirectly. Iterative depth-first
    /// search with three colours.
    /// </summary>
    private static void CheckCycles(Dictionary<XdmQName, CharacterMap> maps)
    {
        Dictionary<XdmQName, int> colour = new();
        const int grey = 1;
        const int black = 2;
        foreach (var start in maps.KeySet())
        {
            if (colour.ContainsKey(start))
                continue;
            // Stack of (name, index of the next use to visit)
            Stack<object[]> stack = new();
            colour.Put(start, grey);
            stack.Push(new object[] { start, (0) });
            while (!stack.IsEmpty)
            {
                object[] top = stack.Peek();
                XdmQName name = (XdmQName)top[0];
                int next = (int)top[1];
                CharacterMap? map = maps.Get(name);
                if (next >= map!.Uses.Count)
                {
                    colour.Put(name, black);
                    stack.Pop();
                    continue;
                }
                top[1] = (next + 1);
                XdmQName dep = map.Uses.Get(next);
                bool known = colour.TryGetValue(dep, out int depColour);
                if (known && depColour == grey)
                    throw XsltException.At(map.Element, "XTSE1600", "The character map " + dep.EQName + " uses itself, directly or indirectly");
                if (!known)
                {
                    colour.Put(dep, grey);
                    stack.Push(new object[] { dep, (0) });
                }
            }
        }
    }

    /// <summary>Check that every name refers to a declared character map.</summary>
    private static void CheckKnown(Dictionary<XdmQName, CharacterMap> maps, XslElement el, List<XdmQName> names)
    {
        foreach (var name in names)
            if (!maps.ContainsKey(name))
                throw XsltException.At(el, "XTSE1590", "There is no character map named " + name.EQName);
    }

    /// <summary>
    /// Check the use-character-maps attribute of xsl:result-document (XTSE1590) and the declarations
    /// themselves after compilation.
    /// </summary>
    private static void Finish(CompileContext ctx)
    {
        CompiledStylesheet sheet = ctx.Stylesheet;
        Dictionary<XdmQName, CharacterMap> maps = GetMaps(sheet);
        foreach (var map in maps.Values)
            CheckKnown(maps, map.Element, map.Uses);
        CheckCycles(maps);
        // use-character-maps of xsl:output and xsl:result-document anywhere in
        // the stylesheet
        foreach (var module in sheet.Modules())
        {
            XslElement? root = module.Root;
            if (root == null)
                continue;
            Stack<XslElement> stack = new();
            stack.Push(root);
            while (!stack.IsEmpty)
            {
                XslElement el = stack.Pop();
                if ((el.IsXsl("output") || el.IsXsl("result-document")) && el.HasAttr("use-character-maps"))
                    CheckKnown(maps, el, ResolveNames(el, el.GetAttr("use-character-maps")));
                foreach (var child in el.ElementChildren)
                    stack.Push(child);
            }
        }
    }

    /// <summary>
    /// Merge the mappings of the named character maps: the maps a map uses come before its own
    /// mappings, and later mappings replace earlier ones for the same character.
    /// </summary>
    public static OrderedDictionary<int, string> Resolve(CompiledStylesheet sheet, List<XdmQName> names)
    {
        OrderedDictionary<int, string> ret = new();
        if (names.IsEmpty)
            return ret;
        Dictionary<XdmQName, CharacterMap> maps = GetMaps(sheet);
        HashSet<XdmQName> visited = new();
        foreach (var top in names)
        {
            // Post-order: the maps used by a map are applied before its own
            // mappings
            Stack<object[]> stack = new();
            if (visited.Add(top) && maps.ContainsKey(top))
                stack.Push(new object[] { top, (0) });
            while (!stack.IsEmpty)
            {
                object[] entry = stack.Peek();
                CharacterMap? map = maps.Get((XdmQName)entry[0]);
                int next = (int)entry[1];
                if (next < map!.Uses.Count)
                {
                    entry[1] = (next + 1);
                    XdmQName dep = map.Uses.Get(next);
                    if (visited.Add(dep) && maps.ContainsKey(dep))
                        stack.Push(new object[] { dep, (0) });
                    continue;
                }
                stack.Pop();
                ret.PutAll(map.Mappings);
            }
        }
        return ret;
    }

    /// <summary>
    /// Apply the character maps named by an output definition to serialization parameters. Mappings
    /// given inline (in a serialization parameter document) that are already in the parameters take
    /// precedence.
    /// </summary>
    public static void ApplyCharacterMaps(CompiledStylesheet sheet, OutputDefinition definition, SerializationParams @params)
    {
        List<XdmQName> names = definition.UseCharacterMaps;
        if (names.IsEmpty)
            return;
        OrderedDictionary<int, string> merged = Resolve(sheet, names);
        if (merged.IsEmpty)
            return;
        foreach (var entry in @params.CharacterMap.EntrySet())
            merged.Put(entry.Key, entry.Value);
        @params.SetCharacterMap(new Dictionary<int, string>(merged));
    }

    public void Register(XsltExtensionRegistry registry)
    {
        registry.RegisterDeclaration("character-map", CharacterMapExtension.CompileCharacterMap);
        registry.RegisterCompileFinisher(CharacterMapExtension.Finish);
        registry.RegisterOutputCustomizer(CharacterMapExtension.ApplyCharacterMaps);
    }
}
