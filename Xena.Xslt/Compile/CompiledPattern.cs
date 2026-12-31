// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using Xena.XPath.Context;
using Xena.XPath.Pattern;
using Xena.XPath.Xdm;
using Xena.Xslt.Runtime;

namespace Xena.Xslt.Compile;

/// <summary>
/// A pattern with the static context it was compiled with; matching uses that
/// static context (function library, namespaces) and only global variables.
/// </summary>
internal sealed record CompiledPattern(XsltPattern Pattern, StaticContext StaticContext)
{
    /// <summary>
    /// Match an item with the static context of the pattern and the pattern
    /// context of the engine. An item that <c>XsltPattern.CanMatch</c>
    /// rejects is answered without creating a context, unless the match tests that
    /// itself first (<c>XsltPattern.IsCanMatchTestedByMatches</c>).
    /// </summary>
    public bool Matches(IXdmItem item, XsltContext ctx)
    {
        // Optimisation: a union of paths tests the last steps in its match anyway, so a pre-test would
        // test them twice for every item that can match
        if (!Pattern.IsCanMatchTestedByMatches && !Pattern.CanMatch(item))
        {
            // No context is created for an item that cannot match; the
            // cancellation check stays as in the match itself
            ctx.Engine.PatternContext.CheckInterrupt();
            return false;
        }
        return Pattern.Matches(item, ctx.Engine.GetPatternContext(StaticContext));
    }
}
