// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using System.Text;
using Xena.XPath;
using Xena.XPath.Ast;
using Xena.XPath.Numerics;
using Xena.XPath.Ops;
using Xena.XPath.Regex;
using Xena.XPath.Serialize;
using Xena.XPath.Value;
using Xena.XPath.Xdm;
using Xena.Xslt;
using Xena.Xslt.Compile;
using Xena.Xslt.Model;
using Xena.Xslt.Runtime;
using Xena.Xslt.Streaming;
using Xena.Xslt.Tree;

namespace Xena.Xslt.Instr;

/// <summary>
/// The control and invocation instructions: xsl:if, xsl:choose, xsl:for-each,
/// xsl:apply-templates, xsl:call-template, xsl:apply-imports, xsl:next-match,
/// xsl:sequence, xsl:analyze-string, xsl:perform-sort, xsl:message,
/// xsl:where-populated, xsl:on-empty and xsl:on-non-empty.
/// </summary>
internal sealed class ControlInstructions
{
    private static readonly XdmQName Xtmm9000 = new XdmQName(XPathException.ErrorNamespace, "XTMM9000", "err");

    private static readonly ControlInstructions Instance = new ControlInstructions();

    private ControlInstructions()
    {}

    /// <summary>
    /// xsl:if (XSLT 3.0 section 8.1): the content runs if the effective boolean
    /// value of the test expression is true.
    /// </summary>
    private static IInstruction CompileIf(CompileContext ctx, XslElement el)
    {
        XPathExpr test = ctx.CompileRequiredExpression(el, "test");
        SequenceConstructor body = ctx.CompileContent(el);
        return new CompiledInstruction(el, (rtCtx, rtOut) => {
            if (test.EvaluateBoolean(rtCtx))
                body.Execute(rtCtx, rtOut);
        });
    }

    /// <summary>
    /// xsl:choose (XSLT 3.0 section 8.2): the xsl:when tests are evaluated in
    /// order and only the content of the first one whose test is true runs; if
    /// none is true the xsl:otherwise content runs, if there is one. A dynamic
    /// error in a test is located at the expression's element (the xsl:when).
    /// </summary>
    private static IInstruction CompileChoose(CompileContext ctx, XslElement el)
    {
        List<XPathExpr> tests = new();
        List<SequenceConstructor> bodies = new();
        SequenceConstructor? otherwise = null;
        foreach (var child in el.ElementChildren)
            if (child.IsXsl("when"))
            {
                tests.Add(ctx.CompileRequiredExpression(child, "test"));
                bodies.Add(ctx.CompileContent(child));
            }
            else
                if (child.IsXsl("otherwise"))
                    otherwise = ctx.CompileContent(child);
        SequenceConstructor? finalOtherwise = otherwise;
        return new CompiledInstruction(el, (rtCtx, rtOut) => {
            for (int i = 0; i < tests.Count; ++i)
            {
                XPathExpr test = tests.Get(i);
                bool @true;
                try
                {
                    @true = test.EvaluateBoolean(rtCtx);
                }
                catch (XPathException ex) when (XsltException.NeedsLocation(ex, test.Element))
                {
                    throw XsltException.Locate(ex, test.Element);
                }
                if (@true)
                {
                    bodies.Get(i).Execute(rtCtx, rtOut);
                    return;
                }
            }
            if (finalOtherwise != null)
                finalOtherwise.Execute(rtCtx, rtOut);
        });
    }

    /// <summary>
    /// The body of <code>&lt;xsl:sequence select="."/&gt;</code>: it adds the context item to the
    /// output. Its own class, so that xsl:for-each can recognise a body that adds its items as they
    /// are (see ._isContextItemSequence(SequenceConstructor)).
    /// </summary>
    private sealed class ContextItemSequenceBody
    {
        private readonly XPathExpr select;

        internal ContextItemSequenceBody(XPathExpr select)
        {
            this.select = select;
        }

        public void Execute(XsltContext ctx, IXsltOutput @out)
        {
            @out.AppendAll(this.select.Evaluate(ctx));
        }
    }

    private static bool IsContextItemSequence(SequenceConstructor body)
    {
        return body.Count == 1 &&
            body.Get(0) is CompiledInstruction instr &&
            instr.Body.Target is ContextItemSequenceBody;
    }

