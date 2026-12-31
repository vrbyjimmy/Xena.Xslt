// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using Xena.XPath.Ast;
using Xena.XPath.Context;
using Xena.XPath.Eval;
using Xena.XPath.Value;
using Xena.XPath.Xdm;
using Xena.Xslt.Compile;
using Xena.Xslt.Instr;
using Xena.Xslt.Runtime;
using Xena.Xslt.Tree;

namespace Xena.Xslt.Model;

/// <summary>
/// A compiled xsl:variable, xsl:param or xsl:with-param (XSLT 3.0 section 9):
/// name, value from select or content, required type.
/// </summary>
internal sealed class VariableDef
{
    private readonly XslElement element;
    private readonly VariableKind kind;
    private readonly XdmQName name;
    private readonly XPathExpr? select;
    private readonly SequenceConstructor? body;
    private readonly SeqType @as;
    private readonly bool tunnel;
    private readonly bool required;
    // The slot of a parameter bound by slot; set once while compiling, null for
    // a definition that is not bound by slot
    private VariableSlot? slot;
    // The slot of the variable if the value is only a reference to a variable bound by slot
    // (select="$v" without content), otherwise null
    private readonly VariableSlot? selectFrameSlot;

    /// <summary>Create a variable or parameter definition.</summary>
    public VariableDef(XslElement element, VariableKind kind, XdmQName name, XPathExpr? select, SequenceConstructor? body, SeqType? @as, bool tunnel, bool required)
    {
        this.element = element;
        this.kind = kind;
        this.name = name;
        this.select = select;
        this.body = body;
        this.@as = @as!;
        this.tunnel = tunnel;
        this.required = required;
        this.selectFrameSlot = select != null &&
            (body == null || body.IsEmpty) &&
            select.Expression is IExpr.VarRefExpr @ref ? select.StaticContext
            .GetFrameVariable(@ref.Name)
                                                                                                                                                                                  : null;
    }

    /// <summary>Get the declaring element.</summary>
    public XslElement Element => this.element;

    /// <summary>Get the kind of declaration.</summary>
    public VariableKind Kind => this.kind;

    /// <summary>Get the variable name.</summary>
    public XdmQName Name => this.name;

    /// <summary>Get the select expression.</summary>
    public XPathExpr? Select => this.select;

    /// <summary>Get the sequence constructor.</summary>
    public SequenceConstructor? Body => this.body;

    /// <summary>Get the declared type.</summary>
    public SeqType? As => this.@as;

    /// <summary>Get the slot of a parameter bound by slot.</summary>
    public VariableSlot? Slot => this.slot;

    /// <summary>Get the slot of a parameter that must be bound by slot.</summary>
    public VariableSlot SlotOrThrow
    {
        get
        {
            if (this.slot == null)
                throw new InvalidOperationException("The parameter $" + this.name.EQName + " has no slot");
            return this.slot;
        }
    }


    public VariableSlot? SelectFrameSlot => this.selectFrameSlot;

    /// <summary>Set the slot of a parameter. Only while compiling.</summary>
    public void SetSlot(VariableSlot slot)
    {
        this.slot = slot;
    }

    /// <summary>Check whether this is a tunnel parameter.</summary>
    public bool IsTunnel => this.tunnel;

    /// <summary>Check whether the parameter is required.</summary>
    public bool IsRequired => this.required;

    /// <summary>
    /// Convert a value to the declared type (function conversion rules). Without
    /// an <code>as</code> attribute the value is returned unchanged.
    /// </summary>
    public XdmSequence Convert(XdmSequence value, XsltContext ctx)
    {
        if (this.@as == null)
            return value;
        return SequenceTypeMatcher.Convert(value, this.@as, ctx.DynamicContext, this.kind.TypeErrorCode);
    }

    /// <summary>
    /// Evaluate the value from select or content (for a parameter: its default
    /// value) and convert it to the declared type (XSLT 3.0 section 9.3). The
    /// select expression is evaluated in the given context. A non-empty
    /// sequence constructor runs in temporary output state; with an
    /// <code>as</code> attribute it yields the constructed sequence, without one
    /// a new document node (a temporary tree, section 9.4) whose base URI is the
    /// static base URI of the declaration. With neither select nor content the
    /// value is the empty sequence if <code>as</code> is given, else the
    /// zero-length string.
    /// </summary>
    public XdmSequence Evaluate(XsltContext ctx)
    {
        XdmSequence value;
        if (this.select != null)
            value = this.select.Evaluate(ctx);
        else
            if (this.body != null && !this.body.IsEmpty)
            {
                // A sequence constructor body is evaluated in temporary output state
                XsltContext bodyCtx = Engine.WithTemporaryOutputState(ctx);
                if (this.@as != null)
                {
                    SequenceOutput @out = new SequenceOutput();
                    this.body.Execute(bodyCtx, @out);
                    value = @out.Sequence;
                }
                else
                {
                    // A temporary tree (XSLT 3.0 section 9.4)
                    IXdmNode doc = IXdmNode.CreateDocument();
                    string? @base = this.element.StaticBaseUri;
                    if (@base != null)
                        doc.BaseUri = @base;
                    ContentOutput @out = new ContentOutput(doc);
                    this.body.Execute(bodyCtx, @out);
                    @out.FinishTree();
                    value = XdmSequence.Of(doc);
                }
            }
            else
                value = this.@as != null ? XdmSequence.Empty : XdmSequence.Of(XdmAtomic.String(""));
        return Convert(value, ctx);
    }

    public override string ToString()
    {
        return this.kind + " $" + this.name.EQName;
    }
}
