// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using Xena.XPath;
using Xena.XPath.Ast;
using Xena.XPath.Eval;
using Xena.XPath.Value;
using Xena.XPath.Xdm;
using Xena.Xslt;
using Xena.Xslt.Compile;
using Xena.Xslt.Model;
using Xena.Xslt.Runtime;
using Xena.Xslt.Schema;
using Xena.Xslt.Tree;

namespace Xena.Xslt.Instr;

/// <summary>
/// Compilation of sequence constructors, variables, literal result elements and
/// fallback, and the registration of the core instructions.
/// </summary>
public sealed class CoreInstructions
{
    private static readonly CoreInstructions Instance = new CoreInstructions();

    private CoreInstructions()
    {}

    /// <summary>Register the core instructions.</summary>
    public static void Register(XsltExtensionRegistry registry)
    {
        NodeInstructions.Register(registry);
        ControlInstructions.Register(registry);
    }

    /// <summary>
    /// XSLT 3.0 section 4.3: whitespace text in the stylesheet that is removed
    /// even under xml:space="preserve".
    /// </summary>
    private static bool IsStrippedDespitePreserve(XslText text)
    {
        XslElement parent = text.Parent;
        if (parent == null)
            return false;
        if (parent.IsInXslNamespace)
            switch (parent.LocalName)
            {
                case "accumulator" or "analyze-string" or "apply-imports" or "apply-templates" or "attribute-set" or "call-template" or "character-map" or "choose" or "evaluate" or "fork" or "merge" or "merge-source" or "mode" or "next-iteration" or "next-match" or "override" or "package" or "stylesheet" or "transform" or "use-package":
                    return true;
                default:
                    break;
            }
        List<AbstractXslNode> siblings = parent.Children;
        int index = siblings.IndexOf(text, StringComparison.Ordinal);
        if (index + 1 < siblings.Count && siblings.Get(index + 1) is XslElement next && next.IsInXslNamespace)
        {
            string s = next.LocalName;
            if ("param".Equals(s) || "sort".Equals(s) || "context-item".Equals(s) || "on-completion".Equals(s))
                return true;
        }
        return index > 0 && siblings.Get(index - 1) is XslElement prev && prev.IsXsl("catch");
    }

    /// <summary>
    /// Compile a sequence constructor (see
    /// List)).
    /// </summary>
    public static SequenceConstructor CompileSequenceConstructor(CompileContext ctx, XslElement parent, List<AbstractXslNode> children)
    {
        List<IInstruction> instrs = new();
        CompileContext cur = ctx;
        bool hasMarker = false;
        for (int index = 0; index < children.Count; ++index)
        {
            AbstractXslNode node = children.Get(index);
            if (node is XslText text)
            {
                if (text.IsWhitespaceOnly && (!text.IsXmlSpacePreserve || IsStrippedDespitePreserve(text)))
                    continue;
                if (CompileContext.IsExpandText(text))
                {
                    Avt avt = cur.CompileTextValueTemplate(parent, text.Value);
                    if (avt.IsConstant)
                        instrs.Add(new LiteralText(text, avt.ConstantValue));
                    else
                        instrs.Add(new CompiledInstruction(parent, (rtCtx, rtOut) => rtOut.AppendNew(IXdmNode.CreateText(avt.Evaluate(rtCtx)))));
                }
                else
                    instrs.Add(new LiteralText(text, text.Value));
                continue;
            }
            XslElement el = (XslElement)node;
            if (el.IsXsl("variable") || el.IsXsl("param"))
            {
                // The expressions of the value are collected for the decision whether it is the same
                // within a transformation
                List<XPathExpr> exprs = new();
                VariableDef def = cur.CompileVariableCollecting(el, VariableKind.LocalVariable, exprs);
                cur = cur.WithVariable(def.Name);
                LocalVariable variable = new LocalVariable(def, cur.GetVariableSlotOrThrow(def.Name));
                variable.SetValueExpressions(FunctionPurity.IsInvariantVariableStructure(el) ? exprs : null);
                cur.RegisterLocalVariable(variable);
                instrs.Add(variable);
                continue;
            }
            if (el.IsXsl("fallback"))
                continue;
            IInstruction instr = cur.CompileInstruction(el);
            if (instr != null)
            {
                if (instr is OnEmptyInstruction)
                    hasMarker = true;
                instrs.Add(instr);
            }
        }
        if (hasMarker)
        {
            for (int i = 0; i < instrs.Count; ++i)
                if (instrs.Get(i) is OnEmptyInstruction marker &&
                    !marker.IsOnNonEmpty &&
                    i != instrs.Count - 1)
                    throw XsltException.At(marker.Element, "XTSE0010", "xsl:on-empty must be the last instruction of its sequence constructor");
            List<IInstruction> wrapped = new();
            wrapped.Add(new ConditionalContent(parent, instrs));
            return new SequenceConstructor(parent, wrapped);
        }
        return new SequenceConstructor(parent, instrs);
    }

