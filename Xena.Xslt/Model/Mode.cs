// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using System.Globalization;
using Xena.XPath;
using Xena.XPath.Pattern;
using Xena.XPath.Xdm;
using Xena.Xslt.Tree;

namespace Xena.Xslt.Model;

/// <summary>
/// A mode: its template rules, ordered best first (import precedence, then
/// priority, then declaration order), and the properties of its xsl:mode
/// declaration. Filled by the compiler and immutable afterwards.
/// </summary>
public sealed class Mode
{
    /// <summary>The name used for the unnamed mode.</summary>
    public static readonly XdmQName Unnamed = new XdmQName(XsltNames.NsXsl, "unnamed");
    /// <summary>The minimum number of rules for which a mode gets a rule index.</summary>
    public const int MinIndexedRules = 2;
    private static readonly int[] NoRules = new int[0];

    private readonly XdmQName name;
    private OnNoMatch onNoMatch = OnNoMatch.TextOnlyCopy;
    private bool failOnMultipleMatch;
    private bool warningOnNoMatch;
    private bool warningOnMultipleMatch;
    private string? visibility;
    private string? typed;
    private bool streamable;
    private XslElement? declaration;
    private readonly List<TemplateRule> rules = new();
    // The rule index (see getNamedRuleIndexes), null if the mode has none
    private Dictionary<XdmQName, int[]>? elementRules;
    private Dictionary<XdmQName, int[]>? attributeRules;
    private int[]? unnamedRules;
    // The unnamed rules that can match a node, by the ordinal of its kind
    private int[][] unnamedRulesByKind = null!;
    // The unnamed rules whose patterns name the parent of the nodes they match, by that name
    private Dictionary<XdmQName, int[]>? parentRules;
    // The named rules of an element or attribute name merged with the unnamed rules of the node kind
    // (see getCandidateRuleIndexes)
    private Dictionary<XdmQName, int[]>? elementCandidates;
    private Dictionary<XdmQName, int[]>? attributeCandidates;
    // Per rule position: the node kinds (bit 1 << ordinal) whose every node the pattern of the rule
    // matches without being matched, 0 if the pattern must be matched (see getMatchedKindMask)
    private int[]? matchedKindMasks;

    /// <summary>Create a mode without rules and with the default properties.</summary>
    public Mode(XdmQName name)
    {
        this.name = name;
    }

    /// <summary>Get the mode name.</summary>
    public XdmQName Name => this.name;

    /// <summary>Check whether this is the unnamed mode.</summary>
    public bool IsUnnamed => Unnamed.Equals(this.name);

    /// <summary>Get the on-no-match behaviour of the mode.</summary>
    public OnNoMatch OnNoMatch => this.onNoMatch;

    /// <summary>Set the on-no-match behaviour of the mode.</summary>
    public void SetOnNoMatch(OnNoMatch onNoMatch)
    {
        this.onNoMatch = onNoMatch;
    }

    /// <summary>Check whether the mode fails on multiple matches.</summary>
    public bool IsFailOnMultipleMatch => this.failOnMultipleMatch;

    /// <summary>Set whether the mode fails on multiple matches.</summary>
    public void SetFailOnMultipleMatch(bool b)
    {
        this.failOnMultipleMatch = b;
    }

    /// <summary>Get the declared warning-on-no-match value.</summary>
    public bool IsWarningOnNoMatch => this.warningOnNoMatch;

    /// <summary>Set the declared warning-on-no-match value.</summary>
    public void SetWarningOnNoMatch(bool b)
    {
        this.warningOnNoMatch = b;
    }

    /// <summary>Get the declared warning-on-multiple-match value.</summary>
    public bool IsWarningOnMultipleMatch => this.warningOnMultipleMatch;

    /// <summary>Set the declared warning-on-multiple-match value.</summary>
    public void SetWarningOnMultipleMatch(bool b)
    {
        this.warningOnMultipleMatch = b;
    }

    /// <summary>Get the declared visibility of the mode.</summary>
    public string? Visibility => this.visibility;

    /// <summary>Set the declared visibility of the mode.</summary>
    public void SetVisibility(string? s)
    {
        this.visibility = s!;
    }

    /// <summary>Get the declared value of the typed attribute.</summary>
    public string? Typed => this.typed;

    /// <summary>Set the declared value of the typed attribute.</summary>
    public void SetTyped(string? s)
    {
        this.typed = s;
    }

    /// <summary>Check whether the mode is declared streamable.</summary>
    public bool IsStreamable => this.streamable;

    /// <summary>Set whether the mode is declared streamable.</summary>
    public void SetStreamable(bool streamable)
    {
        this.streamable = streamable;
    }

    /// <summary>Get the xsl:mode declaration of the mode.</summary>
    public XslElement? Declaration => this.declaration;

