// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a.NET port of phoxtrot, Copyright 2026 Philip Helger.
using Xena.XPath.Xdm;

using Xena.Xslt.Tests.Conformance;
using static Xena.Xslt.Tests.Conformance.QT3.JUnitAssert;

namespace Xena.Xslt.Tests.ConformanceTests;

/// <summary>Test class for class XSLT30CatalogReader.</summary>
[TestClass]
public sealed class XSLT30CatalogReaderTest
{
    private static readonly string Dir = Path.GetFullPath("/tmp/set");

    private static readonly string TestSet = """
        <test-set xmlns="http://www.w3.org/2012/10/xslt-test-catalog"
        xmlns:xs="http://www.w3.org/2001/XMLSchema" name="demo">
        <dependencies>
        <spec value="XSLT20+"/>
        </dependencies>
        <environment name="env-a">
        <source role="." file="a.xml" streaming="true"/>
        <source uri="bib.xml" file="bib.xml" validation="strict"/>
        <source role="."><content><![CDATA[<doc><x/></doc>]]></content></source>
        <package file="lib.xsl" role="secondary" uri="http://lib" package-version="1.0"/>
        <schema uri="http://s" file="s.xsd" role="source-reference"/>
        <collection uri="http://coll">
        <source file="c1.xml"/>
        <source file="c2.xml"/>
        </collection>
        <resource uri="http://r/t.txt" file="t.txt" encoding="iso-8859-1"/>
        <param name="p" static="yes" select="'v'" as="xs:string"/>
        </environment>
        <test-case name="demo-001">
        <dependencies>
        <feature value="streaming" satisfied="false"/>
        <year_component_values value="support negative year"/>
        </dependencies>
        <environment ref="env-a"/>
        <test>
        <stylesheet file="demo-001.xsl"/>
        <stylesheet file="demo-lib.xsl" role="secondary"/>
        <initial-template xmlns:my="http://my" name="my:start">
        <param xmlns:my="http://my" name="my:b" tunnel="yes" select="999"/>
        </initial-template>
        <param name="g" select="12" as="xs:integer"/>
        <output file="out/result.xml" serialize="yes" result-var="r"/>
        </test>
        <result xmlns:h="http://www.w3.org/1999/xhtml">
        <any-of xmlns:q="http://q">
        <assert>/h:html/q:x</assert>
        <error code="XTDE0700"/>
        </any-of>
        </result>
        </test-case>
        <test-case name="demo-002">
        <test>
        <stylesheet file="demo-002.xsl"/>
        <initial-mode name="m" select="//item"/>
        <initial-function name="f:go" xmlns:f="urn:f">
        <param select="1"/>
        <param select="'two'"/>
        </initial-function>
        <context-item select="/doc"/>
        <output file="#absent"/>
        </test>
        <result>
        <assert-xml><![CDATA[<out/>]]></assert-xml>
        </result>
        </test-case>
        <test-case name="demo-003">
        <test>
        <initial-template name="unbound:t"/>
        </test>
        <result/>
        </test-case>
        </test-set>
        """;

