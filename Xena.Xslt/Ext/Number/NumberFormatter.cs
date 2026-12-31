// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using System.Globalization;
using System.Numerics;
using System.Text;
using Xena.XPath.Fn;
using Xena.XPath.Numerics;

namespace Xena.Xslt.Ext.Number;

/// <summary>
/// The formatting half of xsl:number (XSLT 3.0 section 12.4): the format string
/// is split into a prefix, alphanumeric format tokens, the separators between
/// them and a suffix; each number is rendered with its token.
/// </summary>
internal sealed class NumberFormatter
{
    /// <summary>
    /// Unicode "numbering sequence" families: a format token that is a single
    /// character of a family renders the integer <code>start + i</code> as the
    /// i-th character; numbers outside the family fall back to decimal.
    /// </summary>
    private sealed record Family(long Start, int[] Glyphs)
    {}

    /// <summary>An analysed format string.</summary>
    /// <summary>
    /// An analysed format string: the prefix, the format tokens, the separators
    /// between them and the suffix. Read-only once created, so an xsl:number with
    /// a constant format shares one between all evaluations.
    /// </summary>
    internal sealed record Picture(string Prefix, List<string> Tokens, List<string> Seps, string Suffix)
    {}

    private static readonly string[] FamilyGlyphs = { "𐄇𐄈𐄉𐄊𐄋𐄌𐄍𐄎𐄏𐄐",
        "𑁒𑁓𑁔𑁕𑁖𑁗𑁘𑁙𑁚𑁛",
        "⓪①②③④⑤⑥⑦⑧⑨⑩⑪⑫⑬⑭⑮⑯⑰⑱⑲⑳㉑㉒㉓㉔㉕㉖㉗㉘㉙㉚㉛㉜㉝㉞㉟㊱㊲㊳㊴㊵㊶㊷㊸㊹㊺㊻㊼㊽㊾㊿",
        "㊀㊁㊂㊃㊄㊅㊆㊇㊈㊉",
        "𐋡𐋢𐋣𐋤𐋥𐋦𐋧𐋨𐋩𐋪",
        "𝍠𝍡𝍢𝍣𝍤𝍥𝍦𝍧𝍨",
        "🄀⒈⒉⒊⒋⒌⒍⒎⒏⒐⒑⒒⒓⒔⒕⒖⒗⒘⒙⒚⒛",
        "🄁🄂🄃🄄🄅🄆🄇🄈🄉🄊",
        "🄋➀➁➂➃➄➅➆➇➈➉",
        "⓿❶❷❸❹❺❻❼❽❾❿⓫⓬⓭⓮⓯⓰⓱⓲⓳⓴",
        "🄌➊➋➌➍➎➏➐➑➒➓",
        "⓵⓶⓷⓸⓹⓺⓻⓼⓽⓾",
        "𞣇𞣈𞣉𞣊𞣋𞣌𞣍𞣎𞣏",
        "⑴⑵⑶⑷⑸⑹⑺⑻⑼⑽⑾⑿⒀⒁⒂⒃⒄⒅⒆⒇",
        "㈠㈡㈢㈣㈤㈥㈦㈧㈨㈩",
        "𐹠𐹡𐹢𐹣𐹤𐹥𐹦𐹧𐹨𐹩",
        "𑇡𑇢𑇣𑇤𑇥𑇦𑇧𑇨𑇩𑇪" };
    // The integer of the first glyph of each family above (the DIGIT ONE FULL
    // STOP family starts with the unrelated DIGIT ZERO FULL STOP glyph)
    private static readonly long[] FamilyStarts = { 1, 1, 0, 1, 1, 1, 0, 0, 0, 0, 0, 1, 1, 1, 1, 1, 1 };

    // Greek lower case includes the final sigma as its own letter, as the W3C
    // test suite expects; upper case has no such form
    private static readonly string[] Alphabets = { "αβγδεζηθικλμνξοπρςστυφχψω", "ΑΒΓΔΕΖΗΘΙΚΛΜΝΞΟΠΡΣΤΥΦΧΨΩ" };

