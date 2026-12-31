// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using System.Text;
using Xena.XPath;
using Xena.XPath.Xdm.Schema;

namespace Xena.Xslt.Tests.Schema;

/// <summary>
/// Schema-awareness (xsl:import-schema, validation of constructed nodes, schema type tests), with Xena.Xsd as schema processor.
/// </summary>
[TestClass]
public sealed class SchemaAwareTest
{
    private const string End = "</xsl:stylesheet>";

    private const string Sheet = "<xsl:stylesheet version='3.0' xmlns:xsl='http://www.w3.org/1999/XSL/Transform'" +
                " xmlns:xs='http://www.w3.org/2001/XMLSchema' xmlns:my='urn:my'>" +
                "<xsl:output method='text'/>";
    private const string Schema = "<xsl:import-schema><xs:schema targetNamespace='urn:my' elementFormDefault='qualified'>" +
                "<xs:element name='order' type='my:orderType'/>" +
                "<xs:element name='special' substitutionGroup='my:order'/>" +
                "<xs:complexType name='orderType'><xs:sequence>" +
                "<xs:element name='qty' type='my:size' maxOccurs='5'/>" +
                "</xs:sequence><xs:attribute name='sizes' type='my:sizes'/></xs:complexType>" +
                "<xs:simpleType name='size'><xs:restriction base='xs:positiveInteger'>" +
                "<xs:maxInclusive value='20'/></xs:restriction></xs:simpleType>" +
                "<xs:simpleType name='sizes'><xs:list itemType='my:size'/></xs:simpleType>" +
                "</xs:schema></xsl:import-schema>";

    private static string Run(string body, bool schemaAware)
    {
        var options = new XsltCompileOptions().SetSchemaAware(schemaAware);
        var request = new XsltTransformRequest();
        return XsltCompiler.Compile(Sheet + body + End, options).Transform(request).PrincipalSerialized;
    }

    private static string Template(string content)
    {
        return "<xsl:template name='xsl:initial-template'>" + content + "</xsl:template>";
    }

    private static string ErrorCode(string body)
    {
        return Assert.Throws<XPathException>(() => Run(body, true)).Code;
    }

    [TestMethod]
    public void Claim()
    {
        Assert.IsTrue(XdmSchemaSupport.IsAvailable);
        var body = Template("<xsl:value-of select=\"system-property('xsl:is-schema-aware'), element-available('xsl:import-schema')\"/>");
        Assert.AreEqual("yes true", Run(body, true));
        Assert.AreEqual("no false", Run(body, false));
        // A basic processor rejects xsl:import-schema
        Assert.AreEqual("XTSE1650", Assert.Throws<XPathException>(() => Run(Schema + Template("x"), false)).Code);
    }

    [TestMethod]
    public void ConstructedNodes()
    {
        var order = "<xsl:variable name='o' as='element()'><my:order xsl:validation='strict' sizes='3 4'>" +
            "<my:qty>7</my:qty></my:order></xsl:variable>";
        Assert.AreEqual("true true true 2 true",
            Run(Schema +
            Template(order +
                "<xsl:value-of select=\"$o instance of element(*, my:orderType), " +
                "$o instance of schema-element(my:order), " +
                "data($o/my:qty) instance of my:size, " +
                "count(data($o/@sizes)), " +
                "type-available('my:size')\"/>"),
            true));
        // Strict validation of an undeclared element, and of an invalid one
        Assert.AreEqual("XTTE1512", ErrorCode(Schema + Template("<foo xsl:validation='strict'/>")));
        Assert.AreEqual("XTTE1510", ErrorCode(Schema + Template("<my:order xsl:validation='strict'><my:qty>21</my:qty></my:order>")));
        // A type on xsl:attribute
        Assert.AreEqual("XTTE1540", ErrorCode(Schema + Template("<e><xsl:attribute name='a' type='xs:integer' select=\"'abc'\"/></e>")));
        // An unknown type
        Assert.AreEqual("XTSE1520", ErrorCode(Schema + Template("<e xsl:type='my:unknown'/>")));
        // The default strips annotations of copies
        Assert.AreEqual("false true",
            Run(Schema +
            Template(order +
                "<xsl:variable name='c' as='element()'><w><xsl:copy-of select='$o'/></w></xsl:variable>" +
                "<xsl:variable name='p' as='element()'><w xsl:validation='preserve'><xsl:copy-of select='$o' validation='preserve'/></w></xsl:variable>" +
                "<xsl:value-of select=\"$c/my:order instance of element(*, my:orderType), " +
                "$p/my:order instance of element(*, my:orderType)\"/>"),
            true));
    }

