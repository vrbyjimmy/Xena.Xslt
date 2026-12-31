// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using System.Text;
using System.Runtime.CompilerServices;
using Xena.XPath;
using Xena.XPath.Ast;
using Xena.XPath.Pattern;
using Xena.XPath.Streaming;
using Xena.XPath.Xdm;
using Xena.Xslt;
using Xena.Xslt.Compile;
using Xena.Xslt.Instr;
using Xena.Xslt.Model;
using Xena.Xslt.Tree;
using Xena.Xslt.Util;

namespace Xena.Xslt.Streaming;

/// <summary>
/// Guaranteed-streamability analysis at the instruction level (XSLT 3.0
/// section 19.8.3 to 19.8.6, and the streamability rules of sections 6.6.4,
/// 15.4, 18.1 and 18.2.9), built on the expression-level analysis of
/// XPathStreamability. A port of go-xslt's
/// <code>internal/xslt/streamability.go</code>.
/// <para/>
/// The compiler calls
/// boolean) only when
/// streamability declarations are binding
/// (<c>XsltCompileOptions.IsEnforceStreamability</c>) or
/// streaming is claimed
/// (<c>XsltCompileOptions.IsStreamingClaim</c>). When
/// binding, it raises XTSE3430 for a construct declared streamable that is not
/// guaranteed streamable, and XTSE3155 for a declared-streamable stylesheet
/// function without parameters; otherwise a failure only keeps the construct
/// from being executed streamed. It checks:
/// <ul>
/// <li>every template rule of a mode declared <code>streamable="yes"</code>:
/// motionless match pattern (section 19.8.10), a guaranteed-streamable body and
/// a grounded type-adjusted result (section 6.6.4);</li>
/// <li>every stylesheet function with a streamability category other than
/// <code>unclassified</code> (section 19.8.5);</li>
/// <li>every accumulator declared streamable (section 18.2.9);</li>
/// <li>every <code>xsl:merge-source</code> declared streamable (section
/// 15.4);</li>
/// <li>every <code>xsl:source-document</code> declared streamable (section
/// 18.1), reported only for a verdict the Recommendation states
/// unconditionally, a body that returns streamed nodes, or a body calling a
/// declared-streamable function (as go-xslt measured; anything else is this
/// analysis being incomplete and the construct runs buffered).</li>
/// </ul>
/// <para/>
/// <b>Safety direction</b>: the analysis fails closed. An instruction is
/// streamable only if a rule below says so; an unknown instruction, an operand
/// the compiler did not record (StreamabilityIndex) or a nesting deeper
/// than.MAX_DEPTH is roaming and free-ranging.
/// <para/>
/// The analysis walks the stylesheet tree (XslElement); the compiled
/// instructions are opaque. The walk recurses over the nesting of the
/// stylesheet, like the compiler itself, and is depth-limited.
/// </summary>
internal sealed class XsltStreamability
{
    /// <summary>The deepest instruction nesting analysed; anything deeper fails closed.</summary>
    public const int MaxDepth = 1000;

    private static readonly PostureSweep Gm = PostureSweep.GroundedMotionless;
    private static readonly PostureSweep Rf = PostureSweep.RoamingFreeRanging;
    private static readonly StreamUsage Absorption = StreamUsage.Absorption;
    private static readonly StreamUsage Inspection = StreamUsage.Inspection;
    private static readonly StreamUsage Transmission = StreamUsage.Transmission;
    private static readonly StreamUsage Navigation = StreamUsage.Navigation;
    private static readonly XdmQName VarValue = new XdmQName("value");
    private static readonly string[] SortAvts = { "lang", "order", "collation", "stable", "case-order", "data-type" };
    private static readonly string[] MergeKeyAvts = { "lang", "order", "collation", "case-order", "data-type" };
    private static readonly string[] NumberAvts = { "format",
        "lang",
        "letter-value",
        "ordinal",
        "start-at",
        "grouping-separator",
        "grouping-size" };
    private static readonly string[] ResultDocumentAvts = { "format",
        "href",
        "method",
        "allow-duplicate-names",
        "build-tree",
        "byte-order-mark",
        "cdata-section-elements",
        "doctype-public",
        "doctype-system",
        "encoding",
        "escape-uri-attributes",
        "html-version",
        "include-content-type",
        "indent",
        "item-separator",
        "json-node-output-method",
        "media-type",
        "normalization-form",
        "omit-xml-declaration",
        "output-version",
        "parameter-document",
        "standalone",
        "suppress-indentation",
        "undeclare-prefixes" };

    /// <summary>The first construct found non-streamable in one walk.</summary>
    private sealed record Failure(AbstractXslNode? Location, string Reason)
    {}

    /// <summary>The outcome of classifying one sequence constructor.</summary>
    private sealed record Verdict(PostureSweep Result, XsltException? Error)
    {
        internal bool IsStreamable => Error == null;
    }

    private readonly StylesheetCompiler compiler;
    private readonly CompiledStylesheet sheet;
    private readonly StreamabilityIndex index;
    private readonly HashSet<XdmQName> streamableModes = new();
    // "EQName#arity" to the function with the highest import precedence
    private Dictionary<string, UserFunction> functions = new();
    private readonly StreamFunctionResolver resolver;
    // The state of one walk, see _reset
    private Failure? failure;
    private bool childOfFork;
    private readonly HashSet<XdmQName> setsInProgress = new();
    private int depth;

    /// <summary>
    /// Collect what every walk needs from the compiled stylesheet: the names of
    /// the modes declared <code>streamable="yes"</code>, and per EQName and arity
    /// the stylesheet function with the highest import precedence (on equal
    /// precedence the first one in <c>CompiledStylesheet.Functions</c> order
    /// is kept), which is the one a static call resolves to.
    /// </summary>
    private XsltStreamability(StylesheetCompiler compiler, StreamabilityIndex index)
    {
        this.compiler = compiler;
        this.sheet = compiler.Stylesheet;
        this.index = index;
        this.resolver = this.ResolveFunction;
        foreach (var mode in this.sheet.Modes().Values)
            if (mode.IsStreamable)
                this.streamableModes.Add(mode.Name);
        foreach (var func in this.sheet.Functions())
        {
            string key = func.Name.EQName + "#" + func.Arity;
            var prev = this.functions.Get(key);
            if (prev == null || prev.Element.Precedence < func.Element.Precedence)
                this.functions.Put(key, func);
        }
    }

    private static bool IsKind(SeqType? type, params ItemType.ItemKind[] kinds)
    {
        if (type == null || type.Empty || type.ItemType == null)
            return false;
        foreach (var kind in kinds)
            if (type.ItemType.Kind == kind)
                return true;
        return false;
    }

    /// <summary>The type-determined usage of a required type (section 19.4).</summary>
    internal static StreamUsage GetTypeUsage(SeqType? type)
    {
        return XPathStreamability.GetTypeDeterminedUsage(type);
    }

    /// <summary>
    /// A declared type naming a map or an array: the static knowledge the Note of
    /// section 19.8.8.11 needs to read a dynamic call on the variable as a lookup.
    /// </summary>
    internal static bool IsMapOrArray(SeqType? type)
    {
        return IsKind(type, ItemType.ItemKind.Map, ItemType.ItemKind.Array);
    }

    /// <summary>
    /// A declared type that section 19.4 places in the navigation column by
    /// itself (a node test or <code>item()</code>), as opposed to navigation as
    /// the fall-through for a type this analysis does not read.
    /// </summary>
    internal static bool IsNavigationCertain(SeqType? type)
    {
        return IsKind(type, ItemType.ItemKind.Item, ItemType.ItemKind.Node);
    }

    /// <summary>
    /// The usage that applies the function conversion rules to a value of the
    /// declared type (the type-adjusted posture and sweep of section 19.8.5).
    /// </summary>
    internal static StreamUsage GetAdjustUsage(SeqType? type)
    {
        return XPathStreamability.GetTypeAdjustedUsage(type);
    }

    /// <summary>Section 19.8.8.11: the declared type can carry a streamed node.</summary>
    internal static bool IsPermittingNodes(SeqType? type)
    {
        return XPathStreamability.IsPermittingNodes(type);
    }

    /// <summary>
    /// Section 19.8.5.5: the declared type can include a document or an element
    /// node.
    /// </summary>
    internal static bool IsAdmittingNodes(SeqType? type)
    {
        return XPathStreamability.IsAdmittingNodes(type);
    }

    /// <summary>
    /// The declared type permits more than one node: the signature rule of
    /// section 19.8.5 for every category but absorbing.
    /// </summary>
    internal static bool IsPermittingManyNodes(SeqType? type)
    {
        if (type == null)
            return true;
        if (!IsPermittingNodes(type))
            return false;
        return type.Occurrence == Occurrence.ZeroOrMore || type.Occurrence == Occurrence.OneOrMore;
    }

    /// <summary>
    /// Read <code>xsl:function/@streamability</code> (section 19.8.5). A value in
    /// an implementation-defined namespace, or one this processor does not know,
    /// is analysed as <code>unclassified</code>.
    /// </summary>
    internal static StreamFunctionCategory GetFunctionCategory(string? value)
    {
        if (value == null)
            return StreamFunctionCategory.Unclassified;
        return (value.Trim()) switch
        {
            "absorbing" => StreamFunctionCategory.Absorbing,
                "inspection" => StreamFunctionCategory.Inspection,
                "filter" => StreamFunctionCategory.Filter,
                "shallow-descent" => StreamFunctionCategory.ShallowDescent,
                "deep-descent" => StreamFunctionCategory.DeepDescent,
                "ascent" => StreamFunctionCategory.Ascent,
                _ => StreamFunctionCategory.Unclassified,
        };
    }

    /// <summary>
    /// The streamability category of a stylesheet function, read from its
    /// <code>streamability</code> attribute by
    /// <c>GetFunctionCategory</c>.
    /// </summary>
    private static StreamFunctionCategory GetFunctionCategory(UserFunction func)
    {
        return GetFunctionCategory(func.Element.GetAttr("streamability"));
    }


    private static string GetCategoryName(StreamFunctionCategory category)
    {
        return (category) switch
        {
            StreamFunctionCategory.Absorbing => "absorbing",
                StreamFunctionCategory.Inspection => "inspection",
                StreamFunctionCategory.Filter => "filter",
                StreamFunctionCategory.ShallowDescent => "shallow-descent",
                StreamFunctionCategory.DeepDescent => "deep-descent",
                StreamFunctionCategory.Ascent => "ascent",
                _ => "unclassified",
        };
    }

