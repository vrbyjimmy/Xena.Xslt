// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using Xena.XPath;
using Xena.Xslt;
using Xena.Xslt.Tree;

namespace Xena.Xslt.Runtime;

/// <summary>
/// A dynamic error raised while a lazily bound local variable was evaluated. It
/// carries the error code, description, value and location of the original
/// error (its cause), plus the xsl:try scope the variable was declared in (see
/// TryScope).
/// </summary>
internal sealed class LazyVariableException : XsltException
{
    [NonSerialized] private readonly TryScope scope;

    private LazyVariableException(XsltException located, TryScope? scope)
        : base(located, located.ModuleUri, located.Line, located.Column)
    {
        this.scope = scope!;
    }

    /// <summary>
    /// Create the error of a lazily evaluated variable, located at the variable
    /// if the error has no location of its own.
    /// </summary>
    public static LazyVariableException Of(XPathException ex, AbstractXslNode? variable, TryScope? scope)
    {
        XPathException located = XsltException.Locate(ex, variable);
        if (located is XsltException xEx)
            return new LazyVariableException(xEx, scope);
        return new LazyVariableException(new XsltException(located, null, 0, 0), scope);
    }


    internal TryScope? Scope => this.scope;

    /// <summary>
    /// Whether <c>Of</c> would make a new error: not for an error of a variable of the same scope already located, which
    /// passes the catch blocks of the outer variables by this filter (a throw from each would overflow the stack of a deep
    /// recursion).
    /// </summary>
    internal static bool NeedsWrap(XPathException ex, AbstractXslNode? variable, TryScope? scope)
    {
        return !(ex is LazyVariableException lazy && ReferenceEquals(lazy.scope, scope) && (lazy.IsLocated || variable == null));
    }
}
