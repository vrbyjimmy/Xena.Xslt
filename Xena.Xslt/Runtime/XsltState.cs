// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using Xena.XPath.Value;
using Xena.XPath.Xdm;
using Xena.Xslt.Model;

namespace Xena.Xslt.Runtime;

/// <summary>
/// The XSLT part of the dynamic context that XPath does not know: current
/// template rule and mode, tunnel parameters, captured regex groups and the
/// extension slots of instruction families. Immutable; it travels as the host
/// state of the com.helger.phoxtrot.xpath.context.DynamicContext, so XSLT
/// functions called from XPath (current-group(), regex-group(), ...) see the
/// state of the instruction the expression belongs to.
/// </summary>
public sealed class XsltState
{
    /// <summary>A state with nothing set.</summary>
    public static readonly XsltState Empty = new XsltState(null, null, null, null, null);

    private sealed record Tunnel(XdmQName Name, XdmSequence Value, Tunnel? Next)
    {}

    private sealed record Slot(XsltStateKey Key, object? Value, Slot? Next)
    {}

    private readonly TemplateRule? currentRule;
    private readonly Mode currentMode;
    private readonly Tunnel? tunnel;
    private readonly string[]? regexGroups;
    private readonly Slot? slots;
    // The state of a stylesheet function called in this state, computed on first use; immutable
    private volatile XsltState? functionCallState;
    // The state at the start of a template invoked in this state, computed on first use; immutable
    private volatile XsltState? templateCallState;

    private XsltState(TemplateRule? currentRule, Mode? currentMode, Tunnel? tunnel, string[]? regexGroups, Slot? slots)
    {
        this.currentRule = currentRule;
        this.currentMode = currentMode!;
        this.tunnel = tunnel;
        this.regexGroups = regexGroups;
        this.slots = slots;
    }

    private static bool IsChangedByFilter(Slot slots, bool templateCall)
    {
        for (Slot? cur = slots; cur != null; cur = cur.Next)
        {
            XsltStateScope scope = cur.Key.Scope;
            if (scope != XsltStateScope.Kept && !(templateCall && scope == XsltStateScope.ClearedInFunctions))
                return true;
            // All slots before this one are kept, so a key among them shadows this binding
            for (Slot? prev = slots; prev != cur; prev = prev.Next)
                if (prev!.Key == cur.Key)
                    return true;
        }
        return false;
    }

    /// <summary>
    /// Filter the slot list for a call: a slot of scope
    /// XsltStateKey.EScope.KEPT always survives, one of
    /// XsltStateKey.EScope.CLEARED_IN_FUNCTIONS only in a template call,
    /// XsltStateKey.EScope.CLEARED_IN_CALLS never. Of several bindings of
    /// the same key only the innermost (first in the list) is kept; the relative
    /// order of the kept slots is unchanged. Works iteratively.
    /// </summary>
    private static Slot? FilterSlots(Slot? slots, bool templateCall)
    {
        // Iterative: keep the innermost binding of each key that survives the call
        if (slots == null)
            return null;
        // Optimisation: a list that loses nothing (the slots of a template already filtered when it
        // was invoked) is recognised without allocating anything
        if (!IsChangedByFilter(slots, templateCall))
            return slots;
        List<Slot> kept = new();
        bool changed = false;
        for (Slot? cur = slots; cur != null; cur = cur.Next)
        {
            XsltStateScope scope = cur.Key.Scope;
            bool keep = scope == XsltStateScope.Kept ||
                (templateCall && scope == XsltStateScope.ClearedInFunctions);
            bool duplicate = false;
            if (keep)
                foreach (var prev in kept)
                    if (prev.Key == cur.Key)
                    {
                        duplicate = true;
                        break;
                    }
            if (keep && !duplicate)
                kept.Add(cur);
            else
                changed = true;
        }
        if (!changed)
            return slots;
        Slot? ret = null;
        for (int i = kept.Count - 1; i >= 0; --i)
        {
            Slot slot = kept.Get(i);
            ret = new Slot(slot.Key, slot.Value, ret);
        }
        return ret;
    }

    /// <summary>Get the current template rule.</summary>
    public TemplateRule? CurrentRule => this.currentRule;

    /// <summary>Get the current mode.</summary>
    public Mode? CurrentMode => this.currentMode;

    /// <summary>Derive a state with another current template rule and mode.</summary>
    public XsltState WithCurrentRule(TemplateRule? rule, Mode? mode)
    {
        // Optimisation: a template rule that invokes itself for the children (the built-in rules,
        // "@*|node()" of a Schematron pattern) keeps its state
        if (rule == this.currentRule && mode == this.currentMode)
            return this;
        return new XsltState(rule, mode, this.tunnel, this.regexGroups, this.slots);
    }

