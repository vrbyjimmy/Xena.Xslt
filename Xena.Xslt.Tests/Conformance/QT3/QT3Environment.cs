// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
namespace Xena.Xslt.Tests.Conformance.QT3;

/// <summary>
/// A FOTS <c>&lt;environment&gt;</c>: either a reference to a named one
/// (only .getRef() set) or a full declaration (catalog level, test-set
/// level or inline in a test case).
/// </summary>
public sealed class QT3Environment
{
    /// <summary>
    /// A <c>&lt;source&gt;</c>: role "." is the context item, "$name" a
    /// variable, no role a document only reachable through its URI.
    /// </summary>
    public sealed record Source(string Role, string File, string Uri, string Validation)
    {}

    /// <summary>A <c>&lt;resource&gt;</c> for fn:unparsed-text and friends.</summary>
    public sealed record Resource(string File, string Uri, string Encoding, string MediaType)
    {}

    /// <summary>
    /// A <c>&lt;namespace prefix="..." uri="..."/&gt;</c>; an empty prefix
    /// is the default element namespace.
    /// </summary>
    public sealed record Namespace(string Prefix, string Uri)
    {}

    /// <summary>An external variable <c>&lt;param&gt;</c>.</summary>
    public sealed record Param(string Name, string NamespaceUri, string Select, string As, string Declared)
    {}

    /// <summary>A <c>&lt;schema&gt;</c> declaration.</summary>
    public sealed record Schema(string Uri, string File)
    {}

    /// <summary>
    /// A <c>&lt;collection uri="..."&gt;</c> with its member sources; an
    /// empty URI is the default collection.
    /// </summary>
    public sealed record Collection(string Uri, List<Source> Sources)
    {}

    /// <summary>A <c>&lt;collation uri="..." default="..."/&gt;</c>.</summary>
    public sealed record Collation(string Uri, bool IsDefault)
    {}

    /// <summary>
    /// A <c>&lt;decimal-format&gt;</c>, recorded with all its attributes
    /// (including namespace declarations on the element itself).
    /// </summary>
    public sealed record DecimalFormat(OrderedDictionary<string, string> Attributes)
    {}

    private readonly string name;
    private readonly string @ref;
    private readonly string baseDir;
    private readonly List<Source> sources = new();
    private readonly List<Resource> resources = new();
    private readonly List<Namespace> namespaces = new();
    private readonly List<Param> @params = new();
    private readonly List<Schema> schemas = new();
    private readonly List<Collection> collections = new();
    private readonly List<Collation> collations = new();
    private readonly List<DecimalFormat> decimalFormats = new();
    private string? staticBaseUri;
    private string? contextItemSelect;

    /// <summary>Create an environment.</summary>
    public QT3Environment(string name, string @ref, string baseDir)
    {
        this.name = name;
        this.@ref = @ref;
        this.baseDir = baseDir;
    }

    /// <summary>Get the environment name.</summary>
    public string Name => this.name;

    /// <summary>Get the referenced environment name.</summary>
    public string Ref => this.@ref;

    /// <summary>Check whether this is only a reference to a named environment.</summary>
    public bool IsReference => this.@ref.Length != 0;

    /// <summary>Get the base directory.</summary>
    public string BaseDir => this.baseDir;

    /// <summary>Get the sources.</summary>
    public List<Source> AllSources => this.sources.ToList();

    /// <summary>Get the resources.</summary>
    public List<Resource> AllResources => this.resources.ToList();

    /// <summary>Get the namespaces.</summary>
    public List<Namespace> AllNamespaces => this.namespaces.ToList();

    /// <summary>Get the parameters.</summary>
    public List<Param> AllParams => this.@params.ToList();

    /// <summary>Get the schemas.</summary>
    public List<Schema> AllSchemas => this.schemas.ToList();

    /// <summary>Get the collections.</summary>
    public List<Collection> AllCollections => this.collections.ToList();

    /// <summary>Get the collations.</summary>
    public List<Collation> AllCollations => this.collations.ToList();

    /// <summary>Get the decimal formats.</summary>
    public List<DecimalFormat> AllDecimalFormats => this.decimalFormats.ToList();

    /// <summary>Get the explicit static base URI.</summary>
    public string? StaticBaseUri => this.staticBaseUri;

    /// <summary>Get the context item expression.</summary>
    public string? ContextItemSelect => this.contextItemSelect;

    internal void AddSource(Source source)
    {
        this.sources.Add(source);
    }

    internal void AddResource(Resource resource)
    {
        this.resources.Add(resource);
    }

    internal void AddNamespace(Namespace @namespace)
    {
        this.namespaces.Add(@namespace);
    }

    internal void AddParam(Param param)
    {
        this.@params.Add(param);
    }

    internal void AddSchema(Schema schema)
    {
        this.schemas.Add(schema);
    }

    internal void AddCollection(Collection collection)
    {
        this.collections.Add(collection);
    }

    internal void AddCollation(Collation collation)
    {
        this.collations.Add(collation);
    }

    internal void AddDecimalFormat(DecimalFormat decimalFormat)
    {
        this.decimalFormats.Add(decimalFormat);
    }

    internal void SetStaticBaseUri(string? staticBaseUri)
    {
        this.staticBaseUri = staticBaseUri!;
    }

    internal void SetContextItemSelect(string? contextItemSelect)
    {
        this.contextItemSelect = contextItemSelect;
    }

    public override string ToString()
    {
        return IsReference ? "environment ref=" + this.@ref : "environment " + this.name;
    }
}
