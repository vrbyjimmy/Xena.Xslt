// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using Xena.Xslt.Tests.Conformance.QT3;

namespace Xena.Xslt.Tests.Conformance;

/// <summary>Runs the W3C xslt30-test suite (see <see cref="XSLT30Settings"/>): every failure must be an accepted one.</summary>
[TestClass]
public sealed class XSLT30Test
{
    [TestMethod]
    [Timeout(60 * 60 * 1000, CooperativeCancellation = true)]
    public async Task TheXslt30SuitePasses()
    {
        var settings = await XSLT30Settings.FromEnvironmentAsync(XSLT30Suite.GetDirectoryAsync);
        var result = new XSLT30Runner(settings).RunAndReport();
        Assert.AreEqual(0, result.LoadErrorCount, "test sets that could not be read: see the summary");
        if (settings.CheckAccepted)
        {
            var missing = QT3AcceptedFailures.GetUndocumented(settings.AcceptedFile, result.FailNames);
            Assert.IsEmpty(missing, "undocumented failures: fix them, or add them with a reason to " + settings.AcceptedFile + ": " + string.Join(", ", missing));
        }
    }
}