    /// <summary>
    /// Compile the fallback behaviour of an instruction this processor does not
    /// implement (XSLT 3.0 section 24.2.3). With xsl:fallback children the
    /// result runs the content of each of them in order; the instruction itself
    /// is never evaluated. Without any, the result raises XTDE1450 when (and
    /// only when) it is executed.
    /// </summary>
    private static IInstruction CompileFallback(CompileContext ctx, XslElement el, string what)
    {
        List<XslElement> fallbacks = el.GetXslChildren("fallback");
        if (fallbacks.IsEmpty)
            return new CompiledInstruction(el, (rtCtx, rtOut) => {
                throw new XPathException("XTDE1450", what + " <" + el.Name .LexicalName + "> is not available and has no xsl:fallback");
            });
        List<SequenceConstructor> bodies = new();
        foreach (var fallback in fallbacks)
            bodies.Add(ctx.CompileSequenceConstructor(fallback, fallback.Children));
        return new CompiledInstruction(el, (rtCtx, rtOut) => {
            foreach (var body in bodies)
                body.Execute(rtCtx, rtOut);
        });
    }

    /// <summary>Get the extension namespaces in scope for an element.</summary>
    public static HashSet<string> GetExtensionNamespaces(XslElement el)
    {
        HashSet<string> ret = new();
        for (XslElement cur = el; cur != null; cur = cur.Parent)
        {
            string s = cur.GetStandardAttr("extension-element-prefixes");
            if (s != null)
                foreach (var token in XsltNames.Tokenize(s))
                {
                    string uri = cur.LookupNamespaceUri("#default".Equals(token) ? "" : token);
                    if (uri != null)
                        ret.Add(uri);
                }
        }
        return ret;
    }

    /// <summary>Get the namespaces excluded from the copy of a literal result element.</summary>
    public static HashSet<string> GetExcludedNamespaces(XslElement el)
    {
        HashSet<string> ret = GetExtensionNamespaces(el);
        ret.Add(XsltNames.NsXsl);
        for (XslElement cur = el; cur != null; cur = cur.Parent)
        {
            string s = cur.GetStandardAttr("exclude-result-prefixes");
            if (s != null)
                foreach (var token in XsltNames.Tokenize(s))
                    if ("#all".Equals(token))
                        ret.AddAll(cur.InScopeNamespaces .Values);
                    else
                    {
                        string uri = cur.LookupNamespaceUri("#default".Equals(token) ? "" : token);
                        if (uri != null)
                            ret.Add(uri);
                    }
        }
        return ret;
    }

    /// <summary>
    /// Read the attribute set names of the use-attribute-sets attribute of an
    /// element.
    /// </summary>
    public static List<XdmQName> GetUseAttributeSets(CompileContext ctx, XslElement el, bool xslNamespace)
    {
        List<XdmQName> ret = new();
        string s = xslNamespace ? el.GetAttribute(XsltNames.NsXsl, "use-attribute-sets") : el.GetAttr("use-attribute-sets");
        if (s != null)
            foreach (var token in XsltNames.Tokenize(s))
            {
                XdmQName name = ctx.Compiler .MapAttributeSetName(el, ctx.ResolveQName(el, token, false));
                ret.Add(name);
                ctx.Compiler .RegisterAttributeSetRef(el, name);
            }
        return ret;
    }

