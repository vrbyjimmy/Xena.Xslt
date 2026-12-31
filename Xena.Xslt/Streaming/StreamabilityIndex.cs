// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using Xena.XPath.Ast;
using Xena.XPath.Pattern;
using Xena.Xslt.Tree;
using Xena.Xslt.Util;

namespace Xena.Xslt.Streaming;

/// <summary>
/// The parsed expressions, patterns and sequence types of a stylesheet, keyed
/// by the element they are written on and their text. The compiled instructions
/// do not expose their operands, so the compiler records them here while it
/// compiles, and XsltStreamability reads them back while it walks the
/// stylesheet tree. The text of a text value template part is recorded on the
/// element containing the text node, exactly as the compiler compiles it.
/// <para/>
/// The compiler fills an index only when streamability declarations are binding
/// (<c>XsltCompileOptions.IsEnforceStreamability</c>); a
/// lookup that finds nothing makes the analysis fail closed.
/// </summary>
internal sealed class StreamabilityIndex
{
    // XslElement has identity semantics, so these maps are identity maps
    private readonly Dictionary<XslElement, Dictionary<string, IExpr>> expressions = new();
    private readonly Dictionary<XslElement, Dictionary<string, XsltPattern>> patterns = new();
    private readonly Dictionary<XslElement, Dictionary<string, SeqType>> types = new();

    /// <summary>Create an empty index.</summary>
    public StreamabilityIndex()
    {}

    /// <summary>Record the parsed expression of an expression text written on an element.</summary>
    public void AddExpression(XslElement element, string text, IExpr expr)
    {
        this.expressions.ComputeIfAbsent(element, k => new()).Put(text, expr);
    }

    /// <summary>Get the parsed expression recorded for an expression text on an element.</summary>
    public IExpr? GetExpression(XslElement element, string text)
    {
        var map = this.expressions.Get(element);
        return map == null ? null : map.Get(text);
    }

    /// <summary>Get all expressions recorded on an element.</summary>
    public List<IExpr> GetAllExpressions(XslElement element)
    {
        var map = this.expressions.Get(element);
        return map == null ? new() : new(map.Values);
    }

    /// <summary>Record the parsed pattern of a pattern text written on an element.</summary>
    public void AddPattern(XslElement element, string text, XsltPattern pattern)
    {
        this.patterns.ComputeIfAbsent(element, k => new()).Put(text, pattern);
    }

    /// <summary>Get the parsed pattern recorded for a pattern text on an element.</summary>
    public XsltPattern? GetPattern(XslElement element, string text)
    {
        var map = this.patterns.Get(element);
        return map == null ? null : map.Get(text);
    }

    /// <summary>
    /// Record the parsed sequence type of a sequence type text written on an
    /// element.
    /// </summary>
    public void AddSequenceType(XslElement element, string text, SeqType type)
    {
        this.types.ComputeIfAbsent(element, k => new()).Put(text, type);
    }

    /// <summary>
    /// Get the parsed sequence type recorded for a sequence type text on an
    /// element.
    /// </summary>
    public SeqType? GetSequenceType(XslElement element, string text)
    {
        var map = this.types.Get(element);
        return map == null ? null : map.Get(text);
    }
}
