// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
namespace Xena.Xslt;

/// <summary>
/// Receives the warnings of the stylesheet compiler (see
/// XsltCompileOptions.setCompileWarningListener(IXsltCompileWarningListener)). It is called
/// while the stylesheet is compiled, on the thread that compiles (with the default threading a
/// worker thread of com.helger.phoxtrot.xpath.LargeStackRunner), in the order the compiler
/// finds them. A runtime exception thrown by the listener ends the compilation.
/// </summary>
public interface IXsltCompileWarningListener
{
    /// <summary>Called for one warning.</summary>
    void OnWarning(XsltCompileWarning warning);
}
