// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using Xena.XPath.Serialize;
using Xena.Xslt.Model;

namespace Xena.Xslt.Compile;

/// <summary>
/// Adjusts the serialization parameters created from an output definition
/// (e.g. character maps from use-character-maps).
/// </summary>
internal delegate void OutputCustomizer(CompiledStylesheet stylesheet, OutputDefinition definition, SerializationParams @params);
