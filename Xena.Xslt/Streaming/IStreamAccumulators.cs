// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using Xena.XPath.Xdm;
using Xena.Xslt.Util;

namespace Xena.Xslt.Streaming;

/// <summary>
/// The accumulators of a streamed document, computed as the reader advances
/// (XSLT 3.0 section 18.2.9): the start-phase rules when a node is entered, the
/// end-phase rules when it is complete. Every rule of a streamable accumulator
/// is motionless, so a node's value needs nothing but the node and its
/// ancestors. The values are kept only while the node is.
/// </summary>
internal interface IStreamAccumulators
{
    /// <summary>
    /// Apply the start-phase rules of the accumulators to a node that was just
    /// entered.
    /// </summary>
    void Enter(IXdmNode node);

    /// <summary>Apply the end-phase rules of the accumulators to a node that is complete.</summary>
    void Exit(IXdmNode node);

    /// <summary>Release the values of a node and its subtree, when it is dropped.</summary>
    void Forget(IXdmNode node);
}
