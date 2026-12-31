// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
namespace Xena.Xslt.Tests.Conformance;

/// <summary>
/// Decides whether a test case applies to this processor, a port of Go's
/// <code>xsltSkip</code> in its default profile: a basic XSLT 3.0 processor
/// (XSLT 3.0 section 26) without the optional features streaming,
/// schema-awareness and backwards compatibility. Packages, higher-order
/// functions, serialization and dynamic evaluation (<code>xsl:evaluate</code>)
/// are claimed; a test for a processor <em>without</em> a claimed feature does
/// not apply. A run may additionally claim schema-awareness, streaming or
/// backwards compatibility, each in both directions.
/// <p>
/// The test-set dependencies are checked before the test-case ones, and within
/// one <code>&lt;dependencies&gt;</code> element the categories are checked in
/// the fixed order below, so the first reason found is the one Go reports.
/// </summary>
public sealed class XSLT30Dependencies
{
    /// <summary>
    /// Features not implemented: a test requiring one (satisfied other than
    /// "false") is skipped. <code>streaming</code> is supported in a run that
    /// claims it. <code>streaming-fallback</code> names a processor
    /// configuration, not a capability: a processor configured to fall back to
    /// non-streamed execution for a stylesheet found not streamable. A run that
    /// claims streaming configures the opposite (a <code>streamable="yes"</code>
    /// declaration is binding, see
    /// com.helger.phoxtrot.xslt.XsltCompileOptions.setEnforceStreamability(boolean)),
    /// and the two cannot hold at once: <code>streaming-fallback-005/006</code>
    /// run the stylesheets for which <code>merge-094/095</code> expect XTSE3430.
    /// So it stays unsupported in every run. <code>backwards_compatibility</code>
    /// is supported in a run that claims it.
    /// </summary>
    private static readonly HashSet<string> UnsupportedFeatures = new(StringComparer.Ordinal) { "streaming", "static_typing", "staticTyping", "backwards_compatibility", "advanced_uca_fallback", "streaming-fallback" };

    /// <summary>
    /// The four spellings of the schema-awareness feature: unsupported, unless
    /// the run claims schema-awareness; then they are supported in both
    /// directions (a case for a processor without it does not apply).
    /// </summary>
    private static readonly HashSet<string> SchemaAwareFeatures = new(StringComparer.Ordinal) { "schema_aware", "schemaImport", "schemaValidation", "schemaAware" };

    /// <summary>The streaming feature, see .UNSUPPORTED_FEATURES.</summary>
    private const string StreamingFeature = "streaming";

    /// <summary>
    /// The backwards compatibility feature (XSLT 1.0 compatibility, XSLT 3.0
    /// section 27.4), see .UNSUPPORTED_FEATURES.
    /// </summary>
    private const string BackwardsCompatibilityFeature = "backwards_compatibility";

    /// <summary>
    /// Optional features this processor claims: a test written for a processor
    /// without one (satisfied="false") does not apply. A feature in neither set
    /// (e.g. <code>higher_order_functions</code>, <code>serialization</code>,
    /// <code>namespace_axis</code>, <code>dtd</code>) always runs.
    /// </summary>
    private static readonly HashSet<string> SupportedFeatures = new(StringComparer.Ordinal) { "dynamic_evaluation", "disabling_output_escaping", "XPath_3.1", "XSD_1.1" };

    private static readonly XSLT30Dependencies Instance = new XSLT30Dependencies();

    private XSLT30Dependencies()
    {}

    /// <summary>
    /// An XSLT 3.0 processor satisfies any spec admitting 3.0: XSLT30, XSLT10+ or
    /// XSLT20+ ("1.0 or later"), XT30, or XPath-only specs. A spec pinned to an
    /// exact older version does not apply.
    /// </summary>
    private static bool IsSpecApplicable(string v)
    {
        return v.Contains("XSLT30") ||
            v.Contains("XT30") ||
            v.Contains("XP") ||
            ((v.StartsWith("XSLT10", StringComparison.Ordinal) || v.StartsWith("XSLT20", StringComparison.Ordinal) || v.StartsWith("XT10", StringComparison.Ordinal) || v.StartsWith("XT20", StringComparison.Ordinal)) &&
            v.Contains("+"));
    }