    /// <summary>
    /// xsl:for-each (XSLT 3.0 section 7.1): the content runs once for every item
    /// of the select expression, sorted by the xsl:sort children if there are
    /// any, with the item as context item, its position and the size of the
    /// sequence as focus. Inside the body there is no current template rule (so
    /// xsl:apply-imports and xsl:next-match fail), the current mode is kept.
    /// Without sort keys the instruction can be the consumer of a streamed run:
    /// then the body runs for each streamed record, with the record's position
    /// also as context size, and the select expression is not evaluated.
    /// </summary>
    private static IInstruction CompileForEach(CompileContext ctx, XslElement el)
    {
        XPathExpr select = ctx.CompileRequiredExpression(el, "select");
        List<SortKeyDef> sorts = ctx.CompileSortKeys(el);
        SequenceConstructor body = ctx.CompileContent(el);
        bool contextItemBody = IsContextItemSequence(body);
        // Over the records of a streamed document, if it is the consumer. The
        // size is not known while streaming; fn:last is not streamable there
        // (XSLT 3.0 section 19.8.9.14)
        StreamHandlerFactory factory = (rtCtx, rtOut, run) => {
            XsltContext @base = rtCtx.WithState(rtCtx.State.WithCurrentRule(null, rtCtx.State.CurrentMode));
            return IStreamRecordHandler.Of((record, position) => body.Execute(@base.WithFocus(record, position, position), rtOut));
        };
        StreamConsumer? streamed = sorts.IsEmpty ? StreamConsumer.Create(ctx, el, select, factory) : null;
        return new CompiledInstruction(el, (rtCtx, rtOut) => {
            if (streamed != null && streamed.Drive(rtCtx, rtOut))
                return;
            XsltContext @base = rtCtx.WithState(rtCtx.State.WithCurrentRule(null, rtCtx.State.CurrentMode));
            XdmSequence items = select.Evaluate(rtCtx);
            if (sorts.IsNotEmpty)
                items = SortKeyDef.Sort(sorts, items, rtCtx);
            int size = items.Count;
            Engine engine = rtCtx.Engine;
            if (contextItemBody && engine.InstructionTraceListener == null)
            {
                // Optimisation: a body of only <xsl:sequence select="."/> (sorting a sequence in XSLT 2.0)
                // adds the items as they are, without a context per item; the steps are counted as the
                // body would count them
                for (int i = 0; i < size; ++i)
                    engine.Step();
                rtOut.AppendAll(items);
                return;
            }
            for (int i = 0; i < size; ++i)
                body.Execute(@base.WithFocus(items.Get(i), i + 1, size), rtOut);
        });
    }

    /// <summary>Resolve the mode attribute of xsl:apply-templates.</summary>
    private static Mode? ResolveApplyMode(CompileContext ctx, XslElement el)
    {
        string? mode = el.GetAttr("mode");
        XdmQName name;
        if (mode == null)
            name = StylesheetCompiler.GetDefaultMode(el);
        else
        {
            string s = mode.JavaTrim();
            if ("#current".Equals(s))
                return null;
            if ("#default".Equals(s))
                name = StylesheetCompiler.GetDefaultMode(el);
            else
                if ("#unnamed".Equals(s))
                    name = Mode.Unnamed;
                else
                    name = ctx.ResolveQName(el, s, false);
        }
        return ctx.Stylesheet.GetOrCreateMode(name);
    }

    /// <summary>Get the current mode of the context.</summary>
    public static Mode GetCurrentMode(XsltContext ctx)
    {
        Mode ret = ctx.State.CurrentMode!;
        if (ret != null)
            return ret;
        var sheet = ctx.Engine.Stylesheet;
        return sheet.GetOrCreateMode(sheet.DefaultModeName);
    }