    [TestMethod]
    public void TwoInlineSchemasWithDifferentFormDefaults()
    {
        // Merged into one document: the local declarations of the second schema
        // keep their unqualified form
        var schemas = "<xsl:import-schema><xs:schema targetNamespace='urn:m' elementFormDefault='qualified'>" +
            "<xs:element name='a'><xs:complexType><xs:sequence><xs:element name='c'/></xs:sequence></xs:complexType></xs:element>" +
            "</xs:schema></xsl:import-schema>" +
            "<xsl:import-schema><xs:schema targetNamespace='urn:m'>" +
            "<xs:element name='b'><xs:complexType><xs:sequence><xs:element name='d'/></xs:sequence></xs:complexType></xs:element>" +
            "</xs:schema></xsl:import-schema>";
        Assert.AreEqual("2 ok",
            Run(schemas +
            Template("<xsl:variable name='v' as='element()+'>" +
                "<m:a xmlns:m='urn:m' xsl:validation='strict'><m:c/></m:a>" +
                "<m:b xmlns:m='urn:m' xsl:validation='strict'><d/></m:b>" +
                "</xsl:variable><xsl:value-of select=\"count($v), 'ok'\"/>"),
            true));
        Assert.AreEqual("XTTE1510",
            ErrorCode(schemas +
                Template("<xsl:variable name='v' as='element()+'>" +
                "<m:a xmlns:m='urn:m' xsl:validation='strict'><c/></m:a>" +
                "</xsl:variable><xsl:value-of select=\"count($v), 'ok'\"/>")));
        Assert.AreEqual("XTTE1510",
            ErrorCode(schemas +
                Template("<xsl:variable name='v' as='element()+'>" +
                "<m:b xmlns:m='urn:m' xsl:validation='strict'><m:d/></m:b>" +
                "</xsl:variable><xsl:value-of select=\"count($v), 'ok'\"/>")));
    }

    [TestMethod]
    public void MergedSchemaImportsFirst()
    {
        // The xs:import of the second inline schema must precede the
        // declarations of the first one in the merged document
        var schemas = "<xsl:import-schema><xs:schema targetNamespace='urn:o'><xs:element name='x'/></xs:schema></xsl:import-schema>" +
            "<xsl:import-schema><xs:schema targetNamespace='urn:m'><xs:element name='a'/></xs:schema></xsl:import-schema>" +
            "<xsl:import-schema><xs:schema targetNamespace='urn:m' xmlns:o='urn:o'><xs:import namespace='urn:o'/>" +
            "<xs:element name='b'><xs:complexType><xs:sequence><xs:element ref='o:x'/></xs:sequence></xs:complexType></xs:element>" +
            "</xs:schema></xsl:import-schema>";
        Assert.AreEqual("1 ok",
            Run(schemas +
            Template("<xsl:variable name='v' as='element()'>" +
                "<m:b xmlns:m='urn:m' xsl:validation='strict'><o:x xmlns:o='urn:o'/></m:b>" +
                "</xsl:variable><xsl:value-of select=\"count($v), 'ok'\"/>"),
            true));
    }

    [TestMethod]
    public void LaxWithoutDeclaration()
    {
        // The element itself is not known (xs:anyType), its declared children and
        // attributes are validated
        var schema = "<xsl:import-schema><xs:schema targetNamespace='urn:l'>" +
            "<xs:element name='n' type='xs:integer'/><xs:attribute name='at' type='xs:integer'/>" +
            "</xs:schema></xsl:import-schema>";
        Assert.AreEqual("false true true true",
            Run(schema +
            Template("<xsl:variable name='v' as='element()'><w xmlns:l='urn:l' l:at='3' xsl:validation='lax'><u><l:n>5</l:n></u></w></xsl:variable>" +
                "<xsl:value-of select=\"$v instance of element(*, xs:untyped), $v/u instance of element(*, xs:anyType), " +
                "data($v/u/*) instance of xs:integer, data($v/@*) instance of xs:integer\"/>"),
            true));
        Assert.AreEqual("XTTE1515",
            ErrorCode(schema +
                Template("<xsl:variable name='v' as='element()'><w xmlns:l='urn:l' xsl:validation='lax'><l:n>x</l:n></w></xsl:variable>" +
                "<xsl:value-of select='count($v)'/>")));
    }

