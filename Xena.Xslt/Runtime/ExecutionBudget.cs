// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using Xena.XPath;

namespace Xena.Xslt.Runtime;

/// <summary>
/// The execution limits of a transformation: the number of executed
/// instructions and the nesting depth of templates and functions, both
/// XPDY0130 when exceeded. A transformation started by
/// <code>fn:transform</code> spends from the budget of its caller (see
/// com.helger.phoxtrot.xslt.XsltTransformRequest.setSharedBudget(ExecutionBudget)),
/// so nesting transformations cannot multiply what one request may execute.
/// </summary>
public sealed class ExecutionBudget
{
    private readonly long maxSteps;
    private readonly int maxDepth;
    private long steps;
    private int depth;

    /// <summary>Create a new budget with the given limits.</summary>
    public ExecutionBudget(long maxSteps, int maxDepth)
    {
        this.maxSteps = maxSteps;
        this.maxDepth = maxDepth;
    }

    /// <summary>Count one executed instruction.</summary>
    public bool Step()
    {
        // With Long.MAX_VALUE as limit the counter would wrap only after 2^63 steps
        if (++this.steps > maxSteps)
            throw new XPathException("XPDY0130", "The transformation executed more than " + this.maxSteps + " instructions");
        return (this.steps & 1023) == 0;
    }

    /// <summary>Enter a template or function invocation (or a nested transformation).</summary>
    public void EnterDepth()
    {
        if (++this.depth > maxDepth)
        {
            this.depth--;
            throw new XPathException("XPDY0130", "Templates and functions are nested more than " + this.maxDepth + " levels deep");
        }
    }

    /// <summary>
    /// Leave a template or function invocation: the counterpart of
    /// .enterDepth(), called once for each call of it that did not
    /// throw.
    /// </summary>
    public void LeaveDepth()
    {
        this.depth--;
    }

    /// <summary>Get the step limit.</summary>
    public long MaxSteps => this.maxSteps;

    /// <summary>Get the number of steps counted so far.</summary>
    public long Steps => this.steps;

    /// <summary>Get the current nesting depth.</summary>
    public int Depth => this.depth;
}
