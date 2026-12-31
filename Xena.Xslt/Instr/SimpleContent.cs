// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using System.Text;
using Xena.XPath.Ops;
using Xena.XPath.Value;
using Xena.XPath.Xdm;

namespace Xena.Xslt.Instr;

/// <summary>
/// Constructing simple content (XSLT 3.0 section 5.7.2), as for the value of
/// xsl:attribute, xsl:value-of, xsl:comment, ...: zero-length text nodes are
/// dropped, adjacent text nodes merged, every other item atomized, and the
/// string values joined with the separator.
/// </summary>
internal sealed class SimpleContent
{
    private static readonly SimpleContent Instance = new SimpleContent();

    private SimpleContent()
    {}

    /// <summary>Join the string values of a sequence by the rules for simple content.</summary>
    public static string Join(XdmSequence seq, string separator)
    {
        // Fast path: a single atomic value (most attribute value templates and
        // xsl:value-of selects) is its own string value
        if (seq.Count == 1 && seq.Get(0) is XdmAtomic single)
            return Atomizer.GetStringValue(single);
        StringBuilder sb = new StringBuilder();
        bool first = true;
        bool lastText = false;
        foreach (var item in seq)
        {
            if (item is IXdmNode node && node.IsText)
            {
                string? s = node.Value;
                if (s!.IsEmpty)
                    continue;
                if (!lastText)
                {
                    if (!first)
                        sb.Append(separator);
                    first = false;
                }
                sb.Append(s);
                lastText = true;
                continue;
            }
            lastText = false;
            // Fast path: an atomic value is its own atomized value
            if (item is XdmAtomic atomic)
            {
                if (!first)
                    sb.Append(separator);
                sb.Append(Atomizer.GetStringValue(atomic));
                first = false;
                continue;
            }
            foreach (var atom in Atomizer.Atomize(XdmSequence.Of(item)))
            {
                if (!first)
                    sb.Append(separator);
                sb.Append(Atomizer.GetStringValue(atom));
                first = false;
            }
        }
        return sb.ToString();
    }

    /// <summary>
    /// The string value of XSLT 1.0 behaviour (XSLT 3.0 sections 5.6.1 and
    /// 11.4.3): the value is atomized, every item but the first is discarded and
    /// the first is converted to a string; an empty atomized value gives the
    /// zero-length string.
    /// </summary>
    public static string GetFirstItemString(XdmSequence seq)
    {
        XdmSequence atoms = Atomizer.Atomize(seq);
        return atoms.IsEmpty ? "" : Atomizer.GetStringValue(atoms.First);
    }
}
