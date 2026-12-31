// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
namespace Xena.Xslt.Tests.Conformance;

/// <summary>The operations on file paths the harness needs (paths are strings).</summary>
internal static class PathOps
{
    extension(string path)
    {
        /// <summary>Gets the absolute, normalised form of the path.</summary>
        /// <returns>The full path.</returns>
        public string FullPath() => Path.GetFullPath(path);
    }

    /// <summary>Resolves a relative path against a directory (an absolute one stays as it is).</summary>
    /// <param name="dir">The directory.</param>
    /// <param name="relative">The relative path.</param>
    /// <returns>The combined path.</returns>
    public static string Resolve(string dir, string relative) => Path.Combine(dir, relative);

    /// <summary>A path of a string.</summary>
    /// <param name="path">The path.</param>
    /// <returns>The path.</returns>
    public static string Of(string path) => path;

    /// <summary>Whether a file or directory exists.</summary>
    /// <param name="path">The path.</param>
    /// <returns>Whether it exists.</returns>
    public static bool Exists(string path) => File.Exists(path) || Directory.Exists(path);
}