    private static readonly Dictionary<int, Family> FamilyIndex = new();
    private static readonly Dictionary<int, int[]> AlphabetIndex = new();

    private static readonly string[] EnOnes = { "zero",
        "one",
        "two",
        "three",
        "four",
        "five",
        "six",
        "seven",
        "eight",
        "nine",
        "ten",
        "eleven",
        "twelve",
        "thirteen",
        "fourteen",
        "fifteen",
        "sixteen",
        "seventeen",
        "eighteen",
        "nineteen" };
    private static readonly string[] EnTens = { "",
        "",
        "twenty",
        "thirty",
        "forty",
        "fifty",
        "sixty",
        "seventy",
        "eighty",
        "ninety" };
    private static readonly string[] EnScales = { "",
        "thousand",
        "million",
        "billion",
        "trillion",
        "quadrillion",
        "quintillion" };
    private static Dictionary<string, string> EnOrdinalWords = new();

    static NumberFormatter()
    {
        for (int i = 0; i < FamilyGlyphs.Length; ++i)
        {
            Family family = new Family(FamilyStarts[i], Arith.GetCodePoints(FamilyGlyphs[i]));
            foreach (var c in family.Glyphs)
                FamilyIndex.Put(c, family);
        }
        foreach (var alphabetText in Alphabets)
        {
            int[] alphabet = Arith.GetCodePoints(alphabetText);
            foreach (var c in alphabet)
                AlphabetIndex.Put(c, alphabet);
        }
        string[] ordinals = { "zeroth",
            "first",
            "second",
            "third",
            "fourth",
            "fifth",
            "sixth",
            "seventh",
            "eighth",
            "ninth",
            "tenth",
            "eleventh",
            "twelfth",
            "thirteenth",
            "fourteenth",
            "fifteenth",
            "sixteenth",
            "seventeenth",
            "eighteenth",
            "nineteenth" };
        for (int i = 0; i < ordinals.Length; ++i)
            EnOrdinalWords.Put(EnOnes[i], ordinals[i]);
        string[] tensOrdinals = { "twentieth",
            "thirtieth",
            "fortieth",
            "fiftieth",
            "sixtieth",
            "seventieth",
            "eightieth",
            "ninetieth" };
        for (int i = 0; i < tensOrdinals.Length; ++i)
            EnOrdinalWords.Put(EnTens[i + 2], tensOrdinals[i]);
    }

    private static readonly NumberFormatter Instance = new NumberFormatter();

    private NumberFormatter()
    {}

    /// <summary>
    /// Check whether a code point belongs to a format token: alphanumeric as
    /// defined in XSLT 3.0 section 12.4, i.e. Unicode category Nd, Nl, No, Lu,
    /// Ll, Lt, Lm or Lo.
    /// </summary>
    private static bool IsAlnum(int c)
    {
        return JavaCharacter.IsLetter(c) || FormatInteger.IsNumber(c);
    }

    /// <summary>
    /// Analyse a format string. An empty format means "1". A format without any
    /// alphanumeric character wraps the implied token "1" on both sides ("*"
    /// renders as "*1*").
    /// </summary>
    internal static Picture ParsePicture(string formatIn)
    {
        string format = formatIn.IsEmpty ? "1" : formatIn;
        int[] cPs = Arith.GetCodePoints(format);
        int len = cPs.Length;
        int i = 0;
        while (i < len && !IsAlnum(cPs[i]))
            i++;
        string prefix = Arith.FromCodePoints(cPs, 0, i);
        List<string> tokens = new();
        List<string> seps = new();
        string suffix = "";
        while (i < len)
        {
            int start = i;
            while (i < len && IsAlnum(cPs[i]))
                i++;
            tokens.Add(Arith.FromCodePoints(cPs, start, i - start));
            int sepStart = i;
            while (i < len && !IsAlnum(cPs[i]))
                i++;
            string sep = Arith.FromCodePoints(cPs, sepStart, i - sepStart);
            if (i < len)
                seps.Add(sep);
            else
                suffix = sep;
        }
        if (tokens.IsEmpty)
        {
            tokens.Add("1");
            suffix = prefix;
        }
        return new Picture(prefix, tokens, seps, suffix);
    }


