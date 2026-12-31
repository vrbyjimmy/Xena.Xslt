// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using Xena.XPath;
using Xena.XPath.Context;
using Xena.Xslt.Tests.Conformance;
using static Xena.Xslt.Tests.Conformance.QT3.JUnitAssert;

namespace Xena.Xslt.Tests.ConformanceTests;

/// <summary>Tests of <see cref="XSLT30ResourceResolver"/>.</summary>
[TestClass]
public sealed class XSLT30ResourceResolverTest
{
    [TestMethod]
    public void TestCollectionMembers()
    {
        var dir = Directory.CreateTempSubdirectory("xena-xslt30-resolver").FullName;
        try
        {
            File.WriteAllText(Path.Combine(dir, "a.xml"), "<a/>");
            File.WriteAllText(Path.Combine(dir, "b.xml"), "<b/>");
            var resolver = new XSLT30ResourceResolver(null, dir, new XSLT30DocumentCache());
            var uri = new Uri(dir + "/").AbsoluteUri + "?select=*.xml";
            AssertEquals(2, resolver.ResolveCollection(ResourceUri.Of(uri))!.Count);

            // A member that does not parse is an error, never left out silently
            File.WriteAllText(Path.Combine(dir, "c.xml"), "<c>");
            var resolver2 = new XSLT30ResourceResolver(null, dir, new XSLT30DocumentCache());
            var ex = Assert.ThrowsExactly<XPathException>(() => resolver2.ResolveCollection(ResourceUri.Of(uri)));
            AssertEquals("FODC0002", ex.Code);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }
}