    /// <summary>
    /// xsl:apply-templates (XSLT 3.0 section 6.3): the items of the select
    /// expression (default <code>child::node()</code>), sorted by the xsl:sort
    /// children if there are any, are processed by the template rules of the
    /// mode, with the xsl:with-param values evaluated once in the context of the
    /// instruction. Without a select attribute the context item must be a node
    /// (XTTE0510; an absent context item is left to the evaluation of the
    /// default select). A mode of #current (resolved to <code>null</code>) means
    /// the current mode at run time. Inside a declared-streamable construct the
    /// current group and grouping key are cleared for the invoked templates (see
    /// StreamedGroupScope). Without sort keys and parameters the
    /// instruction can be the consumer of a streamed run: then every streamed
    /// record is applied to with its position also as context size and no
    /// parameters.
    /// </summary>
    private static IInstruction CompileApplyTemplates(CompileContext ctx, XslElement el)
    {
        XPathExpr select = el.HasAttr("select") ? ctx.CompileExpression(el, "select", el.GetAttr("select")!)
                                                                                                        : ctx.CompileExpression(el, "select", "child::node()");
        Mode mode = ResolveApplyMode(ctx, el)!;
        List<SortKeyDef> sorts = ctx.CompileSortKeys(el);
        List<VariableDef> @params = ctx.CompileWithParams(el);
        bool defaultSelect = !el.HasAttr("select");
        StreamedGroupScope? groupScope = StreamedGroupScope.Create(ctx, el);
        // Over the records of a streamed document, if it is the consumer. The
        // size is not known while streaming; fn:last is not streamable there
        // (XSLT 3.0 section 19.8.9.14)
        StreamHandlerFactory factory = (rtCtx, rtOut, run) => {
            XsltContext invokeCtx = groupScope != null ? groupScope.Apply(rtCtx) : rtCtx;
            Mode realMode = mode != null ? mode : GetCurrentMode(rtCtx);
            List<ParamValue> noParams = new();
            return IStreamRecordHandler.Of((record, position) => rtCtx.Engine.ApplyTemplates(invokeCtx, record, position, position, realMode, noParams, rtOut));
        };
        StreamConsumer? streamed = sorts.IsEmpty && @params.IsEmpty ? StreamConsumer.Create(ctx, el, select, factory) : null;
        return new CompiledInstruction(el, (rtCtx, rtOut) => {
            XsltContext invokeCtx = groupScope != null ? groupScope.Apply(rtCtx) : rtCtx;
            if (defaultSelect && rtCtx.ContextItem != null && !(rtCtx.ContextItem is IXdmNode))
                throw new XPathException("XTTE0510", "xsl:apply-templates without select needs a node as context item");
            if (streamed != null && streamed.Drive(rtCtx, rtOut))
                return;
            XdmSequence items = select.Evaluate(rtCtx);
            if (sorts.IsNotEmpty)
                items = SortKeyDef.Sort(sorts, items, rtCtx);
            List<ParamValue> values = ParamValue.EvaluateForTemplate(@params, rtCtx);
            rtCtx.Engine.ApplyTemplates(invokeCtx, items, mode != null ? mode : GetCurrentMode(rtCtx), values, rtOut);
        });
    }

    /// <summary>
    /// xsl:call-template (XSLT 3.0 section 10.1): the named template is called
    /// with the context unchanged and the evaluated xsl:with-param values; the
    /// name xsl:original inside an overriding declaration is mapped to the
    /// overridden template (see StylesheetCompiler.mapOriginalName). The
    /// call
    /// and its non-tunnel parameter names are registered with the compiler for
    /// the static checks. If no template of the name exists at run time the
    /// instruction raises XTSE0650, as a dynamic error. Inside a
    /// declared-streamable construct the current group and grouping key are
    /// cleared for the called template.
    /// </summary>
    private static IInstruction CompileCallTemplate(CompileContext ctx, XslElement el)
    {
        XdmQName name = ctx.Compiler.MapOriginalName(el, ctx.ResolveQName(el, el.GetAttr("name")!, false));
        List<VariableDef> @params = ctx.CompileWithParams(el);
        List<XdmQName> nonTunnel = new();
        foreach (var param in @params)
            if (!param.IsTunnel)
                nonTunnel.Add(param.Name);
        ctx.Compiler.RegisterCallTemplate(el, name, nonTunnel);
        StreamedGroupScope? groupScope = StreamedGroupScope.Create(ctx, el);
        return new CompiledInstruction(el, (rtCtx, rtOut) => {
            Engine engine = rtCtx.Engine;
            Template? template = engine.Stylesheet.GetNamedTemplate(name);
            if (template == null)
                throw new XPathException("XTSE0650", "No template named " + name.EQName);
            List<ParamValue> values = ParamValue.EvaluateForTemplate(@params, rtCtx);
            engine.CallTemplate(groupScope != null ? groupScope.Apply(rtCtx) : rtCtx, template, values, rtOut);
        });
    }

