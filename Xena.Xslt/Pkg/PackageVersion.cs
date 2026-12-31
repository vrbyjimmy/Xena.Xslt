// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using System.Globalization;
using System.Text;
using Xena.Xslt.Tree;

namespace Xena.Xslt.Pkg;

/// <summary>
/// A package version (XSLT 3.0 section 3.5.1): decimal parts plus an optional
/// name-part suffix. Versions compare numerically part by part, a missing part
/// counting as 0 ("2.0" equals "2.0.0"); with equal parts a version without a
/// suffix ranks above one with a suffix, and two suffixes compare lexically.
/// </summary>
public sealed class PackageVersion : IComparable<PackageVersion>
{
    /// <summary>The version of a package that declares none.</summary>
    public const string DefaultVersion = "1.0";

    private readonly long[] parts;
    private readonly string suffix;

    private PackageVersion(long[] parts, string suffix)
    {
        this.parts = parts;
        this.suffix = suffix;
    }

    private static bool IsDigits(string s)
    {
        if (s.IsEmpty)
            return false;
        for (int i = 0; i < s.Length; ++i)
            if (s[i] < '0' || s[i] > '9')
                return false;
        return true;
    }

    /// <summary>
    /// Parse a PackageVersion: everything before the first "-" are the decimal
    /// parts, separated by ".", each a non-empty run of at most 18 ASCII digits
    /// (so it fits a <code>long</code>); everything after it is the name-part
    /// suffix, whose "-"-separated pieces must each be an NCName. No whitespace
    /// is trimmed.
    /// </summary>
    public static PackageVersion? Parse(string s)
    {
        string num = s;
        string suffix = "";
        int dash = s.IndexOf('-');
        if (dash >= 0)
        {
            num = s[0..dash];
            suffix = s[(dash + 1)..];
        }
        if (num.IsEmpty)
            return null;
        string[] tokens = num.Split('.');
        long[] parts = new long[tokens.Length];
        for (int i = 0; i < tokens.Length; ++i)
        {
            if (!IsDigits(tokens[i]) || tokens[i].Length > 18)
                return null;
            parts[i] = long.Parse(tokens[i], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
        }
        if (dash >= 0)
            foreach (var piece in suffix.Split('-'))
                if (!XsltNames.IsNCName(piece))
                    return null;
        return new PackageVersion(parts, suffix);
    }

    /// <summary>Get the decimal parts of this version.</summary>
    public long[] Parts => (long[])this.parts.Clone();

    /// <summary>Check whether the version has a name-part suffix.</summary>
    public bool HasSuffix => !this.suffix.IsEmpty;

    /// <summary>Check whether this version starts with the given decimal parts.</summary>
    public bool StartsWith(long[] prefix)
    {
        if (this.parts.Length < prefix.Length)
            return false;
        for (int i = 0; i < prefix.Length; ++i)
            if (this.parts[i] != prefix[i])
                return false;
        return true;
    }

    /// <summary>
    /// Compare numerically part by part, a missing part counting as 0. With
    /// equal parts, a version without a suffix is greater than one with a
    /// suffix, and two suffixes compare by their UTF-16 code units.
    /// </summary>
    public int CompareTo(PackageVersion? other)
    {
        int n = Math.Max(this.parts.Length, other!.parts.Length);
        for (int i = 0; i < n; ++i)
        {
            long a = i < this.parts.Length ? parts[i] : 0;
            long b = i < other.parts.Length ? other.parts[i] : 0;
            if (a != b)
                return a < b ? -1 : 1;
        }
        if (this.suffix.Equals(other.suffix))
            return 0;
        if (this.suffix.IsEmpty)
            return 1;
        if (other.suffix.IsEmpty)
            return -1;
        return string.CompareOrdinal(this.suffix, other.suffix) < 0 ? -1 : 1;
    }

    /// <summary>
    /// Two versions are equal if .compareTo(PackageVersion) gives 0, so
    /// "2.0" equals "2.0.0".
    /// </summary>
    public override bool Equals(object? o)
    {
        return o is PackageVersion other && CompareTo(other) == 0;
    }

    /// <summary>
    /// Consistent with .equals(Object): trailing zero parts are left out
    /// of the hash.
    /// </summary>
    public override int GetHashCode()
    {
        // Trailing zero parts do not change the version
        int n = this.parts.Length;
        while (n > 0 && this.parts[n - 1] == 0)
            n--;
        int ret = this.suffix.GetHashCode(StringComparison.Ordinal);
        for (int i = 0; i < n; ++i)
            ret = ret * 31 + this.parts[i].GetHashCode();
        return ret;
    }


    public override string ToString()
    {
        StringBuilder sb = new StringBuilder();
        for (int i = 0; i < this.parts.Length; ++i)
        {
            if (i > 0)
                sb.Append('.');
            sb.Append(this.parts[i]);
        }
        if (!this.suffix.IsEmpty)
            sb.Append('-').Append(this.suffix);
        return sb.ToString();
    }
}
