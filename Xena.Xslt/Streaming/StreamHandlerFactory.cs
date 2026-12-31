// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using Xena.Xslt.Runtime;

namespace Xena.Xslt.Streaming;

/// <summary>
/// Creates the record handler of a consuming instruction for one streamed
/// execution: the per-item code of the instruction, with the state it keeps
/// across items (the parameters of <code>xsl:iterate</code>, the open group of
/// <code>xsl:for-each-group</code>).
/// </summary>
/// <param name="ctx">The context of the instruction.</param>
/// <param name="out">The output of the instruction (of its prong for xsl:fork).</param>
/// <param name="run">The streamed run.</param>
/// <returns>The record handler.</returns>
internal delegate IStreamRecordHandler StreamHandlerFactory(XsltContext ctx, IXsltOutput @out, StreamedRun run);