    /// <summary>
    /// Compile a literal result element (XSLT 3.0 section 11.1). At compile
    /// time:
    /// <ul>
    /// <li>The element name is mapped by xsl:namespace-alias (section 11.1.4);
    /// an alias to the null namespace drops the prefix.</li>
    /// <li>The namespace nodes to copy are the in-scope namespaces of the
    /// stylesheet element (section 11.1.3) except the xml namespace and the
    /// excluded namespaces (see .getExcludedNamespaces(XslElement)). A
    /// namespace that is the source of an alias is replaced by the result
    /// namespace of the alias under the result prefix (nothing for an alias to
    /// the null namespace); a namespace that is the result of an alias is kept
    /// even if it is excluded.</li>
    /// <li>Attributes in the XSLT namespace are dropped, the others are
    /// compiled as attribute value templates, with their names mapped by
    /// namespace aliases like the element name (section 11.1.2).</li>
    /// <li>xsl:use-attribute-sets, the content, the static base URI,
    /// xsl:inherit-namespaces and the validation request are compiled.</li>
    /// </ul>
    /// At run time a new element is created and gets the copied namespaces
    /// (except a binding of the element's own prefix to another URI, which would
    /// clash with its name) and the static base URI. Then, in this order, the
    /// attribute sets are applied, the literal attributes added, and the content
    /// executed into it, so that later attributes replace earlier ones of the
    /// same name. With xsl:inherit-namespaces="no" the namespaces are then
    /// undeclared on the children, and a validation request is applied last.
    /// The finished element is appended to the output; it is written while it is
    /// built (see ContentOutput.createFor) only if neither of these two
    /// changes it afterwards.
    /// </summary>
    private static IInstruction CompileLiteralResultElement(CompileContext ctx, XslElement el)
    {
        StylesheetCompiler compiler = ctx.Compiler;
        XdmQName srcName = el.Name;
        StylesheetCompiler.NamespaceAlias nameAlias = compiler.GetNamespaceAlias(el, srcName.NamespaceUri);
        XdmQName name = nameAlias == null ? srcName
            : new XdmQName(nameAlias.ResultUri, srcName.LocalName, nameAlias.ResultUri .IsEmpty ? "" : nameAlias.ResultPrefix);
        // Namespace nodes copied from the stylesheet
        HashSet<string> excluded = GetExcludedNamespaces(el);
        OrderedDictionary<string, string> namespaces = new();
        foreach (var entry in el.InScopeNamespaces .EntrySet())
        {
            string prefix = entry.Key;
            string uri = entry.Value;
            if ("xml".Equals(prefix))
                continue;
            StylesheetCompiler.NamespaceAlias alias = compiler.GetNamespaceAlias(el, uri);
            if (alias != null)
            {
                if (!alias.ResultUri .IsEmpty)
                    namespaces.Put(alias.ResultPrefix, alias.ResultUri);
                continue;
            }
            // The result namespace of an xsl:namespace-alias is not excluded
            if (excluded.Contains(uri) && !compiler.IsNamespaceAliasResult(el, uri))
                continue;
            namespaces.Put(prefix, uri);
        }
        // Attributes
        List<XdmQName> attrNames = new();
        List<Avt> attrValues = new();
        foreach (var entry in el.AllAttributes .EntrySet())
        {
            XdmQName attrName = entry.Key;
            if (XsltNames.NsXsl.Equals(attrName.NamespaceUri))
                continue;
            StylesheetCompiler.NamespaceAlias alias = attrName.HasNamespace ? compiler.GetNamespaceAlias(el, attrName.NamespaceUri)
                                                                                                                                                                  : null;
            attrNames.Add(alias == null ? attrName
                : new XdmQName(alias.ResultUri, attrName.LocalName, alias.ResultUri .IsEmpty ? "" : alias.ResultPrefix));
            attrValues.Add(ctx.CompileAvt(el, attrName, entry.Value));
        }
        List<XdmQName> sets = GetUseAttributeSets(ctx, el, true);
        // The literal attributes can be added at once (ContentOutput.appendNewAttributes) if no attribute
        // set comes before them and all are in no namespace (no fixup can rename them) with distinct
        // names after the namespace alias (an alias can move a namespaced name onto an unprefixed one)
        bool plainAttributes = sets.IsEmpty && attrNames.Count > 1;
        HashSet<string> localNames = new();
        foreach (var attrName in attrNames)
            if (attrName.HasNamespace || attrName.HasPrefix || !localNames.Add(attrName.LocalName))
                plainAttributes = false;
        bool attributesAtOnce = plainAttributes;
        SequenceConstructor body = ctx.CompileSequenceConstructor(el, el.Children);
        string @base = el.StaticBaseUri;
        string inherit = el.GetAttribute(XsltNames.NsXsl, "inherit-namespaces");
        bool noInherit = inherit != null && !XsltNames.IsXsltTrue(inherit);
        ValidationRequest validation = ValidationRequest.Compile(ctx, el, ValidationRequest.Kind.Element);
        // The declarations of every element built by this instruction: one map, shared by all of them
        OrderedDictionary<string, string> ownDeclared = new();
        foreach (var entry in namespaces.EntrySet())
            if (!entry.Key .Equals(name.Prefix) || entry.Value .Equals(name.NamespaceUri))
                ownDeclared.Put(entry.Key, entry.Value);
        // Optimisation: also shared with the other literal result elements of the same declarations,
        // so that the walks over the result (DOM, SAX) skip the declarations of a sibling from
        // another template once found bound in scope
        OrderedDictionary<string, string> declared = ownDeclared.IsEmpty ? ownDeclared
            : compiler.GetSharedLiteralNamespaces(ownDeclared);
        return new CompiledInstruction(el, (rtCtx, rtOut) => {
            IXdmNode element = IXdmNode.CreateElement(name);
            if (declared.IsNotEmpty)
                element.DeclareSharedNamespaces(declared);
            if (@base != null)
                element.SetBaseUri(@base);
            ContentOutput content = ContentOutput.CreateFor(element, rtOut, !noInherit && validation == null);
            if (sets.IsNotEmpty)
                rtCtx.Engine .ApplyAttributeSets(sets, rtCtx, content);
            if (attributesAtOnce)
            {
                // Optimisation: the attributes go into the element at once, with one array for all of them
                // and without the search for an attribute of the same name per attribute
                IXdmNode[] attrs = new IXdmNode[attrNames.Count];
                for (int i = 0; i < attrs.Length; ++i)
                    attrs[i] = IXdmNode.CreateAttribute(attrNames.Get(i), attrValues.Get(i).Evaluate(rtCtx));
                content.AppendNewAttributes(attrs);
            }
            else
                for (int i = 0; i < attrNames.Count; ++i)
                    content.AppendNew(IXdmNode.CreateAttribute(attrNames.Get(i), attrValues.Get(i).Evaluate(rtCtx)));
            body.Execute(rtCtx, content);
            if (noInherit)
                NamespaceFixup.ApplyNoInherit(content.Parent);
            if (validation != null)
                validation.Apply(content.Parent);
            rtOut.AppendNew(content.Parent);
        });
    }

