// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
namespace Xena.Xslt.Compile;

/// <summary>
/// Called once after all declarations of a stylesheet were compiled, for
/// checks across declarations.
/// </summary>
public interface ICompileFinisher
{
    /// <summary>Run the checks across declarations once all declarations are compiled.</summary>
    void Finish(CompileContext ctx);
}