    private static int[]? DigitFamily(string token)
    {
        int[] cPs = Arith.GetCodePoints(token);
        if (cPs.Length == 0)
            return null;
        int zero = -1;
        foreach (var c in cPs)
        {
            if (!FormatInteger.IsDigit(c))
                return null;
            int z = c - FormatInteger.GetDigitValue(c);
            if (zero < 0)
                zero = z;
            else
                if (z != zero)
                    return null;
        }
        return new int[] { zero, cPs.Length };
    }

    /// <summary>Insert the separator every nSize digits from the right.</summary>
    private static string Group(string s, string sep, int size)
    {
        if (size <= 0 || s.Length <= size)
            return s;
        StringBuilder sb = new StringBuilder();
        int first = s.Length % size;
        if (first > 0)
            sb.Append(s, 0, first);
        for (int i = first; i < s.Length; i += size)
        {
            if (i > 0)
                sb.Append(sep);
            sb.Append(s, i, size);
        }
        return sb.ToString();
    }

    /// <summary>
    /// Pad ASCII digits with leading zeros to the given width, then insert the
    /// grouping separator (only if it is not empty and the size is positive).
    /// The padding zeros take part in the grouping.
    /// </summary>
    private static string PadAndGroup(string digits, int width, string groupSep, int groupSize)
    {
        string s = digits;
        if (width > s.Length)
            s = "0".Repeat(width - s.Length) + s;
        if (!groupSep.IsEmpty && groupSize > 0)
            s = Group(s, groupSep, groupSize);
        return s;
    }

    /// <summary>
    /// Format an integer outside the <code>long</code> range in decimal notation.
    /// If the token is made of decimal digits of one family, its length is the
    /// minimum width and the digits are mapped to that family; any other token
    /// gives plain ASCII digits. No ordinal suffix is added.
    /// </summary>
    private static string FormatBigDecimal(BigInteger value, string token, string groupSep, int groupSize)
    {
        int[]? family = DigitFamily(token);
        string s = PadAndGroup(value.Abs().ToString(CultureInfo.InvariantCulture), family != null ? family[1] : 0, groupSep, groupSize);
        if (value.Signum < 0)
            s = "-" + s;
        return family != null ? FormatInteger.MapDigitsToFamily(s, family[0]) : s;
    }

    /// <summary>
    /// Check for a words token: one or more characters, all of them 'w' or 'W'
    /// (so "w", "W" and "Ww", but also e.g. "wW" or "www").
    /// </summary>
    private static bool IsWordToken(string token)
    {
        if (token.IsEmpty)
            return false;
        foreach (var c in token.ToCharArray())
            if (c != 'w' && c != 'W')
                return false;
        return true;
    }

    /// <summary>
    /// Check whether the lang value selects English: absent, empty, "en" or
    /// starting with "en-", ignoring case and surrounding whitespace.
    /// </summary>
    private static bool IsEnglish(string? lang)
    {
        if (lang == null)
            return true;
        string s = JavaText.Strip(lang).ToLowerInvariant();
        return s.IsEmpty || s.Equals("en") || s.StartsWith("en-", StringComparison.Ordinal);
    }

