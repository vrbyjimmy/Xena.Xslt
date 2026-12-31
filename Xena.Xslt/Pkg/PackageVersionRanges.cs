// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using Xena.Xslt.Tree;

namespace Xena.Xslt.Pkg;

/// <summary>
/// The package-version-ranges of xsl:use-package (XSLT 3.0 section 3.5.2):
///
/// <pre>
/// PackageVersionRanges ::= PackageVersionRange ("," PackageVersionRange)*
/// PackageVersionRange  ::= "*" | PackageVersion | PackageVersion ".*"
/// | PackageVersion "to" (PackageVersion | PackageVersion ".*")
/// | "to" (PackageVersion | PackageVersion ".*") | PackageVersion "+"
/// </pre>
///
/// An upper bound "to V.*" admits every version that is less than or equal to
/// some version matching the prefix V.*.
/// </summary>
public sealed class PackageVersionRanges
{
    /// <summary>
    /// One PackageVersionRange. Exactly one shape is set: <code>any</code> for
    /// "*", <code>prefix</code> for "V.*", <code>exact</code> for "V", or a
    /// lower bound <code>lo</code> and/or upper bound <code>hi</code> for "V+",
    /// "V to W", "to W" and their ".*" forms (<code>hiIsPrefix</code>).
    /// </summary>
    private sealed record Range(bool Any, long[] Prefix, PackageVersion? Exact, PackageVersion? Lo, PackageVersion? Hi, bool HiIsPrefix)
    {
        /// <summary>
        /// Test one version against this range. A prefix range compares the decimal
        /// parts only, so "2.*" also admits "2.1-beta". Bounds are inclusive; an
        /// upper bound "W.*" additionally admits every version starting with the
        /// parts of W.
        /// </summary>
        internal bool Matches(PackageVersion version)
        {
            if (Any)
                return true;
            if (Prefix != null)
                return version.StartsWith(Prefix, StringComparison.Ordinal);
            if (Exact != null)
                return version.CompareTo(Exact) == 0;
            if (Lo != null && version.CompareTo(Lo) < 0)
                return false;
            if (Hi == null)
                return true;
            if (HiIsPrefix && version.StartsWith(Hi.Parts, StringComparison.Ordinal))
                return true;
            return version.CompareTo(Hi) <= 0;
        }
    }

    private readonly List<Range> ranges;

    private PackageVersionRanges(List<Range> ranges)
    {
        this.ranges = ranges;
    }

    /// <summary>
    /// Parse one comma-separated PackageVersionRange (XSLT 3.0 section 3.5.1).
    /// The token is split at whitespace; if one field is "to", it must be
    /// followed by exactly one field, the upper bound (a version or a version
    /// prefix), and preceded by at most one field, the lower bound (VersionTo or
    /// VersionFromTo). Without "to", the token must be a single field: "V+",
    /// "V.*" or an exact "V". A ".*" prefix must not carry a name-part
    /// suffix.
    /// </summary>
    private static Range? ParseRange(string token)
    {
        if (token.IsEmpty)
            return null;
        if ("*".Equals(token))
            return new Range(true, null, null, null, null, false);
        string[] fields = XsltNames.Tokenize(token);
        for (int i = 0; i < fields.Length; ++i)
            if ("to".Equals(fields[i]))
            {
                if (i > 1 || fields.Length != i + 2)
                    return null;
                PackageVersion lo = null;
                if (i == 1)
                {
                    lo = PackageVersion.Parse(fields[0]);
                    if (lo == null)
                        return null;
                }
                string hiText = fields[i + 1];
                bool hiIsPrefix = hiText.EndsWith(".*", StringComparison.Ordinal);
                PackageVersion hi = PackageVersion.Parse(hiIsPrefix ? hiText[0..hiText.Length - 2] : hiText);
                if (hi == null || (hiIsPrefix && hi.HasSuffix))
                    return null;
                return new Range(false, null, null, lo, hi, hiIsPrefix);
            }
        if (fields.Length != 1)
            return null;
        string s = fields[0];
        if (s.EndsWith("+", StringComparison.Ordinal))
        {
            PackageVersion lo = PackageVersion.Parse(s[0..s.Length - 1]);
            return lo == null ? null : new Range(false, null, null, lo, null, false);
        }
        if (s.EndsWith(".*", StringComparison.Ordinal))
        {
            PackageVersion head = PackageVersion.Parse(s[0..s.Length - 2]);
            return head == null || head.HasSuffix ? null : new Range(false, head.Parts, null, null, null, false);
        }
        PackageVersion exact = PackageVersion.Parse(s);
        return exact == null ? null : new Range(false, null, exact, null, null, false);
    }

    /// <summary>
    /// Parse the comma-separated ranges after trimming. An empty value and an
    /// empty range between two commas are invalid.
    /// </summary>
    public static PackageVersionRanges? Parse(string s)
    {
        string trimmed = s.Trim();
        if (trimmed.IsEmpty)
            return null;
        List<Range> ranges = new();
        foreach (var token in trimmed.Split(",", -1))
        {
            Range range = ParseRange(token.Trim());
            if (range == null)
                return null;
            ranges.Add(range);
        }
        return new PackageVersionRanges(ranges);
    }

    /// <summary>Check whether a package version lies in one of the ranges.</summary>
    public bool Matches(PackageVersion version)
    {
        foreach (var range in this.ranges)
            if (range.Matches(version))
                return true;
        return false;
    }
}
