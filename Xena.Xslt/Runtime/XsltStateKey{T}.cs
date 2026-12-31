// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
namespace Xena.Xslt.Runtime;

/// <summary>
/// Key of an extension slot of XsltState: instruction families keep
/// their per-context state (current group, current merge group, ...) there.
/// Keys are compared by identity, so declare each one once as a constant.
/// </summary>
internal sealed class XsltStateKey<T> : XsltStateKey
{
    /// <summary>Create a key.</summary>
    /// <param name="name">The name, for diagnostics.</param>
    /// <param name="scope">Where the value is visible.</param>
    public XsltStateKey(string name, XsltStateScope scope)
        : base(name, scope)
    {
    }
}
