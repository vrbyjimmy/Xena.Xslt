// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using System.Text;
using Xena.Xslt.Instr;
using Xena.Xslt.Runtime;

namespace Xena.Xslt.Compile;

/// <summary>
/// A compiled attribute value template or text value template: fixed text and XPath expressions. The
/// value of each expression is atomized and its items joined with a single space (XSLT 3.0 section
/// 5.6.1).
/// </summary>
internal sealed class Avt
{
    private readonly object[] parts;
    private readonly bool textValueTemplate;

    /// <summary>Create a value template from its parts.</summary>
    public Avt(List<object> parts, bool textValueTemplate)
    {
        this.parts = parts.ToArray();
        this.textValueTemplate = textValueTemplate;
    }

    /// <summary>
    /// Evaluate one expression of the template and turn its value into a
    /// string by the rules for simple content: zero-length text nodes dropped,
    /// adjacent text nodes merged, the items atomised and joined with single
    /// spaces.
    /// </summary>
    /// <summary>
    /// The effective value of one expression of the template (XSLT 3.0 sections
    /// 5.6.1 and 5.6.2): zero-length text nodes are dropped and adjacent text
    /// nodes merged before the items are joined with spaces. In an attribute
    /// value template on an element processed with XSLT 1.0 behaviour (its
    /// expressions are compiled in XPath 1.0 compatibility mode) only the first
    /// atomized item counts (section 5.6.1); a text value template never has
    /// that mode.
    /// </summary>
    private string EvaluatePart(XPathExpr expr, XsltContext ctx)
    {
        if (!this.textValueTemplate && expr.StaticContext.IsXPath10Compatibility)
            return SimpleContent.GetFirstItemString(expr.Evaluate(ctx));
        return SimpleContent.Join(expr.Evaluate(ctx), " ");
    }

    /// <summary>Check whether the template is constant.</summary>
    public bool IsConstant
    {
        get
        {
            foreach (var part in this.parts)
                if (part is XPathExpr)
                    return false;
            return true;
        }
    }

    /// <summary>Get the fixed value of a constant template.</summary>
    public string? ConstantValue
    {
        get
        {
            if (!IsConstant)
                return null;

            StringBuilder sb = new StringBuilder();
            foreach (var part in this.parts)
                sb.Append((string)part);
            return sb.ToString();
        }
    }

    /// <summary>
    /// Evaluate the template: the fixed text and the string values of the
    /// expressions (see XsltContext))
    /// concatenated in order, without separators between the parts.
    /// </summary>
    public string Evaluate(XsltContext ctx)
    {
        if (this.parts.Length == 1)
            return this.parts[0] is XPathExpr expr ? EvaluatePart(expr, ctx) : (string)this.parts[0];

        StringBuilder sb = new StringBuilder();
        foreach (var part in this.parts)
            if (part is XPathExpr expr)
                sb.Append(EvaluatePart(expr, ctx));
            else
                sb.Append((string)part);
        return sb.ToString();
    }
}