    /// <summary>
    /// Compile an instruction element (see
    /// CompileContext.compileInstruction(XslElement)), whatever its
    /// effective version. In this order:
    /// <ul>
    /// <li>An XSLT element is compiled by the instruction compiler registered for
    /// its local name. Without one, its xsl:fallback children are used if it is
    /// an unknown element in forwards compatible mode (section 3.10) or a known
    /// XSLT element that is no declaration (an instruction this processor does
    /// not implement); otherwise it is the static error XTSE0010.</li>
    /// <li>An element in an extension namespace (extension-element-prefixes on it
    /// or an ancestor) compiles to its xsl:fallback children (section 24.2.3),
    /// since no extension instructions are implemented.</li>
    /// <li>Every other element is a literal result element.</li>
    /// </ul>
    /// </summary>
    private static IInstruction? CompileInstructionImpl(CompileContext ctx, XslElement el)
    {
        if (el.IsInXslNamespace)
        {
            string local = el.LocalName;
            IInstructionCompiler compiler = ctx.Compiler .Registry .GetInstructionCompiler(local);
            if (compiler != null)
                return compiler.Compile(ctx, el);
            // XSLT 3.0 section 3.10: without xsl:fallback children an unknown
            // instruction is a static error even in forwards compatible mode
            if (!XsltElementSpecs.IsKnown(local) && el.IsForwardsCompatible && !el.GetXslChildren("fallback").IsEmpty)
                return CompileFallback(ctx, el, "The XSLT instruction");
            if (XsltElementSpecs.IsKnown(local) && ctx.Compiler .Registry .GetDeclarationCompiler(local) == null &&
                !el.GetXslChildren("fallback").IsEmpty)
                return CompileFallback(ctx, el, "The XSLT instruction");
            throw XsltException.At(el, "XTSE0010", XsltElementSpecs.IsKnown(local) ? "xsl:" + local + " is not allowed here or not supported"
                : "xsl:" + local + " is not an XSLT instruction");
        }
        if (GetExtensionNamespaces(el).Contains(el.Name .NamespaceUri))
            return CompileFallback(ctx, el, "The extension instruction");
        return CompileLiteralResultElement(ctx, el);
    }

