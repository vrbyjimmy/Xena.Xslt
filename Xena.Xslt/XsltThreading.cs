// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
namespace Xena.Xslt;

/// <summary>On which thread a compilation or a transformation runs.</summary>
public enum XsltThreading
{
    /// <summary>A new thread with a large stack (<see cref="LargeStackRunner.StackSize"/>), so that deep recursion of a stylesheet does not exhaust the stack.</summary>
    NewThread,

    /// <summary>
    /// The calling thread, with the stack it has: a deep recursion fails with XPDY0130 when the stack is nearly used up, which on a thread
    /// of the usual 1 MB stack can be well below the default depth limit of 10,000 levels.
    /// </summary>
    CallingThread,
}
