// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
namespace Xena.Xslt;

/// <summary>
/// Receives the messages of one transformation while it runs (see
/// XsltTransformRequest.setMessageListener(IXsltMessageListener)).
///
/// The methods are called synchronously, in the order the messages are
/// produced, on the thread that runs the transformation: normally the
/// large-stack worker thread of
/// com.helger.phoxtrot.xpath.LargeStackRunner, not the thread
/// that called <code>transform</code>. A listener is used by one
/// transformation at a time unless the implementation is thread-safe. A
/// runtime exception thrown by a method ends the transformation and reaches
/// the caller of <code>transform</code>.
/// </summary>
public interface IXsltMessageListener
{
    /// <summary>
    /// Called for every executed <code>xsl:message</code> and every failed
    /// <code>xsl:assert</code>, before a terminating one ends the
    /// transformation. A message inside an <code>xsl:try</code> whose error is
    /// caught, or inside output that is rolled back, has been reported already.
    /// </summary>
    void OnMessage(XsltMessage message);

    /// <summary>
    /// Called for a processor warning (kind EXsltMessageKind.WARNING):
    /// <code>warning-on-no-match="yes"</code> when no template rule matches an
    /// item, and <code>warning-on-multiple-match="yes"</code> when several rules
    /// of the same import precedence and priority match. Warnings are not part
    /// of XsltTransformResult.messages(). Does nothing by default.
    /// </summary>
      void OnWarning(XsltMessage warning)
    {}
}
