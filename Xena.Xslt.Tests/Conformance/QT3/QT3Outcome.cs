// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
namespace Xena.Xslt.Tests.Conformance.QT3;

/// <summary>
/// Status plus a short reason of one test case or assertion. A fail is either
/// conclusive (the assertion was evaluated and does not hold) or inconclusive
/// (it could not be evaluated: the test raised an error, the expected value
/// did not evaluate, the harness could not set the case up). Only a conclusive
/// fail makes a <c>not</c> assertion pass.
/// </summary>
public sealed record QT3Outcome(QT3Status Status, string Reason, bool Conclusive)
{
    /// <summary>
    /// The reason of an expected error raised with another error code: a fail
    /// with strict error codes, otherwise a note on a pass.
    /// </summary>
    public const string NoteErrorCode = "error-code";

    private static readonly QT3Outcome PassOutcome = new QT3Outcome(QT3Status.Pass, "", true);

    /// <summary>Get the plain pass outcome.</summary>
    public static QT3Outcome Pass()
    {
        return PassOutcome;
    }

    /// <summary>Create a pass with a note.</summary>
    public static QT3Outcome PassWithNote(string note)
    {
        return new QT3Outcome(QT3Status.Pass, note, true);
    }

    /// <summary>Create a conclusive fail.</summary>
    public static QT3Outcome Fail(string reason)
    {
        return new QT3Outcome(QT3Status.Fail, reason, true);
    }

    /// <summary>Create an inconclusive fail.</summary>
    public static QT3Outcome FailInconclusive(string reason)
    {
        return new QT3Outcome(QT3Status.Fail, reason, false);
    }

    /// <summary>Create a skip.</summary>
    public static QT3Outcome Skip(string reason)
    {
        return new QT3Outcome(QT3Status.Skip, reason, true);
    }

    /// <summary>Create a pass or a conclusive fail.</summary>
    public static QT3Outcome Of(bool pass, string reason)
    {
        return pass ? PassOutcome : Fail(reason);
    }

    /// <summary>Check whether this is a pass.</summary>
    public bool IsPass => Status == QT3Status.Pass;

    /// <summary>Check whether this is a fail.</summary>
    public bool IsFail => Status == QT3Status.Fail;

    /// <summary>Check whether this is a conclusive fail.</summary>
    public bool IsConclusiveFail => Status == QT3Status.Fail && Conclusive;

    /// <summary>Check whether this is a skip.</summary>
    public bool IsSkip => Status == QT3Status.Skip;
}