    [TestMethod]
    public void TestTestSet()
    {
        XSLT30TestSet set = XSLT30CatalogReader.ReadTestSet(TestSet, Dir);
        AssertEquals("demo", set.Name);
        AssertNull(set.File);
        AssertEquals(Dir, set.Dir);
        AssertEquals(1, set.Dependencies.Count);
        AssertEquals(new XSLT30Dependency("spec", "XSLT20+", ""), set.Dependencies.FirstOrNull);
        AssertEquals(3, set.TestCases.Count);

        var env = set.Environments.Get("env-a")!;
        AssertNotNull(env);
        AssertFalse(env.IsReference);
        AssertFalse(env.CatalogLevel);
        AssertEquals(Dir, env.BaseDir);
        AssertEquals(3, env.Sources.Count);
        XSLT30Environment.Source src0 = env.Sources.Get(0);
        AssertEquals(".", src0.Role);
        AssertEquals("a.xml", src0.File);
        AssertEquals("true", src0.Streaming);
        AssertNull(src0.Content);
        AssertFalse(src0.DefinesStylesheet);
        AssertEquals("bib.xml", env.Sources.Get(1).Uri);
        AssertEquals("strict", env.Sources.Get(1).Validation);
        AssertEquals("<doc><x/></doc>", env.Sources.Get(2).Content);
        AssertEquals(1, env.Packages.Count);
        AssertTrue(env.Packages.FirstOrNull!.IsSecondary);
        AssertEquals("http://lib", env.Packages.FirstOrNull!.Uri);
        AssertEquals("1.0", env.Packages.FirstOrNull!.PackageVersion);
        AssertEquals(new XSLT30Environment.Schema("http://s", "s.xsd", "source-reference"), env.Schemas.FirstOrNull);
        AssertEquals("http://coll", env.Collections.FirstOrNull!.Uri);
        AssertEquals(2, env.Collections.FirstOrNull!.Sources.Count);
        AssertEquals("iso-8859-1", env.Resources.FirstOrNull!.Encoding);
        var envParam = env.Params.FirstOrNull!;
        AssertTrue(envParam.IsStatic);
        AssertEquals("xs:string", envParam.As);
        AssertEquals(new XdmQName("p"), envParam.Name);

        XSLT30TestCase case1 = set.TestCases.Get(0);
        AssertEquals("demo-001", case1.Name);
        AssertEquals(2, case1.Dependencies.Count);
        AssertTrue(case1.Dependencies.Get(0).IsNotSatisfied);
        AssertEquals("year_component_values", case1.Dependencies.Get(1).Type);
        AssertTrue(case1.Environment!.IsReference);
        AssertEquals("env-a", case1.Environment.Ref);

        XSLT30Invocation test1 = case1.Test;
        AssertEquals(2, test1.Stylesheets.Count);
        AssertFalse(test1.Stylesheets.Get(0).IsSecondary);
        AssertTrue(test1.Stylesheets.Get(1).IsSecondary);
        var template = test1.InitialTemplate!;
        AssertNotNull(template);
        AssertEquals(new XdmQName("http://my", "start"), template.Name);
        AssertFalse(template.IsNameUnresolved);
        var tunnel = template.Params.FirstOrNull!;
        AssertEquals(new XdmQName("http://my", "b"), tunnel.Name);
        AssertTrue(tunnel.Tunnel);
        AssertFalse(tunnel.IsStatic);
        AssertEquals("999", tunnel.Select);
        AssertNull(test1.InitialMode);
        AssertNull(test1.InitialFunction);
        AssertEquals("xs:integer", test1.Params.FirstOrNull!.As);
        AssertEquals(new XSLT30Invocation.OutputSpec("out/result.xml", "yes", "r", ""), test1.Output);

        // Namespaces of the assertion: test-set root, <result> and the wrapper
        var anyOf = case1.Result!;
        AssertEquals("any-of", anyOf.Kind);
        AssertEquals(2, anyOf.Children.Count);
        XSLT30Assertion assert = anyOf.Children.Get(0);
        AssertEquals("/h:html/q:x", assert.Value);
        AssertEquals("http://www.w3.org/1999/xhtml", assert.Namespaces.Get("h"));
        AssertEquals("http://q", assert.Namespaces.Get("q"));
        AssertEquals(XdmConstants.NsXs, assert.Namespaces.Get("xs"));
        // the catalog's default namespace is not an assertion namespace
        AssertFalse(assert.Namespaces.ContainsKey(""));
        AssertEquals("XTDE0700", anyOf.Children.Get(1).GetAttribute("code"));
        AssertEquals("", anyOf.Children.Get(1).GetAttribute("missing"));

        XSLT30Invocation test2 = set.TestCases.Get(1).Test;
        AssertNull(set.TestCases.Get(1).Environment);
        AssertEquals(new XdmQName("m"), test2.InitialMode!.Name);
        AssertEquals("//item", test2.InitialMode!.Select);
        AssertEquals(new XdmQName("urn:f", "go"), test2.InitialFunction!.Name);
        AssertEquals(2, test2.InitialFunction!.Params.Count);
        AssertNull(test2.InitialFunction!.Params.Get(0).Name);
        AssertEquals("'two'", test2.InitialFunction!.Params.Get(1).Select);
        AssertEquals("/doc", test2.ContextItemSelect);
        AssertEquals("#absent", test2.Output!.File);
        AssertEquals("<out/>", set.TestCases.Get(1).Result!.Value);

        XSLT30TestCase case3 = set.TestCases.Get(2);
        AssertTrue(case3.Test.InitialTemplate!.IsNameUnresolved);
        AssertTrue(case3.Test.Stylesheets.IsEmpty);
        AssertNull(case3.Result);
    }