    /// <summary>
    /// Section 19.8.5: the constraint each category places on the posture and
    /// sweep of the function result.
    /// </summary>
    private static bool IsFunctionResultAllowed(StreamFunctionCategory category, PostureSweep ps)
    {
        Posture p = ps.Posture;
        Sweep s = ps.Sweep;
        return (category) switch
        {
            StreamFunctionCategory.Absorbing => p == Posture.Grounded && s != Sweep.FreeRanging,
                StreamFunctionCategory.Inspection => p == Posture.Grounded && s == Sweep.Motionless,
                StreamFunctionCategory.Filter =>(p == Posture.Striding || p == Posture.Grounded) && s == Sweep.Motionless,
                StreamFunctionCategory.ShallowDescent =>(p == Posture.Striding || p == Posture.Grounded) && s != Sweep.FreeRanging,
                StreamFunctionCategory.DeepDescent =>(p == Posture.Crawling || p == Posture.Striding || p == Posture.Grounded) &&
                s != Sweep.FreeRanging,
            // Section 19.8.5.7: climbing or grounded, and motionless
            StreamFunctionCategory.Ascent =>(p == Posture.Climbing || p == Posture.Grounded) && s == Sweep.Motionless,
                _ => true,
        };
    }

    /// <summary>
    /// Section 19.8.5 "Rules for the function signature": every
    /// declared-streamable category but absorbing needs a streaming parameter
    /// that permits at most one node.
    /// </summary>
    private static bool IsSingleNodeCategory(StreamFunctionCategory category)
    {
        return (category) switch
        {
            StreamFunctionCategory.Inspection or StreamFunctionCategory.Filter or StreamFunctionCategory.ShallowDescent or StreamFunctionCategory.DeepDescent or StreamFunctionCategory.Ascent => true,
                _ => false,
        };
    }


    private static string GetModeName(XdmQName mode)
    {
        return Mode.Unnamed.Equals(mode) ? "#unnamed" : mode.EQName;
    }


    private static string What(XslElement el)
    {
        if (el.IsInXslNamespace)
            return "xsl:" + el.LocalName;
        return "the literal result element " + el.Name.LexicalName;
    }

    /// <summary>
    /// The context posture and sweep of the implicit
    /// <code>select="child::node()"</code> of <code>xsl:apply-templates</code>
    /// (the child axis row of section 19.8.8.8).
    /// </summary>
    private static PostureSweep GetChildAxis(Posture contextPosture)
    {
        return (contextPosture) switch
        {
            Posture.Grounded => Gm,
                Posture.Striding => new PostureSweep(Posture.Striding, Sweep.Consuming),
                _ => Rf,
        };
    }

    /// <summary>
    /// A crawling posture that comes from a descendant step written in the path
    /// itself (<code>//</code> or the descendant axis outside any predicate or
    /// string literal), not from combining striding operands with a union.
    /// </summary>
    internal static bool IsWritingDescendantStep(string? expr)
    {
        if (expr == null)
            return false;
        int depth = 0;
        var quote = '\0';
        int len = expr.Length;
        for (int i = 0; i < len; ++i)
        {
            char c = expr[i];
            if (quote != 0)
            {
                if (c == quote)
                    quote = '\0';
            }
            else
                if (c == '\'' || c == '"')
                    quote = c;
                else
                    if (c == '[' || c == '(')
                        depth++;
                    else
                        if (c == ']' || c == ')')
                            depth--;
                        else
                            if (depth == 0)
                            {
                                if (c == '/' && i + 1 < len && expr[i + 1] == '/')
                                    return true;
                                if (c == 'd' && expr.StartsWithAt("descendant", i))
                                    return true;
                                // A union: the case of sx-union-202, see _forEach
                                if (c == '|')
                                    return false;
                            }
        }
        return false;
    }

    private static bool IsInsideGroupingElement(XslElement el)
    {
        for (XslElement? cur = el.Parent; cur != null; cur = cur.Parent)
            if (cur.IsXsl("for-each-group") || cur.IsXsl("merge"))
                return true;
        return false;
    }

    /// <summary>
    /// The children of an element that form its sequence constructor: without
    /// xsl:param, xsl:sort, xsl:with-param and xsl:context-item (like
    /// <c>CompileContext.CompileContent</c>).
    /// </summary>
    private static List<AbstractXslNode> GetContent(XslElement el)
    {
        List<AbstractXslNode> ret = new();
        foreach (var node in el.Children)
        {
            if (node is XslElement child && child.IsInXslNamespace)
                switch (child.LocalName)
                {
                    case "param" or "sort" or "with-param" or "context-item":
                        continue;
                    default:
                        break;
                }
            ret.Add(node);
        }
        return ret;
    }

    /// <summary>All elements of the subtree of an element, the element included.</summary>
    private static List<XslElement> GetSubtree(XslElement root)
    {
        List<XslElement> ret = new();
        Stack<XslElement> stack = new();
        stack.Push(root);
        while (!stack.IsEmpty)
        {
            XslElement cur = stack.Pop();
            ret.Add(cur);
            List<XslElement> children = cur.ElementChildren;
            for (int i = children.Count - 1; i >= 0; --i)
                stack.Push(children.Get(i));
        }
        return ret;
    }

    /// <summary>
    /// The IStreamFunctionResolver handed to the expression-level
    /// analysis: what section 19.8.5 needs to know about a static call to a
    /// stylesheet function. The category comes from the
    /// <code>streamability</code> attribute, each parameter usage is
    /// type-determined (section 19.4) from its declared type, and the first
    /// parameter adds its type-adjusted usage and whether it admits document or
    /// element nodes (false for a zero-arity function).
    /// </summary>
    private StreamFunctionSignature? ResolveFunction(XdmQName name, int arity)
    {
        var func = this.functions.Get(name.EQName + "#" + arity);
        if (func == null)
            return null;
        List<SeqType?> paramTypes = new();
        foreach (var param in func.Params)
            paramTypes.Add(param.As);
        return StreamFunctionSignature.CreateForParameterTypes(GetFunctionCategory(func), paramTypes!);
    }

    /// <summary>
    /// Clear the state of one walk before the next declaration is classified:
    /// the first failure, the "child of xsl:fork" flag, the attribute sets on
    /// the cycle guard and the nesting depth.
    /// </summary>
    private void Reset()
    {
        this.failure = null;
        this.childOfFork = false;
        this.setsInProgress.Clear();
        this.depth = 0;
    }

    /// <summary>
    /// Record that the walk failed at a construct. Only the first failure of a
    /// walk is kept, as it is the one the XTSE3430 message names; later calls
    /// only return the verdict.
    /// </summary>
    private PostureSweep Reject(AbstractXslNode? location, string reason)
    {
        if (this.failure == null)
            this.failure = new Failure(location, reason);
        return Rf;
    }

    /// <summary>
    /// String) for a verdict the Recommendation states
    /// unconditionally - a numbered rule of the instruction whose premises are
    /// facts about the stylesheet - rather than one this analysis reached by
    /// failing to prove something. Only those justify XTSE3430 for an
    /// <code>xsl:source-document</code>.
    /// </summary>
    private PostureSweep RejectRec(StreamContext ctx, AbstractXslNode location, string reason)
    {
        ctx.MarkDefinite();
        return Reject(location, reason);
    }


    private IExpr? GetExpr(XslElement el, string attr)
    {
        var s = el.GetAttr(attr);
        if (s == null)
            return null;
        var ret = this.index.GetExpression(el, s);
        if (ret == null)
            Reject(el, "the " + attr + " expression of " + What(el) + " is not known to the analysis");
        return ret;
    }


    private SeqType? GetAs(XslElement el)
    {
        var s = el.GetAttr("as");
        return s == null ? null : this.index.GetSequenceType(el, s);
    }

    /// <summary>
    /// Add the expression in an attribute as an operand of the construct,
    /// classified by XPathStreamability in the given context (in its
    /// higher-order variant for a higher-order operand), together with whether
    /// its static type proves childless. An absent attribute adds nothing; an
    /// attribute the compiler did not record rejects the walk and adds a
    /// roaming, free-ranging operand.
    /// </summary>
    private void AddExpr(List<StreamOperand> ops, XslElement el, string attr, StreamContext ctx, StreamUsage usage, bool higherOrder, int choice, bool recUsage)
    {
        var expr = GetExpr(el, attr);
        if (expr == null)
        {
            if (el.HasAttr(attr))
                ops.Add(StreamOperand.Of(Rf, usage));
            return;
        }
        StreamContext opCtx = higherOrder ? ctx.AsInHigherOrder : ctx;
        PostureSweep ps = XPathStreamability.GetStreamability(expr, opCtx);
        ops.Add(new StreamOperand(ps.Posture, ps.Sweep, usage, XPathStreamability.IsChildless(expr, opCtx), higherOrder, choice, recUsage));
    }

    /// <summary>
    /// boolean)
    /// for an operand that is not higher-order, in no choice group and with a
    /// fall-back usage.
    /// </summary>
    private void AddExpr(List<StreamOperand> ops, XslElement el, string attr, StreamContext ctx, StreamUsage usage)
    {
        AddExpr(ops, el, attr, ctx, usage, false, 0, false);
    }

    /// <summary>
    /// One operand per expression of an attribute value template (or text value
    /// template) written on an element; a constant template has none.
    /// </summary>
    private void AddAvtText(List<StreamOperand> ops, XslElement el, string text, StreamContext ctx, StreamUsage usage)
    {
        List<object> parts;
        try
        {
            parts = AvtParser.Split(text);
        }
        catch (XPathException)
        {
            Reject(el, "an attribute value template of " + What(el) + " cannot be read");
            ops.Add(StreamOperand.Of(Rf, usage));
            return;
        }
        foreach (var part in parts)
            if (part is AvtParser.ExprPart exprPart)
            {
                var expr = this.index.GetExpression(el, exprPart.Text);
                if (expr == null)
                {
                    Reject(el, "an expression of a value template of " + What(el) + " is not known to the analysis");
                    ops.Add(StreamOperand.Of(Rf, usage));
                }
                else
                    ops.Add(StreamOperand.Of(XPathStreamability.GetStreamability(expr, ctx), usage)
                                                                 .WithChildless(XPathStreamability.IsChildless(expr, ctx)));
            }
    }

    /// <summary>
    /// Add the expressions of the attribute value template in an attribute as
    /// operands (section 19.8.7); an absent attribute adds nothing.
    /// </summary>
    private void AddAvt(List<StreamOperand> ops, XslElement el, string attr, StreamContext ctx, StreamUsage usage)
    {
        var s = el.GetAttr(attr);
        if (s != null)
            AddAvtText(ops, el, s, ctx, usage);
    }


    private XsltPattern? GetPattern(XslElement el, string attr)
    {
        var s = el.GetAttr(attr);
        if (s == null)
            return null;
        var ret = this.index.GetPattern(el, s);
        if (ret == null)
            Reject(el, "the " + attr + " pattern of " + What(el) + " is not known to the analysis");
        return ret;
    }

    /// <summary>
    /// Add the pattern in an attribute as an operand, classified by the pattern
    /// rules of section 19.8.10 (in the higher-order variant of the context if
    /// requested). The operand is always marked childless, so an absorption
    /// usage is downgraded to inspection. An absent attribute adds nothing; a pattern the
    /// compiler did not record rejects the walk and adds a roaming,
    /// free-ranging operand.
    /// </summary>
    private void AddPattern(List<StreamOperand> ops, XslElement el, string attr, StreamContext ctx, StreamUsage usage, bool higherOrder)
    {
        if (!el.HasAttr(attr))
            return;
        var pattern = GetPattern(el, attr);
        PostureSweep ps = pattern == null ? Rf
            : XPathStreamability.GetPatternStreamability(pattern, higherOrder ? ctx.AsInHigherOrder
            : ctx);
        ops.Add(new StreamOperand(ps.Posture, ps.Sweep, usage, true, higherOrder, 0, false));
    }

