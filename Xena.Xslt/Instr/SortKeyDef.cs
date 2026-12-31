// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using Xena.XPath;
using Xena.XPath.Collation;
using Xena.XPath.Ops;
using Xena.XPath.Value;
using Xena.Xslt;
using Xena.Xslt.Compile;
using Xena.Xslt.Runtime;
using Xena.Xslt.Tree;

namespace Xena.Xslt.Instr;

/// <summary>
/// A compiled xsl:sort (XSLT 3.0 section 13), plus the sorting of a sequence by
/// a list of sort keys.
/// </summary>
public sealed class SortKeyDef
{
    private readonly XslElement element;
    private readonly XPathExpr? select;
    private readonly SequenceConstructor? body;
    private readonly Avt? order;
    private readonly Avt? dataType;
    private readonly Avt? caseOrder;
    private readonly Avt? collation;
    private readonly Avt? lang;
    private readonly Avt? stable;
    private readonly string defaultCollation;
    // An xsl:sort processed with XSLT 1.0 behaviour (XSLT 3.0 section 13.1.2)
    private readonly bool xslt10;

    private SortKeyDef(XslElement element, XPathExpr? select, SequenceConstructor? body, Avt? order, Avt? dataType, Avt? caseOrder, Avt? collation, Avt? lang, Avt? stable, string defaultCollation, bool xslt10)
    {
        this.element = element;
        this.select = select;
        this.body = body;
        this.order = order;
        this.dataType = dataType;
        this.caseOrder = caseOrder;
        this.collation = collation;
        this.lang = lang;
        this.stable = stable;
        this.defaultCollation = defaultCollation;
        this.xslt10 = xslt10;
    }

    /// <summary>Get the element this sort key was compiled from.</summary>
    public XslElement Element => this.element;

    private static bool IsValidLang(string s)
    {
        return s.IsEmpty || s.Matches("[a-zA-Z]{1,8}(-[a-zA-Z0-9]{1,8})*");
    }

    /// <summary>Compile the sort key of an element.</summary>
    public static SortKeyDef Compile(CompileContext ctx, XslElement el)
    {
        XPathExpr? select = ctx.CompileOptionalExpression(el, "select");
        SequenceConstructor? body = select == null ? ctx.CompileSequenceConstructor(el, el.Children) : null;
        if (body != null && body.IsEmpty)
        {
            // Neither select nor content: the sort key is the item itself
            select = ctx.CompileExpression(el, "select", ".");
            body = null;
        }
        // XTSE0020 for an invalid lang written without curly brackets (XTDE0030
        // is only for an attribute value template with expressions)
        string? lang = el.GetAttr("lang");
        if (lang != null && lang.IndexOf('{') < 0 && !IsValidLang(lang.JavaTrim()))
            throw XsltException.At(el, "XTSE0020", "lang='" + lang + "' is not a valid language code");
        return new SortKeyDef(el, select, body, ctx.CompileOptionalAvt(el, "order"), ctx.CompileOptionalAvt(el, "data-type"), ctx.CompileOptionalAvt(el, "case-order"), ctx.CompileOptionalAvt(el, "collation"), ctx.CompileOptionalAvt(el, "lang"), ctx.CompileOptionalAvt(el, "stable"), StaticContexts.GetDefaultCollation(el), el.IsXsl("sort") && ctx.IsXslt10Behaviour(el));
    }

    /// <summary>The evaluated attributes of a sort key.</summary>
    internal sealed record Settings(bool Descending, string? DataType, int CaseOrder, ICollation? Collation)
    {}

