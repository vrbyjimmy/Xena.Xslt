// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using Xena.XPath.Value;
using Xena.XPath.Xdm;

namespace Xena.Xslt;

/// <summary>
/// The outcome of a transformation: the principal result in raw form, as a
/// tree and serialised, plus secondary results and messages.
/// </summary>
public sealed record XsltTransformResult(XdmSequence PrincipalRaw, IXdmNode? PrincipalTree, string PrincipalSerialized, List<XsltTransformResult.SecondaryResult> SecondaryResults, List<string> Messages, string? PrincipalMethod, bool PrincipalIndent)
{
    /// <summary>Constructor without method and indent information.</summary>
    public XsltTransformResult(XdmSequence principalRaw, IXdmNode? principalTree, string principalSerialized, List<XsltTransformResult.SecondaryResult> secondaryResults, List<string> messages)
        : this(principalRaw, principalTree, principalSerialized, secondaryResults, messages, null, false)
    {
    }

    /// <summary>One xsl:result-document result.</summary>
    public sealed record SecondaryResult(string Href, XdmSequence Raw, IXdmNode? Tree, string Serialized)
    {}
}