    /// <summary>Set the xsl:mode declaration of the mode.</summary>
    public void SetDeclaration(XslElement? declaration)
    {
        this.declaration = declaration;
    }


    private static int[] Append(int[]? array, int value)
    {
        if (array == null)
            return new int[] { value };
        int[] ret = Arith.CopyOf(array, array.Length + 1);
        ret[array.Length] = value;
        return ret;
    }


    private static int[] MergeDisjoint(int[] a, int[] b)
    {
        int[] ret = new int[a.Length + b.Length];
        int aCount = 0;
        int bCount = 0;
        int n = 0;
        while (aCount < a.Length || bCount < b.Length)
            if (bCount >= b.Length || (aCount < a.Length && a[aCount] < b[bCount]))
                ret[n++] = a[aCount++];
            else
                ret[n++] = b[bCount++];
        return ret;
    }


    private static Dictionary<XdmQName, int[]> GetCandidates(Dictionary<XdmQName, int[]> named, int[] unnamedOfKind)
    {
        Dictionary<XdmQName, int[]> ret = new();
        foreach (var entry in named.EntrySet())
            ret.Put(entry.Key, MergeDisjoint(entry.Value, unnamedOfKind));
        return ret;
    }

    /// <summary>
    /// Build the rule index from the sorted rules: the positions of the rules
    /// whose pattern names the elements or attributes it can match
    /// (com.helger.phoxtrot.xpath.pattern.XsltPattern.getFinalNames()),
    /// by these names, and the positions of all other rules: for nodes those whose
    /// pattern names the parent of the nodes it matches
    /// (com.helger.phoxtrot.xpath.pattern.XsltPattern.getParentNames())
    /// by these names, the rest split by the node kinds their patterns can match
    /// (com.helger.phoxtrot.xpath.pattern.XsltPattern.getNodeKinds()).
    /// Every array is in ascending order. A mode with fewer than
    /// .MIN_INDEXED_RULES rules gets no index.
    /// </summary>
    private void BuildRuleIndex()
    {
        // Optimisation: the rule positions by the final names of their patterns, so that the rule
        // search tests only the rules that can match a node of that name
        this.elementRules = null;
        this.attributeRules = null;
        this.unnamedRules = null;
        this.unnamedRulesByKind = null!;
        this.parentRules = null;
        this.elementCandidates = null;
        this.attributeCandidates = null;
        this.matchedKindMasks = null;
        if (this.rules.Count < MinIndexedRules)
            return;
        // Optimisation: a rule whose pattern reads only the node kind (@*|node(), *, text()) is answered
        // from the kind of the node instead of matching its pattern
        int[] matchedKindMasks = new int[this.rules.Count];
        for (int i = 0; i < this.rules.Count; ++i)
        {
            XsltPattern pattern = this.rules.Get(i).Pattern .Pattern;
            if (pattern.IsMatchedByNodeKind)
                foreach (var kind in pattern.NodeKinds!)
                    matchedKindMasks[i] |= 1 << (int)kind;
        }
        this.matchedKindMasks = matchedKindMasks;
        Dictionary<XdmQName, int[]> parentRules = new();
        Dictionary<XdmQName, int[]> elementRules = new();
        Dictionary<XdmQName, int[]> attributeRules = new();
        int[] unnamedRules = NoRules;
        XdmNodeKind[] allKinds = Enum.GetValues<XdmNodeKind>();
        int[] [] unnamedRulesByKind = new int[allKinds.Length] [];
        Array.Fill(unnamedRulesByKind, NoRules);
        for (int i = 0; i < this.rules.Count; ++i)
        {
            PatternFinalNames? names = this.rules.Get(i).Pattern .Pattern .FinalNames;
            if (names == null)
            {
                unnamedRules = Append(unnamedRules, i);
                // Optimisation: a rule whose pattern names the parent of the nodes it matches
                // ("/ubl:Invoice/cbc:Note/*", the unknown element checks of Schematron) is only tested for
                // nodes with such a parent
                List<XdmQName>? parentNames = this.rules.Get(i).Pattern .Pattern .ParentNames;
                if (parentNames != null)
                {
                    // The name list is distinct, so a rule is added once per name
                    foreach (var name in parentNames)
                        parentRules.Put(name, Append(parentRules.Get(name), i));
                    continue;
                }
                // Optimisation: a rule whose pattern cannot match a node of a kind (text(), "/") is not
                // tested for such nodes; the walk of the built-in rules otherwise tests them on every node
                HashSet<XdmNodeKind>? kinds = this.rules.Get(i).Pattern .Pattern .NodeKinds;
                foreach (var kind in allKinds)
                    if (kinds == null || kinds.Contains(kind))
                        unnamedRulesByKind[(int)kind] = Append(unnamedRulesByKind[(int)kind], i);
            }
            else
            {
                // The name lists are distinct, so a rule is added once per name
                foreach (var name in names.ElementNames)
                    elementRules.Put(name, Append(elementRules.Get(name), i));
                foreach (var name in names.AttributeNames)
                    attributeRules.Put(name, Append(attributeRules.Get(name), i));
            }
        }
        this.elementRules = elementRules;
        this.attributeRules = attributeRules;
        this.unnamedRules = unnamedRules;
        this.unnamedRulesByKind = unnamedRulesByKind;
        this.parentRules = parentRules;
        // Optimisation: the candidates of a name are merged once here instead of per rule search
        this.elementCandidates = GetCandidates(elementRules, unnamedRulesByKind[(int)XdmNodeKind.Element]);
        this.attributeCandidates = GetCandidates(attributeRules, unnamedRulesByKind[(int)XdmNodeKind.Attribute]);
    }

