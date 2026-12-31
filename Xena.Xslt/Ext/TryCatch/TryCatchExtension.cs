// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using Xena.XPath;
using Xena.XPath.Context;
using Xena.XPath.Value;
using Xena.XPath.Xdm;
using Xena.Xslt;
using Xena.Xslt.Compile;
using Xena.Xslt.Instr;
using Xena.Xslt.Model;
using Xena.Xslt.Runtime;
using Xena.Xslt.Tree;

namespace Xena.Xslt.Ext.TryCatch;

/// <summary>
/// xsl:try and xsl:catch (XSLT 3.0 section 8.3): the result of the try part is
/// buffered, so that it can be discarded when a dynamic error occurs; the first
/// xsl:catch whose errors attribute matches the error code then supplies the
/// result, with the err:* variables bound.
/// </summary>
internal sealed class TryCatchExtension : IXsltExtension
{
    /// <summary>The namespace of the err:* variables.</summary>
    public static readonly string NsErr = XPathException.ErrorNamespace;

    private static readonly XdmQName VarCode = new XdmQName(NsErr, "code", "err");
    private static readonly XdmQName VarDescription = new XdmQName(NsErr, "description", "err");
    private static readonly XdmQName VarValue = new XdmQName(NsErr, "value", "err");
    private static readonly XdmQName VarModule = new XdmQName(NsErr, "module", "err");
    private static readonly XdmQName VarLineNumber = new XdmQName(NsErr, "line-number", "err");
    private static readonly XdmQName VarColumnNumber = new XdmQName(NsErr, "column-number", "err");
    private static readonly XdmQName VarAdditional = new XdmQName(NsErr, "additional", "err");
    /// <summary>The err:* variables in the order of their slots in a compiled xsl:catch</summary>
    private static readonly List<XdmQName> ErrorVariables = [VarCode,
        VarDescription,
        VarValue,
        VarModule,
        VarLineNumber,
        VarColumnNumber,
        VarAdditional];

    /// <summary>Extension data: the locations inside global variable declarations.</summary>
    private static readonly object KeyGlobalLocations = new object();

    /// <summary>
    /// One name test of xsl:catch/@errors; <code>null</code> parts are
    /// wildcards.
    /// </summary>
    private sealed record NameTest(string? NamespaceUri, string? LocalName)
    {
        internal bool Matches(XdmQName code)
        {
            return (NamespaceUri == null || NamespaceUri.Equals(code.NamespaceUri)) &&
                (LocalName == null || LocalName.Equals(code.LocalName));
        }
    }

    /// <summary>
    /// One compiled xsl:catch: the name tests of its errors attribute, either
    /// its select expression or its content (never both), and the slots of the
    /// err:* variables in the order of .ERROR_VARIABLES.
    /// </summary>
    private sealed record Catch(List<NameTest> Tests, XPathExpr? Select, SequenceConstructor? Body, VariableSlot[] Slots)
    {
        internal bool Matches(XdmQName code)
        {
            foreach (var test in Tests)
                if (test.Matches(code))
                    return true;
            return false;
        }
    }

    /// <summary>Create the extension. Instantiated by reflection when the XsltExtensionRegistry is built.</summary>
    public TryCatchExtension()
    {}

    /// <summary>
    /// Parse one token of xsl:catch/@errors as a NameTest (XSLT 3.0 section
    /// 8.3): <code>*</code>, <code>*:local</code>, <code>Q{uri}local</code>,
    /// <code>Q{uri}*</code>, <code>prefix:*</code> or a lexical QName. Prefixes
    /// are resolved against the in-scope namespaces of the xsl:catch; an
    /// unprefixed name is in no namespace (the default namespace does not
    /// apply).
    /// </summary>
    private static NameTest ParseNameTest(XslElement el, string token)
    {
        if ("*".Equals(token))
            return new NameTest(null, null);
        if (token.StartsWith("*:", StringComparison.Ordinal))
        {
            string local = token[2..];
            if (!XsltNames.IsNCName(local))
                throw XsltException.At(el, "XTSE0020", "'" + token + "' is not a valid name test");
            return new NameTest(null, local);
        }
        if (token.StartsWith("Q{", StringComparison.Ordinal))
        {
            int end = token.IndexOf('}');
            if (end < 0)
                throw XsltException.At(el, "XTSE0020", "'" + token + "' is not a valid name test");
            string uri = token[2..end];
            string local = token[(end + 1)..];
            if ("*".Equals(local))
                return new NameTest(uri, null);
            if (!XsltNames.IsNCName(local))
                throw XsltException.At(el, "XTSE0020", "'" + token + "' is not a valid name test");
            return new NameTest(uri, local);
        }
        if (token.EndsWith(":*", StringComparison.Ordinal))
        {
            string prefix = token[0..(token.Length - 2)];
            if (!XsltNames.IsNCName(prefix))
                throw XsltException.At(el, "XTSE0020", "'" + token + "' is not a valid name test");
            string? uri = el.LookupNamespaceUri(prefix);
            if (uri == null)
                throw XsltException.At(el, "XTSE0280", "The prefix of '" + token + "' is not bound");
            return new NameTest(uri, null);
        }
        if (!XsltNames.IsLexicalQName(token))
            throw XsltException.At(el, "XTSE0020", "'" + token + "' is not a valid name test");
        // An unprefixed name is in no namespace
        XdmQName? name = el.ResolveQName(token, false);
        if (name == null)
            throw XsltException.At(el, "XTSE0280", "The prefix of '" + token + "' is not bound");
        return new NameTest(name.NamespaceUri, name.LocalName);
    }

