// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;

namespace Xena.Xslt.Util;

/// <summary>Checks of arguments.</summary>
internal static class ValueEnforcer
{
    /// <summary>Throw <see cref="ArgumentNullException"/> if the value is <c>null</c>.</summary>
    public static T NotNull<T>([NotNull] T? value, string name)
    {
        if (value is null)
            throw new ArgumentNullException(name);
        return value;
    }

    /// <summary>Throw <see cref="ArgumentException"/> if the string is <c>null</c> or empty.</summary>
    public static string NotEmpty([NotNull] string? value, string name)
    {
        if (string.IsNullOrEmpty(value))
            throw new ArgumentException("The value of '" + name + "' may not be empty", name);
        return value;
    }

    /// <summary>Throw <see cref="ArgumentException"/> if the condition is false.</summary>
    public static void IsTrue(bool condition, string message, [CallerArgumentExpression(nameof(condition))] string? expression = null)
    {
        if (!condition)
            throw new ArgumentException(message + " (" + expression + ")");
    }
}