    /// <summary>A text node of a sequence constructor (section 19.8.3).</summary>
    private PostureSweep TextImpl(XslText text, StreamContext ctx)
    {
        var parent = text.Parent;
        if (parent == null || !CompileContext.IsExpandText(text))
            return Gm;
        // A text value template is an absorption operand
        List<StreamOperand> ops = new();
        AddAvtText(ops, parent, text.Value, ctx, Absorption);
        if (ops.IsEmpty)
            return Gm;
        return XPathStreamability.ApplyGeneralRules(ops);
    }

    /// <summary>
    /// Classify a sequence constructor (section 19.8.3): each contained
    /// instruction is a transmission operand, and the general rules decide.
    /// </summary>
    private PostureSweep Body(List<AbstractXslNode> children, StreamContext ctx)
    {
        List<StreamOperand> ops = new();
        StreamContext cur = ctx;
        foreach (var node in children)
        {
            PostureSweep ps;
            if (node is XslText text)
                ps = TextImpl(text, cur);
            else
            {
                XslElement el = (XslElement)node;
                if (el.IsXsl("fallback"))
                    continue;
                ps = Instr(el, cur);
                // A variable declared as a map or an array type is the static
                // signature the Note of section 19.8.8.11 needs to read a later $v(@x)
                // as a lookup. In scope for the following siblings, as in XSLT.
                if ((el.IsXsl("variable") || el.IsXsl("param")) && IsMapOrArray(GetAs(el)))
                {
                    var name = el.HasAttr("name") ? el.ResolveQName(el.GetAttr("name")!.Trim(), false) : null;
                    if (name != null)
                        cur = cur.Clone.AddMapArrayVariable(name);
                }
            }
            // Section 19.8.9.1 treats the operands of a sequence constructor as
            // ordered: once an instruction consumed the stream, a later
            // accumulator-after is motionless
            if (ps.Sweep == Sweep.Consuming && !cur.IsAccumulatorAfterConsumed)
                cur = cur.Clone.SetAccumulatorAfterConsumed(true);
            ops.Add(StreamOperand.Of(ps, Transmission));
        }
        if (ops.IsEmpty)
            return Gm;
        return XPathStreamability.ApplyGeneralRules(ops, ctx);
    }

    /// <summary>
    /// Add a contained sequence constructor as one operand, classified by
    /// StreamContext) (in the higher-order variant of the
    /// context for a higher-order operand). An empty sequence constructor adds
    /// nothing, since it is grounded and motionless.
    /// </summary>
    private void AddBody(List<StreamOperand> ops, List<AbstractXslNode> children, StreamContext ctx, StreamUsage usage, bool higherOrder, int choice)
    {
        if (children.IsEmpty)
            return;
        PostureSweep ps = Body(children, higherOrder ? ctx.AsInHigherOrder : ctx);
        ops.Add(new StreamOperand(ps.Posture, ps.Sweep, usage, false, higherOrder, choice, false));
    }

    /// <summary>
    /// int)
    /// for an operand that is not higher-order and in no choice group.
    /// </summary>
    private void AddBody(List<StreamOperand> ops, List<AbstractXslNode> children, StreamContext ctx, StreamUsage usage)
    {
        AddBody(ops, children, ctx, usage, false, 0);
    }

    /// <summary>
    /// The usage of the implicit context item operand of an xsl:call-template
    /// (section 19.8.4.9; go-xslt e68138c): none if the called template has
    /// <code>xsl:context-item use="absent"</code> (section 19.8.4.9 still calls
    /// it <code>use="prohibited"</code>, the name of a draft), else the type-determined
    /// usage of its <code>xsl:context-item/@as</code>, item()* (navigation)
    /// without one or for a name that cannot be resolved.
    /// </summary>
    private StreamUsage? GetCalledContextItemUsage(XslElement el)
    {
        var nameText = el.GetAttr("name");
        var name = nameText == null ? null : el.ResolveQName(nameText.Trim(), false);
        var template = name == null ? null : this.sheet.GetNamedTemplate(this.compiler.MapOriginalName(el, name));
        if (template == null || template.ContextItem == null)
            return Navigation;
        Template.ContextItemDecl decl = template.ContextItem;
        if ("absent".Equals(decl.Use))
            return null;
        return decl.As == null ? Navigation : GetTypeUsage(decl.As);
    }

    /// <summary>
    /// xsl:param or xsl:with-param initialisers (section 19.8.4.9): the usage is
    /// type-determined from the declared type.
    /// </summary>
    private List<StreamOperand> ParamsImpl(List<XslElement> @params, StreamContext ctx)
    {
        List<StreamOperand> ret = new();
        foreach (var param in @params)
        {
            StreamUsage usage = GetTypeUsage(GetAs(param));
            AddExpr(ret, param, "select", ctx, usage);
            AddBody(ret, GetContent(param), ctx, usage);
        }
        return ret;
    }

    /// <summary>
    /// xsl:sort children (sections 19.8.4.5 and 19.8.4.33): the attribute value
    /// templates absorb, and the sort key absorbs with a grounded focus.
    /// </summary>
    private List<StreamOperand> Sorts(List<XslElement> sorts, StreamContext ctx)
    {
        List<StreamOperand> ret = new();
        foreach (var sort in sorts)
        {
            foreach (var attr in SortAvts)
                AddAvt(ret, sort, attr, ctx, Absorption);
            StreamContext keyCtx = ctx.Clone.SetContextPosture(Posture.Grounded).SetContextDocument(false);
            AddExpr(ret, sort, "select", keyCtx, Absorption);
            AddBody(ret, GetContent(sort), keyCtx, Absorption);
        }
        return ret;
    }

    /// <summary>The names of a use-attribute-sets attribute, or <code>null</code> on error.</summary>
    private List<XdmQName>? GetUseAttributeSets(XslElement el, bool xslNamespace)
    {
        List<XdmQName> ret = new();
        var s = xslNamespace ? el.GetAttribute(XsltNames.NsXsl, "use-attribute-sets")
                                                                      : el.GetAttr("use-attribute-sets");
        if (s != null)
            foreach (var token in XsltNames.Tokenize(s))
            {
                var name = el.ResolveQName(token, false);
                if (name == null)
                {
                    Reject(el, "the attribute set name " + token + " of " + What(el) + " cannot be resolved");
                    return null;
                }
                ret.Add(this.compiler.MapAttributeSetName(el, name));
            }
        return ret;
    }

    /// <summary>
    /// A use-attribute-sets reference (section 19.8.6). The streamability is
    /// based on the declared streamability of the named sets: a set not declared
    /// <code>streamable="yes"</code> makes the referring instruction roaming and
    /// free-ranging (the Notes of sections 19.8.4.1, 19.8.4.12 and 19.8.4.15),
    /// and a set that is declared so must also be streamable. The operands are
    /// the contents of every declaration of every set, with usage transmission.
    /// </summary>
    private PostureSweep? AttributeSets(List<XdmQName> names, XslElement el, StreamContext ctx)
    {
        List<StreamOperand> ops = new();
        foreach (var name in names)
        {
            // A cycle is XTSE0720, diagnosed by the compiler; here it only has to
            // terminate
            if (this.setsInProgress.Contains(name))
                continue;
            var set = this.sheet.GetAttributeSet(name);
            if (set == null)
            {
                Reject(el, "the attribute set " + name.EQName + " is not declared");
                return null;
            }
            foreach (var decl in set.Decls())
                if (!XsltNames.IsXsltTrue(decl.Element.GetAttr("streamable")))
                {
                    // Stated by the Recommendation without qualification, and turning
                    // only on an attribute that is written or not
                    ctx.MarkDefinite();
                    Reject(el, "the attribute set " + name.EQName + " is not declared streamable");
                    return null;
                }
            this.setsInProgress.Add(name);
            try
            {
                foreach (var decl in set.Decls())
                {
                    if (decl.Uses.IsNotEmpty)
                    {
                        var used = AttributeSets(decl.Uses, el, ctx);
                        if (used == null)
                            return null;
                        ops.Add(StreamOperand.Of(used, Transmission));
                    }
                    ops.Add(StreamOperand.Of(Body(GetContent(decl.Element), ctx), Transmission));
                }
            }
            finally
            {
                this.setsInProgress.Remove(name);
            }
        }
        PostureSweep ret = XPathStreamability.ApplyGeneralRules(ops);
        if (!ret.IsStreamable)
        {
            Reject(el, "the attribute sets used by " + What(el) + " are not streamable");
            return null;
        }
        return ret;
    }

    /// <summary>
    /// The general streamability rules of section 19.8.1 over the operands of an
    /// instruction, plus its use-attribute-sets reference.
    /// </summary>
    private PostureSweep General(XslElement el, List<StreamOperand> ops, List<XdmQName>? useSets, StreamContext ctx, bool operandsStated)
    {
        if (useSets == null)
            return Rf;
        if (!useSets.IsEmpty)
        {
            var sets = AttributeSets(useSets, el, ctx);
            if (sets == null)
                return Rf;
            ops.Add(StreamOperand.Of(sets, Transmission));
        }
        // The adjusted-sweep table of section 19.8.1 makes a navigation operand
        // over any posture but grounded free-ranging, with no escape clause.
        // Reported for the operand roles whose navigation usage the
        // Recommendation states outright.
        foreach (var op in ops)
            if (op.RecUsage &&
                op.Usage == Navigation &&
                op.Posture != Posture.Grounded &&
                op.Posture != Posture.Roaming &&
                op.Sweep != Sweep.FreeRanging)
                return RejectRec(ctx, el, What(el) + " binds a node of the streamed document, which the navigation usage of its initialiser forbids");
        return operandsStated ? XPathStreamability.ApplyGeneralRules(ops, ctx) : XPathStreamability.ApplyGeneralRules(ops);
    }

    /// <summary>
    /// boolean) for an instruction
    /// whose operands this analysis may not model exactly as the Recommendation lists them: a verdict
    /// of the general rules is not reported as definite (an <code>xsl:copy</code> with a
    /// <code>select</code> nested in another one, si-copy-028, would else be rejected).
    /// </summary>
    private PostureSweep General(XslElement el, List<StreamOperand> ops, List<XdmQName>? useSets, StreamContext ctx)
    {
        return General(el, ops, useSets, ctx, false);
    }

    /// <summary>
    /// StreamContext) for an
    /// instruction without use-attribute-sets.
    /// </summary>
    private PostureSweep General(XslElement el, List<StreamOperand> ops, StreamContext ctx)
    {
        return General(el, ops, new(), ctx);
    }

    /// <summary>The xsl:fallback content of an extension or unknown instruction (section 19.8.4.2).</summary>
    private PostureSweep Fallback(XslElement el, StreamContext ctx)
    {
        List<AbstractXslNode> children = new();
        foreach (var fallback in el.GetXslChildren("fallback"))
            children.AddAll(fallback.Children);
        List<StreamOperand> ops = new();
        AddBody(ops, children, ctx, Transmission);
        return General(el, ops, ctx);
    }

