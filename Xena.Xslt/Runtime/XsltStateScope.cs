// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
namespace Xena.Xslt.Runtime;

/// <summary>What happens to a slot value when control passes to another component.</summary>
internal enum XsltStateScope
{
    /// <summary>Kept in template invocations and stylesheet function calls.</summary>
    Kept,
    /// <summary>
    /// Kept in template invocations, cleared in stylesheet function calls (and
    /// for global variables and patterns, which start from an empty state).
    /// </summary>
    ClearedInFunctions,
    /// <summary>Cleared in template invocations and stylesheet function calls.</summary>
    ClearedInCalls
}
