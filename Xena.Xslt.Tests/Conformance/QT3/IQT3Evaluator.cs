// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using Xena.XPath;
using Xena.XPath.Value;
using Xena.XPath.Xdm;

namespace Xena.Xslt.Tests.Conformance.QT3;

/// <summary>
/// Evaluates an assertion expression. The real implementation compiles and runs
/// it with the engine; unit tests plug in a fake.
/// </summary>
public interface IQT3Evaluator
{
    /// <summary>Evaluate an XPath expression in the configured environment.</summary>
    XdmSequence Evaluate(string expr, Dictionary<XdmQName, XdmSequence> extraVars);
}
