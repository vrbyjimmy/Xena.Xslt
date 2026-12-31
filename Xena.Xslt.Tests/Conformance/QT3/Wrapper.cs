// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
namespace Xena.Xslt.Tests.Conformance.QT3;

/// <summary>A mutable holder of one value (Wrapper of ph-commons), for results set inside a lambda.</summary>
/// <typeparam name="T">The type of the value.</typeparam>
internal sealed class Wrapper<T>
{
    private T? value;

    /// <summary>Get the value.</summary>
    public T? Get() => this.value;

    /// <summary>Gets whether no value is set.</summary>
    public bool IsNotSet => this.value is null;

    /// <summary>Set the value.</summary>
    public void Set(T? newValue) => this.value = newValue;
}
