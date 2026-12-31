// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using Xena.XPath;
using Xena.XPath.Serialize;
using Xena.XPath.Value;
using Xena.XPath.Xdm;
using Xena.Xslt;

namespace Xena.Xslt.Tests.Conformance;

/// <summary>
/// What an assertion is checked against: the outcome of one transformation, or
/// a part of it (a secondary result document, a message).
/// </summary>
public sealed record XSLT30Actual(string Output, XPathException? Error, List<XsltTransformResult.SecondaryResult> Secondaries, List<string> Messages, XdmSequence? RawValue, string ResultVar, string? BaseUri, string? IndentedMethod, bool Message, string? TreeXml, string? BaseOutputUri)
{
    /// <summary>The default name of the result variable.</summary>
    public const string DefaultResultVar = "result";

    /// <summary>
    /// Constructor for an output that is neither indented nor a message, without
    /// base output URI.
    /// </summary>
    public XSLT30Actual(string output, XPathException? error, List<XsltTransformResult.SecondaryResult> secondaries, List<string> messages, XdmSequence? rawValue, string resultVar, string? baseUri)
        : this(output, error, secondaries, messages, rawValue, resultVar, baseUri, null, false, null, null)
    {
    }

    /// <summary>Create the actual outcome of a failed transformation.</summary>
    public static XSLT30Actual OfError(XPathException error)
    {
        ValueEnforcer.NotNull(error, "Error");
        return new XSLT30Actual("", error, new(), new(), null, DefaultResultVar, null);
    }

    /// <summary>Create the actual outcome of a transformation result, for a test that asks for the serialised result.</summary>
    public static XSLT30Actual OfResult(XsltTransformResult result, bool initialFunction, string resultVar)
    {
        return OfResult(result, initialFunction, resultVar, true);
    }

    private static bool IsAllNodes(XdmSequence seq)
    {
        if (seq.IsEmpty)
            return false;
        foreach (var item in seq)
            if (!(item is IXdmNode))
                return false;
        return true;
    }

    /// <summary>Create the actual outcome of a transformation result, without a base output URI.</summary>
    public static XSLT30Actual OfResult(XsltTransformResult result, bool initialFunction, string resultVar, bool serialize)
    {
        return OfResult(result, initialFunction, resultVar, serialize, null);
    }

    /// <summary>Create the actual outcome of a transformation result.</summary>
    public static XSLT30Actual OfResult(XsltTransformResult result, bool initialFunction, string resultVar, bool serialize, string? baseOutputUri)
    {
        ValueEnforcer.NotNull(result, "Result");
        XdmSequence raw = result.PrincipalRaw;
        if (!initialFunction && result.PrincipalTree != null)
            raw = XdmSequence.Of(result.PrincipalTree);
        string output = result.PrincipalSerialized;
        string? method = result.PrincipalMethod;
        if (!serialize && (SerializationParams.MethodJson.Equals(method) || SerializationParams.MethodAdaptive.Equals(method)))
        {
            if (result.PrincipalTree != null)
                output = XdmSerializer.Serialize(XdmSequence.Of(result.PrincipalTree), new SerializationParams().SetMethod(SerializationParams.MethodXml));
            else
                if (!initialFunction && IsAllNodes(raw))
                {
                    // No tree was built (build-tree defaults to "no" for these
                    // methods), but the raw result is nodes only: the tree assertions
                    // see them as XML
                    output = XdmSerializer.Serialize(raw, new SerializationParams().SetMethod(SerializationParams.MethodXml));
                }
        }
        string? treeXml = null;
        if (!serialize &&
            result.PrincipalTree != null &&
            (SerializationParams.MethodHtml.Equals(method) || SerializationParams.MethodXhtml.Equals(method)))
            treeXml = XdmSerializer.Serialize(XdmSequence.Of(result.PrincipalTree), new SerializationParams().SetMethod(SerializationParams.MethodXml));
        return new XSLT30Actual(output, null, result.SecondaryResults, result.Messages, raw, resultVar, null, result.PrincipalIndent ? method : null, false, treeXml, baseOutputUri);
    }
}
