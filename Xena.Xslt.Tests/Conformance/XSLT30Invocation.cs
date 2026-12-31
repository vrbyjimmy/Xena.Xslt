// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using Xena.XPath.Xdm;

namespace Xena.Xslt.Tests.Conformance;

/// <summary>
/// The <code>&lt;test&gt;</code> element of a test case: what to compile and how
/// to invoke it.
/// </summary>
public sealed record XSLT30Invocation(List<XSLT30Environment.Module> Stylesheets, List<XSLT30Environment.Module> Packages, XSLT30Invocation.Entry? InitialTemplate, XSLT30Invocation.Entry? InitialMode, XSLT30Invocation.Entry? InitialFunction, List<XSLT30Param> Params, string? ContextItemSelect, XSLT30Invocation.OutputSpec? Output, OrderedDictionary<string, string> Namespaces)
{
    /// <summary>
    /// An <code>&lt;initial-template&gt;</code>, <code>&lt;initial-mode&gt;</code>
    /// or <code>&lt;initial-function&gt;</code>.
    /// </summary>
    public sealed record Entry(XdmQName? Name, string LexicalName, string Select, List<XSLT30Param> Params, OrderedDictionary<string, string> Namespaces)
    {
        /// <summary>Check whether the name cannot be resolved.</summary>
        public bool IsNameUnresolved => Name == null && LexicalName.Length != 0;
    }

    /// <summary>An <code>&lt;output&gt;</code>.</summary>
    public sealed record OutputSpec(string File, string Serialize, string ResultVar, string Tree)
    {
        /// <summary>Constructor without the tree attribute.</summary>
        public OutputSpec(string file, string serialize, string resultVar)
            : this(file, serialize, resultVar, "")
        {
        }
    }
}