    /// <summary>Section 19.8.4.1: literal result elements.</summary>
    private PostureSweep LiteralResultElement(XslElement el, StreamContext ctx)
    {
        List<StreamOperand> ops = new();
        AddBody(ops, el.Children, ctx, Absorption);
        foreach (var entry in el.AllAttributes.EntrySet())
            if (!XsltNames.NsXsl.Equals(entry.Key.NamespaceUri))
                AddAvtText(ops, el, entry.Value, ctx, Absorption);
        // The operands are those section 19.8.4.1 lists: the attribute value
        // templates (absorption) and the sequence constructor. Two of them
        // consuming the stream (current-group() read twice, si-fork-951) make the
        // element roaming and free-ranging by the general rules
        return General(el, ops, GetUseAttributeSets(el, true), ctx, true);
    }

    /// <summary>Section 19.8.4.41: a local xsl:variable.</summary>
    private PostureSweep LocalVariable(XslElement el, StreamContext ctx)
    {
        StreamUsage selectUsage = Navigation;
        StreamUsage bodyUsage = Absorption;
        // Without an as attribute the select expression navigates, as the
        // Recommendation states; with one the usage is type-determined, and only a
        // node or item type makes navigation the Recommendation's answer rather
        // than the fall-through of this analysis
        bool recUsage = true;
        if (el.HasAttr("as"))
        {
            var @as = GetAs(el);
            selectUsage = GetTypeUsage(@as);
            bodyUsage = selectUsage;
            recUsage = IsNavigationCertain(@as);
        }
        List<StreamOperand> ops = new();
        AddExpr(ops, el, "select", ctx, selectUsage, false, 0, recUsage);
        AddBody(ops, GetContent(el), ctx, bodyUsage);
        return General(el, ops, ctx);
    }

    /// <summary>Section 19.8.4.18: xsl:for-each.</summary>
    private PostureSweep ForEach(XslElement el, StreamContext ctx)
    {
        var select = GetExpr(el, "select");
        PostureSweep sel = XPathStreamability.GetStreamability(select, ctx);
        List<XslElement> sorts = el.GetXslChildren("sort");
        List<AbstractXslNode> content = GetContent(el);
        if (sel.Posture == Posture.Grounded)
        {
            List<StreamOperand> ops = new();
            ops.Add(StreamOperand.Of(sel, Inspection));
            // A grounded population makes fn:current() in the body grounded too
            StreamContext groundedBodyCtx = ctx.AsInHigherOrder
               .Clone
               .SetContextPosture(Posture.Grounded)
                                                                                 .SetContextDocument(false)
                                                                                 .SetCurrentPosture(Posture.Grounded);
            ops.Add(StreamOperand.Of(Body(content, groundedBodyCtx), Transmission).WithHigherOrder(true));
            ops.AddAll(Sorts(sorts, ctx));
            return XPathStreamability.ApplyGeneralRules(ops, ctx);
        }
        if (sorts.IsNotEmpty)
            return Reject(el, "xsl:for-each over streamed nodes cannot sort");
        // The context item of the body is one item of the selection, so what the
        // selection can yield decides whether reading its value has to descend
        StreamContext bodyCtx = ctx.Clone
           .SetContextPosture(sel.Posture)
                                                                             .SetCurrentPosture(sel.Posture)
                                                                             .SetContextDocument(false)
                                                                             .SetContextChildless(XPathStreamability.IsChildless(select, ctx));
        PostureSweep body = Body(content, bodyCtx);
        if (sel.Posture == Posture.Crawling && body.Sweep == Sweep.Consuming)
        {
            // Third rule of section 19.8.4.18. Reported as definite only for a
            // descendant step written in the path: a union of striding paths
            // (sx-union-C) is crawling too, but the suite expects it to run, as
            // go-xslt measured
            if (IsWritingDescendantStep(el.GetAttr("select")))
                return RejectRec(ctx, el, "the body of xsl:for-each consumes a crawling selection");
            return Reject(el, "the body of xsl:for-each consumes a crawling selection");
        }
        if (!sel.IsStreamable)
            return Reject(el, "the select expression of xsl:for-each is not streamable");
        if (!body.IsStreamable)
            return Reject(el, "the body of xsl:for-each is not streamable");
        return new PostureSweep(body.Posture, sel.Sweep.GetWider(body.Sweep));
    }

    /// <summary>Section 19.8.4.19: xsl:for-each-group.</summary>
    private PostureSweep ForEachGroup(XslElement el, StreamContext ctx)
    {
        // Only this instruction itself is the child of xsl:fork, not the
        // instructions nested in it
        bool childOfFork = this.childOfFork;
        this.childOfFork = false;

        var select = GetExpr(el, "select");
        PostureSweep sel = XPathStreamability.GetStreamability(select, ctx);
        bool childless = XPathStreamability.IsChildless(select, ctx);
        var keyAttr = el.HasAttr("group-by") ? "group-by" : el.HasAttr("group-adjacent") ? "group-adjacent"
            : null;
        var patternAttr = el.HasAttr("group-starting-with") ? "group-starting-with"
            : el.HasAttr("group-ending-with") ? "group-ending-with"
            : null;
        List<XslElement> sorts = el.GetXslChildren("sort");
        List<AbstractXslNode> content = GetContent(el);
        List<StreamOperand> collation = new();
        AddAvt(collation, el, "collation", ctx, Absorption);

        if (sel.Posture == Posture.Grounded)
        {
            List<StreamOperand> ops = new();
            ops.Add(StreamOperand.Of(sel, Inspection));
            ops.AddAll(collation);
            ops.AddAll(Sorts(sorts, ctx));
            StreamContext groundedCtx = ctx.Clone.SetContextPosture(Posture.Grounded).SetContextDocument(false);
            if (keyAttr != null)
                AddExpr(ops, el, keyAttr, groundedCtx, Absorption);
            // The patterns are matched against the population, which is grounded
            if (patternAttr != null)
                AddPattern(ops, el, patternAttr, groundedCtx, Inspection, true);
            // The body can still reach back into the enclosing stream through the
            // context of the xsl:for-each-group itself
            StreamContext groundedBodyCtx = groundedCtx.Clone.SetGroupPosture(Posture.Grounded).AsInHigherOrder;
            ops.Add(StreamOperand.Of(Body(content, groundedBodyCtx), Transmission).WithHigherOrder(true));
            return XPathStreamability.ApplyGeneralRules(ops);
        }
        if (el.HasAttr("group-by") && !childOfFork)
        {
            // Second rule: group-by and not a child of xsl:fork
            return RejectRec(ctx, el, "xsl:for-each-group with group-by over streamed nodes is only streamable as a child of xsl:fork");
        }
        if (keyAttr != null)
        {
            // The grouping key is evaluated with an item of the population as its
            // focus
            StreamContext keyCtx = ctx.Clone
               .SetContextPosture(sel.Posture)
                                                                               .SetContextDocument(false)
                                                                               .SetContextChildless(childless);
            var key = GetExpr(el, keyAttr);
            if (XPathStreamability.GetStreamability(key, keyCtx).Sweep != Sweep.Motionless)
            {
                // Third rule: a grouping key that is not motionless
                return RejectRec(ctx, el, "the grouping key of xsl:for-each-group is not motionless");
            }
        }
        if (sorts.IsNotEmpty)
            return Reject(el, "xsl:for-each-group over streamed nodes cannot sort");
        foreach (var op in collation)
            if (op.Posture != Posture.Grounded || op.Sweep != Sweep.Motionless)
                return Reject(el, "the collation of xsl:for-each-group is not grounded and motionless");
        if (patternAttr != null)
        {
            // Section 19.8.4.19 lists the patterns as higher-order operands with
            // usage inspection only in its rule for a grounded population. The suite
            // settles the streamed case: si-group-030 and si-group-063 require
            // XTSE3430 for a pattern with a value or positional predicate, and
            // section 19.8.10 lists p[b] as not motionless.
            StreamContext patternCtx = ctx.Clone.SetContextPosture(Posture.Striding).SetContextDocument(false);
            var pattern = GetPattern(el, patternAttr);
            if (pattern == null ||
                XPathStreamability.GetPatternStreamability(pattern, patternCtx).Sweep != Sweep.Motionless)
                return Reject(el, "the grouping pattern of xsl:for-each-group is not motionless");
        }
        StreamContext bodyCtx = ctx.Clone
           .SetContextPosture(sel.Posture)
                                                                             .SetCurrentPosture(sel.Posture)
                                                                             .SetContextDocument(false)
                                                                             .SetGroupPosture(sel.Posture);
        PostureSweep body = Body(content, bodyCtx);
        if (sel.Posture == Posture.Crawling && body.Sweep == Sweep.Consuming)
        {
            // Fifth rule: a crawling population and a consuming body
            return RejectRec(ctx, el, "the body of xsl:for-each-group consumes a crawling population");
        }
        if (!sel.IsStreamable || !body.IsStreamable)
            return Reject(el, "xsl:for-each-group is not streamable");
        return new PostureSweep(body.Posture, sel.Sweep.GetWider(body.Sweep));
    }

    /// <summary>The xsl:on-completion child of xsl:iterate.</summary>
    private PostureSweep OnCompletion(XslElement el, StreamContext ctx)
    {
        List<StreamOperand> ops = new();
        AddExpr(ops, el, "select", ctx, Transmission);
        AddBody(ops, GetContent(el), ctx, Transmission);
        if (ops.IsEmpty)
            return Gm;
        return XPathStreamability.ApplyGeneralRules(ops, ctx);
    }