    /// <summary>
    /// xsl:apply-imports (<code>bImports</code>) or xsl:next-match (XSLT 3.0
    /// section 6.8): the context item is processed by the next matching template
    /// rule after the current one, as found by
    /// Engine.applyNextMatch, with the evaluated xsl:with-param values.
    /// Inside a declared-streamable construct the current group and grouping
    /// key are cleared for the invoked template.
    /// </summary>
    private static IInstruction CompileNextMatch(CompileContext ctx, XslElement el, bool imports)
    {
        List<VariableDef> @params = ctx.CompileWithParams(el);
        StreamedGroupScope? groupScope = StreamedGroupScope.Create(ctx, el);
        return new CompiledInstruction(el, (rtCtx, rtOut) => {
            List<ParamValue> values = ParamValue.EvaluateForTemplate(@params, rtCtx);
            rtCtx.Engine.ApplyNextMatch(groupScope != null ? groupScope.Apply(rtCtx) : rtCtx, imports, values, rtOut);
        });
    }

    /// <summary>
    /// xsl:sequence (XSLT 3.0 section 11.10): appends the value of the select
    /// expression, or else the result of the content, to the output unchanged.
    /// </summary>
    private static IInstruction CompileSequence(CompileContext ctx, XslElement el)
    {
        XPathExpr? select = ctx.CompileOptionalExpression(el, "select");
        if (select != null)
        {
            if (select.Expression is IExpr.ContextItemExpr)
                return new CompiledInstruction(el, new ContextItemSequenceBody(select).Execute);
            return new CompiledInstruction(el, (rtCtx, rtOut) => rtOut.AppendAll(select.Evaluate(rtCtx)));
        }
        SequenceConstructor body = ctx.CompileContent(el);
        return new CompiledInstruction(el, body.Execute);
    }

