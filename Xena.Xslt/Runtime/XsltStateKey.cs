// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
namespace Xena.Xslt.Runtime;

/// <summary>
/// Key of an extension slot of XsltState: instruction families keep
/// their per-context state (current group, current merge group, ...) there.
/// Keys are compared by identity, so declare each one once as a constant.
/// </summary>
internal abstract class XsltStateKey
{
    private readonly string name;
    private readonly XsltStateScope scope;

    /// <summary>Create a new key.</summary>
    private protected XsltStateKey(string name, XsltStateScope scope)
    {
        this.name = name;
        this.scope = scope;
    }

    /// <summary>Get the name of this key.</summary>
    public string Name => this.name;

    /// <summary>Get what happens to the value of this key in calls.</summary>
    public XsltStateScope Scope => this.scope;

    public override string ToString()
    {
        return this.name;
    }
}