    /// <summary>Section 19.8.4.22: xsl:iterate.</summary>
    private PostureSweep Iterate(XslElement el, StreamContext ctx)
    {
        var select = GetExpr(el, "select");
        PostureSweep sel = XPathStreamability.GetStreamability(select, ctx);
        List<XslElement> @params = el.GetXslChildren("param");
        List<XslElement> completions = el.GetXslChildren("on-completion");
        XslElement? completion = completions.FirstOrNull;
        List<AbstractXslNode> content = new();
        foreach (var node in GetContent(el))
            if (!(node is XslElement child && child.IsXsl("on-completion")))
                content.Add(node);
        // xsl:on-completion has no context item: a roaming context posture makes
        // any reference to the focus fail
        StreamContext completionCtx = ctx.Clone.SetContextPosture(Posture.Roaming);

        if (sel.Posture == Posture.Grounded)
        {
            List<StreamOperand> ops = new();
            ops.Add(StreamOperand.Of(sel, Inspection));
            foreach (var op in ParamsImpl(@params, ctx))
                ops.Add(new StreamOperand(op.Posture, op.Sweep, Navigation));
            StreamContext groundedBodyCtx = ctx.Clone
               .SetContextPosture(sel.Posture)
                                                                                 .SetCurrentPosture(sel.Posture);
            ops.Add(StreamOperand.Of(Body(content, groundedBodyCtx), Transmission));
            if (completion != null)
                ops.Add(StreamOperand.Of(OnCompletion(completion, completionCtx), Transmission));
            return XPathStreamability.ApplyGeneralRules(ops);
        }
        foreach (var op in ParamsImpl(@params, ctx))
            if (op.Posture != Posture.Grounded || op.Sweep != Sweep.Motionless)
            {
                // First rule of the non-grounded case
                return RejectRec(ctx, el, "a parameter of xsl:iterate is not grounded and motionless");
            }
        if (completion != null)
        {
            PostureSweep ps = OnCompletion(completion, completionCtx);
            if (ps.Posture != Posture.Grounded || ps.Sweep != Sweep.Motionless)
            {
                // Second rule
                return RejectRec(ctx, el, "xsl:on-completion is not grounded and motionless");
            }
        }
        StreamContext bodyCtx = ctx.Clone
           .SetContextPosture(sel.Posture)
                                                                             .SetCurrentPosture(sel.Posture)
                                                                             .SetContextDocument(false)
                                                                             .SetContextChildless(XPathStreamability.IsChildless(select, ctx));
        PostureSweep body = Body(content, bodyCtx);
        if (sel.Posture == Posture.Crawling && body.Sweep == Sweep.Consuming)
        {
            // Third rule
            return RejectRec(ctx, el, "the body of xsl:iterate consumes a crawling selection");
        }
        if (!sel.IsStreamable || !body.IsStreamable)
            return Reject(el, "xsl:iterate is not streamable");
        return new PostureSweep(body.Posture, sel.Sweep.GetWider(body.Sweep));
    }

    /// <summary>Section 19.8.4.5: xsl:apply-templates.</summary>
    private PostureSweep ApplyTemplates(XslElement el, StreamContext ctx)
    {
        var select = GetExpr(el, "select");
        PostureSweep sel;
        bool childless;
        if (el.HasAttr("select"))
        {
            sel = XPathStreamability.GetStreamability(select, ctx);
            // A selection of childless nodes (attributes, text) is inspected
            // rather than absorbed, which makes select="@*" motionless
            childless = XPathStreamability.IsChildless(select, ctx);
        }
        else
        {
            // An absent select is an implicit child::node(), which can select
            // elements
            sel = GetChildAxis(ctx.ContextPosture);
            childless = false;
        }
        List<XslElement> sorts = el.GetXslChildren("sort");
        List<StreamOperand> ops = new();
        ops.Add(StreamOperand.Of(sel, Absorption).WithChildless(childless));
        ops.AddAll(ParamsImpl(el.GetXslChildren("with-param"), ctx));
        if (sel.Posture == Posture.Grounded)
        {
            ops.AddAll(Sorts(sorts, ctx));
            return XPathStreamability.ApplyGeneralRules(ops);
        }
        if (sorts.IsNotEmpty)
            return Reject(el, "xsl:apply-templates over streamed nodes cannot sort");
        // The mode must itself be declared streamable. mode="#current" is always
        // acceptable: a template reached with a streamed node runs in a
        // streamable mode.
        var modeText = el.GetAttr("mode");
        var modeTrimmed = modeText == null ? null : modeText.Trim();
        if (!"#current".Equals(modeTrimmed))
        {
            XdmQName? mode;
            if (modeTrimmed == null || "#default".Equals(modeTrimmed))
                mode = StylesheetCompiler.GetDefaultMode(el);
            else
                if ("#unnamed".Equals(modeTrimmed))
                    mode = Mode.Unnamed;
                else
                    mode = el.ResolveQName(modeTrimmed, false);
            if (mode == null || !this.streamableModes.Contains(mode))
                return Reject(el, "xsl:apply-templates dispatches into the mode " +
                    (mode == null ? modeTrimmed : GetModeName(mode)) +
                    ", which is not declared streamable");
        }
        if (sel.Posture == Posture.Climbing || sel.Posture == Posture.Crawling)
        {
            // Fourth rule: a climbing or crawling selection
            return RejectRec(ctx, el, "the select expression of xsl:apply-templates is " +
                sel.Posture.Name +
                ", which cannot be dispatched in a single pass");
        }
        return XPathStreamability.ApplyGeneralRules(ops);
    }

    /// <summary>Section 19.8.4.20: xsl:fork.</summary>
    private PostureSweep Fork(XslElement el, StreamContext ctx)
    {
        List<XslElement> groups = el.GetXslChildren("for-each-group");
        if (groups.IsNotEmpty)
        {
            this.childOfFork = true;
            try
            {
                return Instr(groups[0], ctx);
            }
            finally
            {
                this.childOfFork = false;
            }
        }
        Sweep sweep = Sweep.Motionless;
        foreach (var branch in el.GetXslChildren("sequence"))
        {
            PostureSweep ps = Instr(branch, ctx);
            if (ps.Posture != Posture.Grounded)
            {
                // Third rule ("xsl:fork has to assemble its results in the correct
                // order, and streamed nodes cannot be re-ordered"). Not reported as
                // definite: si-fork-006 expects such a fork to run, as go-xslt measured
                return Reject(el, "a branch of xsl:fork returns streamed nodes, which cannot be reordered");
            }
            if (ps.Sweep == Sweep.FreeRanging)
                return Reject(el, "a branch of xsl:fork is not streamable");
            sweep = sweep.GetWider(ps.Sweep);
        }
        return new PostureSweep(Posture.Grounded, sweep);
    }

    /// <summary>Section 19.8.4.23: xsl:map.</summary>
    private PostureSweep MapImpl(XslElement el, StreamContext ctx)
    {
        List<AbstractXslNode> content = GetContent(el);
        List<XslElement> entries = new();
        bool allEntries = true;
        foreach (var node in content)
            if (node is XslElement child)
            {
                if (child.IsXsl("map-entry"))
                    entries.Add(child);
                else
                    if (!child.IsXsl("fallback"))
                        allEntries = false;
            }
            else
                if (!((XslText)node).IsWhitespaceOnly)
                    allEntries = false;
        if (!allEntries || entries.IsEmpty)
            return Body(content, ctx);
        Sweep sweep = Sweep.Motionless;
        foreach (var entry in entries)
        {
            PostureSweep ps = Instr(entry, ctx);
            if (!ps.IsStreamable)
            {
                // First rule for content made only of xsl:map-entry children
                return RejectRec(ctx, entry, "an xsl:map-entry is not streamable");
            }
            sweep = sweep.GetWider(ps.Sweep);
        }
        return new PostureSweep(Posture.Grounded, sweep);
    }

    /// <summary>
    /// Section 19.8.4.25: xsl:merge does not touch the containing stream,
    /// provided every merge source selects grounded, motionless input.
    /// </summary>
    private PostureSweep Merge(XslElement el, StreamContext ctx)
    {
        List<StreamOperand> ops = new();
        StreamContext groundedCtx = ctx.Clone.SetContextPosture(Posture.Grounded).SetContextDocument(false);
        foreach (var source in el.GetXslChildren("merge-source"))
        {
            // With for-each-item or for-each-source the select expression is
            // evaluated against that input, never against the enclosing stream
            bool ownInput = source.HasAttr("for-each-item") || source.HasAttr("for-each-source");
            AddExpr(ops, source, "select", ownInput ? groundedCtx : ctx, Navigation);
            AddExpr(ops, source, "for-each-item", ctx, Navigation);
            AddExpr(ops, source, "for-each-source", ctx, Navigation);
            foreach (var key in source.GetXslChildren("merge-key"))
            {
                foreach (var attr in MergeKeyAvts)
                    AddAvt(ops, key, attr, ctx, Absorption);
                AddExpr(ops, key, "select", groundedCtx, Absorption);
                AddBody(ops, GetContent(key), groundedCtx, Absorption);
            }
        }
        foreach (var op in ops)
            if (op.Posture != Posture.Grounded || op.Sweep != Sweep.Motionless)
                return Reject(el, "the selection of an xsl:merge-source is not grounded and motionless");
        // The merge action runs over grounded merge groups, but nothing in it may
        // reach back into the enclosing stream
        foreach (var action in el.GetXslChildren("merge-action"))
            if (!Body(GetContent(action), groundedCtx).IsStreamable)
                return Reject(el, "the body of xsl:merge-action is not streamable");
        return Gm;
    }

    private bool MentionsGroupFunction(XslElement el)
    {
        foreach (var cur in GetSubtree(el))
            foreach (var expr in this.index.GetAllExpressions(cur))
                if (XPathStreamability.UsesFunction(expr, "current-group") ||
                    XPathStreamability.UsesFunction(expr, "current-merge-group"))
                    return true;
        return false;
    }

    /// <summary>
    /// Section 19.8.4.37: xsl:source-document opens its own stream, so with
    /// respect to the enclosing one it is grounded with the sweep of its href.
    /// The exception is a call to a grouping function whose owning instruction is
    /// outside; any such call is rejected, the conservative form of that test.
    /// </summary>
    private PostureSweep SourceDocument(XslElement el, StreamContext ctx)
    {
        // A grounded population is already materialised, so reaching its current
        // group from inside crosses no boundary that matters
        bool groundedGroup = ctx.GroupPosture == Posture.Grounded;
        if (!groundedGroup && MentionsGroupFunction(el))
            return Reject(el, "xsl:source-document contains a call to a grouping function, which cannot be assessed across a stream boundary");
        List<StreamOperand> ops = new();
        AddAvt(ops, el, "href", ctx, Absorption);
        return XPathStreamability.ApplyGeneralRules(ops);
    }

    /// <summary>Section 19.8.4.30: xsl:number. The node being numbered navigates.</summary>
    private PostureSweep Number(XslElement el, StreamContext ctx)
    {
        List<StreamOperand> ops = new();
        AddExpr(ops, el, "value", ctx, Absorption);
        if (el.HasAttr("select"))
            AddExpr(ops, el, "select", ctx, Navigation);
        else
            if (!el.HasAttr("value"))
            {
                // Without value and select the context item is numbered
                ops.Add(new StreamOperand(ctx.ContextPosture, Sweep.Motionless, Navigation));
            }
        foreach (var attr in NumberAvts)
            AddAvt(ops, el, attr, ctx, Absorption);
        AddPattern(ops, el, "count", ctx, Inspection, true);
        AddPattern(ops, el, "from", ctx, Inspection, true);
        return General(el, ops, ctx);
    }

    /// <summary>
    /// Section 19.8.4.12: xsl:copy. The node itself is only inspected, and the
    /// content is assessed with the selected node as its focus. With a select
    /// attribute the content is a higher-order operand (the Note of that
    /// section).
    /// </summary>
    private PostureSweep Copy(XslElement el, StreamContext ctx)
    {
        var select = GetExpr(el, "select");
        bool selectFlag = el.HasAttr("select");
        List<StreamOperand> ops = new();
        AddExpr(ops, el, "select", ctx, Inspection);
        StreamContext contentCtx = ctx.Clone
           .SetContextPosture(selectFlag ? XPathStreamability.GetStreamability(select, ctx)
                                                                                                                                                                                   .Posture
                                                                                                                                                                                        : ctx.ContextPosture)
                                                                                   .SetContextDocument(false)
                                                                                   .SetContextChildless(selectFlag ? XPathStreamability.IsChildless(select, ctx)
                                                                                                                                                : ctx.IsContextChildless);
        AddBody(ops, GetContent(el), contentCtx, Absorption, selectFlag, 0);
        return General(el, ops, GetUseAttributeSets(el, false), ctx);
    }

