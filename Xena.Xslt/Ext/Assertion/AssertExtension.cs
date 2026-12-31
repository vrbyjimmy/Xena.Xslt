// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using System.Text;
using Xena.XPath;
using Xena.XPath.Serialize;
using Xena.XPath.Value;
using Xena.XPath.Xdm;
using Xena.Xslt;
using Xena.Xslt.Compile;
using Xena.Xslt.Instr;
using Xena.Xslt.Runtime;
using Xena.Xslt.Tree;

namespace Xena.Xslt.Ext.Assertion;

/// <summary>
/// xsl:assert (XSLT 3.0 section 23.2). Assertions are always enabled: a false
/// test raises the dynamic error XTMM9001 (or the code named by error-code)
/// whose error object is the constructed message.
/// </summary>
internal sealed class AssertExtension : IXsltExtension
{
    private static readonly XdmQName Xtmm9001 = new XdmQName(XPathException.ErrorNamespace, "XTMM9001", "err");

    /// <summary>Create the extension. Instantiated by reflection when the XsltExtensionRegistry is built.</summary>
    public AssertExtension()
    {}

    /// <summary>
    /// Build the text of the assertion message from its value: adjacent atomic
    /// values are joined with a single space (their lexical forms); attribute
    /// and namespace nodes contribute their string value; other nodes are
    /// serialised as XML without an XML declaration; any other item (maps,
    /// arrays, functions) is serialised with the adaptive method.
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
                if (node.IsAttribute || node.Kind == XdmNodeKind.Namespace)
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
    /// Compile xsl:assert (XSLT 3.0 section 23.2). At run time the test is
    /// evaluated for its effective boolean value; if true, nothing happens and
    /// the result is empty. Otherwise the value of select (if present) and the
    /// result of the content are collected in that order, the message text
    /// (see ._messageText) is recorded with the engine like an
    /// xsl:message (kind EXsltMessageKind.ASSERTION, with the error
    /// code; XTMM9001 when evaluating error-code fails, before that error is
    /// thrown), and a dynamic error is raised whose error object is the
    /// collected value and whose description is the message text (or
    /// "xsl:assert failed" when it is empty). The error code is XTMM9001 unless
    /// error-code is given: its value is whitespace-trimmed and resolved as an
    /// EQName against the in-scope namespaces of the instruction; a value that
    /// is not a valid EQName or uses an undeclared prefix falls back to
    /// XTMM9001, like xsl:message falls back to its default code (XSLT 3.0
    /// section 23.1). A dynamic error while evaluating the test makes the
    /// assertion fail exactly like a false test (section 23.2).
    /// </summary>
    private static IInstruction CompileAssert(CompileContext ctx, XslElement el)
    {
        XPathExpr test = ctx.CompileRequiredExpression(el, "test");
        XPathExpr? select = ctx.CompileOptionalExpression(el, "select");
        SequenceConstructor body = ctx.CompileContent(el);
        Avt? errorCode = ctx.CompileOptionalAvt(el, "error-code");
        return new CompiledInstruction(el, (rtCtx, rtOut) => {
            bool passed;
            try
            {
                passed = test.EvaluateBoolean(rtCtx);
            }
            catch (XPathException)
            {
                // A dynamic error in the test is an assertion failure
                passed = false;
            }
            if (passed)
                return;
            BufferedOutput content = new BufferedOutput();
            if (select != null)
                ((IXsltOutput)content).AppendAll(select.Evaluate(rtCtx));
            body.Execute(rtCtx, content);
            XdmSequence value = content.Sequence;
            string message = MessageText(value);
            XdmQName code = Xtmm9001;
            try
            {
                if (errorCode != null)
                {
                    string s = XsltNames.TrimXmlWhitespace(errorCode.Evaluate(rtCtx));
                    XdmQName? resolved = XsltNames.IsEQName(s) ? el.ResolveQName(s, false) : null;
                    if (resolved != null)
                        code = resolved;
                }
            }
            catch (XPathException)
            {
                // The message is still output, then the error of error-code ends the
                // transformation
                rtCtx.Engine.AddMessage(XsltMessageKind.Assertion, message, value, code, el);
                throw;
            }
            rtCtx.Engine.AddMessage(XsltMessageKind.Assertion, message, value, code, el);
            throw new XPathException(code, message.IsEmpty ? "xsl:assert failed" : message, value);
        });
    }

    public void Register(XsltExtensionRegistry registry)
    {
        registry.RegisterInstruction("assert", AssertExtension.CompileAssert);
    }
}
