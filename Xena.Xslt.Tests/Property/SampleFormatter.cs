// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of ph-unittest-property of ph-commons, Copyright 2015-2026 Philip Helger.
using System.Collections;
using System.Globalization;
using System.Text;

namespace Xena.Xslt.Tests.Property;

/// <summary>Formats samples for the message of a failed property: strings quoted and escaped, collections and arrays as lists.</summary>
internal static class SampleFormatter
{
    internal static string Format(object? value)
    {
        var sb = new StringBuilder();
        FormatRecursive(sb, value);
        return sb.ToString();
    }

    private static void AppendChar(StringBuilder sb, char c)
    {
        if (c is '"' or '\\')
            sb.Append('\\').Append(c);
        else if (c >= 0x20 && c < 0x7f)
            sb.Append(c);
        else
            sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
    }

    private static string Quote(string text, char quote)
    {
        var sb = new StringBuilder(text.Length + 2).Append(quote);
        foreach (var c in text)
            AppendChar(sb, c);
        return sb.Append(quote).ToString();
    }

    private static void FormatRecursive(StringBuilder sb, object? value)
    {
        switch (value)
        {
            case null:
                sb.Append("null");
                break;
            case string text:
                sb.Append(Quote(text, '"'));
                break;
            case char c:
                sb.Append(Quote(c.ToString(), '\''));
                break;
            case bool b:
                sb.Append(b ? "true" : "false");
                break;
            case IFormattable formattable:
                sb.Append(formattable.ToString(null, CultureInfo.InvariantCulture));
                break;
            case IEnumerable elements:
                sb.Append('[');
                var first = true;
                foreach (var element in elements)
                {
                    if (first)
                        first = false;
                    else
                        sb.Append(", ");
                    FormatRecursive(sb, element);
                }

                sb.Append(']');
                break;
            default:
                sb.Append(value);
                break;
        }
    }
}
