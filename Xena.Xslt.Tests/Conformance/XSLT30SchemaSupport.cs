// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using System.Collections.Concurrent;
using Xena.XPath;
using Xena.XPath.Xdm;
using Xena.XPath.Xdm.Schema;
using Xena.Xslt;
using Xena.Xslt.Schema;

namespace Xena.Xslt.Tests.Conformance;

/// <summary>
/// The schema-aware part of the XSLT30 harness (<code>-Dxslt30.schemaAware=true</code>),
/// a port of the schema handling of go-xslt's harness: the schemas of an
/// environment are offered to xsl:import-schema, and sources are validated as
/// the catalog asks (<code>&lt;source validation="strict|lax"&gt;</code>, or
/// lax for an environment with a <code>source-reference</code> schema).
/// </summary>
public sealed class XSLT30SchemaSupport
{
    private static readonly ConcurrentDictionary<ArrayKey, Wrapper<IXdmSchemaSet>> Cache = new();

    private static readonly XSLT30SchemaSupport Instance = new XSLT30SchemaSupport();

    private XSLT30SchemaSupport()
    {}


    private static List<string> GetEntrySchemaFiles(XSLT30Environment env)
    {
        List<string> ret = new();
        foreach (var schema in env.Schemas)
            if (!schema.File .IsEmpty && !"secondary".Equals(schema.Role))
                ret.Add(XSLT30ResourceResolver.GetAbsolutePath(env.BaseDir, schema.File));
        return ret;
    }

    /// <summary>Get the schema documents offered to xsl:import-schema.</summary>
    public static List<XsltCompileOptions.HostSchema> GetHostSchemas(XSLT30Environment? env, string suiteDir)
    {
        List<XsltCompileOptions.HostSchema> ret = new();
        if (env != null)
            foreach (var schema in env.Schemas)
                if (!schema.File .IsEmpty && !"secondary".Equals(schema.Role))
                    ret.Add(new XsltCompileOptions.HostSchema(null, XSLT30ResourceResolver.GetFileUri(XSLT30ResourceResolver.GetAbsolutePath(env.BaseDir, schema.File))));
        string json = PathOps.Resolve(suiteDir, "tests/fn/json-to-xml/schema-for-json.xsd").FullPath();
        if (File.Exists(json))
            ret.Add(new XsltCompileOptions.HostSchema(XdmConstants.NsFn, XSLT30ResourceResolver.GetFileUri(json)));
        return ret;
    }

    /// <summary>Compile the schema documents together into one schema set.</summary>
    private static Wrapper<IXdmSchemaSet> CompileImpl(IReadOnlyList<string> files)
    {
        List<XdmSchemaSource> sources = new();
        foreach (var file in files)
            sources.Add(new XdmSchemaSource(XSLT30ResourceResolver.GetFileUri(file), null));
        try
        {
            var ret = new Wrapper<IXdmSchemaSet>();
            ret.Set(XdmSchemaSupport.Compile(sources));
            return ret;
        }
        catch (XdmSchemaException)
        {
            return new Wrapper<IXdmSchemaSet>();
        }
    }


    private static IXdmSchemaSet? GetSchemaSet(List<string> files)
    {
        return Cache.GetOrAdd(new ArrayKey([.. files]), _ => CompileImpl(files)).Get();
    }

    private static bool Declares(IXdmSchemaSet? set, IXdmNode root)
    {
        return set != null && set.GetElementDeclaration(root.Name!) != null;
    }

    /// <summary>
    /// The schema to validate a source against: the stylesheet's own schema if it
    /// declares the document element (then annotations and the types the
    /// stylesheet names are the same components), else the environment's.
    /// </summary>
    private static IXdmSchemaSet? ChooseSchema(IXsltExecutable executable, XSLT30Environment? env, IXdmNode root)
    {
        IXdmSchemaSet? own = executable.SchemaSet;
        if (Declares(own, root))
            return own;
        if (env != null)
        {
            List<string> files = GetEntrySchemaFiles(env);
            if (files.IsNotEmpty)
            {
                IXdmSchemaSet? host = GetSchemaSet(files);
                if (host != null && (files.Count == 1 || Declares(host, root)))
                    return host;
                // Each document on its own (their relative imports resolve then)
                foreach (var file in files)
                {
                    var one = GetSchemaSet([file]);
                    if (Declares(one, root))
                        return one;
                }
            }
        }
        return own;
    }

    /// <summary>Get the validation mode of a source.</summary>
    public static string? GetValidationMode(XSLT30Environment? env, XSLT30Environment. Source source)
    {
        string mode = source.Validation .JavaTrim();
        if ("strict".Equals(mode) || "lax".Equals(mode))
            return mode;
        if (mode.IsEmpty && env != null)
            foreach (var schema in env.Schemas)
                if (!schema.File .IsEmpty && "source-reference".Equals(schema.Role))
                    return "lax";
        return null;
    }

    /// <summary>Validate a source document in place (it must be a fresh tree).</summary>
    public static void ValidateSource(IXdmNode doc, string mode, IXsltExecutable executable, XSLT30Environment? env)
    {
        IXdmNode? root = null;
        foreach (var child in doc.GetAllChildren())
            if (child.IsElement)
                root = child;
        if (root == null)
            return;
        IXdmSchemaSet? schema = ChooseSchema(executable, env, root);
        if (schema == null)
            return;
        bool strict = "strict".Equals(mode);
        if (!Declares(schema, root) && root.GetAttribute(XdmConstants.NsXsi, "type") == null)
        {
            if (strict)
                throw new XPathException("XTTE1512", "The source document element " +
                    root.Name! .EQName +
                    " has no top-level declaration in the schema");
            return;
        }
        try
        {
            schema.ValidateElement(root, null, true);
        }
        catch (XdmValidationException ex)
        {
            throw new XPathException(strict ? "XTTE1510" : "XTTE1515", "The source document is not valid: " + ex.Message);
        }
        if (executable.IsStripInputTypeAnnotations)
            ValidationRequest.StripAnnotations(doc);
    }
}
