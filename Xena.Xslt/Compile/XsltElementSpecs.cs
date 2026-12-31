// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using Xena.Xslt.Tree;

namespace Xena.Xslt.Compile;

/// <summary>
/// The static shape of every XSLT 3.0 element (a port of go-xslt's
/// validate.go table): allowed and required attributes and the content model.
/// It covers the elements of all instruction families, so a family needs no
/// entry of its own.
/// </summary>
internal sealed class XsltElementSpecs
{
    /// <summary>The shape of one element.</summary>
    public sealed record Spec(HashSet<string> Attrs, HashSet<string> Required, HashSet<string>? Children, bool NoText)
    {}

    /// <summary>The standard attributes allowed on every XSLT element (unmodifiable, shared by all threads).</summary>
    public static readonly HashSet<string> StandardAttributes = ["version",
        "exclude-result-prefixes",
        "extension-element-prefixes",
        "xpath-default-namespace",
        "expand-text",
        "default-collation",
        "use-when",
        "default-validation",
        "default-mode"];

    private static Dictionary<string, Spec> Specs = new();

    private static readonly XsltElementSpecs Instance = new XsltElementSpecs();

    private XsltElementSpecs()
    {}


    private static HashSet<string> Set(string s)
    {
        HashSet<string> ret = new();
        foreach (var token in XsltNames.Tokenize(s))
            ret.Add(token);
        return ret;
    }

    /// <summary>Register the shape of one XSLT element.</summary>
    private static void AddImpl(string name, string attrs, string required, string childrenText, bool noText)
    {
        HashSet<string>? children = childrenText.IsEmpty ? null : "empty".Equals(childrenText) ? new() : Set(childrenText);
        Specs.Put(name, new Spec(Set(attrs), Set(required), children, noText));
    }

