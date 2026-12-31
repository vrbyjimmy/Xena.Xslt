// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using Xena.XPath.Xdm;

namespace Xena.Xslt.Model;

/// <summary>
/// The xsl:strip-space and xsl:preserve-space declarations of a stylesheet
/// (XSLT 3.0 section 4.4.2). For an element name the matching rule with the
/// highest import precedence, then the highest priority, then the last one
/// wins.
/// </summary>
public sealed class SpaceRules
{
    /// <summary>
    /// One name test of an elements attribute: a QName, <code>*</code>
    /// (both wildcard flags set), <code>prefix:*</code> / <code>Q{uri}*</code>
    /// (any local name) or <code>*:local</code> (any namespace), whether it comes
    /// from xsl:strip-space (<code>strip</code>) or xsl:preserve-space, and the
    /// import precedence of the declaration.
    /// </summary>
    public sealed record Rule(string NamespaceUri, string LocalName, bool AnyNamespace, bool AnyLocalName, bool Strip, int Precedence)
    {
        /// <summary>Get the default priority of the name test.</summary>
        public double Priority()
        {
            if (AnyNamespace && AnyLocalName)
                return -0.5;
            if (AnyNamespace || AnyLocalName)
                return -0.25;
            return 0;
        }

        /// <summary>Check whether the name test matches an element name.</summary>
        public bool Matches(XdmQName name)
        {
            return (AnyNamespace || NamespaceUri.Equals(name.NamespaceUri, StringComparison.Ordinal)) &&
                (AnyLocalName || LocalName.Equals(name.LocalName, StringComparison.Ordinal));
        }
    }

    private readonly List<Rule> rules = new();

    /// <summary>Create a new empty set of rules (nothing is stripped).</summary>
    public SpaceRules()
    {}

    /// <summary>Append a rule.</summary>
    public void AddRule(Rule rule)
    {
        this.rules.Add(rule);
    }

    /// <summary>Check whether no rule strips whitespace.</summary>
    public bool IsNoStripping
    {
        get
        {
            foreach (var rule in this.rules)
                if (rule.Strip)
                    return false;
            return true;
        }
    }

    /// <summary>Get all rules in the order they were added.</summary>
    public List<Rule> Rules()
    {
        return this.rules;
    }

    /// <summary>
    /// Find the rule that decides for an element name: among the matching rules
    /// the one with the highest import precedence, then the highest default
    /// priority; on a tie the later rule wins (the <code>&gt;=</code>
    /// comparison). The compiler reports a strip/preserve conflict between
    /// otherwise equal name tests at the same precedence (XTSE0270), so the tie
    /// break only matters between equal rules. xml:space on the source is not
    /// looked at here; the caller (com.helger.phoxtrot.xslt.runtime.WhitespaceStripper) handles it.
    /// </summary>
    public bool IsStripped(XdmQName elementName)
    {
        Rule? best = null;
        foreach (var rule in this.rules)
            if (rule.Matches(elementName))
                if (best == null ||
                    rule.Precedence > best.Precedence ||
                    (rule.Precedence == best.Precedence && rule.Priority() >= best.Priority()))
                    best = rule;
        return best != null && best.Strip;
    }
}
