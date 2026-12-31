// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using System.Formats.Tar;
using System.IO.Compression;

namespace Xena.Xslt.Tests.Conformance;

/// <summary>
/// The W3C XSLT 3.0 test suite (github.com/w3c/xslt30-test) at the commit the accepted failures were measured on. It is
/// too big for the repository, so the first run downloads that commit into a cache directory of the machine
/// (<c>QT3_CACHE</c>, the cache of the W3C suites that Xena.XPath uses too, else <c>xena/xslt30-test-&lt;commit&gt;</c> of
/// the user's cache folder) and the later runs use it.
/// </summary>
internal static class XSLT30Suite
{
    /// <summary>The commit of xslt30-test the accepted failures were measured on.</summary>
    public const string Commit = "fddf1cf920087e791f13315d68dfbe874d97dc56";

    private static readonly SemaphoreSlim DownloadLock = new(1, 1);

    /// <summary>Gets the suite directory, downloading the suite when it is not there yet.</summary>
    public static async Task<string> GetDirectoryAsync()
    {
        var cache = Environment.GetEnvironmentVariable("QT3_CACHE") is { Length: > 0 } value
            ? value
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create), "xena");
        var dir = Path.Combine(cache, "xslt30-test-" + Commit);
        await DownloadLock.WaitAsync();
        try
        {
            if (!File.Exists(Path.Combine(dir, "catalog.xml")))
            {
                await DownloadAsync(dir);
            }
        }
        finally
        {
            DownloadLock.Release();
        }

        return dir;
    }

    /// <summary>Download the archive of the commit and unpack it into a temporary folder, then move that to its place.</summary>
    private static async Task DownloadAsync(string dir)
    {
        var parent = Path.GetDirectoryName(dir)!;
        Directory.CreateDirectory(parent);
        var temp = Path.Combine(parent, "xslt30-test-download-" + Guid.NewGuid().ToString("N"));
        try
        {
            using (var client = new HttpClient { Timeout = TimeSpan.FromMinutes(10) })
            using (var response = await client.GetAsync("https://codeload.github.com/w3c/xslt30-test/tar.gz/" + Commit, HttpCompletionOption.ResponseHeadersRead))
            {
                response.EnsureSuccessStatusCode();
                await using var gzip = new GZipStream(await response.Content.ReadAsStreamAsync(), CompressionMode.Decompress);
                Directory.CreateDirectory(temp);
                await TarFile.ExtractToDirectoryAsync(gzip, temp, overwriteFiles: false);
            }

            // The archive holds one folder, xslt30-test-<commit>
            var root = Directory.GetDirectories(temp).Single();
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }

            Directory.Move(root, dir);
        }
        finally
        {
            if (Directory.Exists(temp))
            {
                Directory.Delete(temp, recursive: true);
            }
        }
    }
}