    /// <summary>
    /// Section 19.8.4.33: xsl:perform-sort. The population navigates, because
    /// sorting does not preserve document order.
    /// </summary>
    private PostureSweep PerformSort(XslElement el, StreamContext ctx)
    {
        var select = GetExpr(el, "select");
        bool selectFlag = el.HasAttr("select");
        List<StreamOperand> ops = new();
        AddExpr(ops, el, "select", ctx, Navigation);
        AddBody(ops, GetContent(el), ctx, Navigation);
        StreamContext sortCtx = ctx.Clone
           .SetContextPosture(selectFlag ? XPathStreamability.GetStreamability(select, ctx)
                                                                                                                                                                             .Posture
                                                                                                                                                                                  : ctx.ContextPosture)
                                                                             .SetContextDocument(false)
                                                                             .SetContextChildless(selectFlag ? XPathStreamability.IsChildless(select, ctx)
                                                                                                                                          : ctx.IsContextChildless);
        ops.AddAll(Sorts(el.GetXslChildren("sort"), sortCtx));
        return General(el, ops, ctx);
    }

    /// <summary>Section 19.8.4.10: xsl:choose. The branches form one choice operand group.</summary>
    private PostureSweep Choose(XslElement el, StreamContext ctx)
    {
        List<StreamOperand> ops = new();
        foreach (var child in el.ElementChildren)
            if (child.IsXsl("when"))
            {
                AddExpr(ops, child, "test", ctx, Inspection);
                AddBody(ops, GetContent(child), ctx, Transmission, false, 1);
            }
            else
                if (child.IsXsl("otherwise"))
                    AddBody(ops, GetContent(child), ctx, Transmission, false, 1);
        return General(el, ops, ctx);
    }

    /// <summary>
    /// Section 19.8.4.39: xsl:try. The try body and the catch bodies form a
    /// choice operand group.
    /// </summary>
    private PostureSweep TryImpl(XslElement el, StreamContext ctx)
    {
        List<StreamOperand> ops = new();
        AddExpr(ops, el, "select", ctx, Transmission);
        List<AbstractXslNode> body = new();
        foreach (var node in GetContent(el))
            if (!(node is XslElement child && child.IsXsl("catch")))
                body.Add(node);
        AddBody(ops, body, ctx, Transmission);
        foreach (var @catch in el.GetXslChildren("catch"))
        {
            AddExpr(ops, @catch, "select", ctx, Transmission, false, 1, false);
            AddBody(ops, GetContent(@catch), ctx, Transmission, false, 1);
        }
        return General(el, ops, ctx);
    }

    /// <summary>
    /// Section 19.8.4.3: xsl:analyze-string. The branches navigate (they run more
    /// than once) over a grounded focus: their context item is a string.
    /// </summary>
    private PostureSweep AnalyzeString(XslElement el, StreamContext ctx)
    {
        List<StreamOperand> ops = new();
        AddExpr(ops, el, "select", ctx, Absorption);
        AddAvt(ops, el, "regex", ctx, Absorption);
        AddAvt(ops, el, "flags", ctx, Absorption);
        StreamContext groundedCtx = ctx.Clone.SetContextPosture(Posture.Grounded).SetContextDocument(false);
        foreach (var child in el.ElementChildren)
            if (child.IsXsl("matching-substring") || child.IsXsl("non-matching-substring"))
                AddBody(ops, GetContent(child), groundedCtx, Navigation);
        return General(el, ops, ctx);
    }

    /// <summary>Section 19.8.4.16: xsl:evaluate.</summary>
    private PostureSweep Evaluate(XslElement el, StreamContext ctx)
    {
        List<StreamOperand> ops = new();
        AddExpr(ops, el, "xpath", ctx, Absorption);
        AddExpr(ops, el, "context-item", ctx, Navigation);
        AddExpr(ops, el, "with-params", ctx, Navigation);
        AddExpr(ops, el, "namespace-context", ctx, Inspection);
        AddAvt(ops, el, "base-uri", ctx, Absorption);
        AddAvt(ops, el, "schema-aware", ctx, Absorption);
        ops.AddAll(ParamsImpl(el.GetXslChildren("with-param"), ctx));
        return General(el, ops, ctx);
    }

    /// <summary>
    /// Classify one instruction. Every instruction the walk does not know is
    /// roaming and free-ranging, and so is an instruction processed with XSLT 1.0
    /// behaviour (XSLT 3.0 section 3.9.1).
    /// </summary>
    private PostureSweep Instr(XslElement el, StreamContext ctx)
    {
        if (this.depth >= MaxDepth)
            return Reject(el, "the instructions are nested too deeply for the analysis");
        if (this.compiler.IsXslt10Behaviour(el))
            return Reject(el, What(el) + " is processed with XSLT 1.0 behaviour, which is roaming and free-ranging");
        this.depth++;
        try
        {
            if (!el.IsInXslNamespace)
            {
                if (CoreInstructions.GetExtensionNamespaces(el).Contains(el.Name.NamespaceUri))
                    return Fallback(el, ctx);
                return LiteralResultElement(el, ctx);
            }
            List<StreamOperand> ops = new();
            switch (el.LocalName)
            {
                case "variable" or "param":
                    return LocalVariable(el, ctx);
                case "value-of":
                    // Section 19.8.4.40
                    AddExpr(ops, el, "select", ctx, Absorption);
                    AddAvt(ops, el, "separator", ctx, Absorption);
                    AddBody(ops, GetContent(el), ctx, Absorption);
                    return General(el, ops, ctx);
                case "apply-templates":
                    return ApplyTemplates(el, ctx);
                case "for-each":
                    return ForEach(el, ctx);
                case "if":
                    // Section 19.8.4.21
                    AddExpr(ops, el, "test", ctx, Inspection);
                    AddBody(ops, GetContent(el), ctx, Transmission);
                    return General(el, ops, ctx);
                case "choose":
                    return Choose(el, ctx);
                case "call-template":
                {
                    // Section 19.8.4.9: the context item is passed implicitly, with the
                    // type-determined usage of the called template's xsl:context-item
                    var contextUsage = GetCalledContextItemUsage(el);
                    if (contextUsage != null)
                        ops.Add(new StreamOperand(ctx.ContextPosture, Sweep.Motionless, contextUsage.Value));
                    ops.AddAll(ParamsImpl(el.GetXslChildren("with-param"), ctx));
                    return General(el, ops, ctx);
                }
                case "attribute":
                    // Section 19.8.4.7
                    AddAvt(ops, el, "name", ctx, Absorption);
                    AddAvt(ops, el, "namespace", ctx, Absorption);
                    AddExpr(ops, el, "select", ctx, Absorption);
                    AddAvt(ops, el, "separator", ctx, Absorption);
                    AddBody(ops, GetContent(el), ctx, Absorption);
                    return General(el, ops, ctx);
                case "element":
                    // Section 19.8.4.15
                    AddAvt(ops, el, "name", ctx, Absorption);
                    AddAvt(ops, el, "namespace", ctx, Absorption);
                    AddBody(ops, GetContent(el), ctx, Absorption);
                    return General(el, ops, GetUseAttributeSets(el, false), ctx);
                case "text":
                    // Section 19.8.4.38; a text value template absorbs
                    if (CompileContext.IsExpandText(el))
                    {
                        StringBuilder sb = new StringBuilder();
                        foreach (var node in el.Children)
                            if (node is XslText text)
                                sb.Append(text.Value);
                        AddAvtText(ops, el, sb.ToString(), ctx, Absorption);
                    }
                    return General(el, ops, ctx);
                case "copy":
                    return Copy(el, ctx);
                case "copy-of":
                    // Section 19.8.4.13
                    AddExpr(ops, el, "select", ctx, Absorption);
                    return General(el, ops, ctx);
                case "comment":
                    // Section 19.8.4.11
                    AddExpr(ops, el, "select", ctx, Absorption);
                    AddBody(ops, GetContent(el), ctx, Absorption);
                    return General(el, ops, ctx);
                case "processing-instruction":
                    // Section 19.8.4.34
                    AddAvt(ops, el, "name", ctx, Absorption);
                    AddExpr(ops, el, "select", ctx, Absorption);
                    AddBody(ops, GetContent(el), ctx, Absorption);
                    return General(el, ops, ctx);
                case "namespace":
                    // Section 19.8.4.27
                    AddAvt(ops, el, "name", ctx, Absorption);
                    AddExpr(ops, el, "select", ctx, Absorption);
                    AddBody(ops, GetContent(el), ctx, Absorption);
                    return General(el, ops, ctx);
                case "sequence" or "on-empty" or "on-non-empty" or "break":
                    // Sections 19.8.4.36 and 19.8.4.8: the instructions that transmit
                    // streamed nodes; xsl:on-empty and xsl:on-non-empty are ordinary
                    // transmission operands of their sequence constructor (19.8.3)
                    AddExpr(ops, el, "select", ctx, Transmission);
                    AddBody(ops, GetContent(el), ctx, Transmission);
                    return General(el, ops, ctx);
                case "where-populated":
                    AddBody(ops, GetContent(el), ctx, Transmission);
                    return General(el, ops, ctx);
                case "document":
                    // Section 19.8.4.14
                    AddBody(ops, GetContent(el), ctx, Absorption);
                    return General(el, ops, ctx);
                case "analyze-string":
                    return AnalyzeString(el, ctx);
                case "next-match" or "apply-imports":
                    // Sections 19.8.4.4 and 19.8.4.29: an implicit context item operand
                    // with usage absorption
                    ops.Add(new StreamOperand(ctx.ContextPosture, Sweep.Motionless, Absorption));
                    ops.AddAll(ParamsImpl(el.GetXslChildren("with-param"), ctx));
                    return General(el, ops, ctx);
                case "next-iteration":
                    // Section 19.8.4.28
                    ops.AddAll(ParamsImpl(el.GetXslChildren("with-param"), ctx));
                    return General(el, ops, ctx);
                case "for-each-group":
                    return ForEachGroup(el, ctx);
                case "evaluate":
                    return Evaluate(el, ctx);
                case "iterate":
                    return Iterate(el, ctx);
                case "fork":
                    return Fork(el, ctx);
                case "merge":
                    return Merge(el, ctx);
                case "perform-sort":
                    return PerformSort(el, ctx);
                case "number":
                    return Number(el, ctx);
                case "result-document":
                    // Section 19.8.4.35
                    foreach (var attr in ResultDocumentAvts)
                        AddAvt(ops, el, attr, ctx, Absorption);
                    AddBody(ops, GetContent(el), ctx, Absorption);
                    return General(el, ops, ctx);
                case "map":
                    return MapImpl(el, ctx);
                case "map-entry":
                    // Section 19.8.4.24: the value navigates, so a map cannot hold
                    // streamed nodes
                    AddExpr(ops, el, "key", ctx, Absorption);
                    AddExpr(ops, el, "select", ctx, Navigation);
                    AddBody(ops, GetContent(el), ctx, Navigation);
                    return General(el, ops, ctx);
                case "message":
                    // Section 19.8.4.26
                    AddExpr(ops, el, "select", ctx, Absorption);
                    AddAvt(ops, el, "terminate", ctx, Absorption);
                    AddAvt(ops, el, "error-code", ctx, Absorption);
                    AddBody(ops, GetContent(el), ctx, Absorption);
                    return General(el, ops, ctx);
                case "assert":
                    // Section 19.8.4.6
                    AddExpr(ops, el, "test", ctx, Inspection);
                    AddExpr(ops, el, "select", ctx, Absorption);
                    AddAvt(ops, el, "error-code", ctx, Absorption);
                    AddBody(ops, GetContent(el), ctx, Absorption);
                    return General(el, ops, ctx);
                case "source-document":
                    return SourceDocument(el, ctx);
                case "try":
                    return TryImpl(el, ctx);
                default:
                    // An unknown instruction in forwards compatible mode runs its
                    // xsl:fallback content (section 19.8.4.2)
                    if (!XsltElementSpecs.IsKnown(el.LocalName) && el.GetXslChildren("fallback").IsNotEmpty)
                        return Fallback(el, ctx);
                    return Reject(el, What(el) + " has no streamability rule");
            }
        }
        finally
        {
            this.depth--;
        }
    }

