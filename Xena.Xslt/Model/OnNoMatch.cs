// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
namespace Xena.Xslt.Model;

/// <summary>The on-no-match values of xsl:mode (XSLT 3.0 section 6.7).</summary>
internal enum OnNoMatch
{
    /// <summary>on-no-match="deep-copy"</summary>
    DeepCopy,

    /// <summary>on-no-match="shallow-copy"</summary>
    ShallowCopy,

    /// <summary>on-no-match="deep-skip"</summary>
    DeepSkip,

    /// <summary>on-no-match="shallow-skip"</summary>
    ShallowSkip,

    /// <summary>on-no-match="text-only-copy"</summary>
    TextOnlyCopy,

    /// <summary>on-no-match="fail"</summary>
    Fail,
}
