// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using Xena.XPath.Collation;
using Xena.XPath.Context;
using Xena.XPath.Fn;
using Xena.XPath.Xdm;
using Xena.Xslt;
using Xena.Xslt.Tree;

namespace Xena.Xslt.Compile;

/// <summary>
/// Builds the XPath static context of an expression written on a stylesheet
/// element (XSLT 3.0 section 5.3.1).
/// </summary>
public sealed class StaticContexts
{
    private static readonly StaticContexts Instance = new StaticContexts();

    private StaticContexts()
    {}

    /// <summary>
    /// Determine the default collation from the nearest ancestor-or-self element
    /// with <code>[xsl:]default-collation</code> (XSLT 3.0 section 3.7.1): the
    /// first of its whitespace-separated URIs, resolved against that element's
    /// static base URI, that names a supported collation. Without the attribute
    /// the Unicode codepoint collation applies.
    /// </summary>
    public static string GetDefaultCollation(XslElement el)
    {
        XslElement? owner = el.GetStandardAttrOwner("default-collation");
        if (owner == null)
            return CollationRegistry.CodepointUri;
        string? value = owner.GetStandardAttr("default-collation");
        foreach (var token in XsltNames.Tokenize(value!))
        {
            string uri = CollationRegistry.ResolveUri(token, owner.StaticBaseUri);
            if (CollationRegistry.GetCollation(uri) != null)
                return uri;
        }
        throw XsltException.At(owner, "XTSE0125", "default-collation='" + value + "' names no supported collation");
    }

    /// <summary>
    /// Create the static context of an element (XSLT 3.0 section 5.3.1): the
    /// namespaces in scope on the element (only these, plus <code>xml</code>),
    /// the inherited <code>[xsl:]xpath-default-namespace</code> as default
    /// element and type namespace, the static base URI, the default collation,
    /// the given function library, variables and decimal formats. The XML
    /// version is always 1.1, so XML 1.1 characters are accepted.
    /// </summary>
    public static StaticContext Create(XslElement el, FunctionLibrary functions, IEnumerable<XdmQName> variables, FormatDecimalFormat? defaultDecimalFormat, Dictionary<XdmQName, FormatDecimalFormat>? decimalFormats)
    {
        StaticContext ret = new StaticContext();
        ret.RemoveAllNamespacesExceptXml();
        foreach (var entry in el.InScopeNamespaces .EntrySet())
            if (entry.Key .IsEmpty)
                ret.SetInScopeDefaultNamespace(entry.Value);
            else
                if (!"xml".Equals(entry.Key))
                    ret.DeclareNamespace(entry.Key, entry.Value);
        string? xpathDefault = el.GetInheritedStandardAttr("xpath-default-namespace");
        if (xpathDefault != null)
            ret.SetDefaultElementNamespace(xpathDefault.JavaTrim());
        ret.SetBaseUri(el.StaticBaseUri);
        // The processor supports XML 1.1, so its characters are allowed (only
        // fn:codepoints-to-string asks; xml-to-json-D015/017/018), as in go-xslt
        ret.SetXmlVersion(XmlVersion.V11);
        ret.SetFunctionLibrary(functions);
        ret.SetDefaultCollation(GetDefaultCollation(el));
        foreach (var name in variables)
            ret.DeclareVariable(name);
        if (defaultDecimalFormat != null)
            ret.SetDefaultDecimalFormat(defaultDecimalFormat);
        if (decimalFormats != null)
            foreach (var entry in decimalFormats.EntrySet())
                ret.AddDecimalFormat(entry.Key, entry.Value);
        return ret;
    }
}