    [TestMethod]
    public void TestCatalog()
    {
        var dir = Directory.CreateTempSubdirectory("xena-xslt30-catalog").FullName;
        var file = Path.Combine(dir, "catalog.xml");
        File.WriteAllText(file, """
            <catalog xmlns="http://www.w3.org/2012/10/xslt-test-catalog">
            <environment name="shared"><source role="." file="shared.xml"/></environment>
            <test-set name="as" file="tests/attr/as/_as-test-set.xml"/>
            <test-set name="avt" file="tests/attr/avt/_avt-test-set.xml"/>
            </catalog>
            """);
        var catalog = XSLT30CatalogReader.ReadCatalog(file);
        Directory.Delete(dir, true);
        AssertEquals(dir, catalog.RootDir);
        AssertEquals(2, catalog.TestSets.Count);
        AssertEquals(new XSLT30Catalog.TestSetRef("avt", "tests/attr/avt/_avt-test-set.xml"), catalog.TestSets.Get(1));
        AssertTrue(catalog.Environments.Get("shared")!.CatalogLevel);
    }

    [TestMethod]
    public void TestResolveName()
    {
        var ns = new OrderedDictionary<string, string> { ["a"] = "http://a" };
        AssertEquals(new XdmQName("local"), XSLT30CatalogReader.ResolveName("local", ns));
        AssertEquals(new XdmQName("http://a", "x"), XSLT30CatalogReader.ResolveName(" a:x ", ns));
        AssertEquals(new XdmQName("urn:e", "y"), XSLT30CatalogReader.ResolveName("Q{urn:e}y", ns));
        AssertEquals(new XdmQName(XdmConstants.NsXsl, "initial-template"), XSLT30CatalogReader.ResolveName("xsl:initial-template", ns));
        AssertNull(XSLT30CatalogReader.ResolveName("b:x", ns));
        AssertNull(XSLT30CatalogReader.ResolveName("", ns));
    }

    [TestMethod]
    public void TestAssertionDepthLimit()
    {
        int limit = XSLT30CatalogReader.MaxAssertionDepth;
        string set = "<test-set xmlns='http://www.w3.org/2012/10/xslt-test-catalog' name='t'>" +
            "<test-case name='c'><test/><result>{0}</result></test-case></test-set>";
        string allowed = string.Concat(Enumerable.Repeat("<all-of>", limit - 1)) + "<assert>true()</assert>" + string.Concat(Enumerable.Repeat("</all-of>", limit - 1));
        AssertNotNull(XSLT30CatalogReader.ReadTestSet(string.Format(set, allowed), ".").TestCases.Get(0).Result);
        string tooDeep = string.Concat(Enumerable.Repeat("<all-of>", limit)) + "<assert>true()</assert>" + string.Concat(Enumerable.Repeat("</all-of>", limit));
        var ex = Assert.ThrowsExactly<IOException>(() => XSLT30CatalogReader.ReadTestSet(string.Format(set, tooDeep), "."));
        AssertTrue(ex.Message.Contains("nested deeper", StringComparison.Ordinal));
    }
}
