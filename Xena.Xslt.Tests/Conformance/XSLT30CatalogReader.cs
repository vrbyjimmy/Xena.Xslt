// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using System.Text;
using System.Xml;
using Xena.XPath.Xdm;

namespace Xena.Xslt.Tests.Conformance;

/// <summary>
/// Reads the xslt30-test catalog and test-set files with the JDK DOM. Elements
/// are matched by local name, like the Go harness does. Namespace prefixes in
/// names and expressions resolve with normal XML scoping in the catalog file.
/// </summary>
public sealed class XSLT30CatalogReader
{
    /// <summary>
    /// The maximum nesting depth of assertions (<code>all-of</code>,
    /// <code>any-of</code>, <code>not</code>, <code>assert-message</code>,
    /// <code>assert-result-document</code>); the catalogue nests at most a few
    /// levels.
    /// </summary>
    public const int MaxAssertionDepth = 64;

    private static readonly XSLT30CatalogReader Instance = new XSLT30CatalogReader();

    private XSLT30CatalogReader()
    {}

    /// <summary>
    /// Parse a catalog or test-set file into a namespace-aware DOM. Secure
    /// processing is on and no external DTD is loaded (the catalog files need
    /// none).
    /// </summary>
    private static XmlDocument ParseImpl(string file)
    {
        try
        {
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null };
            using var reader = XmlReader.Create(file, settings);
            var doc = new XmlDocument { PreserveWhitespace = true, XmlResolver = null };
            doc.Load(reader);
            return doc;
        }
        catch (XmlException ex)
        {
            throw new IOException("Failed to parse catalog file: " + ex.Message, ex);
        }
    }

    private static XmlDocument ParseText(string text)
    {
        try
        {
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null };
            using var reader = XmlReader.Create(new StringReader(text), settings);
            var doc = new XmlDocument { PreserveWhitespace = true, XmlResolver = null };
            doc.Load(reader);
            return doc;
        }
        catch (XmlException ex)
        {
            throw new IOException("Failed to parse catalog file: " + ex.Message, ex);
        }
    }

    private static string LocalNameImpl(XmlNode node)
    {
        return node.LocalName;
    }


    private static List<XmlElement> ChildElements(XmlElement parent, string? localName)
    {
        List<XmlElement> ret = new();
        for (XmlNode? child = parent.FirstChild; child != null; child = child.NextSibling)
            if (child is XmlElement element && (localName == null || localName.Equals(LocalNameImpl(element))))
                ret.Add(element);
        return ret;
    }


    private static XmlElement? FirstChildElement(XmlElement parent, string localName)
    {
        for (XmlNode? child = parent.FirstChild; child != null; child = child.NextSibling)
            if (child is XmlElement element && localName.Equals(LocalNameImpl(element)))
                return element;
        return null;
    }

    /// <summary>The direct text and CDATA content, like Go's <code>xml:",chardata"</code>.</summary>
    private static string DirectText(XmlElement element)
    {
        StringBuilder sb = new StringBuilder();
        for (XmlNode? child = element.FirstChild; child != null; child = child.NextSibling)
        {
            var type = child.NodeType;
            if (type == XmlNodeType.Text || type == XmlNodeType.CDATA)
                sb.Append(child.Value);
        }
        return sb.ToString();
    }

    private static string Attr(XmlElement element, string name)
    {
        // Returns "" when absent
        return element.GetAttribute(name);
    }

    private static bool IsYes(string value)
    {
        string s = value.JavaTrim();
        return "yes".Equals(s) || "true".Equals(s) || "1".Equals(s);
    }


    internal static OrderedDictionary<string, string> GetInScopeNamespaces(XmlElement element)
    {
        OrderedDictionary<string, string> ret = new();
        for (XmlNode? node = element; node is XmlElement cur; node = cur.ParentNode)
        {
            XmlAttributeCollection attrs = cur.Attributes;
            for (int i = 0; i < attrs.Count; ++i)
            {
                var attr = attrs[i];
                if ("http://www.w3.org/2000/xmlns/".Equals(attr.NamespaceURI) &&
                    !"xmlns".Equals(attr.LocalName))
                    ret.PutIfAbsent(attr.LocalName, attr.Value);
            }
        }
        return ret;
    }

    /// <summary>Resolve a lexical QName or EQName written in the catalog.</summary>
    internal static XdmQName? ResolveName(string lexical, OrderedDictionary<string, string> namespaces)
    {
        string name = lexical.JavaTrim();
        if (name.IsEmpty)
            return null;
        if (name.StartsWith("Q{", StringComparison.Ordinal))
        {
            int end = name.IndexOf('}');
            if (end < 0)
                return null;
            return new XdmQName(name[2..end], name[(end + 1)..]);
        }
        int colon = name.IndexOf(':');
        if (colon < 0)
            return new XdmQName(name);
        string prefix = name[0..colon];
        string? uri = namespaces.Get(prefix);
        if (uri == null && "xsl".Equals(prefix))
            uri = XdmConstants.NsXsl;
        if (uri == null)
            return null;
        return new XdmQName(uri, name[(colon + 1)..], prefix);
    }


    private static List<XSLT30Dependency> ReadDependencies(XmlElement parent)
    {
        List<XSLT30Dependency> ret = new();
        foreach (var deps in ChildElements(parent, "dependencies"))
            foreach (var dep in ChildElements(deps, null))
                ret.Add(new XSLT30Dependency(LocalNameImpl(dep), Attr(dep, "value"), Attr(dep, "satisfied")));
        return ret;
    }

    /// <summary>
    /// Read a <code>&lt;source&gt;</code> (of an environment or a collection).
    /// The text of a <code>&lt;content&gt;</code> child is the inline document;
    /// only <code>defines-stylesheet="true"</code> (exactly, after trimming) marks
    /// a source that embeds the stylesheet.
    /// </summary>
    private static XSLT30Environment.Source ReadSource(XmlElement source)
    {
        XmlElement? content = FirstChildElement(source, "content");
        return new XSLT30Environment.Source(Attr(source, "role"), Attr(source, "file"), Attr(source, "uri"), Attr(source, "select"), Attr(source, "validation"), Attr(source, "streaming"), content == null ? null : DirectText(content), "true".Equals(Attr(source, "defines-stylesheet").JavaTrim()));
    }

    /// <summary>
    /// Read a <code>&lt;stylesheet&gt;</code> or <code>&lt;package&gt;</code>:
    /// <code>file</code>, <code>role</code>, <code>uri</code> and
    /// <code>package-version</code>, each empty if absent.
    /// </summary>
    private static XSLT30Environment.Module ReadModule(XmlElement module)
    {
        return new XSLT30Environment.Module(Attr(module, "file"), Attr(module, "role"), Attr(module, "uri"), Attr(module, "package-version"));
    }

    /// <summary>
    /// Read a <code>&lt;param&gt;</code>. The name is resolved with the
    /// namespaces in scope on the element (<code>null</code> if its prefix is
    /// unbound; the case runner reports that as a harness error), the
    /// <code>as</code> type is trimmed, and <code>static</code> and
    /// <code>tunnel</code> are read with ._isYes(String).
    /// </summary>
    private static XSLT30Param ReadParam(XmlElement param)
    {
        OrderedDictionary<string, string> namespaces = GetInScopeNamespaces(param);
        string name = Attr(param, "name");
        return new XSLT30Param(ResolveName(name, namespaces), name, Attr(param, "select"), Attr(param, "as").JavaTrim(), IsYes(Attr(param, "static")), IsYes(Attr(param, "tunnel")), namespaces);
    }

    private static List<XSLT30Param> ReadParams(XmlElement parent)
    {
        List<XSLT30Param> ret = new();
        foreach (var param in ChildElements(parent, "param"))
            ret.Add(ReadParam(param));
        return ret;
    }

    /// <summary>Read one environment element.</summary>
    internal static XSLT30Environment ReadEnvironment(XmlElement env, string baseDir, bool catalogLevel)
    {
        List<XSLT30Environment.Source> sources = new();
        List<XSLT30Environment.Module> stylesheets = new();
        List<XSLT30Environment.Module> packages = new();
        List<XSLT30Environment.Schema> schemas = new();
        List<XSLT30Environment.Resource> resources = new();
        List<XSLT30Environment.Collection> collections = new();
        List<XSLT30Param> @params = new();
        foreach (var child in ChildElements(env, null))
        {
            switch (LocalNameImpl(child))
            {
                case "source":
                    sources.Add(ReadSource(child));
                    break;
                case "stylesheet":
                    stylesheets.Add(ReadModule(child));
                    break;
                case "package":
                    packages.Add(ReadModule(child));
                    break;
                case "schema":
                    schemas.Add(new XSLT30Environment.Schema(Attr(child, "uri"), Attr(child, "file"), Attr(child, "role")));
                    break;
                case "resource":
                    resources.Add(new XSLT30Environment.Resource(Attr(child, "file"), Attr(child, "uri"), Attr(child, "encoding"), Attr(child, "media-type")));
                    break;
                case "collection":
                {
                    List<XSLT30Environment.Source> members = new();
                    foreach (var source in ChildElements(child, "source"))
                        members.Add(ReadSource(source));
                    collections.Add(new XSLT30Environment.Collection(Attr(child, "uri"), members));
                    break;
                }
                case "param":
                    @params.Add(ReadParam(child));
                    break;
                default:
                    // description, collation, output etc. are not used
                    break;
            }
        }
        return new XSLT30Environment(Attr(env, "name"), Attr(env, "ref"), baseDir, catalogLevel, sources, stylesheets, packages, schemas, resources, collections, @params);
    }

    /// <summary>
    /// Read one assertion element with its nested assertions, down to
    /// .MAX_ASSERTION_DEPTH levels.
    /// </summary>
    private static XSLT30Assertion ReadAssertionRecursive(XmlElement element, int depth)

    {
        if (depth > MaxAssertionDepth)
            throw new IOException("Assertions nested deeper than " + MaxAssertionDepth + " levels");
        List<XSLT30Assertion> children = new();
        foreach (var child in ChildElements(element, null))
            children.Add(ReadAssertionRecursive(child, depth + 1));
        OrderedDictionary<string, string> attrMap = new();
        XmlAttributeCollection attrs = element.Attributes;
        for (int i = 0; i < attrs.Count; ++i)
        {
            var attr = attrs[i];
            if (!"http://www.w3.org/2000/xmlns/".Equals(attr.NamespaceURI))
                attrMap.Put(LocalNameImpl(attr), attr.Value);
        }
        return new XSLT30Assertion(LocalNameImpl(element), attrMap, DirectText(element), GetInScopeNamespaces(element), children);
    }

    /// <summary>
    /// Read one assertion element with its nested assertions, see
    /// int).
    /// </summary>
    internal static XSLT30Assertion ReadAssertion(XmlElement element)
    {
        return ReadAssertionRecursive(element, 1);
    }

    /// <summary>
    /// Read an <code>&lt;initial-template&gt;</code>,
    /// <code>&lt;initial-mode&gt;</code> or <code>&lt;initial-function&gt;</code>
    /// with its <code>&lt;param&gt;</code> children. A blank <code>name</code>
    /// gives a <code>null</code> name and an empty lexical name (for an initial
    /// template: the default <code>xsl:initial-template</code>).
    /// </summary>
    private static XSLT30Invocation.Entry? ReadEntry(XmlElement? entry)
    {
        if (entry == null)
            return null;
        OrderedDictionary<string, string> namespaces = GetInScopeNamespaces(entry);
        string name = Attr(entry, "name");
        return new XSLT30Invocation.Entry(name.IsBlank ? null : ResolveName(name, namespaces), name.JavaTrim(), Attr(entry, "select"), ReadParams(entry), namespaces);
    }

    /// <summary>
    /// Read the <code>&lt;test&gt;</code> element of a test case: its
    /// stylesheets, packages, initial template/mode/function (the first of each),
    /// stylesheet parameters, the <code>select</code> of the first
    /// <code>&lt;context-item&gt;</code> and the first <code>&lt;output&gt;</code>.
    /// Without a <code>&lt;test&gt;</code> element everything is empty and the
    /// namespaces are those of the test case.
    /// </summary>
    private static XSLT30Invocation ReadTest(XmlElement? test, XmlElement testCase)
    {
        if (test == null)
            return new XSLT30Invocation(new(), new(), null, null, null, new(), null, null, GetInScopeNamespaces(testCase));
        List<XSLT30Environment.Module> stylesheets = new();
        foreach (var child in ChildElements(test, "stylesheet"))
            stylesheets.Add(ReadModule(child));
        List<XSLT30Environment.Module> packages = new();
        foreach (var child in ChildElements(test, "package"))
            packages.Add(ReadModule(child));
        XmlElement? contextItem = FirstChildElement(test, "context-item");
        XmlElement? output = FirstChildElement(test, "output");
        return new XSLT30Invocation(stylesheets, packages, ReadEntry(FirstChildElement(test, "initial-template")), ReadEntry(FirstChildElement(test, "initial-mode")), ReadEntry(FirstChildElement(test, "initial-function")), ReadParams(test), contextItem == null ? null : Attr(contextItem, "select"), output == null ? null : new XSLT30Invocation.OutputSpec(Attr(output, "file"), Attr(output, "serialize").JavaTrim(), Attr(output, "result-var").JavaTrim(), Attr(output, "tree").JavaTrim()), GetInScopeNamespaces(test));
    }

    /// <summary>
    /// Read a <code>&lt;test-case&gt;</code>. Only the first
    /// <code>&lt;environment&gt;</code> and, of the <code>&lt;result&gt;</code>,
    /// only its first child element (the single top-level assertion) are read; a
    /// case without a result gets a <code>null</code> assertion and is skipped by
    /// the case runner.
    /// </summary>
    private static XSLT30TestCase ReadTestCase(XmlElement tc, string dir)
    {
        XmlElement? env = FirstChildElement(tc, "environment");
        XmlElement? result = FirstChildElement(tc, "result");
        XSLT30Assertion? assertion = null;
        if (result != null)
        {
            List<XmlElement> asserts = ChildElements(result, null);
            if (asserts.IsNotEmpty)
                assertion = ReadAssertion(asserts.FirstOrNull!);
        }
        return new XSLT30TestCase(Attr(tc, "name"), ReadDependencies(tc), env == null ? null : ReadEnvironment(env, dir, false), ReadTest(FirstChildElement(tc, "test"), tc), assertion);
    }

    /// <summary>Read the catalog.</summary>
    private static XSLT30Catalog ReadCatalog(XmlDocument doc, string rootDir)
    {
        var root = doc.DocumentElement!;
        Dictionary<string, XSLT30Environment> envs = new();
        foreach (var env in ChildElements(root, "environment"))
        {
            XSLT30Environment parsed = ReadEnvironment(env, rootDir, true);
            envs.Put(parsed.Name, parsed);
        }
        List<XSLT30Catalog.TestSetRef> sets = new();
        foreach (var set in ChildElements(root, "test-set"))
            sets.Add(new XSLT30Catalog.TestSetRef(Attr(set, "name"), Attr(set, "file")));
        return new XSLT30Catalog(rootDir, envs, sets);
    }

    /// <summary>Read the catalog from a file.</summary>
    public static XSLT30Catalog ReadCatalog(string catalogFile)
    {
        string abs = catalogFile.FullPath();
        return ReadCatalog(ParseImpl(abs), Path.GetDirectoryName(abs)!);
    }

    /// <summary>Read a test-set file.</summary>
    private static XSLT30TestSet ReadTestSet(XmlDocument doc, string? file, string dir)
    {
        var root = doc.DocumentElement!;
        Dictionary<string, XSLT30Environment> envs = new();
        foreach (var env in ChildElements(root, "environment"))
        {
            XSLT30Environment parsed = ReadEnvironment(env, dir, false);
            envs.Put(parsed.Name, parsed);
        }
        List<XSLT30TestCase> cases = new();
        foreach (var tc in ChildElements(root, "test-case"))
            cases.Add(ReadTestCase(tc, dir));
        return new XSLT30TestSet(Attr(root, "name"), file, dir, ReadDependencies(root), envs, cases);
    }

    /// <summary>Read a test-set file.</summary>
    public static XSLT30TestSet ReadTestSet(string file)
    {
        string abs = file.FullPath();
        return ReadTestSet(ParseImpl(abs), abs, Path.GetDirectoryName(abs)!);
    }

    /// <summary>Convenience for tests: read a test set from a string.</summary>
    public static XSLT30TestSet ReadTestSet(string xml, string dir)
    {
        return ReadTestSet(ParseText(xml), null, dir);
    }
}
