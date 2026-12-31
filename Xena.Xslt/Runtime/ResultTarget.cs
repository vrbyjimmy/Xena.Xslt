// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using System.Text;
using Xena.XPath.Serialize;

namespace Xena.Xslt.Runtime;

/// <summary>
/// Where the serialized principal result of a transformation goes: a writer
/// (characters) or an output stream (bytes in the output encoding). Neither is
/// closed.
/// </summary>
internal sealed class ResultTarget
{
    private readonly Stream? os;
    private TextWriter? writer;

    private ResultTarget(Stream? os, TextWriter? writer)
    {
        this.os = os;
        this.writer = writer;
    }

    internal static ResultTarget Of(Stream os)
    {
        return new ResultTarget(os, null);
    }

    internal static ResultTarget Of(TextWriter writer)
    {
        return new ResultTarget(null, writer);
    }

    /// <summary>
    /// Get the writer for the serialized characters. For an output stream they
    /// are encoded with the encoding parameter. UTF-16 is written big-endian
    /// with exactly one byte order mark (which XML 1.0 section 4.3.3 requires
    /// for UTF-16), whether or not byte-order-mark is set; the serializer writes
    /// the byte order mark of the other encodings when byte-order-mark is set.
    /// </summary>
    internal TextWriter Open(SerializationParams @params)
    {
        if (this.writer == null)
        {
            var charset = XdmSerializer.GetEncodingCharset(@params);
            if (charset is UnicodeEncoding)
            {
                this.writer = new StreamWriter(this.os!, new UnicodeEncoding(true, false), leaveOpen: true);
                if (!@params.IsByteOrderMark)
                    this.writer.Write('\uFEFF');
            }
            else
            {
                // No preamble: the serializer writes the byte order mark itself when byte-order-mark is set
                Encoding encoding = charset switch
                {
                    UTF8Encoding => new UTF8Encoding(false),
                    UTF32Encoding => new UTF32Encoding(true, false),
                    _ => charset,
                };
                this.writer = new StreamWriter(this.os!, encoding, leaveOpen: true);
            }
        }
        return this.writer;
    }

    /// <summary>Flush what was written so far, ignoring errors (after a failure).</summary>
    internal void FlushQuietly()
    {
        try
        {
            this.writer?.Flush();
        }
        catch (IOException)
        {
            // The original error is reported
        }
    }
}