    /// <summary>
    /// Evaluate the attribute value templates of the sort key once for the
    /// sorting instruction (XSLT 3.0 section 13.1), all values trimmed:
    /// <ul>
    /// <li>order: ascending (default) or descending, otherwise XTDE0030.</li>
    /// <li>data-type: text or number; another value with a colon (a prefixed
    /// QName) is accepted and treated as if data-type were absent, any other
    /// value is XTDE0030.</li>
    /// <li>case-order: upper-first or lower-first, otherwise XTDE0030; it is
    /// neither evaluated nor checked if there is a collation attribute.</li>
    /// <li>stable: only checked to be a boolean (XTDE0030); sorting is always
    /// stable.</li>
    /// <li>lang: must be a valid language code (XTDE0030).</li>
    /// <li>collation: resolved against the static base URI of the element. If
    /// absent but lang is given (and not empty), the UCA collation for that
    /// language with fallback is used, with case-order turned into its
    /// caseFirst parameter (and no longer applied separately). Otherwise the
    /// default collation of the element applies.</li>
    /// </ul>
    /// The Unicode codepoint collation is represented as <code>null</code>; an
    /// unknown collation is XTDE1035.
    /// </summary>
    private Settings EvaluateSettings(XsltContext ctx)
    {
        bool descending = false;
        if (this.order != null)
        {
            string s = this.order.Evaluate(ctx).JavaTrim();
            if ("descending".Equals(s))
                descending = true;
            else
                if (!"ascending".Equals(s))
                    throw new XPathException("XTDE0030", "order='" + s + "' is not ascending or descending");
        }
        string? dataType = null;
        if (this.dataType != null)
        {
            string s = this.dataType.Evaluate(ctx).JavaTrim();
            if (!"text".Equals(s) && !"number".Equals(s))
            {
                if (s.IndexOf(':') < 0)
                    throw new XPathException("XTDE0030", "data-type='" + s + "' is not text or number");
            }
            else
                dataType = s;
        }
        int caseOrder = 0;
        if (this.caseOrder != null && this.collation == null)
        {
            string s = this.caseOrder.Evaluate(ctx).JavaTrim();
            if ("upper-first".Equals(s))
                caseOrder = 1;
            else
                if ("lower-first".Equals(s))
                    caseOrder = -1;
                else
                    throw new XPathException("XTDE0030", "case-order='" + s + "' is not upper-first or lower-first");
        }
        if (this.stable != null)
        {
            string s = this.stable.Evaluate(ctx).JavaTrim();
            if (!XsltNames.IsXsltBooleanLexical(s))
                throw new XPathException("XTDE0030", "stable='" + s + "' is not a boolean");
        }
        string? lang = null;
        if (this.lang != null)
        {
            lang = this.lang.Evaluate(ctx).JavaTrim();
            if (!IsValidLang(lang))
                throw new XPathException("XTDE0030", "lang='" + lang + "' is not a valid language code");
        }
        string collationText = this.defaultCollation;
        if (this.collation != null)
            collationText = CollationRegistry.ResolveUri(this.collation.Evaluate(ctx).JavaTrim(), this.element.StaticBaseUri);
        else
            if (lang != null && !lang.IsEmpty)
            {
                // lang without collation: a collation for that language (XSLT 3.0
                // leaves the choice to the processor), with case-order as its
                // case-first parameter. Swedish sorts å, ä and ö after z.
                collationText = CollationRegistry.UcaUri + "?fallback=yes;lang=" + lang;
                if (caseOrder != 0)
                    collationText += ";caseFirst=" + (caseOrder > 0 ? "upper" : "lower");
                caseOrder = 0;
            }
        ICollation? collation;
        if (CollationRegistry.CodepointUri.Equals(collationText))
            collation = null;
        else
        {
            collation = CollationRegistry.GetCollation(collationText)!;
            if (collation == null)
                throw new XPathException("XTDE1035", "The collation '" + collationText + "' is not supported");
        }
        return new Settings(descending, dataType, caseOrder, collation);
    }