    /// <summary>
    /// Classify a sequence constructor declared streamable. The verdict carries
    /// the XTSE3430 error naming the construct that defeated the analysis.
    /// </summary>
    private Verdict Classify(List<AbstractXslNode> children, AbstractXslNode location, StreamContext ctx, string what)
    {
        ctx.SetFunctionResolver(this.resolver);
        PostureSweep ps = Body(children, ctx);
        if (ps.IsStreamable && this.failure == null)
            return new Verdict(ps, null);
        AbstractXslNode at = location;
        string why = "it is " + ps.Posture.Name + " and " + ps.Sweep.Name;
        if (this.failure != null)
        {
            why = this.failure.Reason;
            if (this.failure.Location != null)
                at = this.failure.Location;
        }
        return new Verdict(ps, XsltException.At(at, "XTSE3430", what + " is declared streamable but is not guaranteed streamable: " + why));
    }

    /// <summary>Section 19.8.5: a zero-arity function may only be unclassified (XTSE3155).</summary>
    private void CheckFunctionSignatures()
    {
        foreach (var func in this.functions.Values)
        {
            StreamFunctionCategory category = GetFunctionCategory(func);
            if (category != StreamFunctionCategory.Unclassified && func.Params.IsEmpty)
                throw XsltException.At(func.Element, "XTSE3155", "The function " +
                    func.Name.EQName +
                    " has no parameters, so its streamability must be unclassified, not " +
                    GetCategoryName(category));
        }
    }

    /// <summary>
    /// Every template rule of a mode declared streamable: a motionless match
    /// pattern (section 19.8.10), a guaranteed-streamable body assessed with a
    /// striding context posture, and a grounded type-adjusted result (section
    /// 6.6.4).
    /// </summary>
    private void CheckModeRules()
    {
        if (this.streamableModes.IsEmpty)
            return;
        foreach (var template in this.sheet.Templates())
        {
            if (template.Pattern == null)
                continue;
            XdmQName? mode = null;
            if (template.IsAllModes)
                mode = this.streamableModes.First();
            else
                foreach (var cur in template.Modes)
                    if (this.streamableModes.Contains(cur))
                    {
                        mode = cur;
                        break;
                    }
            if (mode == null)
                continue;
            XslElement el = template.Element;
            string what = "the template rule for the streamable mode " + GetModeName(mode);
            XsltPattern pattern = template.Pattern.Pattern;
            if (!XPathStreamability.GetPatternStreamability(pattern, new StreamContext(Posture.Striding))
                                                         .IsStreamable)
                throw XsltException.At(el, "XTSE3430", what + " has a match pattern that is not motionless: " + pattern);
            // Section 19.2: the context item type of the body is the match type of
            // the pattern, which section 19.8.1 needs to downgrade absorption to
            // inspection
            var compiled = pattern as CompiledXsltPattern;
            var patternExpr = compiled?.PatternExpr;
            bool childless = XPathStreamability.IsPatternChildless(patternExpr);
            string source = compiled != null ? compiled.Source.Trim()
                                                                                                                                                                        : "";
            StreamContext ctx = new StreamContext(Posture.Striding).SetContextDocument("/".Equals(source) ||
                "document-node()".Equals(source))
                                                                                                                                           .SetContextChildless(childless)
                                                                                                                                           .SetCurrentChildless(childless);
            Reset();
            Verdict verdict = Classify(GetContent(el), el, ctx, what);
            if (!verdict.IsStreamable)
                throw verdict.Error!;
            // Section 6.6.4: the type-adjusted posture of the body, with respect to
            // the declared result type, must be grounded - a template rule cannot
            // hand streamed nodes back to its caller
            PostureSweep adjusted = XPathStreamability.ApplyGeneralRules([StreamOperand.Of(verdict.Result, GetAdjustUsage(template.As))]);
            if (adjusted.Posture != Posture.Grounded)
                throw XsltException.At(el, "XTSE3430", what +
                    " is declared streamable but returns streamed nodes: its body is " +
                    adjusted.Posture.Name);
        }
    }

    /// <summary>
    /// Section 19.8.5: the body of every declared-streamable stylesheet function.
    /// The category fixes what posture and sweep the type-adjusted result may
    /// have. A stylesheet function has no focus, so the body is assessed with a
    /// roaming context posture; the first parameter is the streaming parameter.
    /// </summary>
    private void CheckFunctions()
    {
        foreach (var func in this.functions.Values)
        {
            XslElement el = func.Element;
            StreamFunctionCategory category = GetFunctionCategory(func);
            if (category == StreamFunctionCategory.Unclassified || func.Params.IsEmpty)
                continue;
            string what = "the function " + func.Name.EQName + " with streamability " + GetCategoryName(category);
            VariableDef first = func.Params[0];
            var firstType = first.As;
            if (IsSingleNodeCategory(category) && IsPermittingManyNodes(firstType))
                throw XsltException.At(el, "XTSE3430", what +
                    " is not guaranteed streamable: its streaming parameter $" +
                    first.Name.EQName +
                    " permits more than one node");
            StreamContext ctx = new StreamContext(Posture.Roaming);
            // Section 19.8.8.12: a reference to a parameter whose type cannot hold a
            // node is grounded, the ordinary rule
            if (IsPermittingNodes(firstType))
            {
                ctx.AddStreamingParam(first.Name);
                // The "Rules for references to the streaming parameter" of section
                // 19.8.5: striding everywhere, climbing in an ascent function, and
                // consuming in an absorbing function whose parameter permits more
                // than one node
                ctx.SetStreamingParamPosture(category == StreamFunctionCategory.Ascent ? Posture.Climbing
                    : Posture.Striding);
                ctx.SetStreamingParamSweep(category == StreamFunctionCategory.Absorbing &&
                    IsPermittingManyNodes(firstType) ? Sweep.Consuming : Sweep.Motionless);
                // Retained conservatism of go-xslt, not a rule of the Recommendation:
                // the "singular" test of the 2015 draft, which only ever rejects more
                ctx.SetStreamingParamRepeatable(category == StreamFunctionCategory.Inspection ||
                    category == StreamFunctionCategory.Filter ||
                    category == StreamFunctionCategory.Ascent);
            }
            Reset();
            ctx.SetFunctionResolver(this.resolver);
            PostureSweep body = Body(GetContent(el), ctx);
            PostureSweep result = XPathStreamability.ApplyGeneralRules([StreamOperand.Of(body, GetAdjustUsage(func.As))]);
            if (IsFunctionResultAllowed(category, result) && this.failure == null)
                continue;
            AbstractXslNode at = el;
            string why = "its result is " + result.Posture.Name + " and " + result.Sweep.Name;
            if (this.failure != null)
            {
                why = this.failure.Reason;
                if (this.failure.Location != null)
                    at = this.failure.Location;
            }
            throw XsltException.At(at, "XTSE3430", what + " is not guaranteed streamable: " + why);
        }
    }


    private List<XslElement> GetDeclarations()
    {
        List<XslElement> ret = new();
        foreach (var module in this.sheet.Modules())
            if (module.Root != null)
                foreach (var decl in module.Root.ElementChildren)
                    if (decl.IsXsl("use-package"))
                    {
                        foreach (var @override in decl.GetXslChildren("override"))
                            ret.AddAll(@override.ElementChildren);
                    }
                    else
                        ret.Add(decl);
        return ret;
    }

    /// <summary>
    /// Section 18.2.9: every accumulator declared streamable needs motionless
    /// match patterns, and a grounded and motionless initial value and rule
    /// values.
    /// </summary>
    private void CheckAccumulators()
    {
        foreach (var el in GetDeclarations())
        {
            if (!el.IsXsl("accumulator") || !XsltNames.IsXsltTrue(el.GetAttr("streamable")))
                continue;
            string what = "the accumulator " + el.GetAttr("name");
            Reset();
            // The initial value has no context item at all
            var initial = GetExpr(el, "initial-value");
            PostureSweep init = initial == null ? Rf
                : XPathStreamability.GetStreamability(initial, new StreamContext(Posture.Roaming).SetFunctionResolver(this.resolver));
            if (init.Posture != Posture.Grounded || init.Sweep != Sweep.Motionless)
                throw XsltException.At(el, "XTSE3430", what +
                    " is declared streamable but its initial value is " +
                    init.Posture.Name +
                    " and " +
                    init.Sweep.Name);
            var @as = GetAs(el);
            foreach (var rule in el.GetXslChildren("accumulator-rule"))
            {
                var match = GetPattern(rule, "match");
                if (match == null ||
                    !XPathStreamability.GetPatternStreamability(match, new StreamContext(Posture.Striding)).IsStreamable)
                    throw XsltException.At(rule, "XTSE3430", what +
                        " is declared streamable but the match pattern " +
                        rule.GetAttr("match") +
                        " of one of its rules is not motionless");
                // The value is evaluated with the matched node as its focus, so a
                // pattern that can only match childless nodes keeps string(.)
                // motionless; fn:current() is the same node
                bool childless = match is CompiledXsltPattern compiled &&
                    XPathStreamability.IsPatternChildless(compiled.PatternExpr);
                var phaseText = rule.GetAttr("phase");
                AccumulatorRulePhase phaseType = phaseText != null && "end".Equals(phaseText.Trim()) ? AccumulatorRulePhase.End
                    : AccumulatorRulePhase.Start;
                StreamContext ctx = new StreamContext(Posture.Striding).SetContextChildless(childless)
                                                                                                                                               .SetCurrentChildless(childless)
                                                                                                                                               .SetAccumulatorPhase(phaseType)
                                                                                                                                               .SetFunctionResolver(this.resolver);
                // $value holds the value so far, of the declared type of the
                // accumulator (accumulator-053)
                if (IsMapOrArray(@as))
                    ctx.AddMapArrayVariable(VarValue);
                List<StreamOperand> ops = new();
                if (rule.HasAttr("select"))
                    AddExpr(ops, rule, "select", ctx, GetAdjustUsage(@as));
                else
                    ops.Add(StreamOperand.Of(Body(GetContent(rule), ctx), GetAdjustUsage(@as)));
                // The declared type applies the function conversion rules to the rule
                // result, so the value held is the type-adjusted one
                PostureSweep ps = XPathStreamability.ApplyGeneralRules(ops);
                if (ps.Posture != Posture.Grounded || ps.Sweep != Sweep.Motionless || this.failure != null)
                    throw XsltException.At(rule, "XTSE3430", what +
                        " is declared streamable but one of its rules computes a value that is " +
                        ps.Posture.Name +
                        " and " +
                        ps.Sweep.Name);
            }
        }
    }