    /// <summary>
    /// Append a template rule. The order is irrelevant until
    /// .sortRules() runs.
    /// </summary>
    public void AddRule(TemplateRule rule)
    {
        this.rules.Add(rule);
    }

    /// <summary>
    /// Sort the rules best first: descending by import precedence, then by
    /// priority, then by declaration order. The first rule in this order whose
    /// pattern matches is the one conflict resolution (XSLT 3.0 section 6.4)
    /// selects, the later declared rule winning among equals, and the rules
    /// after it are the candidates for xsl:next-match. Called once at the end of
    /// compilation.
    /// </summary>
    public void SortRules()
    {
        // Highest precedence first, then highest priority, then the last declared
        Arith.StableSort(this.rules, static (a, b) =>
        {
            int ret = b.Precedence.CompareTo(a.Precedence);
            if (ret == 0)
                ret = b.Priority.CompareTo(a.Priority);
            if (ret == 0)
                ret = b.Order.CompareTo(a.Order);
            return ret;
        });
        BuildRuleIndex();
    }

    /// <summary>Get the template rules of the mode.</summary>
    public List<TemplateRule> Rules()
    {
        return this.rules;
    }

    /// <summary>
    /// The rules of the index whose pattern names the item: for an element or
    /// attribute the positions (in .rules()) of the rules whose pattern
    /// can match only elements or attributes of the given names and names that
    /// of the item; empty for any other item. Together with
    /// .getUnnamedRuleIndexes(IXdmItem) and .getParentRuleIndexes(IXdmItem) they are all rules that can match the
    /// item.
    /// </summary>
    public int[]? GetNamedRuleIndexes(IXdmItem item)
    {
        if (this.unnamedRules == null)
            return null;
        if (item is IXdmNode node)
        {
            Dictionary<XdmQName, int[]>? map = node.IsElement ? elementRules
                : node.IsAttribute ? attributeRules : null;
            if (map != null)
            {
                int[]? ret = map.Get(node.Name!);
                if (ret != null)
                    return ret;
            }
        }
        return NoRules;
    }

    /// <summary>
    /// The rules of the index whose pattern names no element or attribute but the
    /// parent of the nodes it matches, and names the parent of the item.
    /// </summary>
    public int[]? GetParentRuleIndexes(IXdmItem item)
    {
        if (this.unnamedRules == null)
            return null;
        if (this.parentRules!.IsEmpty || !(item is IXdmNode node))
            return NoRules;
        IXdmNode? parent = node.Parent;
        if (parent == null || !parent.IsElement)
            return NoRules;
        int[]? ret = this.parentRules!.Get(parent.Name!);
        return ret != null ? ret : NoRules;
    }

    /// <summary>
    /// Get the rules of the index whose pattern names no element or attribute and
    /// can match the item: for a node those whose pattern can match a node of its
    /// kind and names no parent
    /// (.getParentRuleIndexes(IXdmItem)), for any other item all of
    /// them.
    /// </summary>
    public int[]? GetUnnamedRuleIndexes(IXdmItem item)
    {
        if (this.unnamedRules == null)
            return null;
        if (item is IXdmNode node)
            return this.unnamedRulesByKind[(int)node.Kind];
        return this.unnamedRules;
    }

    /// <summary>
    /// The rules of the index that can match the item, except those of
    /// .getParentRuleIndexes(IXdmItem): the union of
    /// .getNamedRuleIndexes(IXdmItem) and
    /// .getUnnamedRuleIndexes(IXdmItem), merged when the index was built.
    /// </summary>
    public int[]? GetCandidateRuleIndexes(IXdmItem item)
    {
        if (this.unnamedRules == null)
            return null;
        if (!(item is IXdmNode node))
            return this.unnamedRules;
        XdmNodeKind kind = node.Kind;
        Dictionary<XdmQName, int[]>? map = kind == XdmNodeKind.Element ? elementCandidates
            : kind == XdmNodeKind.Attribute ? attributeCandidates
            : null;
        if (map != null)
        {
            int[]? ret = map.Get(node.Name!);
            if (ret != null)
                return ret;
        }
        return this.unnamedRulesByKind[(int)kind];
    }

