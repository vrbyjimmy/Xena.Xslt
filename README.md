[![License: Apache 2.0](https://img.shields.io/badge/license-Apache--2.0-blue)](https://www.apache.org/licenses/LICENSE-2.0) [![NuGet: Xena.Xslt](https://img.shields.io/nuget/v/Xena.Xslt?label=Xena.Xslt)](https://www.nuget.org/packages/Xena.Xslt)

# Xena.Xslt

**A native C# XSLT 3.0 processor for .NET, built on the XPath 3.1 engine [Xena.XPath](https://github.com/vrbyjimmy/Xena.XPath).**

.NET's built-in `XslCompiledTransform` stops at XSLT 1.0 and XPath 1.0. Xena.Xslt runs the stylesheets of today: XSLT 3.0 with the whole XPath 3.1 language, maps, arrays and JSON, grouping, merging, accumulators, iteration, packages and dynamic evaluation. It is pure managed code; its only dependency is Xena.XPath.

---

## Key features

*   **XSLT 3.0:** template rules and modes (`xsl:mode`, `on-no-match`, `xsl:next-match`, `xsl:apply-imports`), named templates and stylesheet functions (with `cache` and `new-each-time`), `xsl:for-each-group`, `xsl:merge`, `xsl:iterate`, `xsl:try`/`xsl:catch`, accumulators, `xsl:analyze-string`, `xsl:number`, keys, `xsl:evaluate`, `xsl:result-document` (several results), `xsl:map` and `xsl:array`, `xsl:fork`, text value templates, static parameters and `use-when`, shadow attributes, character maps.
*   **Streaming:** with the streaming claim, `xsl:source-document`, streamable modes, `xsl:merge` and accumulators read documents larger than memory record by record, checked against the streamability rules (see [Streaming](#streaming)).
*   **Packages:** `xsl:package`, `xsl:use-package`, visibility, overriding, `xsl:expose` and `xsl:accept`.
*   **XPath 3.1 and its functions,** plus the XSLT functions (`current-group()`, `accumulator-before()`, `format-date()`, `json-to-xml()`, `xml-to-json()`, `fn:transform()` and the others).
*   **Serialization:** `xml`, `html` (HTML5), `xhtml`, `text`, `json` and `adaptive`, with `xsl:output` and character maps; or the result tree or sequence itself.
*   **XSLT 1.0 stylesheets** run with backwards compatible behaviour (XSLT 3.0 section 3.9), and the EXSLT Common functions `exsl:node-set` and `exsl:object-type` are there.
*   **Checked against the W3C suite:** the xslt30-test conformance suite is part of the tests, see [Conformance](#conformance).
*   **Compile once, run many times:** an `IXsltExecutable` is immutable and can be used from several threads at once.
*   **Safe by default:** documents, text and collections are read only through a resolver you set, and external entities only when you allow them. Exceptions: `xsl:include`, `xsl:import` and packages given only by a location are read from local files, as are the schema documents of `xsl:import-schema` when schema-awareness is on (switch that off with `SetReadLocalSchemaFiles(false)`); with external entities allowed, `XmlUrlResolver` may also fetch http(s) URIs. For stylesheets you do not trust, set `SetMaxSteps`, `SetMaxDepth` and `SetInterrupt` on the request; a recursion too deep for the stack of the thread fails with XPDY0130 instead of ending the process.
*   **Diagnostics:** messages (`xsl:message`, `xsl:assert`) and compile warnings go to listeners you set; a trace listener sees templates, functions, instructions and variables; `Explain()` shows how a stylesheet was compiled.

---

## Installation

Xena.Xslt needs .NET 11.

```bash
dotnet add package Xena.Xslt
```

## Quick start

```csharp
using Xena.Xslt;
using Xena.XPath.Value;
using Xena.XPath.Xdm;

var stylesheet = XsltCompiler.Compile("""
    <xsl:stylesheet version="3.0" xmlns:xsl="http://www.w3.org/1999/XSL/Transform">
      <xsl:output method="xml" omit-xml-declaration="yes"/>
      <xsl:template match="/orders">
        <big>
          <xsl:for-each select="order[total > 100]">
            <xsl:sort select="total" data-type="number" order="descending"/>
            <id><xsl:value-of select="@id"/></id>
          </xsl:for-each>
        </big>
      </xsl:template>
    </xsl:stylesheet>
    """, new XsltCompileOptions());

var document = XdmParser.Parse(
    "<orders><order id='1'><total>40</total></order><order id='2'><total>120</total></order></orders>");

var result = stylesheet.Transform(new XsltTransformRequest()
    .SetGlobalContextItem(document)
    .SetInitialMatchSelection(XdmSequence.Of(document)));

Console.WriteLine(result.PrincipalSerialized); // <big><id>2</id></big>
```

`XdmParser.Parse` (of Xena.XPath) takes a string, a `Stream`, an `XmlReader` or an `XDocument`. `Transform` can also write the result to a `Stream`, a `TextWriter` or an `XmlWriter` instead of returning it.

### Parameters and the initial template

```csharp
var stylesheet = XsltCompiler.Compile("""
    <xsl:stylesheet version="3.0" xmlns:xsl="http://www.w3.org/1999/XSL/Transform">
      <xsl:param name="name" as="xs:string" xmlns:xs="http://www.w3.org/2001/XMLSchema"/>
      <xsl:output method="text"/>
      <xsl:template name="xsl:initial-template">Hello, <xsl:value-of select="$name"/>!</xsl:template>
    </xsl:stylesheet>
    """, new XsltCompileOptions());

var request = new XsltTransformRequest()
    .SetInitialTemplate(new XdmQName("http://www.w3.org/1999/XSL/Transform", "initial-template"));
request.Params()[new XdmQName("name")] = XdmSequence.Of(XdmAtomic.String("world"));

Console.WriteLine(stylesheet.Transform(request).PrincipalSerialized); // Hello, world!
```

`SetInitialMode` and `SetInitialFunction` (with `FunctionArgs()`) start the transformation in a mode or at a public function.

### Documents, `xsl:include` and several results

A stylesheet reads other files (`xsl:include`, `xsl:import`, `document()`, `doc()`, `unparsed-text()`, `collection()`) only through an `IResourceResolver` of Xena.XPath, given by `XsltCompileOptions.SetResolver` for the compilation and by `XsltTransformRequest.SetResolver` for the transformation; `SetBaseUri` gives the stylesheet its base URI. `FileResourceResolver` reads local `file:` URIs: `new XsltTransformRequest().SetResolver(FileResourceResolver.Instance)` lets a trusted stylesheet read the files next to it. The results of `xsl:result-document` are in `SecondaryResults`, each with its `Href`, relative to `SetBaseOutputUri`; nothing is written to disk.

### Errors

A static error of the stylesheet is an `XsltException` with the code of the specification (`Code`, for example `XTSE0010`) and the module, line and column where it was found. A dynamic error is an `XPathException` (an `XsltException` where the position is known), also with its code; `xsl:message terminate="yes"` raises `XTMM9000` unless the stylesheet gives another code.

---

## Schema-awareness

A schema-aware stylesheet (`xsl:import-schema`, `validation` and `type` attributes, typed source documents) needs a schema processor: [Xena.Xsd](https://github.com/vrbyjimmy/Xena.Xsd), the XML Schema 1.0 and 1.1 validator. Add its package and set `XsltCompileOptions.SetSchemaAware(true)`; Xena.Xslt finds it by name when its assembly is present. Without it, a basic XSLT processor rejects schema-aware constructs as the specification asks.

```csharp
var stylesheet = XsltCompiler.Compile("""
    <xsl:stylesheet version="3.0" xmlns:xsl="http://www.w3.org/1999/XSL/Transform">
      <xsl:import-schema>
        <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema">
          <xs:element name="total" type="xs:decimal"/>
        </xs:schema>
      </xsl:import-schema>
      <xsl:output method="xml" omit-xml-declaration="yes"/>
      <xsl:template name="xsl:initial-template">
        <total xsl:validation="strict">12.50</total>
      </xsl:template>
    </xsl:stylesheet>
    """, new XsltCompileOptions().SetSchemaAware(true));

Console.WriteLine(stylesheet.Transform(new XsltTransformRequest()).PrincipalSerialized); // <total>12.50</total>
```

An element that is not valid (`<total>much</total>`) raises `XTTE1510`. Schemas can also be given by the application: `XsltCompileOptions.HostSchemas()` lists schema documents by namespace. They are used for an `xsl:import-schema` that gives no usable location, and for validating elements and attributes that the imported schemas do not declare.

## Streaming

Xena.Xslt claims streaming (XSLT 3.0 section 19) when `XsltCompileOptions.SetStreamingClaim(true)` is set: `xsl:source-document streamable="yes"`, streamable modes, `xsl:merge-source streamable="yes"` and streamable accumulators then read their document as a stream, record by record, so a document much larger than memory can be transformed. `xsl:for-each`, `xsl:apply-templates`, `xsl:copy-of`, `xsl:iterate`, `xsl:for-each-group`, `xsl:fork`, `xsl:merge`, accumulators and `fn:snapshot` run streamed; the memory used is that of one record (plus what the stylesheet keeps, such as an open group).

```csharp
using Xena.Xslt;

var stylesheet = XsltCompiler.Compile("""
    <xsl:stylesheet version="3.0" xmlns:xsl="http://www.w3.org/1999/XSL/Transform">
      <xsl:output method="text"/>
      <xsl:template name="xsl:initial-template">
        <xsl:source-document streamable="yes" href="invoices.xml">
          <xsl:iterate select="Invoices/Invoice">
            <xsl:param name="total" select="0"/>
            <xsl:on-completion><xsl:value-of select="$total"/></xsl:on-completion>
            <xsl:next-iteration><xsl:with-param name="total" select="$total + Total"/></xsl:next-iteration>
          </xsl:iterate>
        </xsl:source-document>
      </xsl:template>
    </xsl:stylesheet>
    """, new XsltCompileOptions().SetStreamingClaim(true).SetBaseUri(new Uri(Path.GetFullPath("invoices.xml")).AbsoluteUri));

var result = stylesheet.Transform(new XsltTransformRequest().SetResolver(FileResourceResolver.Instance));
Console.WriteLine(result.PrincipalSerialized); // the sum of all totals
```

The stylesheet is checked against the streamability rules of section 19. With the claim alone, a construct that is not guaranteed streamable runs with the whole document in memory, with the same result; `SetEnforceStreamability(true)` makes `streamable="yes"` binding, so such a stylesheet is refused with XTSE3430. `IXsltExecutable.Explain()` shows which constructs stream and why the others do not. The principal source document can be streamed as well: give its URI with `XsltTransformRequest.SetStreamedSourceUri` (and no context item) to start a streamable initial mode. Documents are streamed through `IResourceResolver.OpenDocumentStream` (`FileResourceResolver` streams local files); a resolver that does not stream a document makes it read in full.

## Not supported

*   XInclude, and loading resources from the network in the tests.

## Conformance

The tests run the [W3C xslt30-test suite](https://github.com/w3c/xslt30-test) at a fixed commit, as a basic processor (no schema-awareness, no streaming claimed): **8,639 of the 8,647 applicable cases pass (99.9 %)**; 5,954 cases are skipped because they need a feature that is not claimed (schema-awareness, streaming, backwards compatibility, XQuery, ...). The whole suite runs in about 7 to 16 minutes on 4 cores.

Every change also runs the suite with more features claimed:

| Processor | Applicable cases | Pass | Failures and their reasons |
|---|---|---|---|
| Basic (the default) | 8,647 | 8,639 | [xslt30-accepted-failures.md](https://github.com/vrbyjimmy/Xena.Xslt/blob/main/Xena.Xslt.Tests/Conformance/xslt30-accepted-failures.md) |
| Schema-aware, with Xena.Xsd (`XSLT30_SCHEMA_AWARE=true`) | 9,310 | 9,299 | [xslt30-schema-aware-accepted-failures.md](https://github.com/vrbyjimmy/Xena.Xslt/blob/main/Xena.Xslt.Tests/Conformance/xslt30-schema-aware-accepted-failures.md) |
| Backwards compatible (`XSLT30_BACKWARDS=true`) | 8,762 | 8,751 | [xslt30-backwards-accepted-failures.md](https://github.com/vrbyjimmy/Xena.Xslt/blob/main/Xena.Xslt.Tests/Conformance/xslt30-backwards-accepted-failures.md) |
| Streaming (`XSLT30_STREAMING=true`) | 11,291 | 11,233 | [xslt30-streaming-accepted-failures.md](https://github.com/vrbyjimmy/Xena.Xslt/blob/main/Xena.Xslt.Tests/Conformance/xslt30-streaming-accepted-failures.md) |

A failure not listed there fails the build.

## Building

```bash
dotnet build -c Release
dotnet test -c Release
```

The Release build also creates the NuGet package in `Xena.Xslt/bin/Release`. The first test run downloads the xslt30-test suite into the local cache folder (set `QT3_CACHE` to choose the folder, or `XSLT30_DIR` to use your own copy); `XSLT30_ONLY` runs only the test sets whose name contains it. To build against a local checkout of Xena.XPath instead of its package, clone it to `external/Xena.XPath`.

## Origin and license

Xena.Xslt is licensed under the [Apache License 2.0](https://github.com/vrbyjimmy/Xena.Xslt/blob/main/LICENSE).

It is a .NET port of the XSLT processor of [phoxtrot](https://github.com/phax/phoxtrot) by Philip Helger, which is itself largely a Java port of [go-xslt](https://github.com/tim-riep/go-xslt) by Tim Riep. Thank you both. The full notices are in [NOTICE](https://github.com/vrbyjimmy/Xena.Xslt/blob/main/NOTICE).
