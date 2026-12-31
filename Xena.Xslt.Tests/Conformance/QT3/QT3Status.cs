// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
namespace Xena.Xslt.Tests.Conformance.QT3;

/// <summary>The outcome class of one QT3 test case or assertion.</summary>
public enum QT3Status
{
    /// <summary>The case ran and its assertion held; counted in the pass rate.</summary>
    Pass,
    /// <summary>
    /// The case ran and its assertion did not hold, or the run crashed; the
    /// case name goes to the fail list and must be named in the
    /// accepted-failures file.
    /// </summary>
    Fail,
    /// <summary>
    /// The case was not run (inapplicable dependency, missing environment or
    /// test file, no assertion, unknown assertion kind); not part of the pass
    /// rate.
    /// </summary>
    Skip
}
