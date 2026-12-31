// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using System.Collections.Concurrent;
using System.Globalization;
using Xena.Xslt.Tests.Conformance.QT3;

namespace Xena.Xslt.Tests.Conformance;

/// <summary>
/// Runs the whole xslt30-test catalog (or the test sets selected by
/// <c>XSLT30_ONLY</c>/<c>XSLT30_SKIP</c>), a port of Go's
/// <code>TestXSLT30</code>/<code>runXSLTSet</code>. Test sets run
/// concurrently, each with its own document cache, sharing one compile cache;
/// the result is independent of the scheduling. There is no per-case timeout:
/// a verdict must not depend on how busy the machine is.
/// </summary>
public sealed class XSLT30Runner
{
    private readonly XSLT30Settings settings;
    private readonly DateTimeOffset now = DateTimeOffset.Now;
    // The cases running now and when they started, for the progress log
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, long> running = new(StringComparer.Ordinal);

    /// <summary>Initializes a new instance of the <see cref="XSLT30Runner"/> class.</summary>
    /// <param name="settings">The settings of the run.</param>
    public XSLT30Runner(XSLT30Settings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        this.settings = settings;

        // The run keeps every core busy: the guard against expressions too complex for their input (2 s by default) would stop
        // ordinary ones that only wait for a core. No case of the suite needs the guard to finish.
        Xena.XPath.Regex.XPathRegex.MatchTimeout = TimeSpan.FromSeconds(60);
    }

    /// <summary>Writes a line of progress to the standard error and to <c>xslt30-progress.log</c> of the output folder (the test host keeps the console until the end).</summary>
    private void Log(string line)
    {
        Console.Error.WriteLine(line);
        lock (this.settings)
        {
            Directory.CreateDirectory(this.settings.OutDir);
            File.AppendAllText(Path.Combine(this.settings.OutDir, "xslt30-progress.log"), line + "\n");
        }
    }

    private QT3SetResult RunSet(XSLT30Catalog catalog, XSLT30Catalog.TestSetRef @ref, XSLT30CaseRunner caseRunner)
    {
        if (this.settings.Progress)
            this.Log("SET " + @ref.Name);
        XSLT30TestSet set;
        try
        {
            set = XSLT30CatalogReader.ReadTestSet(Path.Combine(catalog.RootDir, @ref.File));
        }
        catch (IOException ex)
        {
            var failed = new QT3SetResult(@ref.Name);
            failed.SetLoadError(ex.Message);
            return failed;
        }
        var ret = new QT3SetResult(set.Name.Length == 0 ? @ref.Name : set.Name);
        var docs = new XSLT30DocumentCache();
        var collect = this.settings.IsCollectFailLines;
        foreach (var @case in set.TestCases)
        {
            var started = System.Diagnostics.Stopwatch.GetTimestamp();
            var key = ret.Name + "/" + @case.Name;
            this.running[key] = started;
            var result = caseRunner.Run(set, @case, docs);
            this.running.TryRemove(key, out _);
            var elapsed = System.Diagnostics.Stopwatch.GetElapsedTime(started);
            if (this.settings.Progress && elapsed.TotalSeconds >= 10)
                this.Log("SLOW " + ret.Name + "/" + @case.Name + " " + elapsed.TotalSeconds.ToString("0", CultureInfo.InvariantCulture) + " s");
            var outcome = result.Outcome;
            switch (outcome.Status)
            {
                case QT3Status.Pass:
                    ret.AddPass();
                    break;
                case QT3Status.Skip:
                    ret.AddSkip(outcome.Reason);
                    break;
                default:
                    ret.AddFail(@case.Name, outcome.Reason, collect
                        ? "FAIL " + ret.Name + "/" + @case.Name + " [" + outcome.Reason + "]" + (result.Detail.Length == 0 ? string.Empty : " " + result.Detail)
                        : null);
                    break;
            }
        }
        return ret;
    }

    /// <summary>Runs the selected test sets.</summary>
    /// <returns>The result.</returns>
    public XSLT30RunResult Run()
    {
        var catalog = XSLT30CatalogReader.ReadCatalog(this.settings.CatalogFile);
        var refs = catalog.TestSets.Where(x => this.settings.IsSetSelected(x.Name)).ToList();
        var caseRunner = new XSLT30CaseRunner(catalog, IXSLT30Compiler.Engine, new XSLT30StylesheetCache(), this.now, this.settings.StrictErrorCodes, this.settings.RunUnicodeExcluded, this.settings.SchemaAware, this.settings.Streaming, this.settings.BackwardsCompatible);
        var results = new QT3SetResult[refs.Count];
        var options = new ParallelOptions { MaxDegreeOfParallelism = this.settings.Sequential ? 1 : Math.Max(1, Environment.ProcessorCount) };
        using var watchdog = this.settings.Progress
            ? new Timer(
                _ =>
                {
                    foreach (var entry in this.running)
                        if (System.Diagnostics.Stopwatch.GetElapsedTime(entry.Value).TotalSeconds >= 60)
                            this.Log("RUNNING " + entry.Key + " " + System.Diagnostics.Stopwatch.GetElapsedTime(entry.Value).TotalSeconds.ToString("0", CultureInfo.InvariantCulture) + " s");
                },
                null,
                TimeSpan.FromSeconds(60),
                TimeSpan.FromSeconds(60))
            : null;
        // One set at a time per worker (no range partitions): a slow set must not keep the sets
        // of the same range waiting while the other workers are idle
        var indexes = Partitioner.Create(Enumerable.Range(0, refs.Count), EnumerablePartitionerOptions.NoBuffering);
        Parallel.ForEach(indexes, options, i =>
        {
            try
            {
                results[i] = this.RunSet(catalog, refs[i], caseRunner);
            }
            catch (Exception ex)
            {
                // RunSet guards every case, so this is a harness bug
                var broken = new QT3SetResult(refs[i].Name);
                broken.SetLoadError("harness error: " + ex);
                results[i] = broken;
            }
        });
        return new XSLT30RunResult(catalog.TestSets.Count, [.. results]);
    }

    /// <summary>Runs the selected test sets and prints the summary.</summary>
    /// <returns>The result.</returns>
    public XSLT30RunResult RunAndReport()
    {
        var ret = this.Run();
        if (this.settings.IsCollectFailLines)
            foreach (var set in ret.AllSets)
                foreach (var line in set.FailLines)
                    Console.WriteLine(line);
        Console.Write(ret.Summary);
        if (XSLT30CaseRunner.WriteTo)
            Console.WriteLine("writeTo: " + Interlocked.Read(ref XSLT30CaseRunner.WriteToCompared) + " runs compared");
        ret.WriteFiles(this.settings.OutDir);
        Console.WriteLine("fail list written to " + Path.GetFullPath(Path.Combine(this.settings.OutDir, "xslt30-fails.txt")));
        return ret;
    }
}
