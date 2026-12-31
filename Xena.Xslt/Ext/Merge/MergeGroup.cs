// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using Xena.XPath.Value;

namespace Xena.Xslt.Ext.Merge;

/// <summary>
/// The current merge group (XSLT 3.0 section 15.6): all items of the group and
/// the items per named merge source.
/// </summary>
internal sealed record MergeGroup(XdmSequence Items, IReadOnlyDictionary<string, XdmSequence> BySource)
{}