    /// <summary>
    /// The node kinds a rule matches without matching its pattern: a rule whose pattern is decided by
    /// the node kind alone (XsltPattern.isMatchedByNodeKind(), as <code>@*|node()</code>)
    /// matches every node of a kind in this mask and no other item. Kept with the rule index, so only
    /// for a mode that has one.
    /// </summary>
    public int GetMatchedKindMask(int rule)
    {
        return this.matchedKindMasks == null ? 0 : this.matchedKindMasks[rule];
    }

    /// <summary>The name of a node kind in an explanation, e.g. <c>processing_instruction</c>.</summary>
    private static string KindName(XdmNodeKind kind) => kind == XdmNodeKind.ProcessingInstruction ? "processing_instruction" : kind.ToString().ToLowerInvariant();

    private static bool ContainsImpl(int[]? array, int value)
    {
        return array != null && Array.BinarySearch(array, value) >= 0;
    }


    private static string GetIndexNames(Dictionary<XdmQName, int[]> index, int rule)
    {
        List<string> names = new();
        foreach (var entry in index.EntrySet())
            if (ContainsImpl(entry.Value, rule))
                names.Add(entry.Key .EQName);
        // The index is a hash map: sort for a stable explanation
        names.Sort(string.CompareOrdinal);
        return string.Join(" ", names);
    }

    /// <summary>For the explanation: where the rule index keeps a rule, read from the index itself.</summary>
    private void ExplainIndex(int rule, ExplainNode node)
    {
        if (this.unnamedRules == null)
            return;
        if (this.matchedKindMasks![rule] != 0)
            node.SetAttribute("match", "by node kind, the pattern is not matched");
        string elements = GetIndexNames(this.elementRules!, rule);
        string attributes = GetIndexNames(this.attributeRules!, rule);
        string parents = GetIndexNames(this.parentRules!, rule);
        if (!elements.IsEmpty || !attributes.IsEmpty)
        {
            node.SetAttribute("index", "by name");
            if (!elements.IsEmpty)
                node.SetAttribute("index-elements", elements);
            if (!attributes.IsEmpty)
                node.SetAttribute("index-attributes", attributes);
            return;
        }
        if (!parents.IsEmpty)
        {
            node.SetAttribute("index", "by parent name");
            node.SetAttribute("index-parents", parents);
            return;
        }
        List<string> kinds = new();
        XdmNodeKind[] allKinds = Enum.GetValues<XdmNodeKind>();
        foreach (var kind in allKinds)
            if (ContainsImpl(this.unnamedRulesByKind[(int)kind], rule))
                kinds.Add(KindName(kind));
        node.SetAttribute("index", kinds.Count == allKinds.Length ? "every node" : "by node kind");
        if (kinds.Count < allKinds.Length)
            node.SetAttribute("index-kinds", string.Join(" ", kinds));
    }

    /// <summary>
    /// Explain the mode: its settings, whether it has a rule index (.MIN_INDEXED_RULES), and
    /// its template rules in the order the rule search tries them, each with its priority, import
    /// precedence, where the index keeps it (by element or attribute name, by parent name, by node
    /// kind, or tested for every node), the explanation of its pattern and that of its template.
    /// </summary>
    public ExplainNode Explain(ExplainNode parent, Action<Template, ExplainNode> templateExplainer)
    {
        ExplainNode ret = parent.AddChild("mode");
        ret.SetAttribute("name", ToString());
        ret.SetAttribute("on-no-match", this.onNoMatch.ID);
        ret.SetAttribute("rules", rules.Count.ToString(CultureInfo.InvariantCulture));
        ret.SetAttribute("rule-index", this.unnamedRules != null ? "yes" : "no (fewer than " + MinIndexedRules + " rules)");
        for (int i = 0; i < this.rules.Count; ++i)
        {
            TemplateRule rule = this.rules.Get(i);
            ExplainNode ruleNode = ret.AddChild("rule");
            ruleNode.SetAttribute("priority", JavaNumberText.DoubleToString(rule.Priority));
            ruleNode.SetAttribute("precedence", rule.Precedence.ToString(CultureInfo.InvariantCulture));
            ExplainIndex(i, ruleNode);
            rule.Pattern .Pattern .Explain(ruleNode);
            templateExplainer(rule.Template, ruleNode);
        }
        return ret;
    }

    public override string ToString()
    {
        return IsUnnamed ? "#unnamed" : this.name.EQName;
    }
}
