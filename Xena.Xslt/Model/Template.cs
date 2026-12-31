// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using Xena.XPath.Ast;
using Xena.XPath.Xdm;
using Xena.Xslt.Compile;
using Xena.Xslt.Instr;
using Xena.Xslt.Tree;

namespace Xena.Xslt.Model;

/// <summary>
/// A compiled xsl:template: a template rule (match pattern) and/or a named
/// template. Filled by the compiler and immutable afterwards.
/// </summary>
internal sealed class Template
{
    /// <summary>
    /// The xsl:context-item declaration of a template (XSLT 3.0 section
    /// 10.1.1): the required type (<code>null</code> if there is no
    /// <code>as</code> attribute) and the trimmed <code>use</code> value
    /// (required, optional or absent).
    /// </summary>
    public sealed record ContextItemDecl(SeqType? As, string Use)
    {}

    private readonly XslElement element;
    private readonly CompiledPattern? pattern;
    private readonly XdmQName? name;
    private readonly List<XdmQName> modes;
    private readonly bool allModes;
    private readonly double? priority;
    private readonly int precedence;
    private readonly int importLo;
    private readonly List<VariableDef> @params = new();
    private readonly SeqType @as;
    private ContextItemDecl? contextItem;
    private SequenceConstructor body = SequenceConstructor.Empty;

    /// <summary>
    /// Create a template. The import precedence and the import range for
    /// xsl:apply-imports are taken from the declaration element; the parameters,
    /// the context item declaration and the body are added afterwards.
    /// </summary>
    public Template(XslElement element, CompiledPattern? pattern, XdmQName? name, List<XdmQName> modes, bool allModes, double? priority, SeqType? @as)
    {
        this.element = element;
        this.pattern = pattern;
        this.name = name;
        this.modes = modes;
        this.allModes = allModes;
        this.priority = priority;
        this.precedence = element.Precedence;
        this.importLo = element.ImportLo;
        this.@as = @as!;
    }

    /// <summary>Get the declaring element.</summary>
    public XslElement Element => this.element;

    /// <summary>Get the match pattern.</summary>
    public CompiledPattern? Pattern => this.pattern;

    /// <summary>Get the template name.</summary>
    public XdmQName? Name => this.name;

    /// <summary>Get the modes of the template rule.</summary>
    public List<XdmQName> Modes => this.modes.Clone;

    /// <summary>Check whether the template rule applies in all modes.</summary>
    public bool IsAllModes => this.allModes;

    /// <summary>Get the explicit priority.</summary>
    public double? Priority => this.priority;

    /// <summary>Get the import precedence of the declaration.</summary>
    public int Precedence => this.precedence;

    /// <summary>Get the lower end of the import range for xsl:apply-imports.</summary>
    public int ImportLo => this.importLo;

    /// <summary>Get a copy of the template parameters.</summary>
    public List<VariableDef> Params => this.@params.Clone;

    /// <summary>Get the template parameters without copying.</summary>
    public List<VariableDef> ParamsView()
    {
        return this.@params;
    }

    /// <summary>Append a template parameter.</summary>
    public void AddParam(VariableDef param)
    {
        this.@params.Add(param);
    }

    /// <summary>Get the declared result type.</summary>
    public SeqType? As => this.@as;

    /// <summary>Get the xsl:context-item declaration.</summary>
    public ContextItemDecl? ContextItem => this.contextItem;

    /// <summary>Set the xsl:context-item declaration.</summary>
    public void SetContextItem(ContextItemDecl? contextItem)
    {
        this.contextItem = contextItem;
    }

    /// <summary>Get the compiled body of the template.</summary>
    public SequenceConstructor Body => this.body;

    /// <summary>Set the compiled body of the template.</summary>
    public void SetBody(SequenceConstructor body)
    {
        this.body = body;
    }

    public override string ToString()
    {
        return "template" +
            (this.name != null ? " name=" + this.name.EQName : "") +
            (this.pattern != null ? " match=" + this.pattern.Pattern.Source : "");
    }
}
