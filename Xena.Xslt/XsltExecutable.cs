// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using System.Xml;
using Xena.XPath;
using Xena.XPath.Context;
using Xena.XPath.Xdm.Schema;

namespace Xena.Xslt;

/// <summary>
/// A compiled stylesheet. Immutable and usable from several threads at once. Its
/// model is filled during compilation and not guarded afterwards, so it must be
/// handed to other threads safely (a <code>final</code> or <code>volatile</code>
/// field, a concurrent collection, an executor or the start of the thread);
/// through a plain field another thread may see it incomplete.
/// </summary>
public interface XsltExecutable
{
    /// <summary>Run the transformation described by the request and return its results.</summary>
    XsltTransformResult Transform(XsltTransformRequest request);

    /// <summary>
    /// Transform and write the serialized principal result to an output stream
    /// instead of returning it, encoded with the encoding of the output
    /// definition (UTF-16 is written big-endian with a byte order mark). Where
    /// the unnamed xsl:output allows it (not schema-aware, an explicit method
    /// that builds a tree, no xsl:result-document in the stylesheet, no indentation, item separator,
    /// standalone or doctype-system declaration for xml and xhtml, no
    /// Content-Type meta element for html and xhtml, no character map or
    /// normalisation for text), the result is also written while it is built,
    /// so that it never exists as a whole; otherwise it is built in full and
    /// then written. The output is the same either way.
    /// </summary>
      XsltTransformResult Transform(XsltTransformRequest request, Stream os)
    {
        throw new NotSupportedException("Writing to a stream is not supported by " + GetType().Name);
    }

    /// <summary>
    /// Transform and write the serialized principal result to a writer instead
    /// of returning it: the same characters as
    /// XsltTransformResult.principalSerialized() of
    /// .transform(XsltTransformRequest). The encoding of the output
    /// definition only decides which characters are written as character
    /// references. See Stream)
    /// for when the result is written while it is built.
    /// </summary>
      XsltTransformResult Transform(XsltTransformRequest request, TextWriter writer)
    {
        throw new NotSupportedException("Writing to a writer is not supported by " + GetType().Name);
    }

    /// <summary>
    /// Transform and pass the principal result tree to SAX handlers instead of
    /// returning it, with the events of
    /// LexicalHandler)
    /// for the tree. Where the stylesheet allows it (not schema-aware, no
    /// xsl:result-document in the stylesheet, an unnamed xsl:output that builds
    /// a tree), the events are passed on while the result is built, so that it
    /// never exists as a whole; otherwise the tree is built in full and then
    /// passed on. The events are the same either way. A SAXException of
    /// a handler stops the transformation at once.
    /// </summary>
      XsltTransformResult Transform(XsltTransformRequest request, XmlWriter writer)
    {
        throw new NotSupportedException("Passing the result to SAX handlers is not supported by " +
            GetType().Name);
    }

    /// <summary>
    /// Create the static context for standalone XPath expressions and patterns of
    /// a host (e.g. a Schematron executor) that use the declarations of this
    /// stylesheet: they see what an expression written on the principal
    /// stylesheet element sees, i.e. its namespaces, base URI,
    /// xpath-default-namespace and default collation, the stylesheet functions
    /// (xsl:function) together with the XSLT functions such as
    /// <code>current()</code> and <code>key()</code>, the global variables and
    /// parameters, and the decimal formats. The host may declare further
    /// namespaces and variables on the returned object. Its function library is
    /// the frozen one of the stylesheet (see
    /// com.helger.phoxtrot.xpath.fn.FunctionLibrary.freeze()), so
    /// registering into it throws.
    /// </summary>
      StaticContext CreateStaticContext()
    {
        throw new NotSupportedException("Host expressions are not supported by " + GetType().Name);
    }

    /// <summary>
    /// Prepare the evaluation of expressions compiled against
    /// .createStaticContext() for one source document, set up like a
    /// transformation with the same request: global context item (with
    /// whitespace stripping), global variables and parameters evaluated on first
    /// use, keys, and the resolvers and limits of the request.
    /// </summary>
      XsltEvaluation CreateEvaluation(XsltTransformRequest request)
    {
        throw new NotSupportedException("Host expressions are not supported by " + GetType().Name);
    }

    /// <summary>Get the in-scope schema definitions of the stylesheet.</summary>
      IXdmSchemaSet? SchemaSet => null;

    /// <summary>Check whether type annotations of source documents are to be stripped.</summary>
      bool IsStripInputTypeAnnotations => false;

    /// <summary>
    /// Explain how the stylesheet was compiled: per mode its template rules in the order the rule
    /// search tries them, where the rule index keeps each rule and how its pattern is matched; per
    /// stylesheet function whether it is pure and whether its values are kept across runs, with the
    /// explanation of its body expressions; the global variables and keys; and whether the principal
    /// result can be written while it is built. The explanation reads what the compilation stored and
    /// costs nothing at run time; it changes nothing a transformation reads.
    /// </summary>
      ExplainNode Explain()
    {
        throw new NotSupportedException("Explaining is not supported by " + GetType().Name);
    }
}
