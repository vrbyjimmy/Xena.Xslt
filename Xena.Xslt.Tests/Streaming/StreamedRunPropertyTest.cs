// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using System.Text;
using Xena.Xslt.Streaming;
using Xena.Xslt.Tests.Property;

namespace Xena.Xslt.Tests.Streaming;

/// <summary>
/// Property based tests for the streamed execution (StreamedRun): for
/// generated record documents, every body shape that the dispatcher streams
/// gives the output of the buffered execution, and the streamed run really
/// streams.
/// </summary>
[TestClass]
public sealed class StreamedRunPropertyTest
{
    /// <summary>A stylesheet compiled with and without the streaming claim</summary>
    private sealed record SheetPair(string Body, IXsltExecutable Buffered, IXsltExecutable Streamed);

    private const string Base = "file:/streamed/";

    /// <summary>One record: its text, group key and whether it has an extra child element and a comment</summary>
    private sealed record Rec(string Text, string Group, bool Extra);

    private const string TextChars = "<>&\"' \t\n\r]\u00e4\u20ac\u0085\u2028ab";

    /// <summary>Text of XML characters only: mostly the characters of markup, sometimes any Unicode.</summary>
    private static readonly Generator<string> Text = Generators.OneOf(
        Generators.Strings(TextChars, 0, 12),
        Generators.UnicodeStrings(0, 8).Filter(IsValidXmlText));

    private static readonly Generator<string> Groups = Generators.Of("a", "b", "1");

    private static readonly Generator<Rec> Recs = choices => new Rec(Text(choices), Groups(choices), choices.Draw(1) == 1);

    private static readonly List<SheetPair> Sheets = [Pair("<xsl:for-each select='/data/rec'><xsl:value-of select='v'/>,</xsl:for-each>"),
        Pair("<xsl:for-each select='/data/rec'>[<xsl:value-of select='position()'/>:<xsl:value-of select='@id'/>]</xsl:for-each>"),
        Pair("<out><xsl:for-each select='/data/rec'><item id='{@id}' v='{v}'/></xsl:for-each></out>"),
        Pair("<xsl:copy-of select='/data/rec'/>"),
        Pair("<xsl:iterate select='data/rec'><xsl:param name='n' select='0'/>" +
        "<xsl:on-completion><t n='{$n}'/></xsl:on-completion>" +
        "<xsl:value-of select='position()'/>," +
        "<xsl:next-iteration><xsl:with-param name='n' select='$n + string-length(v)'/></xsl:next-iteration>" +
        "</xsl:iterate>"),
        Pair("<xsl:for-each-group select='data/rec' group-adjacent='@g'>" +
        "<g k='{current-grouping-key()}' n='{position()}' ids='{current-group()/@id}'/>" +
        "</xsl:for-each-group>")];

    private static string SheetImpl(string body)
    {
        return XsltTestHelper.Sheet.Replace("<xsl:stylesheet ", "<xsl:stylesheet exclude-result-prefixes='xs' xml:base='" + Base + "' ") +
            "<xsl:output method='xml' omit-xml-declaration='yes'/>" +
            "<xsl:template name='xsl:initial-template'><xsl:source-document href='d.xml' streamable='yes'>" +
            body +
            "</xsl:source-document></xsl:template>" +
            XsltTestHelper.End;
    }

    private static SheetPair Pair(string body)
    {
        var sheet = SheetImpl(body);
        return new SheetPair(body, XsltCompiler.Compile(sheet, new XsltCompileOptions().SetStreamingClaim(false)), XsltCompiler.Compile(sheet, new XsltCompileOptions().SetStreamingClaim(true)));
    }

    private static bool IsValidXmlText(string s)
    {
        for (var i = 0; i < s.Length; ++i)
        {
            var c = s[i];
            if (char.IsHighSurrogate(s, i) && i + 1 < s.Length && char.IsLowSurrogate(s, i + 1))
            {
                ++i;
                continue;
            }

            var valid = c == 0x9 || c == 0xa || c == 0xd || (c >= 0x20 && c <= 0xd7ff) || (c >= 0xe000 && c <= 0xfffd);
            if (!valid)
            {
                return false;
            }
        }

        return true;
    }

    private static void Escape(StringBuilder sb, string s)
    {
        foreach (var c in s)
        {
            switch (c)
            {
                case '<':
                    sb.Append("&lt;");
                    break;
                case '>':
                    sb.Append("&gt;");
                    break;
                case '&':
                    sb.Append("&amp;");
                    break;
                case '\'':
                    sb.Append("&apos;");
                    break;
                case '\r':
                    sb.Append("&#13;");
                    break;
                default:
                    sb.Append(c);
                    break;
            }
        }
    }

    private static string Document(List<Rec> recs)
    {
        var sb = new StringBuilder("<?xml version='1.0'?>\n<data id='d'>\n");
        for (var i = 0; i < recs.Count; ++i)
        {
            var rec = recs[i];
            sb.Append("  <rec id='r").Append(i).Append("' g='").Append(rec.Group).Append("' t='");
            Escape(sb, rec.Text);
            sb.Append("'><v>");
            Escape(sb, rec.Text);
            sb.Append("</v>");
            if (rec.Extra)
            {
                sb.Append("<x a='1'>y<!--c--></x><?pi d?>");
            }

            sb.Append("</rec>\n");
        }
        return sb.Append("</data>\n").ToString();
    }

    /// <summary>
    /// For-each, literal result elements, copy-of, iterate and group-adjacent over
    /// the records of a generated document give the same result streamed as
    /// buffered, and each streamed run is counted as one.
    /// </summary>
    [TestMethod]
    public void TestStreamedMatchesBuffered()
    {
        new PropertyChecker().SetTries(500).ForAll(Generators.Lists(Recs, 0, 12), recs =>
        {
            var resolver = new StreamedExecutionTest.MemoryResolver().Add(Base + "d.xml", Document(recs));
            foreach (var pair in Sheets)
            {
                var buffered = pair.Buffered.Transform(new XsltTransformRequest().SetResolver(resolver)).PrincipalSerialized;
                var before = StreamedRun.StreamedRunCount;
                var streamed = pair.Streamed.Transform(new XsltTransformRequest().SetResolver(resolver)).PrincipalSerialized;
                Assert.AreEqual(1, StreamedRun.StreamedRunCount - before, pair.Body);
                Assert.AreEqual(buffered, streamed, pair.Body);
            }
        });
    }
}
