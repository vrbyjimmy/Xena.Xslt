// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using System.Globalization;
using System.Text;
using Xena.XPath;
using Xena.XPath.Context;
using Xena.XPath.Xdm;
using Xena.Xslt.Runtime;
using Xena.Xslt.Streaming;

namespace Xena.Xslt.Tests.Streaming;

/// <summary>
/// Bounded memory of the streamed execution: a generated document (about 90 bytes a record) is transformed by a streamable
/// stylesheet per streamed construct (xsl:for-each, xsl:iterate, xsl:for-each-group, xsl:fork, xsl:merge of two such documents,
/// predicates with fn:generate-id, snapshots with accumulator values), and the live managed heap, measured after a full
/// collection at every megabyte read, stays far below the size of the document, while the same transformation without streaming
/// holds a multiple of it. A further case copies every record into a result of the size of the document, written to a stream
/// while it is built. The document is generated while it is read and never stored. The upstream test runs the transformations
/// in a JVM with a small heap; this port measures the heap of its own process instead. The number of records can be set with
/// the environment variable <c>XENA_STREAMED_MEMORY_RECORDS</c>.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class StreamedMemoryTest
{
    private const string DocUri = "file:///generated/big.xml";
    private const string Doc2Uri = "file:///generated/big2.xml";

    private const string CopyTail = "</out>";

    /// <summary>The live heap a streamed run may hold at most, far below the size of the document.</summary>
    private const long StreamedLimit = 16L * 1024 * 1024;

    private static readonly long Records = long.TryParse(Environment.GetEnvironmentVariable("XENA_STREAMED_MEMORY_RECORDS"), NumberStyles.None, CultureInfo.InvariantCulture, out var records)
        ? records
        : 400_000L;

    private static readonly long HitEvery = Math.Max(1, Records / 8);

    private static readonly long HitEveryGroup = Math.Max(1, HitEvery / 4);

    private static readonly string[] Shapes = ["for-each", "iterate", "group", "fork", "merge", "generate-id", "snapshot"];

    /// <summary>Measures the live heap after a full collection, as often as it is asked.</summary>
    private sealed class HeapProbe
    {
        public long Peak { get; private set; }

        public void Measure()
        {
            var live = GC.GetTotalMemory(true);
            if (live > this.Peak)
            {
                this.Peak = live;
            }
        }
    }

    /// <summary>Generates the records of the document while it is read; measures the heap at every megabyte.</summary>
    private sealed class GeneratorStream(long records, HeapProbe probe) : Stream
    {
        private const int MeasureEvery = 1024 * 1024;

        private long next;
        private byte[] chunk = Encoding.UTF8.GetBytes("<?xml version='1.0'?>\n<data>\n");
        private int pos;
        private bool end;
        private long sinceMeasure;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        private bool Fill()
        {
            if (this.pos < this.chunk.Length)
            {
                return true;
            }

            if (this.end)
            {
                return false;
            }

            var sb = new StringBuilder((64 * 1024) + 256);
            while (sb.Length < 64 * 1024 && this.next < records)
            {
                ++this.next;
                sb.Append("  <rec id='r").Append(this.next).Append("' g='").Append(this.next / 4).Append("'><v>").Append(this.next % 7)
                    .Append("</v><pad>xxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxx</pad></rec>\n");
            }

            if (this.next >= records)
            {
                sb.Append("</data>\n");
                this.end = true;
            }

            this.chunk = Encoding.UTF8.GetBytes(sb.ToString());
            this.pos = 0;
            return true;
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (count == 0 || !this.Fill())
            {
                return 0;
            }

            var n = Math.Min(count, this.chunk.Length - this.pos);
            Array.Copy(this.chunk, this.pos, buffer, offset, n);
            this.pos += n;
            this.sinceMeasure += n;
            if (this.sinceMeasure >= MeasureEvery)
            {
                this.sinceMeasure = 0;
                probe.Measure();
            }

            return n;
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    /// <summary>Serves the generated documents, read in full or streamed.</summary>
    private sealed class GeneratorResolver(long records, HeapProbe probe) : IResourceResolver
    {
        private static bool IsGenerated(ResourceUri uri) => uri.AbsoluteUri == DocUri || uri.AbsoluteUri == Doc2Uri;

        public IXdmNode? ResolveDocument(ResourceUri uri)
        {
            return IsGenerated(uri) ? XdmParser.Parse(new GeneratorStream(records, probe), false, uri.AbsoluteUri) : null;
        }

        public string? ResolveText(ResourceUri uri, string? encoding) => null;

        public XdmStreamReader? OpenDocumentStream(ResourceUri uri, Func<XdmQName, bool>? stripWhitespace)
        {
            return IsGenerated(uri) ? XdmStreamReader.Open(new GeneratorStream(records, probe), uri.AbsoluteUri, stripWhitespace) : null;
        }
    }

    /// <summary>Counts the bytes written and keeps the last ones.</summary>
    private sealed class CountingStream : Stream
    {
        private readonly byte[] tail = new byte[64];

        public long Bytes { get; private set; }

        public override bool CanRead => false;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => this.Bytes;

        public override long Position
        {
            get => this.Bytes;
            set => throw new NotSupportedException();
        }

        public string Tail
        {
            get
            {
                var len = (int)Math.Min(this.Bytes, this.tail.Length);
                var ret = new byte[len];
                for (var i = 0; i < len; ++i)
                {
                    ret[i] = this.tail[(int)((this.Bytes - len + i) % this.tail.Length)];
                }

                return Encoding.UTF8.GetString(ret);
            }
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            for (var i = 0; i < count; ++i)
            {
                this.tail[(int)(this.Bytes % this.tail.Length)] = buffer[offset + i];
                this.Bytes++;
            }
        }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();
    }

    private static string Hits => "<xsl:for-each select='data/rec'>" +
        "<xsl:if test='position() mod " + HitEvery + " = 0'><xsl:value-of select='@id'/>,</xsl:if>" +
        "</xsl:for-each>";

    private const string Sum = "<xsl:iterate select='data/rec'><xsl:param name='s' select='0'/>" +
        "<xsl:on-completion><xsl:value-of select='$s'/></xsl:on-completion>" +
        "<xsl:next-iteration><xsl:with-param name='s' select='$s + xs:integer(v)'/></xsl:next-iteration>" +
        "</xsl:iterate>";

    private static string Sheet(string decls, string body)
    {
        return XsltTestHelper.Sheet + "<xsl:output method='text'/>" + decls +
            "<xsl:template name='xsl:initial-template'>" + body + "</xsl:template>" + XsltTestHelper.End;
    }

    private static string SourceDocument(string attrs, string body)
    {
        return "<xsl:source-document href='" + DocUri + "' streamable='yes'" + attrs + ">" + body + "</xsl:source-document>";
    }

    private static string GetSheet(string shape)
    {
        return shape switch
        {
            "for-each" => Sheet("", SourceDocument("", Hits)),
            "iterate" => Sheet("", SourceDocument("", Sum)),
            "group" => Sheet("", SourceDocument("", "<xsl:for-each-group select='data/rec' group-adjacent='@g'>" +
                "<xsl:if test='position() mod " + HitEveryGroup + " = 0'><xsl:value-of select='current-grouping-key()'/>,</xsl:if>" +
                "</xsl:for-each-group>")),
            "fork" => Sheet("", SourceDocument("", "<xsl:fork><xsl:sequence>" + Hits + "</xsl:sequence><xsl:sequence>" + Sum + "</xsl:sequence></xsl:fork>")),
            "merge" => Sheet("", "<xsl:merge>" +
                "<xsl:merge-source for-each-source=\"'" + DocUri + "', '" + Doc2Uri + "'\" streamable='yes' select='data/rec'><xsl:merge-key select='xs:integer(substring(@id, 2))'/></xsl:merge-source>" +
                "<xsl:merge-action><xsl:if test='position() mod " + HitEvery + " = 0'><xsl:value-of select='current-merge-key()'/>:<xsl:value-of select='count(current-merge-group())'/>,</xsl:if></xsl:merge-action>" +
                "</xsl:merge>"),

            // Every record gets an identifier; the predicate and the wrapper do not read the document
            "generate-id" => Sheet("<xsl:param name='p' select='1'/>", SourceDocument("", "<out a='{$p + 1}'><xsl:for-each select=\"data/rec[@g != '-1']\">" +
                "<xsl:if test='string-length(generate-id()) gt 0 and position() mod " + HitEvery + " = 0'><xsl:value-of select='@id'/>,</xsl:if>" +
                "</xsl:for-each></out>")),

            // A snapshot of every record keeps its accumulator values after the record is dropped
            "snapshot" => Sheet("<xsl:accumulator name='total' initial-value='0' streamable='yes'>" +
                "<xsl:accumulator-rule match='v/text()' select='$value + xs:integer(.)'/>" +
                "</xsl:accumulator>", SourceDocument(" use-accumulators='total'", "<xsl:iterate select='data/rec'><xsl:param name='prev' select='()'/>" +
                "<xsl:if test='position() mod " + HitEvery + " = 0'><xsl:value-of select=\"$prev/accumulator-after('total')\"/>,</xsl:if>" +
                "<xsl:next-iteration><xsl:with-param name='prev' select='snapshot(.)'/></xsl:next-iteration>" +
                "</xsl:iterate>")),
            _ => throw new ArgumentException("Unknown shape " + shape, nameof(shape)),
        };
    }

    private static long SumOf(long records)
    {
        long ret = 0;
        for (long i = 1; i <= records; ++i)
        {
            ret += i % 7;
        }

        return ret;
    }

    private static string GetExpected(string shape, long records)
    {
        var sb = new StringBuilder();
        switch (shape)
        {
            case "for-each" or "fork" or "generate-id":
                for (var i = HitEvery; i <= records; i += HitEvery)
                {
                    sb.Append('r').Append(i).Append(',');
                }

                if (shape == "fork")
                {
                    sb.Append(SumOf(records));
                }

                break;
            case "iterate":
                sb.Append(SumOf(records));
                break;
            case "group":
                // Group p (1-based) has the key p - 1; keys 0 to records / 4
                for (var p = HitEveryGroup; p <= (records / 4) + 1; p += HitEveryGroup)
                {
                    sb.Append(p - 1).Append(',');
                }

                break;
            case "merge":
                for (var i = HitEvery; i <= records; i += HitEvery)
                {
                    sb.Append(i).Append(":2,");
                }

                break;
            case "snapshot":
                for (var i = HitEvery; i <= records; i += HitEvery)
                {
                    sb.Append(SumOf(i - 1)).Append(',');
                }

                break;
            default:
                throw new ArgumentException("Unknown shape " + shape, nameof(shape));
        }

        return sb.ToString();
    }

    private static string CopySheet()
    {
        return XsltTestHelper.Sheet + "<xsl:output method='xml'/>" +
            "<xsl:template name='xsl:initial-template'>" +
            "<xsl:source-document href='" + DocUri + "' streamable='yes'>" +
            "<out xsl:exclude-result-prefixes='#all'><xsl:copy-of select='data/rec'/></out>" +
            "</xsl:source-document>" +
            "</xsl:template>" +
            XsltTestHelper.End;
    }

    private static XsltTransformRequest Request(HeapProbe probe, long records)
    {
        // An accumulator rule per node
        return new XsltTransformRequest().SetResolver(new GeneratorResolver(records, probe)).SetMaxSteps(long.MaxValue);
    }

    /// <summary>The size of the document of so many records, in bytes.</summary>
    private static long DocumentBytes(long records) => records * 90;

    [TestMethod]
    public void TestBoundedMemory()
    {
        foreach (var shape in Shapes)
        {
            var probe = new HeapProbe();
            probe.Measure();
            var baseline = probe.Peak;
            var before = StreamedRun.StreamedRunCount;
            var result = XsltCompiler.Compile(GetSheet(shape), new XsltCompileOptions().SetStreamingClaim(true)).Transform(Request(probe, Records)).PrincipalSerialized;
            Assert.AreEqual(GetExpected(shape, Records), result, shape);
            Assert.AreEqual(1, StreamedRun.StreamedRunCount - before, shape);
            var held = probe.Peak - baseline;
            Assert.IsTrue(held < StreamedLimit, shape + " held " + held + " bytes of a document of " + DocumentBytes(Records));
        }

        // The same document read in full is held in full, a multiple of the streamed limit
        var buffered = new HeapProbe();
        buffered.Measure();
        var bufferedBaseline = buffered.Peak;
        var bufferedResult = XsltCompiler.Compile(GetSheet("for-each"), new XsltCompileOptions()).Transform(Request(buffered, Records)).PrincipalSerialized;
        Assert.AreEqual(GetExpected("for-each", Records), bufferedResult);
        var bufferedHeld = buffered.Peak - bufferedBaseline;
        Assert.IsTrue(bufferedHeld > DocumentBytes(Records) / 2, "the buffered run held only " + bufferedHeld + " bytes");
    }

    [TestMethod]
    public void TestBoundedOutput()
    {
        var probe = new HeapProbe();
        probe.Measure();
        var baseline = probe.Peak;
        var runsBefore = StreamedRun.StreamedRunCount;
        var drainedBefore = ResultDrain.DrainedRunCount;
        var os = new CountingStream();
        XsltCompiler.Compile(CopySheet(), new XsltCompileOptions().SetStreamingClaim(true)).Transform(Request(probe, Records), os);
        Assert.AreEqual(1, StreamedRun.StreamedRunCount - runsBefore);
        Assert.AreEqual(1, ResultDrain.DrainedRunCount - drainedBefore);
        Assert.IsTrue(os.Bytes > DocumentBytes(Records) * 9 / 10, "only " + os.Bytes + " bytes written");
        StringAssert.EndsWith(os.Tail, "</pad></rec>" + CopyTail);
        var held = probe.Peak - baseline;
        Assert.IsTrue(held < StreamedLimit, "the copy held " + held + " bytes of a result of " + os.Bytes);
    }
}
