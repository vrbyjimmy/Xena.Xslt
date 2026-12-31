// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using Xena.XPath.Xdm;

namespace Xena.Xslt.Streaming;

/// <summary>
/// Processes the records of a streamed document, in document order (see
/// <see cref="StreamedRun.Drive"/>).
/// The records of one handler are its population: a consuming instruction, or
/// one prong of an <code>xsl:fork</code>.
/// </summary>
internal interface IStreamRecordHandler
{
    /// <summary>Process one record of this handler's population.</summary>
    void Handle(IXdmNode record, int position);

    /// <summary>
    /// Check whether the handler is finished. The default implementation returns
    /// <code>false</code>.
    /// </summary>
    bool IsDone => false;

    /// <summary>
    /// Check whether the handler retains the records it is given. The default
    /// implementation returns <code>false</code>.
    /// </summary>
    bool IsRetaining => false;

    /// <summary>
    /// Called once at the end of the document, unless the handler is
    /// done: what the instruction owes after its last item
    /// (<code>xsl:on-completion</code>, the last group).
    /// </summary>
    void Complete()
    {
    }

    /// <summary>A handler that only processes each record.</summary>
    /// <param name="handle">Processes one record with its position.</param>
    /// <returns>The handler.</returns>
    static IStreamRecordHandler Of(Action<IXdmNode, int> handle) => new SimpleHandler(handle);

    private sealed class SimpleHandler(Action<IXdmNode, int> handle) : IStreamRecordHandler
    {
        public void Handle(IXdmNode record, int position) => handle(record, position);
    }
}