    /// <summary>
    /// Compile one xsl:catch. A missing errors attribute matches every error
    /// (like <code>errors="*"</code>). The select expression or the content is
    /// compiled in a context in which the err:* variables (code, description,
    /// value, module, line-number, column-number, additional) are in scope; the
    /// content is compiled only when there is no select.
    /// </summary>
    private static Catch CompileCatch(CompileContext ctx, XslElement el)
    {
        List<NameTest> tests = new();
        string? errors = el.GetAttr("errors");
        if (errors == null)
            tests.Add(new NameTest(null, null));
        else
            foreach (var token in XsltNames.Tokenize(errors))
                tests.Add(ParseNameTest(el, token));
        CompileContext catchCtx = ctx;
        VariableSlot[] slots = new VariableSlot[ErrorVariables.Count];
        for (int i = 0; i < slots.Length; ++i)
        {
            catchCtx = catchCtx.WithVariable(ErrorVariables.Get(i));
            slots[i] = catchCtx.GetVariableSlotOrThrow(ErrorVariables.Get(i));
        }
        XPathExpr? select = catchCtx.CompileOptionalExpression(el, "select");
        SequenceConstructor? body = select == null ? catchCtx.CompileContent(el) : null;
        return new Catch(tests, select, body, slots);
    }

    /// <summary>
    /// Bind the err:* variables of XSLT 3.0 section 8.3 for a caught error.
    /// err:code is the error QName; err:description and err:value are empty if
    /// the error has none. err:module, err:line-number and err:column-number
    /// come from the error location if the error is an XsltException
    /// with a location, otherwise from the xsl:try element itself; a line or
    /// column of 0 or less gives the empty sequence. err:additional is always
    /// empty.
    /// </summary>
    private static XsltContext BindErrorVariables(XsltContext ctx, VariableSlot[] slots, XPathException ex, XslElement tryEl)
    {
        string? description = ex.Description;
        XdmSequence? value = ex.ErrorObject;
        string? module = null;
        int line = 0;
        int column = 0;
        if (ex is XsltException xEx && xEx.IsLocated)
        {
            module = xEx.ModuleUri!;
            line = xEx.Line;
            column = xEx.Column;
        }
        else
        {
            module = tryEl.Module.Uri!;
            line = tryEl.Line;
            column = tryEl.Column;
        }
        // In the order of ERROR_VARIABLES
        return ctx.WithSlotValue(slots[0], XdmSequence.Of(XdmAtomic.QName(ex.CodeName)))
                              .WithSlotValue(slots[1], description == null ? XdmSequence.Empty : XdmSequence.Of(XdmAtomic.String(description)))
                              .WithSlotValue(slots[2], value == null ? XdmSequence.Empty : value)
                              .WithSlotValue(slots[3], module == null ? XdmSequence.Empty : XdmSequence.Of(XdmAtomic.String(module)))
                              .WithSlotValue(slots[4], line > 0 ? XdmSequence.Of(XdmAtomic.Integer(line)) : XdmSequence.Empty)
                              .WithSlotValue(slots[5], column > 0 ? XdmSequence.Of(XdmAtomic.Integer(column)) : XdmSequence.Empty)
                              .WithSlotValue(slots[6], XdmSequence.Empty);
    }

    /// <summary>
    /// Build the key that identifies a source location, as used by
    /// ._collectGlobalLocations and ._isGlobalVariableError.
    /// </summary>
    private static string LocationKey(string? moduleUri, int line, int column)
    {
        return moduleUri + "#" + line + "#" + column;
    }

    /// <summary>
    /// Collect the locations of all elements of the global variables and
    /// parameters, so that an error raised while evaluating one can be
    /// recognised.
    /// </summary>
    private static void CollectGlobalLocations(CompileContext ctx)
    {
        HashSet<string> keys = new();
        Stack<XslElement> stack = new();
        foreach (var def in ctx.Stylesheet.Globals().Values)
            stack.Push(def.Element);
        while (!stack.IsEmpty)
        {
            XslElement el = stack.Pop();
            keys.Add(LocationKey(el.Module.Uri, el.Line, el.Column));
            foreach (var child in el.ElementChildren)
                stack.Push(child);
        }
        ctx.Stylesheet.PutExtensionData(KeyGlobalLocations, keys);
    }


