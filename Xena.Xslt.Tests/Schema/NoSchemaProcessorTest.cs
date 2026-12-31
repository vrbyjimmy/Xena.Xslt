// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using System.Reflection;
using System.Runtime.Loader;

namespace Xena.Xslt.Tests.Schema;

/// <summary>
/// The processor in an application without Xena.Xsd: Xena.Xslt and Xena.XPath are loaded once more, into a context that does not find
/// Xena.Xsd. The types of that context are not those of the tests, so they are used by reflection.
/// </summary>
[TestClass]
public sealed class NoSchemaProcessorTest
{
    private const string Start = "<xsl:stylesheet version='3.0' xmlns:xsl='http://www.w3.org/1999/XSL/Transform'><xsl:output method='text'/>";
    private const string End = "</xsl:stylesheet>";

    private readonly Assembly xslt = new WithoutXsd().LoadFromAssemblyPath(typeof(XsltCompiler).Assembly.Location);

    [TestMethod]
    public void TransformsAsABasicProcessor() =>
        Assert.AreEqual("no 3 false", this.Run("<xsl:template name='xsl:initial-template'><xsl:value-of select=\"system-property('xsl:is-schema-aware'), 1 + 2, element-available('xsl:import-schema')\"/></xsl:template>", false));

    [TestMethod]
    public void RejectsTheSchemaAwareConstructs()
    {
        Assert.AreEqual("XTSE1650", this.ErrorCode("<xsl:import-schema namespace='urn:x'/><xsl:template name='xsl:initial-template'/>"));
        Assert.AreEqual("XTSE1660", this.ErrorCode("<xsl:template name='xsl:initial-template'><e xsl:validation='strict'/></xsl:template>"));
    }

    [TestMethod]
    public void ClaimingSchemaAwarenessFailsClearly()
    {
        var error = Assert.ThrowsExactly<InvalidOperationException>(() => this.Run("<xsl:template name='xsl:initial-template'/>", true));
        Assert.Contains("Xena.Xsd", error.Message);
    }

    private string ErrorCode(string body)
    {
        var error = Assert.Throws<Exception>(() => this.Run(body, false));
        return (string)error.GetType().GetProperty("Code")!.GetValue(error)!;
    }

    private string Run(string body, bool schemaAware)
    {
        dynamic options = this.Create(nameof(XsltCompileOptions));
        options.SetSchemaAware(schemaAware);
        var compile = this.xslt.GetType(typeof(XsltCompiler).FullName!)!.GetMethod(nameof(XsltCompiler.Compile), [typeof(string), (Type)options.GetType()])!;
        var executable = compile.Invoke(null, BindingFlags.DoNotWrapExceptions, null, [Start + body + End, options], null)!;
        var request = this.Create(nameof(XsltTransformRequest));
        var transform = this.xslt.GetType(typeof(IXsltExecutable).FullName!)!.GetMethod(nameof(IXsltExecutable.Transform), [request.GetType()])!;
        var result = transform.Invoke(executable, BindingFlags.DoNotWrapExceptions, null, [request], null)!;
        return (string)result.GetType().GetProperty(nameof(XsltTransformResult.PrincipalSerialized))!.GetValue(result)!;
    }

    private object Create(string type) => Activator.CreateInstance(this.xslt.GetType("Xena.Xslt." + type)!)!;

    private sealed class WithoutXsd : AssemblyLoadContext
    {
        protected override Assembly? Load(AssemblyName assemblyName) => assemblyName.Name switch
        {
            "Xena.Xsd" => throw new FileNotFoundException("Not in this application", "Xena.Xsd"),
            "Xena.XPath" => this.LoadFromAssemblyPath(typeof(Xena.XPath.XPathException).Assembly.Location),
            _ => null,
        };
    }
}
