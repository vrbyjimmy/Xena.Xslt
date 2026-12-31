// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using Xena.XPath.Xdm;

namespace Xena.Xslt.Runtime;

/// <summary>
/// Where a ResultDrain writes the parts of the principal result that
/// can no longer change: a serializer or a SAX content handler. Serialization
/// errors are thrown as com.helger.phoxtrot.xpath.XPathException; the
/// drain records them and raises the first one at the end.
/// </summary>
public interface IResultDrainSink
{
    /// <summary>Write a complete node with its subtree.</summary>
    void WriteNode(IXdmNode node);

    /// <summary>
    /// Write the start tag of an element whose children follow as separate
    /// parts.
    /// </summary>
    void StartElement(IXdmNode element);

    /// <summary>Write the end tag of the innermost started element.</summary>
    void EndElement();

    /// <summary>Complete the result after its last part.</summary>
    void Finish();

    /// <summary>Pass on what was written so far, after an error.</summary>
    void Flush();
}
