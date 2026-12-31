// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using Xena.XPath.Value;
using Xena.XPath.Xdm;

namespace Xena.Xslt.Runtime;

/// <summary>
/// Where a sequence constructor writes its result (XSLT 3.0 section 5.7). Two
/// kinds exist: a SequenceOutput keeps the items as they are (the
/// result of xsl:function, of xsl:variable with an <code>as</code> attribute,
/// ...), a ContentOutput builds the children of an element or document
/// node by the rules for constructing complex content (atomic values become
/// text, adjacent text is merged, attributes are attached, ...).
/// </summary>
public interface IXsltOutput
{
    /// <summary>
    /// Append an existing item. Its identity is kept where items are kept as
    /// they are; where content is built, a node is copied (with its namespaces).
    /// </summary>
    void Append(IXdmItem item);

    /// <summary>
    /// Append a node that was just constructed by an instruction: it has no
    /// parent and nobody else refers to it, so a content builder may adopt it
    /// without copying. The node must be complete when it is appended.
    /// </summary>
    void AppendNew(IXdmNode node);

    /// <summary>Append a new text node.</summary>
      void AppendText(string text)
    {
        AppendNew(IXdmNode.CreateText(text));
    }

    /// <summary>Append all items of a sequence via .append(IXdmItem).</summary>
      void AppendAll(XdmSequence seq)
    {
        foreach (var item in seq)
            Append(item);
    }

    /// <summary>
    /// An instruction that constructs a document node (xsl:document, xsl:copy of
    /// a document node) may write the content of that node straight into the
    /// output instead, when the output would only replace the document node by
    /// its children anyway.
    /// </summary>
      IXsltOutput? DocumentContentOutput => null;
}