    /// <summary>
    /// xsl:analyze-string (XSLT 3.0 section 17.1). The select value is atomised;
    /// more than one item, or an item that is not string-like, is XPTY0004, and
    /// an empty sequence counts as the zero-length string. The regex and flags
    /// attribute value templates are evaluated and compiled at every execution;
    /// invalid flags (FORX0001 from the regex compiler) raise XTDE1145, every
    /// other compile error XTDE1140. All matching and non-matching substrings
    /// are collected first, in order, because the position and size of the
    /// focus refer to the whole list. A zero-length match is allowed; the code
    /// point after it starts the next non-matching substring and the search goes
    /// on behind that code point. Then xsl:matching-substring runs for each
    /// match and xsl:non-matching-substring for each text between matches, with
    /// the substring as context item; a part whose element is missing produces
    /// nothing but still counts for the positions. While a matching part runs,
    /// fn:regex-group sees its captured groups (an unmatched group as the
    /// zero-length string), in a non-matching part there are none. There is no
    /// current template rule inside the parts.
    /// </summary>
    private static IInstruction CompileAnalyzeString(CompileContext ctx, XslElement el)
    {
        XPathExpr select = ctx.CompileRequiredExpression(el, "select");
        Avt regex = ctx.CompileAvt(el, "regex", el.GetAttr("regex")!);
        Avt? flags = ctx.CompileOptionalAvt(el, "flags");
        SequenceConstructor? matching = null;
        SequenceConstructor? nonMatching = null;
        foreach (var child in el.ElementChildren)
            if (child.IsXsl("matching-substring"))
                matching = ctx.CompileContent(child);
            else
                if (child.IsXsl("non-matching-substring"))
                    nonMatching = ctx.CompileContent(child);
        SequenceConstructor? finalMatching = matching;
        SequenceConstructor? finalNonMatching = nonMatching;
        return new CompiledInstruction(el, (rtCtx, rtOut) => {
            XdmSequence input = Atomizer.Atomize(select.Evaluate(rtCtx));
            if (input.Count > 1)
                throw new XPathException("XPTY0004", "The select expression of xsl:analyze-string returns more than one item");
            if (input.IsSingleton && !((XdmAtomic)input.Get(0)).IsStringLike)
                throw new XPathException("XPTY0004", "The select expression of xsl:analyze-string must return a string");
            string inputText = input.IsEmpty ? "" : Atomizer.GetStringValue(input.Get(0));
            string regexText = regex.Evaluate(rtCtx);
            string flagsText = flags == null ? "" : flags.Evaluate(rtCtx);
            XPathRegex compiled;
            try
            {
                compiled = XPathRegex.Compile(regexText, flagsText);
            }
            catch (XPathException ex)
            {
                throw new XPathException("FORX0001".Equals(ex.Code) ? "XTDE1145" : "XTDE1140", "Invalid regular expression or flags: " + ex.Description);
            }
            // Collect the parts first: position and size refer to all of them
            List<string> texts = new();
            List<string[]?> groups = new();
            Matcher matcher = compiled.Matcher(rtCtx.DynamicContext, inputText);
            int last = 0;
            int from = 0;
            int groupCount = compiled.GroupCount;
            while (matcher.Find(from))
            {
                int start = matcher.Start();
                if (start > last)
                {
                    texts.Add(inputText[last..start]);
                    groups.Add(null);
                }
                string[] matchGroups = new string[groupCount + 1];
                matchGroups[0] = matcher.Group()!;
                for (int g = 1; g <= groupCount; ++g)
                    matchGroups[g] = matcher.Group(compiled.GetNetGroup(g)) ?? "";
                texts.Add(matchGroups[0]);
                groups.Add(matchGroups);
                last = matcher.End();
                rtCtx.DynamicContext.CheckInterrupt();
                if (start < last)
                    from = last;
                else
                {
                    // A zero-length match: the character after it belongs to the next non-matching substring
                    // (section 17.1), and that character is a whole code point, never half a surrogate pair
                    if (last >= inputText.Length)
                        break;
                    from = last + Arith.CharCount(inputText.CodePointAt(last));
                }
            }
            if (last < inputText.Length)
            {
                texts.Add(inputText[last..]);
                groups.Add(null);
            }
            int size = texts.Count;
            XsltState state = rtCtx.State.WithCurrentRule(null, rtCtx.State.CurrentMode);
            for (int i = 0; i < size; ++i)
            {
                string[]? matchGroups = groups.Get(i);
                SequenceConstructor? body = matchGroups != null ? finalMatching : finalNonMatching;
                if (body == null)
                    continue;
                XsltContext partCtx = rtCtx.WithState(state.WithRegexGroups(matchGroups))
                                                                            .WithFocus(XdmAtomic.String(texts.Get(i)), i + 1, size);
                body.Execute(partCtx, rtOut);
            }
        });
    }

    /// <summary>
    /// xsl:perform-sort (XSLT 3.0 section 13.2): the value of the select
    /// expression, or else the result of the content, is sorted by the xsl:sort
    /// children and appended to the output.
    /// </summary>
    private static IInstruction CompilePerformSort(CompileContext ctx, XslElement el)
    {
        XPathExpr? select = ctx.CompileOptionalExpression(el, "select");
        List<SortKeyDef> sorts = ctx.CompileSortKeys(el);
        SequenceConstructor? body = select == null ? ctx.CompileContent(el) : null;
        return new CompiledInstruction(el, (rtCtx, rtOut) => {
            XdmSequence items;
            if (select != null)
                items = select.Evaluate(rtCtx);
            else
            {
                SequenceOutput @out = new SequenceOutput();
                body!.Execute(rtCtx, @out);
                items = @out.Sequence;
            }
            rtOut.AppendAll(SortKeyDef.Sort(sorts, items, rtCtx));
        });
    }

    /// <summary>
    /// The text of an xsl:message as passed to the message listener. Adjacent
    /// atomic values are written as their lexical forms separated by one space.
    /// An attribute node is written as <code>name="value"</code> (without
    /// escaping), a namespace node as its URI, any other node serialised as XML
    /// without an XML declaration, and a function item, map or array with the
    /// adaptive output method (Serialization 3.1 section 10). Nothing separates
    /// a node or function item from its neighbours.
    /// </summary>
    private static string MessageText(XdmSequence value)
    {
        SerializationParams @params = new SerializationParams();
        @params.SetOmitXmlDeclaration(true);
        StringBuilder sb = new StringBuilder();
        bool lastAtomic = false;
        foreach (var item in value)
        {
            if (item is XdmAtomic atomic)
            {
                if (lastAtomic)
                    sb.Append(' ');
                sb.Append(atomic.Lexical);
                lastAtomic = true;
                continue;
            }
            lastAtomic = false;
            if (item is IXdmNode node)
            {
                if (node.IsAttribute)
                    sb.Append(node.Name!.LexicalName).Append("=\"").Append(node.Value).Append('"');
                else
                    if (node.Kind == XdmNodeKind.Namespace)
                        sb.Append(node.Value);
                    else
                        sb.Append(XdmSerializer.Serialize(XdmSequence.Of(node), @params));
            }
            else
            {
                SerializationParams adaptive = new SerializationParams();
                adaptive.SetMethod(SerializationParams.MethodAdaptive);
                sb.Append(XdmSerializer.Serialize(XdmSequence.Of(item), adaptive));
            }
        }
        return sb.ToString();
    }

