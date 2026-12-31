// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
namespace Xena.Xslt.Tests.Conformance;

/// <summary>
/// The settings of a run of the W3C xslt30-test suite, from environment variables: <c>XSLT30_DIR</c> (the suite, else it is
/// downloaded), <c>XSLT30_ONLY</c> (only the test sets whose name contains it), <c>XSLT30_SKIP</c> (comma-separated parts of names of
/// test sets to leave out), <c>XSLT30_PROGRESS</c>, <c>XSLT30_FAILDUMP</c> (print every failure), <c>XSLT30_SEQ</c> (one test set at
/// a time), <c>XSLT30_STRICT_CODE</c> (an expected error must have the expected code), <c>XSLT30_U90</c> (run the cases excluded for
/// their Unicode version too), <c>XSLT30_SCHEMA_AWARE</c> (claim schema-awareness: needs Xena.Xsd), <c>XSLT30_BACKWARDS</c> (claim
/// backwards compatibility), <c>XSLT30_STREAMING</c> (claim streaming, with binding streamability declarations), <c>XSLT30_CHECK_ACCEPTED</c> (<c>false</c>: no gate of the accepted failures), <c>XSLT30_OUT</c> (where
/// the fail list is written) and <c>XSLT30_ACCEPTED</c> (the file of the accepted failures).
/// </summary>
public sealed record XSLT30Settings(string SuiteDir, string Only, List<string> SkipSets, bool Progress, bool FailDump, bool Sequential, bool CheckAccepted, bool StrictErrorCodes, bool RunUnicodeExcluded, string OutDir, string AcceptedFile, bool SchemaAware, bool BackwardsCompatible, bool Streaming)
{
    /// <summary>The accepted failures of the default run.</summary>
    public const string DefaultAcceptedFile = "Conformance/xslt30-accepted-failures.md";

    /// <summary>The accepted failures of the schema-aware run.</summary>
    public const string DefaultAcceptedFileSchemaAware = "Conformance/xslt30-schema-aware-accepted-failures.md";

    /// <summary>The accepted failures of the backwards compatible run.</summary>
    public const string DefaultAcceptedFileBackwards = "Conformance/xslt30-backwards-accepted-failures.md";

    /// <summary>The accepted failures of the streaming run.</summary>
    public const string DefaultAcceptedFileStreaming = "Conformance/xslt30-streaming-accepted-failures.md";

    /// <summary>Gets the catalog of the suite.</summary>
    public string CatalogFile => Path.Combine(this.SuiteDir, "catalog.xml");

    /// <summary>Gets whether a line is collected for every failure.</summary>
    public bool IsCollectFailLines => this.FailDump || this.Only.Length != 0;

    /// <summary>Gets whether a test set runs.</summary>
    /// <param name="setName">The name of the test set.</param>
    /// <returns>Whether it runs.</returns>
    public bool IsSetSelected(string setName)
    {
        if (this.Only.Length != 0 && !setName.Contains(this.Only, StringComparison.Ordinal))
            return false;
        foreach (var skip in this.SkipSets)
            if (setName.Contains(skip, StringComparison.Ordinal))
                return false;
        return true;
    }

    /// <summary>Reads the settings from the environment.</summary>
    /// <param name="defaultSuiteDir">Gives the suite when <c>XSLT30_DIR</c> is not set.</param>
    /// <returns>The settings.</returns>
    public static async Task<XSLT30Settings> FromEnvironmentAsync(Func<Task<string>> defaultSuiteDir)
    {
        static string? Get(string name) => Environment.GetEnvironmentVariable(name) is { Length: > 0 } value ? value : null;
        static bool Flag(string name) => "true".Equals(Get(name), StringComparison.OrdinalIgnoreCase);
        var schemaAware = Flag("XSLT30_SCHEMA_AWARE");
        var backwards = Flag("XSLT30_BACKWARDS");
        var streaming = Flag("XSLT30_STREAMING");
        var outName = "xena-xslt30" + (schemaAware ? "-schema-aware" : string.Empty) + (backwards ? "-backwards" : string.Empty) + (streaming ? "-streaming" : string.Empty);
        var accepted = streaming ? DefaultAcceptedFileStreaming : backwards ? DefaultAcceptedFileBackwards : schemaAware ? DefaultAcceptedFileSchemaAware : DefaultAcceptedFile;
        // A combination of claims is no gate unless asked for
        var checkAcceptedText = Get("XSLT30_CHECK_ACCEPTED");
        var claims = (schemaAware ? 1 : 0) + (backwards ? 1 : 0) + (streaming ? 1 : 0);
        var checkAccepted = claims > 1
            ? "true".Equals(checkAcceptedText, StringComparison.OrdinalIgnoreCase)
            : !"false".Equals(checkAcceptedText, StringComparison.OrdinalIgnoreCase);
        var skipSets = (Get("XSLT30_SKIP") ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        return new XSLT30Settings(
            Get("XSLT30_DIR") ?? await defaultSuiteDir(),
            Get("XSLT30_ONLY") ?? string.Empty,
            skipSets,
            Flag("XSLT30_PROGRESS"),
            Flag("XSLT30_FAILDUMP"),
            Flag("XSLT30_SEQ"),
            checkAccepted,
            Flag("XSLT30_STRICT_CODE"),
            Flag("XSLT30_U90"),
            Get("XSLT30_OUT") ?? Path.Combine(Path.GetTempPath(), outName),
            Get("XSLT30_ACCEPTED") ?? Path.Combine(AppContext.BaseDirectory, accepted),
            schemaAware,
            backwards,
            streaming);
    }
}
