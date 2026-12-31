// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using Xena.XPath;
using Xena.XPath.Numerics;
using Xena.XPath.Serialize;
using Xena.XPath.Xdm;

namespace Xena.Xslt.Runtime;

/// <summary>
/// Serialization errors that depend on the result tree and that the serializer
/// does not detect itself (a port of go-xslt's checkSerializationErrors):
/// SEPM0004, SESU0013 for the html method, SEPM0016 for doctype-public,
/// SERE0014 and SERE0015.
/// </summary>
public sealed class SerializationChecks
{
    private static readonly SerializationChecks Instance = new SerializationChecks();

    private SerializationChecks()
    {}

    /// <summary>
    /// The requested HTML version (Serialization 3.1 section 7.4.1): html-version
    /// if present, else version.
    /// </summary>
    private static bool IsHtml5(SerializationParams @params)
    {
        BigDecimal? version = @params.HtmlVersion;
        if (version == null && @params.Version != null)
            try
            {
                version = BigDecimal.Parse(@params.Version .JavaTrim());
            }
            catch (Exception ex) when (ex is FormatException or OverflowException)
            {
                return false;
            }
        return version == null || version.Value.CompareTo(BigDecimal.ValueOf(5)) >= 0;
    }

    private static bool HasC1(string s)
    {
        for (int i = 0; i < s.Length; ++i)
        {
            char c = s[i];
            if (c >= 0x7F && c <= 0x9F)
                return true;
        }
        return false;
    }

    /// <summary>
    /// The checks of the html output method on the content of a result tree
    /// (SERE0014, SERE0015; Serialization 3.1 section 7.3). The tree is walked
    /// iteratively: a processing instruction whose value contains
    /// <code>&gt;</code> raises SERE0015; for a requested HTML version below 5.0
    /// a text node or an attribute value with a character in #x7F-#x9F raises
    /// SERE0014 (comments and processing instructions are not checked for
    /// these characters).
    /// </summary>
    internal static void CheckHtmlContent(SerializationParams @params, IXdmNode root, bool deep)
    {
        bool checkC1 = !IsHtml5(@params);
        Stack<IXdmNode> stack = new();
        stack.Push(root);
        while (!stack.IsEmpty)
        {
            IXdmNode cur = stack.Pop();
            if (cur.Kind == XdmNodeKind.ProcessingInstruction && cur.Value! .IndexOf('>') >= 0)
                throw new XPathException("SERE0015", "The html output method cannot write '>' in a processing instruction");
            if (checkC1)
            {
                if (cur.IsText && HasC1(cur.Value!))
                    throw new XPathException("SERE0014", "The html output method cannot write a character in #x7F-#x9F");
                for (int i = 0; i < cur.AttributeCount; ++i)
                    if (HasC1(cur.GetAttributeAtIndex(i).Value!))
                        throw new XPathException("SERE0014", "The html output method cannot write a character in #x7F-#x9F");
            }
            if (deep)
                for (int i = 0; i < cur.ChildCount; ++i)
                    stack.Push(cur.GetChildAtIndex(i));
        }
    }

    /// <summary>
    /// Check the serialisation parameters and the result tree before the result
    /// is serialised:
    /// <ul>
    /// <li>html method with a version that is not a decimal number of at least
    /// 1.0: SESU0013;</li>
    /// <li>xml or xhtml method with a doctype-public that contains a character
    /// outside the XML <code>PubidChar</code> production: SEPM0016;</li>
    /// <li>xml or xhtml method with standalone other than <code>omit</code> or
    /// with doctype-system, and more than one element child or a text child of
    /// the tree root: SEPM0004 (Serialization 3.1 section 5);</li>
    /// <li>html method: the content checks of
    /// boolean) on the
    /// whole tree.</li>
    /// </ul>
    /// The parameter checks run even without a tree; the tree checks are skipped
    /// for <code>null</code>.
    /// </summary>
    public static void Check(SerializationParams @params, IXdmNode? tree)
    {
        string method = @params.Method;
        bool xml = SerializationParams.MethodXml.Equals(method) || SerializationParams.MethodXhtml.Equals(method);
        bool html = SerializationParams.MethodHtml.Equals(method);
        if (html && @params.Version != null)
        {
            bool ok;
            try
            {
                ok = BigDecimal.Parse(@params.Version .JavaTrim()).CompareTo(BigDecimal.One) >= 0;
            }
            catch (Exception ex) when (ex is FormatException or OverflowException)
            {
                ok = false;
            }
            if (!ok)
                throw new XPathException("SESU0013", "Unsupported HTML version '" + @params.Version + "'");
        }
        string? @public = @params.DoctypePublic;
        if (xml && @public != null)
            for (int i = 0; i < @public.Length; ++i)
            {
                char c = @public[i];
                if (!(c == ' ' || c == '\r' || c == '\n' || (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') ||
                    "-'()+,./:=?;!*#@$_%".IndexOf(c, StringComparison.Ordinal) >= 0))
                    throw new XPathException("SEPM0016", "doctype-public '" + @public + "' is not a valid public identifier");
            }
        if (tree == null)
            return;
        if (xml && (!SerializationParams.StandaloneOmit.Equals(@params.Standalone) || @params.DoctypeSystem != null))
        {
            int elements = 0;
            for (int i = 0; i < tree.ChildCount; ++i)
            {
                IXdmNode child = tree.GetChildAtIndex(i);
                if (child.IsElement)
                    elements++;
                else
                    if (child.IsText)
                        throw new XPathException("SEPM0004", "A result with a top-level text node cannot be serialized with standalone or doctype-system");
            }
            if (elements > 1)
                throw new XPathException("SEPM0004", "A result with " + elements + " top-level elements cannot be serialized with standalone or doctype-system");
        }
        if (html)
            CheckHtmlContent(@params, tree, true);
    }

}