    /// <summary>
    /// xsl:message (XSLT 3.0 section 23.1). The value of the message is the
    /// select value followed by the result of the content. A dynamic error while
    /// the value is evaluated does not end the transformation: the message text
    /// becomes "Error in xsl:message: " and the error message, with an empty
    /// value. Then terminate is evaluated: a value other than yes/no (true,
    /// false, 1, 0) is XTDE0030; if it is true, the error code is the evaluated
    /// error-code (an EQName or lexical QName resolved against the instruction's
    /// namespaces, without the default namespace), or XTMM9000 if there is none
    /// or it is not a valid name. The message (text, see
    /// ._messageText(XdmSequence), value, terminate flag, code and
    /// location) is then passed to the engine, which records it and reports it to
    /// the message listener; when evaluating terminate or error-code raises an
    /// error, the message is passed as not terminating before that error is
    /// thrown. Finally a terminating message ends the transformation with a
    /// dynamic error of that code, carrying the message text and the message
    /// value as the error object.
    /// </summary>
    private static IInstruction CompileMessage(CompileContext ctx, XslElement el)
    {
        XPathExpr? select = ctx.CompileOptionalExpression(el, "select");
        SequenceConstructor body = ctx.CompileContent(el);
        Avt? terminate = ctx.CompileOptionalAvt(el, "terminate");
        Avt? errorCode = ctx.CompileOptionalAvt(el, "error-code");
        return new CompiledInstruction(el, (rtCtx, rtOut) => {
            // The message is the sequence of the select value and the content; a
            // dynamic error in it does not end the transformation
            BufferedOutput content = new BufferedOutput();
            XdmSequence value;
            string message;
            try
            {
                if (select != null)
                    ((IXsltOutput)content).AppendAll(select.Evaluate(rtCtx));
                body.Execute(rtCtx, content);
                value = content.Sequence;
                message = MessageText(value);
            }
            catch (XPathException ex)
            {
                value = XdmSequence.Empty;
                message = "Error in xsl:message: " + ex.Message;
            }
            bool terminateFlag = false;
            XdmQName? code = null;
            try
            {
                if (terminate != null)
                {
                    string s = terminate.Evaluate(rtCtx);
                    if (!XsltNames.IsXsltBooleanLexical(s))
                        throw new XPathException("XTDE0030", "terminate='" + s + "' is not yes or no");
                    terminateFlag = XsltNames.IsXsltTrue(s);
                }
                if (terminateFlag)
                {
                    code = Xtmm9000;
                    if (errorCode != null)
                    {
                        string s = XsltNames.TrimXmlWhitespace(errorCode.Evaluate(rtCtx));
                        // XSLT 3.0 section 23.1: an effective value that is not a valid
                        // EQName gives the default code XTMM9000
                        XdmQName? resolved = el.ResolveQName(s, false);
                        if (resolved != null)
                            code = resolved;
                    }
                }
            }
            catch (XPathException)
            {
                // The message is still output, then the error of terminate or
                // error-code ends the transformation
                rtCtx.Engine.AddMessage(XsltMessageKind.Message, message, value, null, el);
                throw;
            }
            rtCtx.Engine.AddMessage(XsltMessageKind.Message, message, value, code, el);
            if (terminateFlag)
                throw new XPathException(code!, message, value);
        });
    }

