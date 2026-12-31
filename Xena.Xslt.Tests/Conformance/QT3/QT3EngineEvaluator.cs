// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using Xena.XPath;
using Xena.XPath.Ast;
using Xena.XPath.Context;
using Xena.XPath.Fn;
using Xena.XPath.Parser;
using Xena.XPath.Value;
using Xena.XPath.Xdm;
using Xena.XPath.Xdm.Schema;

namespace Xena.Xslt.Tests.Conformance.QT3;

/// <summary>
/// Compiles and evaluates expressions with the engine under one configured
/// environment: namespaces, default element namespace, static base URI,
/// variables (declared in the static context, bound in the dynamic context),
/// focus, resource resolver and the run's fixed current date/time. A fresh
/// static context is built per expression, so the static context is never
/// changed after compiling.
/// </summary>
public sealed class QT3EngineEvaluator : IQT3Evaluator
{
    private readonly DateTimeOffset now;
    private OrderedDictionary<string, string> namespaces = new();
    private OrderedDictionary<XdmQName, XdmSequence> vars = new();
    private OrderedDictionary<XdmQName, SeqType> varTypes = new();
    private string? defaultElementNamespace;
    private string? baseUri;
    private string? defaultCollation;
    private bool xPath10Compatibility;
    private bool staticTyping;
    private IXdmItem? contextItem;
    private IResourceResolver? resolver;
    private System.Xml.XmlResolver? parseXmlEntityResolver;
    private XmlVersion? xmlVersion;
    private XsdVersion? xsdVersion;
    private string? defaultLanguage;
    private IXdmSchemaSet? schemaSet;
    private FormatDecimalFormat? defaultDecimalFormat;
    private OrderedDictionary<XdmQName, FormatDecimalFormat> decimalFormats = new();

    /// <summary>Create an evaluator with the given current date/time.</summary>
    public QT3EngineEvaluator(DateTimeOffset now)
    {
        this.now = now;
    }

    /// <summary>Declare a namespace prefix for the expressions.</summary>
    public QT3EngineEvaluator DeclareNamespace(string prefix, string uri)
    {
        this.namespaces[prefix] = uri;
        return this;
    }

    /// <summary>Get the namespace URI declared for a prefix.</summary>
    public string? GetNamespaceUri(string prefix)
    {
        return this.namespaces.GetValueOrDefault(prefix);
    }

    /// <summary>Set the default element namespace.</summary>
    public QT3EngineEvaluator SetDefaultElementNamespace(string? uri)
    {
        this.defaultElementNamespace = uri!;
        return this;
    }

    /// <summary>Set the static base URI.</summary>
    public QT3EngineEvaluator SetBaseUri(string? baseUri)
    {
        this.baseUri = baseUri;
        return this;
    }

    /// <summary>Set the default collation.</summary>
    public QT3EngineEvaluator SetDefaultCollation(string? defaultCollation)
    {
        this.defaultCollation = defaultCollation;
        return this;
    }

    /// <summary>Switch XPath 1.0 compatibility mode on or off.</summary>
    public QT3EngineEvaluator SetXPath10Compatibility(bool b)
    {
        this.xPath10Compatibility = b;
        return this;
    }

    /// <summary>Switch the engine's narrow part of the Static Typing Feature on or off.</summary>
    public QT3EngineEvaluator SetStaticTyping(bool b)
    {
        this.staticTyping = b;
        return this;
    }

    /// <summary>Set the XML version.</summary>
    public QT3EngineEvaluator SetXmlVersion(XmlVersion? xmlVersion)
    {
        this.xmlVersion = xmlVersion;
        return this;
    }

    /// <summary>Set the XSD version.</summary>
    public QT3EngineEvaluator SetXsdVersion(XsdVersion? xsdVersion)
    {
        this.xsdVersion = xsdVersion;
        return this;
    }

    /// <summary>Set the default language.</summary>
    public QT3EngineEvaluator SetDefaultLanguage(string? defaultLanguage)
    {
        this.defaultLanguage = defaultLanguage;
        return this;
    }

    /// <summary>Set the unnamed decimal format.</summary>
    public QT3EngineEvaluator SetDefaultDecimalFormat(FormatDecimalFormat? format)
    {
        this.defaultDecimalFormat = format;
        return this;
    }

    /// <summary>Add a named decimal format.</summary>
    public QT3EngineEvaluator AddDecimalFormat(XdmQName name, FormatDecimalFormat format)
    {
        this.decimalFormats[name] = format;
        return this;
    }

    /// <summary>Set the context item.</summary>
    public QT3EngineEvaluator SetContextItem(IXdmItem? item)
    {
        this.contextItem = item;
        return this;
    }

    /// <summary>Get the context item.</summary>
    public IXdmItem? ContextItem => this.contextItem;

    /// <summary>Set the entity resolver of <c>fn:parse-xml</c>.</summary>
    public QT3EngineEvaluator SetParseXmlEntityResolver(System.Xml.XmlResolver? entityResolver)
    {
        this.parseXmlEntityResolver = entityResolver;
        return this;
    }

    /// <summary>Set the resource resolver.</summary>
    public QT3EngineEvaluator SetResourceResolver(IResourceResolver? resolver)
    {
        this.resolver = resolver;
        return this;
    }

    /// <summary>Set the in-scope schema definitions.</summary>
    public QT3EngineEvaluator SetSchemaSet(IXdmSchemaSet? schemaSet)
    {
        this.schemaSet = schemaSet;
        return this;
    }

    /// <summary>Bind a variable, deriving its static type from the value.</summary>
    public QT3EngineEvaluator SetVariable(XdmQName name, XdmSequence value)
    {
        return SetVariable(name, value, null);
    }