    [TestMethod]
    public void Casts()
    {
        Assert.AreEqual("true false 2",
            Run(Schema +
            Template("<xsl:value-of select=\"my:size('7') instance of my:size, " +
                "'21' castable as my:size, " +
                "count(my:sizes('1 2'))\"/>"),
            true));
    }

    /// <summary>
    /// The typed value of an element follows the content type of its complex type (XDM 3.1 section
    /// 6.2.2): none for element-only content, also without children; the empty sequence for empty
    /// content (also a model written empty, XSD 1.1 section 3.4.2.3.3); the string value for mixed
    /// content. Ported from go-xslt (TestTypedValueByContentType, v0.5.2), Apache 2.0.
    /// </summary>
    [TestMethod]
    public void TypedValueByContentType()
    {
        var sheet = "<xsl:stylesheet version='3.0' xmlns:xsl='http://www.w3.org/1999/XSL/Transform'" +
            " xmlns:xs='http://www.w3.org/2001/XMLSchema'><xsl:output method='text'/>" +
            "<xsl:import-schema><xs:schema>" +
            "<xs:complexType name='only'><xs:sequence><xs:element name='i' type='xs:string' minOccurs='0'/></xs:sequence></xs:complexType>" +
            "<xs:complexType name='mixed' mixed='true'><xs:sequence><xs:element name='i' type='xs:string' minOccurs='0'/></xs:sequence></xs:complexType>" +
            "<xs:complexType name='empty'><xs:sequence/><xs:attribute name='a'/></xs:complexType>" +
            "<xs:complexType name='more'><xs:complexContent><xs:extension base='only'><xs:attribute name='a'/></xs:extension></xs:complexContent></xs:complexType>" +
            "<xs:element name='r'><xs:complexType><xs:sequence>" +
            "<xs:element name='only' type='only'/><xs:element name='only0' type='only'/>" +
            "<xs:element name='mixed' type='mixed'/><xs:element name='mixed0' type='mixed'/>" +
            "<xs:element name='empty' type='empty'/><xs:element name='more' type='more'/>" +
            "</xs:sequence></xs:complexType></xs:element>" +
            "</xs:schema></xsl:import-schema>" +
            "<xsl:template name='xsl:initial-template'>" +
            "<xsl:variable name='r' as='element(r)'><r xsl:validation='strict'><only><i>x</i></only><only0/>" +
            "<mixed><i>x</i></mixed><mixed0/><empty/><more><i>x</i></more></r></xsl:variable>" +
            "<xsl:for-each select=\"$r, $r/*, analyze-string('c','((c))')/*\">" +
            "<xsl:value-of select='local-name()'/>" +
            "<xsl:try><xsl:text>=</xsl:text><xsl:value-of select='count(data(.)), data(.) instance of xs:untypedAtomic'/>" +
            "<xsl:catch errors='*:FOTY0012'>none</xsl:catch></xsl:try><xsl:text>;</xsl:text>" +
            "</xsl:for-each></xsl:template></xsl:stylesheet>";
        var result = XsltCompiler.Compile(sheet, new XsltCompileOptions().SetSchemaAware(true))
                .Transform(new XsltTransformRequest())
                .PrincipalSerialized;
        Assert.AreEqual("rnone;onlynone;only0none;mixed=1 true;mixed0=1 true;empty=0 false;morenone;match=1 true;",
            result.Replace("=none", "none"));
    }