    /// <summary>
    /// Check one list of dependencies (of a test set or of a test case). The
    /// categories are checked in this order, and the first reason found wins:
    /// <ol>
    /// <li><code>spec</code> not admitting XSLT 3.0
    /// (<code>spec:&lt;value&gt;</code>);</li>
    /// <li><code>feature</code>: the schema-awareness spellings must match the
    /// claim in both directions, <code>streaming</code> in a streaming run and
    /// <code>backwards_compatibility</code> in a backwards compatible run too;
    /// otherwise an unsupported feature required or a supported one required
    /// absent skips (<code>feat:</code>/<code>feat-not:</code>);</li>
    /// <li><code>xsd-version</code> 1.0 without 1.1 (<code>xsd1.0</code>);</li>
    /// <li><code>year_component_values</code> with
    /// <code>satisfied="false"</code>;</li>
    /// <li><code>languages_for_numbering</code> other than en, de, fr, it (by the
    /// part before the first hyphen, case-insensitive);</li>
    /// <li><code>default_html_version</code> other than 5;</li>
    /// <li><code>enable_assertions</code> with <code>satisfied="false"</code>
    /// (assertions are always enabled);</li>
    /// <li><code>ignore_doc_failure</code> with <code>satisfied="true"</code>;</li>
    /// <li><code>package_version_resolution</code> other than
    /// <code>highest_version</code> or <code>unspecified</code>.</li>
    /// </ol>
    /// Any other dependency type (e.g. <code>unicode-version</code>,
    /// <code>sweep_and_posture</code>) never skips.
    /// </summary>
    private static string? GetSkipReason(List<XSLT30Dependency> deps, bool schemaAware, bool streaming, bool backwardsCompatible)
    {
        foreach (var dep in deps)
            if ("spec".Equals(dep.Type) && !dep.IsNotSatisfied && !IsSpecApplicable(dep.Value))
                return "spec:" + dep.Value;

        foreach (var dep in deps)
            if ("feature".Equals(dep.Type))
            {
                if (SchemaAwareFeatures.Contains(dep.Value))
                {
                    if (dep.IsNotSatisfied == schemaAware)
                        return (schemaAware ? "feat-not:" : "feat:") + dep.Value;
                    continue;
                }
                // A run that claims streaming claims it in both directions
                if (streaming && StreamingFeature.Equals(dep.Value))
                {
                    if (dep.IsNotSatisfied)
                        return "feat-not:" + dep.Value;
                    continue;
                }
                // So does a run that claims backwards compatibility
                if (backwardsCompatible && BackwardsCompatibilityFeature.Equals(dep.Value))
                {
                    if (dep.IsNotSatisfied)
                        return "feat-not:" + dep.Value;
                    continue;
                }
                if (!dep.IsNotSatisfied && UnsupportedFeatures.Contains(dep.Value))
                    return "feat:" + dep.Value;
                if (dep.IsNotSatisfied && SupportedFeatures.Contains(dep.Value))
                    return "feat-not:" + dep.Value;
            }

        // XSD 1.1 is what the reference processor claims (see SUPPORTED_FEATURES)
        foreach (var dep in deps)
            if ("xsd-version".Equals(dep.Type) &&
                !dep.IsNotSatisfied &&
                dep.Value.Contains("1.0") &&
                !dep.Value.Contains("1.1"))
                return "xsd1.0";

        // A unicode-version dependency does not skip a whole set; see
        // XSLT30UnicodeExclusions

        // Negative years and years above 9999 are supported, so the variants for
        // a processor without them do not apply
        foreach (var dep in deps)
            if ("year_component_values".Equals(dep.Type) && dep.IsNotSatisfied)
                return "year-component-values-unsupported-variant";

        // Word numbering exists in English, German, French and Italian
        foreach (var dep in deps)
            if ("languages_for_numbering".Equals(dep.Type) && !dep.IsNotSatisfied)
            {
                string value = dep.Value.JavaTrim().ToLowerInvariant();
                int dash = value.IndexOf('-');
                string @base = dash >= 0 ? value[0..dash] : value;
                switch (@base)
                {
                    case "":
                    case "en":
                    case "de":
                    case "fr":
                    case "it":
                        break;
                    default:
                        return "lang:" + dep.Value;
                }
            }

        // The default html-version is 5
        foreach (var dep in deps)
            if ("default_html_version".Equals(dep.Type) && !dep.IsNotSatisfied)
            {
                string value = dep.Value.JavaTrim();
                if (!value.IsEmpty && !"5".Equals(value) && !"5.0".Equals(value))
                    return "default_html_version:" + value;
            }

        // Assertions are always evaluated
        foreach (var dep in deps)
            if ("enable_assertions".Equals(dep.Type) && dep.IsNotSatisfied)
                return "feat:assertions-disabled";

        // A failed document retrieval is always an error
        foreach (var dep in deps)
            if ("ignore_doc_failure".Equals(dep.Type) && "true".Equals(dep.Satisfied))
                return "feat:ignore_doc_failure";

        // xsl:use-package picks the highest matching version
        foreach (var dep in deps)
            if ("package_version_resolution".Equals(dep.Type) && !dep.IsNotSatisfied)
            {
                string value = dep.Value.JavaTrim();
                if (!"highest_version".Equals(value) && !"unspecified".Equals(value))
                    return "package_version_resolution:" + value;
            }
        return null;
    }

    /// <summary>
    /// Determine the skip reason of a case for a run that claims neither schema-awareness, nor streaming, nor backwards
    /// compatibility.
    /// </summary>
    public static string? GetSkipReason(List<XSLT30Dependency> setDeps, List<XSLT30Dependency> caseDeps)
    {
        return GetSkipReason(setDeps, caseDeps, false);
    }

    /// <summary>Determine the skip reason of a case for a run that claims neither streaming nor backwards compatibility.</summary>
    public static string? GetSkipReason(List<XSLT30Dependency> setDeps, List<XSLT30Dependency> caseDeps, bool schemaAware)
    {
        return GetSkipReason(setDeps, caseDeps, schemaAware, false);
    }

    /// <summary>Determine the skip reason of a case for a run that does not claim backwards compatibility.</summary>
    public static string? GetSkipReason(List<XSLT30Dependency> setDeps, List<XSLT30Dependency> caseDeps, bool schemaAware, bool streaming)
    {
        return GetSkipReason(setDeps, caseDeps, schemaAware, streaming, false);
    }

    /// <summary>Determine the skip reason of a case from the dependencies of its test set, then from its own.</summary>
    public static string? GetSkipReason(List<XSLT30Dependency> setDeps, List<XSLT30Dependency> caseDeps, bool schemaAware, bool streaming, bool backwardsCompatible)
    {
        string? ret = GetSkipReason(setDeps, schemaAware, streaming, backwardsCompatible);
        return ret != null ? ret : GetSkipReason(caseDeps, schemaAware, streaming, backwardsCompatible);
    }
}