    /// <summary>Get the value of a tunnel parameter.</summary>
    public XdmSequence? GetTunnelParam(XdmQName name)
    {
        for (Tunnel? cur = this.tunnel; cur != null; cur = cur.Next)
            if (cur.Name .Equals(name))
                return cur.Value;
        return null;
    }

    /// <summary>Get all tunnel parameters in scope.</summary>
    public OrderedDictionary<XdmQName, XdmSequence> AllTunnelParams
    {
        get
        {
            OrderedDictionary<XdmQName, XdmSequence> ret = new();
            for (Tunnel? cur = this.tunnel; cur != null; cur = cur.Next)
                if (!ret.ContainsKey(cur.Name))
                    ret.Put(cur.Name, cur.Value);
            return ret;
        }
    }

    /// <summary>Derive a state with an additional tunnel parameter.</summary>
    public XsltState WithTunnelParam(XdmQName name, XdmSequence value)
    {
        return new XsltState(this.currentRule, this.currentMode, new Tunnel(name, value, this.tunnel), this.regexGroups, this.slots);
    }

    /// <summary>Get the captured groups of the innermost xsl:analyze-string match.</summary>
    public string[]? RegexGroups => this.regexGroups;

    /// <summary>Derive a state with other captured regex groups.</summary>
    public XsltState WithRegexGroups(string[]? groups)
    {
        return new XsltState(this.currentRule, this.currentMode, this.tunnel, groups, this.slots);
    }

    /// <summary>Get the value of an extension slot.</summary>
    public T Get<T>(XsltStateKey<T> key)
    {
        for (Slot? cur = this.slots; cur != null; cur = cur.Next)
            if (cur.Key == key)
                return (T)cur.Value!;
        return default!;
    }

    /// <summary>Check whether an extension slot is bound.</summary>
    public bool IsSet(XsltStateKey key)
    {
        for (Slot? cur = this.slots; cur != null; cur = cur.Next)
            if (cur.Key == key)
                return true;
        return false;
    }

    /// <summary>Derive a state with an extension slot bound to a value.</summary>
    public XsltState With<T>(XsltStateKey<T> key, T? value) => this.WithSlot(key, value);

    private XsltState WithSlot(XsltStateKey key, object? value)
    {
        // Replace a binding of the same key at the head, so repeated updates do not
        // grow the list
        Slot? rest = this.slots != null && this.slots.Key == key ? slots.Next : this.slots;
        return new XsltState(this.currentRule, this.currentMode, this.tunnel, this.regexGroups, new Slot(key, value, rest));
    }

    /// <summary>Derive a state in which an extension slot is unbound.</summary>
    public XsltState Without(XsltStateKey key)
    {
        if (!IsSet(key))
            return this;
        return this.WithSlot(key, null);
    }

    /// <summary>Get the state for the start of a template invocation.</summary>
    public XsltState ForTemplateCall()
    {
        // Optimisation: the templates an xsl:apply-templates invokes for its items start in the same
        // state, which keeps that start state instead of filtering the slots per invocation
        XsltState? ret = this.templateCallState;
        if (ret == null)
        {
            Slot? slots = FilterSlots(this.slots, true);
            if (slots == this.slots)
                ret = this;
            else
                ret = new XsltState(this.currentRule, this.currentMode, this.tunnel, this.regexGroups, slots);
            this.templateCallState = ret;
        }
        return ret;
    }

    /// <summary>Get the state for the body of a stylesheet function.</summary>
    public XsltState ForFunctionCall()
    {
        // Optimisation: the calls of a loop are made in the same state, which keeps the state of their
        // bodies instead of filtering the slots and creating it per call
        XsltState? ret = this.functionCallState;
        if (ret == null)
        {
            Slot? slots = FilterSlots(this.slots, false);
            if (slots == null)
                ret = Empty;
            else
                if (this.currentRule == null && this.currentMode == null && this.tunnel == null && this.regexGroups == null && slots == this.slots)
                    ret = this;
                else
                    ret = new XsltState(null, null, null, null, slots);
            this.functionCallState = ret;
        }
        return ret;
    }

    /// <summary>Derive a state without tunnel parameters.</summary>
    public XsltState WithoutTunnelParams()
    {
        if (this.tunnel == null)
            return this;
        return new XsltState(this.currentRule, this.currentMode, null, this.regexGroups, this.slots);
    }
}
