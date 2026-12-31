// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using System.Collections.Concurrent;
using Xena.XPath.Xdm.Schema;

namespace Xena.Xslt.Schema;

/// <summary>
/// The schemas the host offers (<see cref="XsltCompileOptions.HostSchemas"/>) as a further source of declarations for strict and lax
/// validation. XSLT 3.0 section 25.4.1.1 guarantees only the in-scope schema components, and adds that "if additional schema
/// components are needed, they may be located in other ways, for example implicitly from knowledge of the namespace in which the
/// elements and attributes appear". A request whose element or attribute has no top-level declaration among the imported schemas takes
/// it from the host schema for its namespace, if there is one. The schema set of a namespace is compiled on first use and kept for all
/// runs of the stylesheet; a host schema that does not compile counts as none. Thread-safe.
/// </summary>
internal sealed class HostSchemaSets
{
    private readonly List<XsltCompileOptions.HostSchema> hostSchemas;
    private readonly ConcurrentDictionary<string, Lazy<IXdmSchemaSet?>> byNamespace = new(StringComparer.Ordinal);

    /// <summary>Initializes a new instance of the <see cref="HostSchemaSets"/> class.</summary>
    /// <param name="hostSchemas">The host schemas of the compilation, copied.</param>
    public HostSchemaSets(IEnumerable<XsltCompileOptions.HostSchema> hostSchemas) => this.hostSchemas = [.. hostSchemas];

    /// <summary>Gets the schema set of the host schema for a namespace.</summary>
    /// <param name="namespace">The namespace, "" for no namespace.</param>
    /// <returns>The compiled host schema, or <c>null</c> if the host offers none for the namespace or it does not compile.</returns>
    // PublicationOnly: an unexpected exception is not kept, the next run tries again
    public IXdmSchemaSet? GetSchemaSet(string @namespace) =>
        this.byNamespace.GetOrAdd(@namespace, ns => new Lazy<IXdmSchemaSet?>(() => this.Compile(ns), LazyThreadSafetyMode.PublicationOnly)).Value;

    private IXdmSchemaSet? Compile(string @namespace)
    {
        var source = SchemaImportCompiler.GetHostSchema(this.hostSchemas, @namespace);
        if (source == null)
            return null;
        try
        {
            // The host chose the schema, so the local files it references are read
            return XdmSchemaSupport.Compile([source], true);
        }
        catch (XdmSchemaException)
        {
            return null;
        }
    }
}
