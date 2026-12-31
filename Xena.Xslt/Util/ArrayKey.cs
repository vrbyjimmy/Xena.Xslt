// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
namespace Xena.Xslt.Util;

/// <summary>A key of several parts, equal to another of equal parts in the same order (as <c><c>List.Of</c></c> of Java as a map key).</summary>
internal sealed class ArrayKey : IEquatable<ArrayKey>
{
    private readonly object?[] parts;
    private readonly int hash;

    /// <summary>Create a key of the given parts; the array is not copied and must not change.</summary>
    /// <param name="parts">The parts.</param>
    public ArrayKey(object?[] parts)
    {
        this.parts = parts;
        var h = new HashCode();
        foreach (var part in parts)
            h.Add(part);
        this.hash = h.ToHashCode();
    }

    /// <inheritdoc/>
    public bool Equals(ArrayKey? other)
    {
        if (other is null || other.parts.Length != this.parts.Length || other.hash != this.hash)
            return false;
        for (var i = 0; i < this.parts.Length; ++i)
            if (!Equals(this.parts[i], other.parts[i]))
                return false;
        return true;
    }

    /// <inheritdoc/>
    public override bool Equals(object? obj) => obj is ArrayKey other && this.Equals(other);

    /// <inheritdoc/>
    public override int GetHashCode() => this.hash;
}