    /// <summary>Bind a variable with the type it is declared with.</summary>
    public QT3EngineEvaluator SetVariable(XdmQName name, XdmSequence value, SeqType? declaredType)
    {
        this.vars[name] = value;
        if (declaredType != null)
            this.varTypes[name] = declaredType;
        else
            this.varTypes.Remove(name);
        return this;
    }

    /// <summary>Get the variables bound so far.</summary>
    public IReadOnlyList<KeyValuePair<XdmQName, XdmSequence>> AllVariables => this.vars.ToList();


    private static ItemType GetStaticItemType(IXdmItem item)
    {
        if (item is IXdmNode node)
        {
            var kind = (node.Kind) switch
            {
                XdmNodeKind.Document => NodeTestKind.Document,
                    XdmNodeKind.Element => NodeTestKind.Element,
                    XdmNodeKind.Attribute => NodeTestKind.Attribute,
                    XdmNodeKind.Text => NodeTestKind.Text,
                    XdmNodeKind.Comment => NodeTestKind.Comment,
                    XdmNodeKind.ProcessingInstruction => NodeTestKind.ProcessingInstruction,
                    XdmNodeKind.Namespace => NodeTestKind.NamespaceNode,
                    _ => throw new InvalidOperationException("Unknown node kind " + node.Kind),
            };
            return ItemType.Node(NodeTest.OfKind(kind));
        }
        if (item is XdmAtomic atomic)
            return ItemType.Atomic(atomic.Type);
        return ItemType.Item;
    }


    private static SeqType GetStaticType(XdmSequence value)
    {
        if (value.IsEmpty)
            return SeqType.EmptySequence;
        ItemType? common = null;
        foreach (var item in value)
        {
            var type = GetStaticItemType(item);
            if (common == null)
                common = type;
            else
                if (!common.Equals(type))
                    common = ItemType.Item;
        }
        return SeqType.Of(common!, value.IsSingleton ? Occurrence.One : Occurrence.OneOrMore);
    }


    private StaticContext CreateStaticContext()
    {
        var @static = new StaticContext();
        foreach (var entry in this.namespaces)
            @static.DeclareNamespace(entry.Key, entry.Value);
        if (this.defaultElementNamespace != null)
            @static.SetDefaultElementNamespace(this.defaultElementNamespace);
        @static.SetBaseUri(this.baseUri);
        if (this.defaultCollation != null)
            @static.SetDefaultCollation(this.defaultCollation);
        @static.SetXPath10Compatibility(this.xPath10Compatibility);
        @static.SetStaticTyping(this.staticTyping);
        @static.SetSchemaSet(this.schemaSet);
        if (this.xmlVersion != null)
            @static.SetXmlVersion(this.xmlVersion.Value);
        if (this.xsdVersion != null)
            @static.SetXsdVersion(this.xsdVersion.Value);
        if (this.defaultDecimalFormat != null)
            @static.SetDefaultDecimalFormat(this.defaultDecimalFormat);
        foreach (var entry in this.decimalFormats)
            @static.AddDecimalFormat(entry.Key, entry.Value);
        return @static;
    }

    /// <summary>
    /// Parse a SequenceType under the configured namespaces, default element
    /// namespace and schema set.
    /// </summary>
    public SeqType ParseSequenceType(string type)
    {
        return XPathParser.ParseSequenceType(type, CreateStaticContext());
    }

    private SeqType GetVariableStaticType(XdmQName name, XdmSequence value)
    {
        // A declared type wins over the narrower type of the value: an empty
        // value would otherwise make $x an XPST0005
        var declared = this.varTypes.GetValueOrDefault(name);
        return declared != null ? declared : GetStaticType(value);
    }

    /// <summary>
    /// Compile and evaluate an expression under the configured environment. A
    /// new StaticContext gets the namespaces, the default element
    /// namespace, the static base URI, the default collation, XPath 1.0
    /// compatibility mode, static typing, the schema set, the XML and XSD
    /// versions, the decimal formats and a declaration of every configured and
    /// extra variable (under static typing with its declared type if it has one,
    /// else the type of its value). The dynamic context gets the run's current
    /// date/time, the default language, the resource resolver, the context item
    /// as a singleton focus (position and size 1) if one is set, and the
    /// variable values; an extra variable with the same name as a configured one
    /// wins. Unset optional settings leave the engine's defaults.
    /// </summary>
    public XdmSequence Evaluate(string expr, Dictionary<XdmQName, XdmSequence> extraVars)
    {
        var @static = CreateStaticContext();
        // With static typing the host declares the types of what it supplies
        if (this.staticTyping && this.contextItem != null)
            @static.SetContextItemStaticType(GetStaticItemType(this.contextItem));
        foreach (var entry in this.vars)
            @static.DeclareVariable(entry.Key, this.staticTyping ? GetVariableStaticType(entry.Key, entry.Value) : null);
        foreach (var entry in extraVars)
            @static.DeclareVariable(entry.Key, this.staticTyping ? GetStaticType(entry.Value) : null);

        var compiled = XPathCompiler.Compile(expr, @static);
        var ctx = compiled.CreateDynamicContext();
        ctx.SetCurrentDateTime(this.now);
        if (this.defaultLanguage != null)
            ctx.SetDefaultLanguage(this.defaultLanguage);
        if (this.resolver != null)
            ctx.SetResourceResolver(this.resolver);
        ctx.SetParseXmlEntityResolver(this.parseXmlEntityResolver);
        if (this.contextItem != null)
            ctx = ctx.WithFocus(this.contextItem, 1, 1);
        foreach (var entry in this.vars)
            ctx = ctx.WithVariable(entry.Key, entry.Value);
        foreach (var entry in extraVars)
            ctx = ctx.WithVariable(entry.Key, entry.Value);
        return compiled.Evaluate(ctx);
    }
}