    private List<XslElement> GetAllElements()
    {
        List<XslElement> ret = new();
        foreach (var module in this.sheet.Modules())
            if (module.Root != null)
                ret.AddAll(GetSubtree(module.Root));
        return ret;
    }

    /// <summary>
    /// Section 15.4: an xsl:merge-source declared streamable needs a
    /// for-each-source attribute, no sort-before-merge, and a select expression
    /// that, assessed with a striding document node as context item, is striding
    /// or grounded and motionless or consuming. Each condition reads a written
    /// attribute or the posture of one expression, so each is reported directly.
    /// </summary>
    private void CheckMergeSources(List<XslElement> all)
    {
        foreach (var el in all)
        {
            if (!el.IsXsl("merge-source") || !XsltNames.IsXsltTrue(el.GetAttr("streamable")))
                continue;
            var selectText = el.GetAttr("select");
            var select = selectText == null ? null : this.index.GetExpression(el, selectText);
            // Not compiled (inside an xsl:fallback that is never used)
            if (select == null)
                continue;
            if (!el.HasAttr("for-each-source"))
                throw XsltException.At(el, "XTSE3430", "xsl:merge-source is declared streamable but has no for-each-source attribute");
            if (XsltNames.IsXsltTrue(el.GetAttr("sort-before-merge")))
                throw XsltException.At(el, "XTSE3430", "xsl:merge-source is declared streamable but specifies sort-before-merge='yes'");
            PostureSweep ps = XPathStreamability.GetStreamability(select, new StreamContext(Posture.Striding).SetContextDocument(true));
            if ((ps.Posture != Posture.Striding && ps.Posture != Posture.Grounded) ||
                (ps.Sweep != Sweep.Motionless && ps.Sweep != Sweep.Consuming))
                throw XsltException.At(el, "XTSE3430", "xsl:merge-source is declared streamable but its select expression is " +
                    ps.Posture.Name +
                    " and " +
                    ps.Sweep.Name +
                    ", not striding or grounded with a motionless or consuming sweep");
        }
    }

    private bool CallsDeclaredStreamable(XslElement el)
    {
        foreach (var cur in GetSubtree(el))
            foreach (var expr in this.index.GetAllExpressions(cur))
                if (XPathStreamability.UsesDeclaredStreamableFunction(expr, this.resolver))
                    return true;
        return false;
    }

    /// <summary>
    /// Section 18.1: an xsl:source-document declared streamable needs a grounded
    /// sequence constructor. Every such body is classified, but only some
    /// verdicts are reported (XTSE3430 permits processing without streaming "if
    /// the user has indicated that the processor is to handle this situation"):
    /// a body that classifies and is not grounded, a verdict of a rule the
    /// Recommendation states unconditionally, and a body calling a
    /// declared-streamable function, whose rules are implemented completely.
    /// Anything else is this analysis being incomplete; go-xslt measured that
    /// reporting it loses far more cases than it wins.
    /// </summary>
    private void CheckSourceDocuments(List<XslElement> all, StreamVerdicts verdicts, bool enforce)
    {
        foreach (var el in all)
        {
            if (!el.IsXsl("source-document") || !XsltNames.IsXsltTrue(el.GetAttr("streamable")))
                continue;
            // Not compiled (inside an xsl:fallback that is never used)
            var href = el.GetAttr("href");
            if (href == null)
                continue;
            // Inside xsl:for-each-group or xsl:merge the body may legitimately
            // reach the current group, which a fresh context cannot express; the
            // analysis of the enclosing construct covers it
            if (IsInsideGroupingElement(el))
                continue;
            var definite = new StrongBox<bool>(false);
            StreamContext ctx = new StreamContext(Posture.Striding).SetContextDocument(true)
                                                                                                                                           .SetDefiniteFlag(definite);
            Reset();
            Verdict verdict = Classify(GetContent(el), el, ctx, "xsl:source-document");
            if (verdict.IsStreamable)
            {
                if (verdict.Result.Posture != Posture.Grounded)
                {
                    if (enforce)
                        throw XsltException.At(el, "XTSE3430", "xsl:source-document is declared streamable but is not guaranteed streamable: its sequence constructor is " +
                            verdict.Result.Posture.Name +
                            " rather than grounded, so it returns nodes of the streamed document");
                }
                else
                    verdicts.AddSourceDocument(el);
            }
            else
                if (enforce && (definite.Value || CallsDeclaredStreamable(el)))
                    throw verdict.Error!;
        }
    }

    /// <summary>
    /// The verdicts streamed execution needs beyond guaranteed streamability:
    /// the literal result elements around the consumer of a streamed body whose
    /// attribute value templates are motionless with the document node as
    /// context item (they are evaluated before any record is read), and the
    /// xsl:merge instructions whose streamable merge sources can be read as
    /// streams (the merge action does not ask for the number of merge groups).
    /// </summary>
    private void CheckStreamedExecution(List<XslElement> all, StreamVerdicts verdicts)
    {
        foreach (var el in all)
        {
            bool host = (el.IsXsl("source-document") && XsltNames.IsXsltTrue(el.GetAttr("streamable"))) ||
                (el.IsXsl("template") && el.HasAttr("match"));
            if (host)
                foreach (var wrapper in StreamPlanner.GetWrapperCandidates(el))
                {
                    if (!StreamPlanner.HasAvt(wrapper))
                        continue;
                    StreamContext ctx = new StreamContext(Posture.Striding).SetContextDocument(true)
                                                                                                                                                   .SetFunctionResolver(this.resolver);
                    List<StreamOperand> ops = new();
                    Reset();
                    foreach (var entry in wrapper.AllAttributes.EntrySet())
                        if (!XsltNames.NsXsl.Equals(entry.Key.NamespaceUri))
                            AddAvtText(ops, wrapper, entry.Value, ctx, Absorption);
                    PostureSweep ps = XPathStreamability.ApplyGeneralRules(ops, ctx);
                    if (this.failure == null && ps.IsStreamable && ps.Sweep == Sweep.Motionless)
                        verdicts.AddMotionlessWrapper(wrapper);
                }
            if (el.IsXsl("merge"))
            {
                bool streamable = false;
                foreach (var source in el.GetXslChildren("merge-source"))
                    if (XsltNames.IsXsltTrue(source.GetAttr("streamable")))
                        streamable = true;
                var usesLast = false;
                HashSet<XslElement> visited = new(ReferenceEqualityComparer.Instance);
                foreach (var action in el.GetXslChildren("merge-action"))
                    if (UsesLastWithFocus(action, visited))
                        usesLast = true;
                if (streamable && !usesLast)
                    verdicts.AddStreamedMerge(el);
            }
        }
    }

    /// <summary>
    /// Whether fn:last can be called on the focus of a sequence constructor: in its own expressions, or in a named template it
    /// calls (xsl:call-template keeps the focus) or an attribute set it uses, followed transitively. xsl:next-match and xsl:apply-imports keep the focus too,
    /// and the rule they invoke is not known statically, so they count as a use. A streamed merge cannot tell the number of its
    /// groups in advance.
    /// </summary>
    private bool UsesLastWithFocus(XslElement root, HashSet<XslElement> visited)
    {
        if (!visited.Add(root))
            return false;
        foreach (var cur in GetSubtree(root))
        {
            foreach (var expr in this.index.GetAllExpressions(cur))
                if (XPathStreamability.UsesFunction(expr, "last"))
                    return true;
            if (cur.IsXsl("next-match") || cur.IsXsl("apply-imports"))
                return true;
            if (cur.IsXsl("call-template"))
            {
                var nameText = cur.GetAttr("name");
                var name = nameText == null ? null : cur.ResolveQName(nameText.Trim(), false);
                var template = name == null ? null : this.sheet.GetNamedTemplate(this.compiler.MapOriginalName(cur, name));
                if (template == null || UsesLastWithFocus(template.Element, visited))
                    return true;
            }

            // Attribute sets are expanded with the focus of their use
            var sets = cur.IsInXslNamespace ? cur.GetAttr("use-attribute-sets") : cur.GetAttribute(XsltNames.NsXsl, "use-attribute-sets");
            if (sets != null)
                foreach (var token in XsltNames.Tokenize(sets))
                {
                    var name = cur.ResolveQName(token, false);
                    var set = name == null ? null : this.sheet.GetAttributeSet(this.compiler.MapAttributeSetName(cur, name));
                    if (set == null)
                        return true;
                    foreach (var decl in set.Decls())
                        if (UsesLastWithFocus(decl.Element, visited))
                            return true;
                }
        }

        return false;
    }

    /// <summary>
    /// Check that everything a stylesheet declares streamable is guaranteed
    /// streamable. Called by the compiler at the end of compilation when
    /// streamability declarations are binding or streaming is claimed (then the
    /// verdicts decide what is executed streamed).
    /// </summary>
    public static StreamVerdicts Check(StylesheetCompiler compiler, StreamabilityIndex index, bool enforce)
    {
        XsltStreamability checker = new XsltStreamability(compiler, index);
        StreamVerdicts ret = new StreamVerdicts();
        try
        {
            checker.CheckFunctionSignatures();
            checker.CheckModeRules();
            checker.CheckFunctions();
            checker.CheckAccumulators();
            checker.CheckMergeSources(checker.GetAllElements());
        }
        catch (XsltException)
        {
            if (enforce)
                throw;
            // Fail closed: the verdicts of the other constructs trust the
            // declarations
            ret.SetDeclarationsFailed();
            return ret;
        }
        foreach (var mode in checker.streamableModes)
            ret.AddStreamableMode(mode);
        foreach (var el in checker.GetDeclarations())
            if (el.IsXsl("accumulator") && XsltNames.IsXsltTrue(el.GetAttr("streamable")) && el.HasAttr("name"))
            {
                var name = el.ResolveQName(el.GetAttr("name")!.Trim(), false);
                if (name != null)
                    ret.AddStreamableAccumulator(name);
            }
        checker.CheckSourceDocuments(checker.GetAllElements(), ret, enforce);
        checker.CheckStreamedExecution(checker.GetAllElements(), ret);
        return ret;
    }
}
