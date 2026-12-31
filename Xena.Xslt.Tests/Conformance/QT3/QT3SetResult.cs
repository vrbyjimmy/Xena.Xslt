// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
namespace Xena.Xslt.Tests.Conformance.QT3;

/// <summary>The counts of one test set.</summary>
public sealed class QT3SetResult
{
    private readonly string name;
    private int pass;
    private int fail;
    private int skip;
    private SortedDictionary<string, int> skipReasons = new();
    private SortedDictionary<string, int> failReasons = new();
    private readonly List<string> failNames = new();
    private readonly List<string> failLines = new();
    private readonly List<string> codeMismatches = new();
    private string? loadError;

    /// <summary>Create the result of a test set.</summary>
    public QT3SetResult(string name)
    {
        this.name = name;
    }

    /// <summary>Increment the counter of a reason, starting at 1 for a new one.</summary>
    private static void Inc(SortedDictionary<string, int> map, string key)
    {
        int? old = map.GetValueOrDefault(key);
        map[key] = (old == null ? 1 : old.Value + 1);
    }

    /// <summary>Get the test-set name.</summary>
    public string Name => this.name;

    /// <summary>Count one passing case.</summary>
    public void AddPass()
    {
        this.pass++;
    }

    /// <summary>
    /// Count one skipped case and its reason (e.g.
    /// <c>spec-inapplicable</c>).
    /// </summary>
    public void AddSkip(string reason)
    {
        this.skip++;
        Inc(this.skipReasons, reason);
    }

    /// <summary>Count one failed case and its reason.</summary>
    public void AddFail(string caseName, string reason, string? line)
    {
        this.fail++;
        Inc(this.failReasons, reason);
        this.failNames.Add(caseName);
        if (line != null)
            this.failLines.Add(line);
    }

    /// <summary>
    /// Remember a case whose expected error was raised with another error code
    /// (whether that passed or, with strict error codes, failed).
    /// </summary>
    public void AddCodeMismatch(string line)
    {
        this.codeMismatches.Add(line);
    }

    /// <summary>
    /// Remember why the test-set file could not be read (or, for a harness
    /// bug, why its run ended with an exception); the set then has no counts
    /// and the error is listed in the run summary.
    /// </summary>
    public void SetLoadError(string loadError)
    {
        this.loadError = loadError;
    }

    /// <summary>Get the load error.</summary>
    public string? LoadError => this.loadError;

    /// <summary>Get the number of passing cases.</summary>
    public int Pass => this.pass;

    /// <summary>Get the number of failing cases.</summary>
    public int Fail => this.fail;

    /// <summary>Get the number of skipped cases.</summary>
    public int Skip => this.skip;

    /// <summary>Get the skip reasons.</summary>
    public SortedDictionary<string, int> SkipReasons => new(this.skipReasons);

    /// <summary>Get the fail reasons.</summary>
    public SortedDictionary<string, int> FailReasons => new(this.failReasons);

    /// <summary>Get the names of the failing cases.</summary>
    public List<string> FailNames => this.failNames.ToList();

    /// <summary>Get the error code mismatches.</summary>
    public List<string> CodeMismatches => this.codeMismatches.ToList();

    /// <summary>Get the fail dump lines.</summary>
    public List<string> FailLines => this.failLines.ToList();
}
