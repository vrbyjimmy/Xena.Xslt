// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using Xena.XPath;

namespace Xena.Xslt.Runtime;

/// <summary>
/// The xsl:try evaluations a piece of code runs inside, innermost first: one
/// object per evaluation of an xsl:try body, linked to the enclosing one. A
/// lazily evaluated local variable remembers the scope it was declared in, so
/// that an xsl:try catches its errors only if the variable was declared inside
/// it (XSLT 3.0 section 8.3: the errors caught "do not include errors that
/// occur while evaluating references to variables whose declaration and
/// initialization is outside the xsl:try").
/// </summary>
internal sealed class TryScope
{
    /// <summary>The innermost xsl:try evaluation, kept in template and function calls.</summary>
    public static readonly XsltStateKey<TryScope> Key = new("try-scope", XsltStateScope.Kept);

    private readonly TryScope? parent;

    private TryScope(TryScope? parent)
    {
        this.parent = parent;
    }

    /// <summary>Enter the body of an xsl:try instruction.</summary>
    public static XsltContext Enter(XsltContext ctx)
    {
        return ctx.With(Key, new TryScope(ctx.Get(Key)));
    }

    private bool Contains(TryScope? declared)
    {
        for (TryScope? cur = declared; cur != null; cur = cur.parent)
            if (cur == this)
                return true;
        return false;
    }

    /// <summary>Check whether an error must not be caught by the innermost xsl:try.</summary>
    public static bool IsDeclaredOutside(XsltContext ctx, XPathException ex)
    {
        TryScope @this = ctx.Get(Key);
        for (Exception? cur = ex; cur != null; cur = cur.InnerException)
            if (cur is LazyVariableException lazy && (@this == null || !@this.Contains(lazy.Scope)))
                return true;
        return false;
    }
}