    /// <summary>
    /// The test of xsl:where-populated (XSLT 3.0 section 8.4.1): an item is kept
    /// unless it is deemed empty.
    /// <ul>
    /// <li>A document or element node is kept if it has a child, even an empty
    /// comment or processing instruction. Only a zero-length text node does not
    /// count (it cannot exist in a constructed tree).</li>
    /// <li>A namespace node is always kept, even with a zero-length value, so
    /// that adding it raises its error later.</li>
    /// <li>Any other node is kept if its string value is not empty.</li>
    /// <li>A map is kept if it is not empty, an array if any item of its
    /// members is kept (an empty array is dropped).</li>
    /// <li>An atomic value is kept if its string value is not empty.</li>
    /// </ul>
    /// </summary>
    private static bool IsPopulated(IXdmItem item)
    {
        if (item is IXdmNode node)
        {
            if (node.IsElement || node.IsDocument)
            {
                for (int i = 0; i < node.ChildCount; ++i)
                {
                    IXdmNode child = node.GetChildAtIndex(i);
                    if (!child.IsText || !child.Value!.IsEmpty)
                        return true;
                }
                return false;
            }
            // A zero-length namespace node stays, so that it raises its error
            if (node.Kind == XdmNodeKind.Namespace)
                return true;
            return !node.Value!.IsEmpty;
        }
        if (item is XdmMap map)
            return !map.IsEmpty;
        if (item is XdmArray array)
        {
            foreach (var member in array.Members())
                foreach (var memberItem in member)
                    if (IsPopulated(memberItem))
                        return true;
            return false;
        }
        return !ConditionalContent.IsDeemedEmpty(item);
    }

    /// <summary>
    /// xsl:where-populated (XSLT 3.0 section 8.4.1): the content runs into a
    /// buffer and only the items that pass ._isPopulated(IXdmItem) are
    /// replayed to the output, in order.
    /// </summary>
    private static IInstruction CompileWherePopulated(CompileContext ctx, XslElement el)
    {
        SequenceConstructor body = ctx.CompileContent(el);
        return new CompiledInstruction(el, (rtCtx, rtOut) => {
            BufferedOutput buffer = new BufferedOutput();
            body.Execute(rtCtx, buffer);
            for (int i = 0; i < buffer.Count; ++i)
                if (IsPopulated(buffer.Get(i)))
                    buffer.Replay(i, rtOut);
        });
    }

    /// <summary>
    /// xsl:on-empty or xsl:on-non-empty (XSLT 3.0 sections 8.4.2 and 8.4.3):
    /// compiled to an OnEmptyInstruction with either its select
    /// expression or its content. Whether it runs is decided by the
    /// ConditionalContent the enclosing sequence constructor is wrapped
    /// in (see CoreInstructions.compileSequenceConstructor).
    /// </summary>
    private static IInstruction CompileOnEmpty(CompileContext ctx, XslElement el, bool onNonEmpty)
    {
        XPathExpr? select = ctx.CompileOptionalExpression(el, "select");
        SequenceConstructor? body = select == null ? ctx.CompileContent(el) : null;
        return new OnEmptyInstruction(el, onNonEmpty, select, body);
    }

    internal static void Register(XsltExtensionRegistry registry)
    {
        registry.RegisterInstruction("if", ControlInstructions.CompileIf);
        registry.RegisterInstruction("choose", ControlInstructions.CompileChoose);
        registry.RegisterInstruction("for-each", ControlInstructions.CompileForEach);
        registry.RegisterInstruction("apply-templates", ControlInstructions.CompileApplyTemplates);
        registry.RegisterInstruction("call-template", ControlInstructions.CompileCallTemplate);
        registry.RegisterInstruction("apply-imports", (cc, elem) => CompileNextMatch(cc, elem, true));
        registry.RegisterInstruction("next-match", (cc, elem) => CompileNextMatch(cc, elem, false));
        registry.RegisterInstruction("sequence", ControlInstructions.CompileSequence);
        registry.RegisterInstruction("analyze-string", ControlInstructions.CompileAnalyzeString);
        registry.RegisterInstruction("perform-sort", ControlInstructions.CompilePerformSort);
        registry.RegisterInstruction("message", ControlInstructions.CompileMessage);
        registry.RegisterInstruction("where-populated", ControlInstructions.CompileWherePopulated);
        registry.RegisterInstruction("on-empty", (cc, elem) => CompileOnEmpty(cc, elem, false));
        registry.RegisterInstruction("on-non-empty", (cc, elem) => CompileOnEmpty(cc, elem, true));
    }
}
