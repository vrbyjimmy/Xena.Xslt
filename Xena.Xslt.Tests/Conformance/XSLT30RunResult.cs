// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using System.Globalization;
using System.Text;

using Xena.Xslt.Tests.Conformance.QT3;

namespace Xena.Xslt.Tests.Conformance;

/// <summary>The aggregated result of a XSLT30 run.</summary>
public sealed class XSLT30RunResult
{
    private const int TopSets = 25;

    private readonly int catalogTestSets;
    private readonly List<QT3SetResult> sets;

    /// <summary>Create a run result.</summary>
    public XSLT30RunResult(int catalogTestSets, List<QT3SetResult> sets)
    {
        this.catalogTestSets = catalogTestSets;
        this.sets = sets.ToList();
    }

    /// <summary>Add the counts of one map to another, key by key.</summary>
    private static void Add(SortedDictionary<string, int> target, IDictionary<string, int> source)
    {
        foreach (var entry in source)
        {
            target[entry.Key] = target.GetValueOrDefault(entry.Key) + entry.Value;
        }
    }

    /// <summary>Format as "a=3 b=1", largest count first, then by name.</summary>
    private static string FormatCounts(IDictionary<string, int> counts, int max)
    {
        var entries = counts.OrderByDescending(e => e.Value).ThenBy(e => e.Key, StringComparer.Ordinal).ToList();
        var sb = new StringBuilder();
        var n = 0;
        foreach (var entry in entries)
        {
            if (n++ >= max)
                break;
            if (sb.Length > 0)
                sb.Append(' ');
            sb.Append(entry.Key).Append('=').Append(entry.Value);
        }
        return sb.ToString();
    }

    /// <summary>Get the results of all test sets.</summary>
    public List<QT3SetResult> AllSets => this.sets.ToList();

    /// <summary>Get the number of passing cases.</summary>
    public int Pass => this.sets.Sum(x => x.Pass);

    /// <summary>Get the number of failing cases.</summary>
    public int Fail => this.sets.Sum(x => x.Fail);

    /// <summary>Get the number of skipped cases.</summary>
    public int Skip => this.sets.Sum(x => x.Skip);

    /// <summary>Get the number of test sets that could not be read.</summary>
    public int LoadErrorCount => this.sets.Count(x => x.LoadError != null);

    /// <summary>Get the skip reasons of all test sets.</summary>
    public SortedDictionary<string, int> SkipReasons
    {
        get
        {
            var ret = new SortedDictionary<string, int>();
            foreach (var set in this.sets)
                Add(ret, set.SkipReasons);
            return ret;
        }
    }

    /// <summary>Get the fail reasons of all test sets.</summary>
    public SortedDictionary<string, int> FailReasons
    {
        get
        {
            var ret = new SortedDictionary<string, int>();
            foreach (var set in this.sets)
                Add(ret, set.FailReasons);
            return ret;
        }
    }

    /// <summary>Get the names of all failing cases.</summary>
    public List<string> FailNames
    {
        get
        {
            var ret = new List<string>();
            foreach (var set in this.sets)
                ret.AddRange(set.FailNames);
            ret.Sort(StringComparer.Ordinal);
            return ret;
        }
    }

    /// <summary>Get the error code mismatches of all test sets.</summary>
    public List<string> CodeMismatches
    {
        get
        {
            var ret = new List<string>();
            foreach (var set in this.sets)
                ret.AddRange(set.CodeMismatches);
            ret.Sort(StringComparer.Ordinal);
            return ret;
        }
    }

    /// <summary>Build the human readable summary of the run.</summary>
    public string Summary
    {
        get
        {
            var pass = Pass;
            var fail = Fail;
            var skip = Skip;
            var ran = pass + fail;
            var rate = ran > 0 ? 100.0 * pass / ran : 0;
            var sb = new StringBuilder();
            sb.Append(string.Format(CultureInfo.InvariantCulture, "XSLT30 results: {0} cases | ran {1} (pass {2}, fail {3} = {4:0.0}% pass) | skipped {5}\n", pass + fail + skip, ran, pass, fail, rate, skip));
            sb.Append("test sets: ").Append(this.sets.Count).Append(" of ").Append(this.catalogTestSets).Append('\n');
            sb.Append("skip reasons: ").Append(FormatCounts(SkipReasons, int.MaxValue)).Append('\n');
            sb.Append("fail reasons: ").Append(FormatCounts(FailReasons, int.MaxValue)).Append('\n');
            sb.Append("expected errors with another code: ").Append(CodeMismatches.Count).Append('\n');
            var failBySet = new SortedDictionary<string, int>();
            foreach (var set in this.sets)
            {
                if (set.Fail > 0)
                    failBySet[set.Name] = (set.Fail);
                if (set.LoadError != null)
                    sb.Append("test set not loaded: ").Append(set.Name).Append(": ").Append(set.LoadError).Append('\n');
            }
            sb.Append("top failing test sets: ").Append(FormatCounts(failBySet, TopSets)).Append('\n');
            return sb.ToString();
        }
    }

    /// <summary>Build the per test-set counts as CSV.</summary>
    public string BySetCsv
    {
        get
        {
            var sorted = this.sets.OrderBy(x => x.Name, StringComparer.Ordinal).ToList();
            var sb = new StringBuilder("set,pass,fail,skip\n");
            foreach (var set in sorted)
                sb.Append(set.Name)
                      .Append(',')
                      .Append(set.Pass)
                      .Append(',')
                      .Append(set.Fail)
                      .Append(',')
                      .Append(set.Skip)
                      .Append('\n');
            return sb.ToString();
        }
    }

    /// <summary>
    /// Write <c>xslt30-fails.txt</c> (sorted fail names),
    /// <c>xslt30-code-mismatches.txt</c> (one line per case whose expected
    /// error was raised with another code: name, expected and got) and
    /// <c>xslt30-byset.csv</c> (per test-set counts).
    /// </summary>
    public void WriteFiles(string outDir)
    {
        Directory.CreateDirectory(outDir);
        var sb = new StringBuilder();
        foreach (var name in FailNames)
            sb.Append(name).Append('\n');
        File.WriteAllText(Path.Combine(outDir, "xslt30-fails.txt"), sb.ToString(), Encoding.UTF8);
        var mismatches = new StringBuilder();
        foreach (var line in CodeMismatches)
            mismatches.Append(line).Append('\n');
        File.WriteAllText(Path.Combine(outDir, "xslt30-code-mismatches.txt"), mismatches.ToString(), Encoding.UTF8);
        File.WriteAllText(Path.Combine(outDir, "xslt30-byset.csv"), BySetCsv, Encoding.UTF8);
    }
}
