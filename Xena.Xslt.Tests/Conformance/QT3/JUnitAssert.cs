// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using System.Collections;

namespace Xena.Xslt.Tests.Conformance.QT3;

/// <summary>The asserts of JUnit 4 the harness tests of phoxtrot use, with its semantics (collections equal by content).</summary>
internal static class JUnitAssert
{
    public static void AssertEquals(object? expected, object? actual) => AssertEquals(null, expected, actual);

    public static void AssertEquals(string? message, object? expected, object? actual)
    {
        if (expected is IEnumerable left and not string && actual is IEnumerable right and not string)
        {
            var a = left.Cast<object?>().ToList();
            var b = right.Cast<object?>().ToList();
            var sets = expected is ISet<string> || actual is ISet<string>;
            Assert.IsTrue(sets ? a.Count == b.Count && !a.Except(b).Any() : a.SequenceEqual(b), (message ?? string.Empty) + " expected [" + string.Join(", ", a) + "] but was [" + string.Join(", ", b) + "]");
            return;
        }

        Assert.AreEqual(expected, actual, message);
    }

    public static void AssertTrue(bool condition) => Assert.IsTrue(condition);

    public static void AssertTrue(string message, bool condition) => Assert.IsTrue(condition, message);

    public static void AssertFalse(bool condition) => Assert.IsFalse(condition);

    public static void AssertFalse(string message, bool condition) => Assert.IsFalse(condition, message);

    public static void AssertNull(object? value) => Assert.IsNull(value);

    public static void AssertNull(string message, object? value) => Assert.IsNull(value, message);

    public static void AssertNotNull(object? value) => Assert.IsNotNull(value);

    public static void AssertNotNull(string message, object? value) => Assert.IsNotNull(value, message);

    // A boxed value of Java (Boolean.FALSE) is one instance; a boxed value of .NET is compared by value
    public static void AssertSame(object? expected, object? actual)
    {
        if (expected is ValueType)
            Assert.AreEqual(expected, actual);
        else
            Assert.AreSame(expected, actual);
    }
}
