// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
namespace Xena.Xslt;

/// <summary>What produced an XsltMessage.</summary>
public enum XsltMessageKind
{
    /// <summary>An executed <code>xsl:message</code> instruction (XSLT 3.0 section 23.1).</summary>
    Message,
    /// <summary>A failed <code>xsl:assert</code> instruction (XSLT 3.0 section 23.2).</summary>
    Assertion,
    /// <summary>
    /// A warning of the processor, e.g. for <code>warning-on-no-match</code> or
    /// <code>warning-on-multiple-match</code> of <code>xsl:mode</code>.
    /// </summary>
    Warning
}
