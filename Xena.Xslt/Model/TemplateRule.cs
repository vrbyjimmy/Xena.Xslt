// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using Xena.Xslt.Compile;

namespace Xena.Xslt.Model;

/// <summary>
/// One template rule of a mode: a template with one alternative of its match
/// pattern (a union pattern without explicit priority gives one rule per
/// alternative, XSLT 3.0 section 6.4), its priority and its position in the
/// declaration order.
/// </summary>
internal sealed class TemplateRule
{
    private readonly Template template;
    private readonly CompiledPattern pattern;
    private readonly double priority;
    private readonly int order;

    /// <summary>Create a template rule.</summary>
    public TemplateRule(Template template, CompiledPattern pattern, double priority, int order)
    {
        this.template = template;
        this.pattern = pattern;
        this.priority = priority;
        this.order = order;
    }

    /// <summary>Get the owning template.</summary>
    public Template Template => this.template;

    /// <summary>Get the pattern alternative of this rule.</summary>
    public CompiledPattern Pattern => this.pattern;

    /// <summary>Get the priority of this rule.</summary>
    public double Priority => this.priority;

    /// <summary>Get the import precedence of the owning template.</summary>
    public int Precedence => this.template.Precedence;

    /// <summary>Get the position of this rule in the declaration order.</summary>
    public int Order => this.order;

    public override string ToString()
    {
        return "rule " + this.pattern.Pattern.Source + " priority " + this.priority + " precedence " + Precedence;
    }
}