    private static bool IsGlobalVariableError(XsltContext ctx, XPathException ex)
    {
        if (!(ex is XsltException xEx) || !xEx.IsLocated)
            return false;
        HashSet<string>? keys = (HashSet<string>)ctx.Engine.Stylesheet.GetExtensionData(KeyGlobalLocations)!;
        return keys != null && keys.Contains(LocationKey(xEx.ModuleUri, xEx.Line, xEx.Column));
    }

    /// <summary>
    /// Compile xsl:try (XSLT 3.0 section 8.3). The children before the first
    /// xsl:catch form the try body (children after it other than xsl:catch,
    /// i.e. xsl:fallback, are ignored); without any xsl:catch child the static
    /// error XTSE0010 is raised. rollback-output defaults to yes.
    ///
    /// At run time the select expression or the body is evaluated in a new
    /// TryScope into a BufferedOutput; on success the buffer is
    /// replayed into the real output. On a dynamic error:
    ///
    /// <ul>
    /// <li>an error raised while evaluating a global variable or a variable
    /// declared outside this xsl:try is rethrown unchanged;</li>
    /// <li>with rollback-output="no" and some output already buffered, the
    /// dynamic error XTDE3530 is raised with the original error as cause;</li>
    /// <li>otherwise the first xsl:catch (in document order) whose name tests
    /// match the error code supplies the result, evaluated with the err:*
    /// variables bound and written directly to the real output; the buffered
    /// output of the try body is discarded;</li>
    /// <li>if no xsl:catch matches, the error is rethrown.</li>
    /// </ul>
    /// Any other runtime exception (the non-local exits of xsl:break and
    /// xsl:next-iteration) first replays the buffered output and is then
    /// rethrown.
    /// </summary>
    private static IInstruction CompileTry(CompileContext ctx, XslElement el)
    {
        XPathExpr? select = ctx.CompileOptionalExpression(el, "select");
        string? rollbackText = el.GetAttr("rollback-output");
        bool rollbackFlag = rollbackText == null || XsltNames.IsXsltTrue(rollbackText);
        List<AbstractXslNode> bodyNodes = new();
        List<Catch> catches = new();
        foreach (var node in el.Children)
            if (node is XslElement child && child.IsXsl("catch"))
                catches.Add(CompileCatch(ctx, child));
            else
                if (catches.IsEmpty)
                    bodyNodes.Add(node);
        if (catches.IsEmpty)
            throw XsltException.At(el, "XTSE0010", "xsl:try requires at least one xsl:catch child");
        SequenceConstructor? body = select == null ? ctx.CompileSequenceConstructor(el, bodyNodes) : null;
        return new CompiledInstruction(el, (rtCtx, rtOut) => {
            BufferedOutput buffer = new BufferedOutput();
            XsltContext bodyCtx = TryScope.Enter(rtCtx);
            XPathException? caught = null;
            try
            {
                if (select != null)
                    ((IXsltOutput)buffer).AppendAll(select.Evaluate(bodyCtx));
                else
                    body!.Execute(bodyCtx, buffer);
            }
            catch (XPathException ex) when (!IsGlobalVariableError(rtCtx, ex) && !TryScope.IsDeclaredOutside(bodyCtx, ex)
                                            && ((!rollbackFlag && buffer.Count > 0) || catches.Any(c => c.Matches(ex.CodeName))))
            {
                // Errors of variables declared outside are not caught (section 8.3), nor those no xsl:catch matches: by the
                // filter, they pass without being thrown again (a throw from each level would overflow the stack of a deep
                // recursion). The xsl:catch runs after the catch block, on the stack of the xsl:try.
                caught = ex;
            }
            catch (Exception ex) when (ex is not XPathException)
            {
                // A non-local exit (xsl:break, xsl:next-iteration) is no error: keep
                // what was produced up to that point
                buffer.ReplayAll(rtOut);
                throw;
            }
            if (caught != null)
            {
                if (!rollbackFlag && buffer.Count > 0)
                    throw new XPathException("XTDE3530", "xsl:try with rollback-output='no' cannot recover after output was written: " + caught.Message, caught);
                foreach (var @catch in catches)
                    if (@catch.Matches(caught.CodeName))
                    {
                        XsltContext catchCtx = BindErrorVariables(rtCtx, @catch.Slots, caught, el);
                        if (@catch.Select != null)
                            rtOut.AppendAll(@catch.Select.Evaluate(catchCtx));
                        else
                            @catch.Body!.Execute(catchCtx, rtOut);
                        return;
                    }
            }
            buffer.ReplayAll(rtOut);
        });
    }

    public void Register(XsltExtensionRegistry registry)
    {
        registry.RegisterInstruction("try", TryCatchExtension.CompileTry);
        // Only reachable for a misplaced xsl:catch; makes element-available('xsl:catch') true
        registry.RegisterInstruction("catch", (ctx, el) => {
            throw XsltException.At(el, "XTSE0010", "xsl:catch is only allowed as a child of xsl:try");
        });
        registry.RegisterCompileFinisher(TryCatchExtension.CollectGlobalLocations);
    }
}