    /// <summary>
    /// Spell a group of three digits in English lower case words, e.g. 342 is
    /// "three hundred forty two" (no "and", no hyphen).
    /// </summary>
    private static string SpellHundreds(long n)
    {
        List<string> parts = new();
        long g = n;
        if (g >= 100)
        {
            parts.Add(EnOnes[(int)(g / 100)] + " hundred");
            g %= 100;
        }
        if (g > 0)
        {
            if (g < 20)
                parts.Add(EnOnes[(int)g]);
            else
                if (g % 10 == 0)
                    parts.Add(EnTens[(int)(g / 10)]);
                else
                    parts.Add(EnTens[(int)(g / 10)] + " " + EnOnes[(int)(g % 10)]);
        }
        return string.Join(" ", parts);
    }

    /// <summary>English cardinal words separated by spaces, e.g. 21 is "twenty one".</summary>
    private static string SpellEnglish(long n)
    {
        if (n == 0)
            return "zero";
        BigInteger thousand = new BigInteger(1000);
        BigInteger rest = new BigInteger(n).Abs();
        List<long> groups = new();
        while (rest.Signum > 0)
        {
            groups.Add((rest.Mod(thousand).IntValue()));
            rest = rest.Divide(thousand);
        }
        List<string> parts = new();
        for (int i = groups.Count - 1; i >= 0; --i)
        {
            long g = groups.Get(i);
            if (g == 0)
                continue;
            string s = SpellHundreds(g);
            if (i < EnScales.Length && !EnScales[i].IsEmpty)
                s += " " + EnScales[i];
            parts.Add(s);
        }
        string ret = string.Join(" ", parts);
        return n < 0 ? "minus " + ret : ret;
    }

    /// <summary>English ordinal words: only the last word becomes an ordinal.</summary>
    private static string OrdinalEnglish(long n)
    {
        string[] words = SpellEnglish(n).Split(' ');
        string last = words[words.Length - 1];
        string? ord = EnOrdinalWords.Get(last);
        words[words.Length - 1] = ord != null ? ord : last + "th";
        return string.Join(" ", words);
    }

    /// <summary>"w" lower case, "W" upper case, anything else title case per word.</summary>
    private static string CaseWords(string words, string token)
    {
        if (token.Equals("w"))
            return words;
        if (token.Equals("W"))
            return words.ToUpperInvariant();
        string[] parts = words.Split(' ');
        for (int i = 0; i < parts.Length; ++i)
        {
            string p = parts[i];
            if (!p.IsEmpty)
            {
                int c = p.CodePointAt(0);
                parts[i] = JavaCharacter.ToString(JavaCharacter.ToUpperCase(c)) + p[Arith.CharCount(c)..];
            }
        }
        return string.Join(" ", parts);
    }