    /// <summary>
    /// Compile an instruction element (see
    /// CompileContext.compileInstruction(XslElement)) as
    /// XslElement) does, so that the
    /// static errors of its content are reported. An instruction with an
    /// effective version below 2.0 (XSLT 3.0 section 3.9) that is compiled
    /// without the backwards compatibility claim is then replaced by an
    /// instruction that raises the dynamic error XTDE0160 when it is evaluated
    /// (sections 3.9 and 27.4: a processor without the XSLT 1.0 compatibility
    /// feature raises it only for an instruction that is actually evaluated).
    /// With the claim the instruction is processed with XSLT 1.0 behaviour.
    /// </summary>
    public static IInstruction? CompileInstruction(CompileContext ctx, XslElement el)
    {
        IInstruction ret = CompileInstructionImpl(ctx, el);
        if (el.IsXslt10Version && !ctx.Compiler .Options .IsBackwardsCompatibleClaim)
            return new CompiledInstruction(el, (rtCtx, rtOut) => {
                throw new XPathException("XTDE0160", "The effective version " +
                    el.EffectiveVersion .ToPlainString() +
                    " requests backwards compatible behaviour, which is not claimed (XsltCompileOptions.setBackwardsCompatibleClaim)");
            });
        return ret;
    }

    private static bool HasContent(XslElement el)
    {
        foreach (var node in el.Children)
            if (node is XslElement || !((XslText)node).IsWhitespaceOnly ||
                (((XslText)node).IsXmlSpacePreserve && !((XslText)node).Value .IsEmpty))
                return true;
        return false;
    }

    /// <summary>
    /// Compile a variable or parameter (see
    /// VariableDef.EKind)).
    /// </summary>
    public static VariableDef CompileVariable(CompileContext ctx, XslElement el, VariableKind kind)
    {
        string nameText = el.GetAttr("name");
        if (nameText == null)
            throw XsltException.At(el, "XTSE0010", "xsl:" + el.LocalName + " requires a name attribute");
        XdmQName name = ctx.ResolveQName(el, nameText, false);
        string asText = el.GetAttr("as");
        SeqType @as = asText == null ? null : ctx.CompileSequenceType(el, asText);
        XPathExpr select = null;
        SequenceConstructor body = null;
        string selectText = el.GetAttr("select");
        bool content = HasContent(el);
        if (selectText != null)
        {
            if (content)
                throw XsltException.At(el, "XTSE0620", "xsl:" + el.LocalName + " has both a select attribute and content");
            select = ctx.CompileExpression(el, "select", selectText);
        }
        else
            if (content)
                body = ctx.CompileSequenceConstructor(el, el.Children);
        bool tunnel = XsltNames.IsXsltTrue(el.GetAttr("tunnel"));
        bool required = false;
        if (el.IsXsl("param"))
        {
            required = XsltNames.IsXsltTrue(el.GetAttr("required"));
            if (!required && select == null && body == null && @as != null && !SequenceTypeMatcher.Matches(XdmSequence.Empty, @as))
                required = true;
        }
        return new VariableDef(el, kind, name, select, body, @as, tunnel, required);
    }
}