    /// <summary>
    /// Compute the sort key value of one item (XSLT 3.0 section 13.1.2): the
    /// select expression, or else the content evaluated in temporary output
    /// state, is atomised. An empty result is the empty key
    /// (<code>null</code>), more than one item is XTTE1020, except for an
    /// xsl:sort processed with XSLT 1.0 behaviour, whose key is then the first
    /// item. With data-type text
    /// the value becomes its string value. With data-type number the value is
    /// converted like fn:number: a numeric value becomes an xs:double, a boolean
    /// 1 or 0, a string or untyped value is cast from its trimmed value to
    /// xs:double (NaN if that fails), any other value is NaN. Without data-type an
    /// xs:untypedAtomic value becomes an xs:string and every other value is
    /// kept.
    /// </summary>
    private XdmAtomic? ComputeKey(XsltContext ctx, Settings settings)
    {
        XdmSequence value;
        if (this.select != null)
            value = this.select.Evaluate(ctx);
        else
        {
            SequenceOutput @out = new SequenceOutput();
            this.body!.Execute(Engine.WithTemporaryOutputState(ctx), @out);
            value = @out.Sequence;
        }
        XdmSequence atoms = Atomizer.Atomize(value);
        if (atoms.IsEmpty)
            return null;
        if (atoms.Count > 1 && !this.xslt10)
            throw new XPathException("XTTE1020", "A sort key evaluates to more than one item");
        XdmAtomic atom = (XdmAtomic)atoms.Get(0);
        if ("text".Equals(settings.DataType))
            return XdmAtomic.String(Atomizer.GetStringValue(atom));
        if ("number".Equals(settings.DataType))
        {
            if (atom.Type .IsNumeric)
                return XdmAtomic.Double(atom.GetAsDouble());
            // Like fn:number: a boolean is 1 or 0, a string or untyped value is cast,
            // anything else is NaN
            if (atom.Type == AtomicType.Boolean)
                return XdmAtomic.Double(atom.BooleanValue ? 1 : 0);
            if (!atom.IsStringLike || atom.Type == AtomicType.AnyUri)
                return XdmAtomic.Double(double.NaN);
            try
            {
                return AtomicCaster.CastFromString(Atomizer.GetStringValue(atom).JavaTrim(), AtomicType.Double, ctx.DynamicContext .StaticContext);
            }
            catch (XPathException)
            {
                return XdmAtomic.Double(double.NaN);
            }
        }
        if (atom.Type == AtomicType.UntypedAtomic)
            return XdmAtomic.String(atom.StringValue);
        return atom;
    }

    /// <summary>
    /// Compare two strings for case-order without a collation: first
    /// case-insensitively (lower-cased in the root locale, then by UTF-16 code
    /// units); if they are equal that way, the first position at which they
    /// differ decides: with <code>nCaseOrder</code> 1 (upper-first) the string
    /// with the upper-case character there sorts first, with -1 (lower-first)
    /// the other one. Otherwise the shorter string sorts first.
    /// </summary>
    private static int CompareCase(string a, string b, int caseOrder)
    {
        int lower = string.CompareOrdinal(a.ToLowerInvariant(), b.ToLowerInvariant());
        if (lower != 0)
            return lower;
        for (int i = 0; i < Math.Min(a.Length, b.Length); ++i)
        {
            char ca = a[i];
            char cb = b[i];
            if (ca != cb)
            {
                bool upperA = JavaCharacter.IsUpperCase(ca);
                return upperA ? -caseOrder : caseOrder;
            }
        }
        return a.Length.CompareTo(b.Length);
    }

    private static bool IsNaNImpl(XdmAtomic a)
    {
        // Optimisation: only xs:double and xs:float can be NaN; the payload type tells them apart
        // without converting an integer or decimal to double for every comparison
        object payload = a.Value;
        return (payload is double @double && double.IsNaN(@double)) ||
            (payload is float @float && double.IsNaN(@float));
    }

    /// <summary>
    /// Compare two sort key values in ascending order (XSLT 3.0 section
    /// 13.1.2): empty keys are equal to each other and less than any other
    /// value, NaN values are equal to each other and less than any other value
    /// except the empty key. With a case-order, the codepoint collation and two
    /// string-like values the strings are compared by
    /// int); everything else uses the
    /// value comparison for ordering with the collation of the key.
    /// </summary>
    private static int CompareImpl(XdmAtomic? a, XdmAtomic? b, Settings settings, XsltContext ctx)
    {
        if (a == null || b == null)
            return a == null ? b == null ? 0 : -1 : 1;
        bool naNA = IsNaNImpl(a);
        bool naNB = IsNaNImpl(b);
        if (naNA || naNB)
            return naNA ? naNB ? 0 : -1 : 1;
        if (settings.CaseOrder != 0 && settings.Collation == null && a.IsStringLike && b.IsStringLike)
            return CompareCase(a.StringValue, b.StringValue, settings.CaseOrder);
        try
        {
            return AtomicComparator.CompareForOrder(a, b, settings.Collation, ctx.DynamicContext);
        }
        catch (XPathException ex)
        {
            throw new XPathException("XTDE1030", "Sort key values are not comparable: " + ex.Description);
        }
    }

    /// <summary>
    /// A list of sort keys whose attributes (order, data-type, collation, ...)
    /// have been evaluated once, for instructions that evaluate the key values
    /// themselves: xsl:for-each-group sorts groups, xsl:merge compares merge
    /// keys. Valid for one execution of the instruction only.
    /// </summary>
    public sealed class Evaluated
    {
        private readonly List<SortKeyDef> keys;
        private readonly Settings[] settings;
        private readonly XsltContext ctx;

