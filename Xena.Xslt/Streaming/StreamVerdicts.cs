// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using Xena.XPath.Xdm;
using Xena.Xslt.Tree;
using Xena.Xslt.Util;

namespace Xena.Xslt.Streaming;

/// <summary>
/// What the streamability analysis (XsltStreamability) proved
/// guaranteed streamable: the input of streamed execution. Filled once at the
/// end of compilation and only read afterwards.
/// <para/>
/// Fail closed: a declaration the analysis rejected (a template rule of a
/// streamable mode, a declared-streamable function or accumulator, a streamable
/// <code>xsl:merge-source</code>) makes the verdicts of every construct
/// unusable, because the analysis of one construct trusts the declarations of
/// the others. That can only happen when streamability is not enforced
/// (with enforcement the compilation fails instead).
/// </summary>
internal sealed class StreamVerdicts
{
    private readonly HashSet<XdmQName> streamableModes = new();
    private readonly HashSet<XdmQName> streamableAccumulators = new();
    private readonly HashSet<XslElement> sourceDocuments = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<XslElement> motionlessWrappers = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<XslElement> streamedMerges = new(ReferenceEqualityComparer.Instance);
    private bool declarationsFailed;

    /// <summary>
    /// Create empty verdicts: until something is added, every query answers
    /// <code>false</code>.
    /// </summary>
    public StreamVerdicts()
    {}

    internal void AddStreamableMode(XdmQName mode)
    {
        this.streamableModes.Add(mode);
    }

    internal void AddStreamableAccumulator(XdmQName name)
    {
        this.streamableAccumulators.Add(name);
    }

    internal void AddSourceDocument(XslElement el)
    {
        this.sourceDocuments.Add(el);
    }

    internal void AddMotionlessWrapper(XslElement el)
    {
        this.motionlessWrappers.Add(el);
    }

    internal void AddStreamedMerge(XslElement el)
    {
        this.streamedMerges.Add(el);
    }

    /// <summary>
    /// Record that the analysis rejected a declaration (see the class
    /// description): from now on every query of these verdicts answers
    /// <code>false</code>, whatever was added before or after.
    /// </summary>
    internal void SetDeclarationsFailed()
    {
        this.declarationsFailed = true;
    }

    /// <summary>Check whether a mode is streamable.</summary>
    public bool IsModeStreamable(XdmQName? mode)
    {
        return !this.declarationsFailed && mode != null && this.streamableModes.Contains(mode);
    }

    /// <summary>Check whether an accumulator is streamable.</summary>
    public bool IsAccumulatorStreamable(XdmQName? name)
    {
        return !this.declarationsFailed && name != null && this.streamableAccumulators.Contains(name);
    }

    /// <summary>Check whether an <code>xsl:source-document</code> element is streamable.</summary>
    public bool IsSourceDocumentStreamable(XslElement? el)
    {
        return !this.declarationsFailed && el != null && this.sourceDocuments.Contains(el);
    }

    /// <summary>
    /// Check whether a literal result element is a motionless wrapper around the
    /// consumer of a streamed body.
    /// </summary>
    public bool IsMotionlessWrapper(XslElement? el)
    {
        return !this.declarationsFailed && el != null && this.motionlessWrappers.Contains(el);
    }

    /// <summary>
    /// Check whether an <code>xsl:merge</code> element may read its streamable
    /// merge sources as streams.
    /// </summary>
    public bool IsStreamedMerge(XslElement? el)
    {
        return !this.declarationsFailed && el != null && this.streamedMerges.Contains(el);
    }

    public bool IsDeclarationsFailed => this.declarationsFailed;



    public HashSet<XdmQName> AllStreamableAccumulators => new(this.streamableAccumulators);



    public List<XslElement> AllStreamedElements
    {
        get
        {
            List<XslElement> ret = new(this.sourceDocuments);
            ret.AddAll(this.streamedMerges);
            // The sets are identity sets without an order: by line for a stable explanation
            ret.Sort((a, b) => a.Line != b.Line ? a.Line.CompareTo(b.Line) : a.Column.CompareTo(b.Column));
            return ret;
        }
    }
}