    /// <summary>The host schema in strict and lax validation of elements and attributes; one that does not compile counts as none.</summary>
    [TestMethod]
    [DataRow("<h:h xmlns:h='urn:host' xsl:validation='strict'>x</h:h>", true, "XTTE1510")]
    [DataRow("<h:h xmlns:h='urn:host' xsl:validation='lax'>5</h:h>", true, "true")]
    [DataRow("<h:h xmlns:h='urn:host' xsl:validation='lax'>x</h:h>", true, "XTTE1515")]
    [DataRow("<h:h xmlns:h='urn:host' xsl:validation='strict'>5</h:h>", false, "XTTE1512")]
    [DataRow("<xsl:attribute name='h:a' namespace='urn:host' xmlns:h='urn:host' validation='strict'>5</xsl:attribute>", true, "true")]
    [DataRow("<xsl:attribute name='h:a' namespace='urn:host' xmlns:h='urn:host' validation='strict'>x</xsl:attribute>", true, "XTTE1510")]
    [DataRow("<xsl:attribute name='h:a' namespace='urn:host' xmlns:h='urn:host' validation='strict'>5</xsl:attribute>", false, "XTTE1512")]
    public void HostSchemaOfElementsAndAttributes(string constructed, bool compiles, string expected)
    {
        var directory = Directory.CreateTempSubdirectory("xena-host-schema").FullName;
        try
        {
            var xsd = Path.Combine(directory, "host.xsd");
            File.WriteAllText(xsd, "<xs:schema xmlns:xs='http://www.w3.org/2001/XMLSchema' targetNamespace='urn:host'>" +
                "<xs:element name='h' type='" + (compiles ? "xs:integer" : "xs:unknown") + "'/><xs:attribute name='a' type='xs:integer'/></xs:schema>");
            var options = new XsltCompileOptions().SetSchemaAware(true);
            // No namespace: the one of the schema document
            options.HostSchemas().Add(new XsltCompileOptions.HostSchema(null, new Uri(xsd).AbsoluteUri));
            var executable = XsltCompiler.Compile(Sheet + Schema + Template("<xsl:variable name='v' as='node()'>" + constructed +
                "</xsl:variable><xsl:value-of select='data($v) instance of xs:integer'/>") + End, options);
            string actual;
            try
            {
                actual = executable.Transform(new XsltTransformRequest()).PrincipalSerialized;
            }
            catch (XPathException ex)
            {
                actual = ex.Code;
            }

            Assert.AreEqual(expected, actual);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [TestMethod]
    public void HostSchemaInValidation()
    {
        // XSLT 3.0 section 25.4.1.1: a declaration that the imported schemas lack
        // may be located from the namespace, here in the schema the host offers
        var directory = Directory.CreateTempSubdirectory("xena-host-schema").FullName;
        var xsd = Path.Combine(directory, "host.xsd");
        try
        {
            File.WriteAllText(xsd,
            "<xs:schema xmlns:xs='http://www.w3.org/2001/XMLSchema' targetNamespace='urn:host'>" +
                "<xs:element name='h' type='xs:integer'/></xs:schema>");
            var sheet = Sheet +
            Schema +
            Template("<xsl:variable name='v' as='element()'><h xmlns='urn:host' xsl:validation='strict'>5</h></xsl:variable>" +
                "<xsl:value-of select='data($v) instance of xs:integer'/>") +
            End;
            Assert.AreEqual("XTTE1512", ErrorCode(Schema + Template("<h xmlns='urn:host' xsl:validation='strict'>5</h>")));
            var options = new XsltCompileOptions().SetSchemaAware(true);
            options.HostSchemas().Add(new XsltCompileOptions.HostSchema("urn:host", new Uri(xsd).AbsoluteUri));
            Assert.AreEqual("true", XsltCompiler.Compile(sheet, options).Transform(new XsltTransformRequest()).PrincipalSerialized);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    /// <summary>
    /// The value index of the rule index (rules told apart by the value of an attribute or child
    /// element) leaves rules for typed attributes and children to their patterns: the typed value of
    /// a list is compared item by item, not as its string value.
    /// </summary>
    [TestMethod]
    public void RulesByValueOnTypedNodes()
    {
        var schema = "<xsl:import-schema><xs:schema targetNamespace='urn:t' xmlns:t='urn:t' elementFormDefault='qualified'>" +
            "<xs:simpleType name='strings'><xs:list itemType='xs:string'/></xs:simpleType>" +
            "<xs:element name='e'><xs:complexType><xs:sequence><xs:element name='n' type='t:strings'/>" +
            "</xs:sequence><xs:attribute name='k' type='t:strings'/></xs:complexType></xs:element>" +
            "</xs:schema></xsl:import-schema>";
        var main = "<xsl:template name='xsl:initial-template'><xsl:variable name='v' as='element()'>" +
            "<t:e xmlns:t='urn:t' k='2 1' xsl:validation='strict'><t:n>2 1</t:n></t:e></xsl:variable>" +
            "<xsl:apply-templates select='$v' mode='m'/><xsl:apply-templates select='$v' mode='p'/></xsl:template>";
        var rules = new StringBuilder();
        // Matched: the first and the third (the typed values are lists); not matched: the others (the
        // last one is an error for a list of two items)
        string[] conditions = [ "@k = '1'", "@k = '2 1'", "t:n = '1'", "t:n = ('2 1', '3')", "@k eq '1'"];
        for (var i = 0; i < conditions.Length; i++)
        {
            rules.Append("<xsl:template xmlns:t='urn:t' mode='m' priority='")
            .Append(10 - i)
            .Append("' match=\"t:e[")
            .Append(conditions[i])
            .Append("]\">m")
            .Append(i)
            .Append(";<xsl:next-match/></xsl:template>");
            rules.Append("<xsl:template xmlns:t='urn:t' mode='p' priority='")
            .Append(10 - i)
            .Append("' match=\"t:e[(")
            .Append(conditions[i])
            .Append(") or false()]\">p")
            .Append(i)
            .Append(";<xsl:next-match/></xsl:template>");
        }
        rules.Append("<xsl:template xmlns:t='urn:t' mode='m p' match='t:e'>none;</xsl:template>");
        Assert.AreEqual("m0;m2;none;p0;p2;none;", Run(schema + main + rules, true));
    }

    /// <summary>
    /// Keys with <code>use="@k"</code> and <code>use="t:n"</code> on typed nodes and lookups with a
    /// typed node: the typed values (lists) are the keys, not the string values that the direct path
    /// for untyped nodes reads.
    /// </summary>
    [TestMethod]
    public void KeysOnTypedNodes()
    {
        var schema = "<xsl:import-schema><xs:schema targetNamespace='urn:t' xmlns:t='urn:t' elementFormDefault='qualified'>" +
            "<xs:simpleType name='strings'><xs:list itemType='xs:string'/></xs:simpleType>" +
            "<xs:element name='e'><xs:complexType><xs:sequence><xs:element name='n' type='t:strings'/>" +
            "</xs:sequence><xs:attribute name='k' type='t:strings'/></xs:complexType></xs:element>" +
            "</xs:schema></xsl:import-schema>";
        var main = "<xsl:key name='a' match='t:e' use='@k' xmlns:t='urn:t'/>" +
            "<xsl:key name='c' match='t:e' use='t:n' xmlns:t='urn:t'/>" +
            "<xsl:template name='xsl:initial-template' xmlns:t='urn:t'><xsl:variable name='d'>" +
            "<t:e k='2 1' xsl:validation='strict'><t:n>2 1</t:n></t:e></xsl:variable>" +
            "<xsl:value-of select=\"count(key('a', '1', $d)), count(key('a', '2 1', $d)), count(key('c', '1', $d))," +
            " count(key('c', '2 1', $d)), count(key('a', $d/t:e/@k, $d)), count(key('c', $d/t:e/t:n, $d))\"/>" +
            "</xsl:template>";
        Assert.AreEqual("1 0 1 0 1 1", Run(schema + main, true));
    }

    /// <summary>
    /// <code>xsl:value-of</code> and attribute value templates of one node write the typed value of a
    /// typed node (canonical form), the string value of an untyped one.
    /// </summary>
    [TestMethod]
    public void ValueOfTypedAndUntypedNode()
    {
        var schema = "<xsl:import-schema><xs:schema targetNamespace='urn:t' xmlns:t='urn:t'>" +
            "<xs:element name='e'><xs:complexType><xs:attribute name='d' type='xs:decimal'/></xs:complexType></xs:element>" +
            "</xs:schema></xsl:import-schema>";
        var main = "<xsl:template name='xsl:initial-template' xmlns:t='urn:t'><xsl:variable name='d'>" +
            "<t:e d='01.50' xsl:validation='strict'/></xsl:variable><xsl:variable name='u'><e d='01.50'/></xsl:variable>" +
            "<xsl:value-of select='$d/t:e/@d'/>;<xsl:value-of select='$u/e/@d'/>;" +
            "<xsl:variable name='x'><x a='{$d/t:e/@d}' b='v{$d/t:e/@d}' c='{$u/e/@d}' f='v{$u/e/@d}'/></xsl:variable>" +
            "<xsl:value-of select='$x/x/@*' separator=','/></xsl:template>";
        Assert.AreEqual("1.5;01.50;1.5,v1.5,01.50,v01.50", Run(schema + main, true));
    }
}