        internal Evaluated(List<SortKeyDef> keys, Settings[] settings, XsltContext ctx)
        {
            this.keys = keys;
            this.settings = settings;
            this.ctx = ctx;
        }

        /// <summary>Get the number of evaluated sort keys.</summary>
        public int KeyCount => this.settings.Length;

        /// <summary>Evaluate all sort keys for one item.</summary>
        public XdmAtomic[] ComputeKeys(XsltContext itemCtx)
        {
            XdmAtomic?[] ret = new XdmAtomic?[this.settings.Length];
            for (int k = 0; k < this.settings.Length; ++k)
                ret[k] = this.keys.Get(k).ComputeKey(itemCtx, this.settings[k]);
            return ret!;
        }

        /// <summary>Compare two key tuples computed with .computeKeys(XsltContext).</summary>
        public int Compare(XdmAtomic[] a, XdmAtomic[] b)
        {
            for (int k = 0; k < this.settings.Length; ++k)
            {
                int c = CompareImpl(a[k], b[k], this.settings[k], this.ctx);
                if (this.settings[k].Descending)
                    c = -c;
                if (c != 0)
                    return c;
            }
            return 0;
        }

        /// <summary>Check whether a key has the same settings in two evaluated key lists.</summary>
        public bool HasSameSettings(int key, Evaluated other)
        {
            Settings a = this.settings[key];
            Settings b = other.settings[key];
            if (a.Descending != b.Descending || a.CaseOrder != b.CaseOrder)
                return false;
            if (a.DataType == null ? b.DataType != null : !a.DataType .Equals(b.DataType))
                return false;
            string collA = a.Collation == null ? CollationRegistry.CodepointUri : a.Collation .Uri;
            string collB = b.Collation == null ? CollationRegistry.CodepointUri : b.Collation .Uri;
            return collA.Equals(collB);
        }
    }

    /// <summary>Evaluate the attributes of sort keys.</summary>
    public static Evaluated Evaluate(List<SortKeyDef> keys, XsltContext ctx)
    {
        Settings[] settings = new Settings[keys.Count];
        for (int k = 0; k < settings.Length; ++k)
            settings[k] = keys.Get(k).EvaluateSettings(ctx);
        return new Evaluated(keys, settings, ctx);
    }

    /// <summary>Sort a sequence.</summary>
    public static XdmSequence Sort(List<SortKeyDef> keys, XdmSequence seq, XsltContext ctx)
    {
        int items = seq.Count;
        if (keys.IsEmpty)
            return seq;
        int keysCount = keys.Count;
        Settings[] settings = new Settings[keysCount];
        for (int k = 0; k < keysCount; ++k)
            settings[k] = keys.Get(k).EvaluateSettings(ctx);
        if (items < 2)
            return seq;
        // The key values of item i at i * nKeys + k: one flat array, as a two-dimensional one allocates
        // an array per item
        XdmAtomic?[] values = new XdmAtomic?[items * keysCount];
        XsltContext @base = ctx.WithState(ctx.State .WithCurrentRule(null, ctx.State .CurrentMode));
        for (int i = 0; i < items; ++i)
        {
            XsltContext itemCtx = @base.WithFocus(seq.Get(i), i + 1, items);
            for (int k = 0; k < keysCount; ++k)
                values[i * keysCount + k] = keys.Get(k).ComputeKey(itemCtx, settings[k]);
        }
        // The JDK sort (stable TimSort) on boxed positions: it detects runs in the input and needs far
        // fewer calls of the expensive key comparison than CollectionSort.getSortedIndices on sorted,
        // reversed or nearly sorted input
        List<int> order = new(items);
        for (int i = 0; i < items; ++i)
            order.Add((i));
        Arith.StableSort(order, (x, y) => {
            for (int k = 0; k < keysCount; ++k)
            {
                int c = CompareImpl(values[x * keysCount + k], values[y * keysCount + k], settings[k], ctx);
                if (settings[k].Descending)
                    c = -c;
                if (c != 0)
                    return c;
            }
            return 0;
        });
        XdmSequence.Builder ret = new XdmSequence.Builder();
        foreach (var idx in order)
            ret.Add(seq.Get(idx));
        return ret.Build();
    }
}