    /// <summary>
    /// Format one number with one format token (XSLT 3.0 section 12.4). An empty
    /// token means "1". Values outside the <code>long</code> range are always
    /// decimal. Otherwise, by token:
    /// <ul>
    /// <li>"a"/"A": Latin alphabetic numbering (a, ..., z, aa, ...), decimal for
    /// 0 and below;</li>
    /// <li>"i"/"I": Roman numerals for 1 to 3999, decimal otherwise;</li>
    /// <li>a words token ("w", "W", "Ww", ...): English cardinal or ordinal words
    /// for English (or no) lang; for another language that FormatWords
    /// supports, its words within <code>FormatWords.LANG_MAX</code>, with the
    /// ordinal value passed on as the variant unless it is "yes"; otherwise it
    /// falls through to the rules below and ends as decimal;</li>
    /// <li>decimal digits of one family: zero-padded to the token length,
    /// grouped, mapped to that family, with an English ordinal suffix ("st",
    /// "nd", ...) if ordinal is set and the language is English;</li>
    /// <li>a single character of a numbering family (circled digits, ...): that
    /// family's glyph if the value is in its range, decimal otherwise;</li>
    /// <li>a single Greek letter: Greek alphabetic numbering;</li>
    /// <li>anything else: plain decimal.</li>
    /// </ul>
    /// </summary>
    private static string FormatOne(BigInteger value, string tokenIn, string groupSep, int groupSize, string? lang, string ordinal)
    {
        string token = tokenIn.IsEmpty ? "1" : tokenIn;
        if (value.GetBitLength() >= 64)
        {
            // Beyond the long range only decimal has a defined meaning
            return FormatBigDecimal(value, token, groupSep, groupSize);
        }
        long n = value.LongValue();
        switch (token)
        {
            case "a":
            case "A":
                return n > 0 ? FormatInteger.ToAlphabetic(n, FormatInteger.GetLatinAlphabet(token.Equals("A")))
                                          : n.ToString(CultureInfo.InvariantCulture);
            case "i":
            case "I":
                return n > 0 && n < 4000 ? FormatInteger.ToRoman(n, token.Equals("I")) : n.ToString(CultureInfo.InvariantCulture);
            default:
                break;
        }
        bool english = IsEnglish(lang);
        if (IsWordToken(token))
        {
            if (english)
                return CaseWords(ordinal.IsEmpty ? SpellEnglish(n) : OrdinalEnglish(n), token);
            if (FormatWords.GetNativeLanguage(lang) != null && BigInteger.Abs(value) < FormatWords.LangMax)
                return FormatWords.Spell(n, token, !ordinal.IsEmpty, lang, "yes".Equals(ordinal) ? "" : ordinal);
        }
        int[]? family = DigitFamily(token);
        if (family != null)
        {
            string s = PadAndGroup(BigInteger.Abs(value).ToString(CultureInfo.InvariantCulture), family[1], groupSep, groupSize);
            if (n < 0)
                s = "-" + s;
            if (!ordinal.IsEmpty && english)
                s += FormatWords.GetOrdinalSuffix(n);
            return FormatInteger.MapDigitsToFamily(s, family[0]);
        }
        if (token.CodePointCount(0, token.Length) == 1)
        {
            int cp = token.CodePointAt(0);
            Family? fam = FamilyIndex.Get(cp);
            if (fam != null)
            {
                long idx = n - fam.Start;
                if (idx >= 0 && idx < fam.Glyphs.Length)
                    return new string(char.ConvertFromUtf32(fam.Glyphs[(int)idx]));
            }
            int[]? alphabet = AlphabetIndex.Get(cp);
            if (alphabet != null)
                return n > 0 ? FormatInteger.ToAlphabetic(n, alphabet) : n.ToString(CultureInfo.InvariantCulture);
        }
        // Unknown token: plain decimal
        return n.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Format numbers with an analysed format string, as
    /// String) does. A
    /// <code>null</code> number stands for a value that cannot be converted to an
    /// integer under XSLT 1.0 behaviour and is written as the string
    /// <code>NaN</code> in its position (XSLT 3.0 section 12.2).
    /// </summary>
    internal static string Format(List<BigInteger?> nums, Picture pic, string groupSep, int groupSize, string? lang, string ordinal)
    {
        int m = pic.Tokens.Count;
        StringBuilder sb = new StringBuilder(pic.Prefix);
        for (int i = 0; i < nums.Count; ++i)
        {
            int k = Math.Min(i, m - 1);
            if (i > 0)
            {
                if (k >= 1 && k - 1 < pic.Seps.Count)
                    sb.Append(pic.Seps.Get(k - 1));
                else
                    sb.Append('.');
            }
            BigInteger? num = nums.Get(i);
            if (num == null)
                sb.Append("NaN");
            else
                sb.Append(FormatOne(num.Value, pic.Tokens.Get(k), groupSep, groupSize, lang, ordinal));
        }
        sb.Append(pic.Suffix);
        return sb.ToString();
    }

    /// <summary>
    /// Format a list of numbers. The last format token is reused for surplus
    /// numbers; the separator before a number is the one preceding its token, or
    /// "." when there is only one token. An empty list still yields the prefix
    /// and the suffix.
    /// </summary>
    public static string Format(List<BigInteger?> nums, string format, string groupSep, int groupSize, string? lang, string ordinal)
    {
        return Format(nums, ParsePicture(format), groupSep, groupSize, lang, ordinal);
    }
}