    static XsltElementSpecs()
    {
        AddImpl("stylesheet", "id input-type-annotations", "version", "", false);
        AddImpl("transform", "id input-type-annotations", "version", "", false);
        AddImpl("package", "id input-type-annotations name package-version declared-modes", "version", "", false);
        AddImpl("use-package", "name package-version", "name", "accept override", true);
        AddImpl("accept", "component names visibility", "component names visibility", "empty", true);
        AddImpl("expose", "component names visibility", "component names visibility", "empty", true);
        AddImpl("override", "", "", "template function variable param attribute-set", true);
        AddImpl("template", "match name priority mode as visibility", "", "", false);
        AddImpl("apply-templates", "select mode", "", "sort with-param", true);
        AddImpl("apply-imports", "", "", "with-param", true);
        AddImpl("next-match", "", "", "with-param fallback", true);
        AddImpl("call-template", "name", "name", "with-param", true);
        AddImpl("for-each", "select", "select", "", false);
        AddImpl("for-each-group", "select group-by group-adjacent group-starting-with group-ending-with collation composite bind-group bind-grouping-key", "select", "", false);
        AddImpl("if", "test", "test", "", false);
        AddImpl("choose", "", "", "when otherwise", true);
        AddImpl("when", "test", "test", "", false);
        AddImpl("otherwise", "", "", "", false);
        AddImpl("value-of", "select separator disable-output-escaping", "", "", false);
        AddImpl("copy-of", "select copy-accumulators copy-namespaces type validation", "select", "empty", true);
        AddImpl("copy", "select copy-namespaces inherit-namespaces use-attribute-sets type validation", "", "", false);
        AddImpl("text", "disable-output-escaping", "", "empty", false);
        AddImpl("sequence", "select", "", "", false);
        AddImpl("variable", "name select as static visibility", "name", "", false);
        AddImpl("param", "name select as required tunnel static", "name", "", false);
        AddImpl("with-param", "name select as tunnel", "name", "", false);
        AddImpl("attribute", "name namespace select separator type validation", "name", "", false);
        AddImpl("element", "name namespace inherit-namespaces use-attribute-sets type validation", "name", "", false);
        AddImpl("attribute-set", "name use-attribute-sets visibility streamable", "name", "attribute", true);
        AddImpl("namespace", "name select", "name", "", false);
        AddImpl("comment", "select", "", "", false);
        AddImpl("processing-instruction", "name select", "name", "", false);
        AddImpl("document", "validation type", "", "", false);
        AddImpl("sort", "select lang order collation stable case-order data-type", "", "", false);
        AddImpl("key", "name match use composite collation", "name match", "", false);
        AddImpl("decimal-format", "name decimal-separator grouping-separator infinity minus-sign exponent-separator NaN percent per-mille zero-digit digit pattern-separator", "", "empty", true);
        AddImpl("import", "href", "href", "empty", true);
        AddImpl("include", "href", "href", "empty", true);
        AddImpl("strip-space", "elements", "elements", "empty", true);
        AddImpl("preserve-space", "elements", "elements", "empty", true);
        AddImpl("output", "name method allow-duplicate-names build-tree byte-order-mark cdata-section-elements doctype-public doctype-system encoding escape-uri-attributes html-version include-content-type indent item-separator json-node-output-method media-type normalization-form omit-xml-declaration parameter-document standalone suppress-indentation undeclare-prefixes use-character-maps version", "", "empty", true);
        AddImpl("namespace-alias", "stylesheet-prefix result-prefix", "stylesheet-prefix result-prefix", "empty", true);
        AddImpl("character-map", "name use-character-maps", "name", "output-character", true);
        AddImpl("output-character", "character string", "character string", "empty", true);
        AddImpl("number", "value select level count from format lang letter-value ordinal start-at grouping-separator grouping-size", "", "", false);
        AddImpl("message", "select terminate error-code", "", "", false);
        AddImpl("assert", "test select error-code", "test", "", false);
        AddImpl("function", "name as visibility override override-extension-function cache new-each-time identity-sensitive streamability", "name", "", false);
        AddImpl("analyze-string", "select regex flags", "select regex", "matching-substring non-matching-substring fallback", true);
        AddImpl("matching-substring", "", "", "", false);
        AddImpl("non-matching-substring", "", "", "", false);
        AddImpl("fallback", "", "", "", false);
        AddImpl("where-populated", "", "", "", false);
        AddImpl("fork", "", "", "sequence for-each-group fallback", true);
        AddImpl("on-empty", "select", "", "", false);
        AddImpl("on-non-empty", "select", "", "", false);
        AddImpl("iterate", "select", "select", "", false);
        AddImpl("next-iteration", "", "", "with-param", true);
        AddImpl("break", "select", "", "", false);
        AddImpl("on-completion", "select", "", "", false);
        AddImpl("try", "select rollback-output", "", "", false);
        AddImpl("catch", "errors select", "", "", false);
        AddImpl("perform-sort", "select", "", "", false);
        AddImpl("merge", "", "", "merge-source merge-action fallback", true);
        AddImpl("merge-action", "", "", "", false);
        AddImpl("merge-key", "select lang order collation case-order data-type", "", "", false);
        AddImpl("mode", "name streamable use-accumulators on-no-match on-multiple-match warning-on-no-match warning-on-multiple-match typed visibility", "", "empty", true);
        AddImpl("accumulator", "name initial-value as streamable visibility", "name initial-value", "accumulator-rule", true);
        AddImpl("accumulator-rule", "match phase select", "match", "", false);
        AddImpl("source-document", "href streamable use-accumulators validation type", "href", "", false);
        AddImpl("result-document", "format href validation type method allow-duplicate-names build-tree byte-order-mark cdata-section-elements doctype-public doctype-system encoding escape-uri-attributes html-version include-content-type indent item-separator json-node-output-method media-type normalization-form omit-xml-declaration output-version parameter-document standalone suppress-indentation undeclare-prefixes use-character-maps version", "", "", false);
        AddImpl("map", "", "", "", false);
        AddImpl("map-entry", "key select", "key", "", false);
        AddImpl("evaluate", "xpath as base-uri with-params context-item namespace-context schema-aware", "xpath", "", false);
        AddImpl("global-context-item", "as use", "", "empty", true);
        AddImpl("context-item", "as use", "", "empty", true);
        AddImpl("merge-source", "name for-each-item for-each-source select streamable use-accumulators sort-before-merge validation type", "select", "merge-key", true);
        AddImpl("import-schema", "namespace schema-location", "", "", false);
    }

    /// <summary>Get the shape of an XSLT element.</summary>
    public static Spec? GetSpec(string localName)
    {
        return Specs.Get(localName);
    }

    /// <summary>Check whether XSLT 3.0 defines an element.</summary>
    public static bool IsKnown(string localName)
    {
        return Specs.ContainsKey(localName);
    }
}
