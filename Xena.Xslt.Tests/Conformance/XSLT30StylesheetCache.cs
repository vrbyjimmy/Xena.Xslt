// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using System.Collections.Concurrent;
using Xena.Xslt;

namespace Xena.Xslt.Tests.Conformance;

/// <summary>
/// Compile cache shared by all test sets of a run: many cases use the same
/// stylesheet file. The key must contain everything that changes the
/// compilation (file, embedded or not, static parameters). A compile that
/// throws a RuntimeException is cached as that exception, so every case
/// using the stylesheet sees the same error; an Error is not cached.
/// Two threads may compile the same key at once; the first result stored wins.
/// </summary>
public sealed class XSLT30StylesheetCache
{
    private readonly ConcurrentDictionary<string, Lazy<IXsltExecutable>> map = new(StringComparer.Ordinal);

    /// <summary>Gets the compiled stylesheet of a key, compiling it on first use; a compile error is kept and thrown again.</summary>
    /// <param name="key">The key.</param>
    /// <param name="compiler">Compiles the stylesheet.</param>
    /// <returns>The compiled stylesheet.</returns>
    public IXsltExecutable GetOrCompile(string key, Func<IXsltExecutable> compiler)
    {
        var entry = this.map.GetOrAdd(key, _ => new Lazy<IXsltExecutable>(compiler, LazyThreadSafetyMode.ExecutionAndPublication));
        try
        {
            return entry.Value;
        }
        catch (Exception ex)
        {
            // Lazy keeps the exception and throws it again: rethrow with its own stack
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex).Throw();
            throw;
        }
    }
}
