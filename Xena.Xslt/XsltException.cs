// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using Xena.XPath;
using Xena.XPath.Xdm;
using Xena.Xslt.Tree;

namespace Xena.Xslt;

/// <summary>
/// A static or dynamic XSLT error with its W3C error code (e.g. XTSE0010,
/// XTDE0640) and, where known, the stylesheet location of the instruction it
/// was raised in. An error that ends a transformation also carries the
/// messages the transformation produced until then
/// (<c>GetCollectedMessages</c>), and an error raised in the body of an
/// <code>xsl:function</code> names that function (<c>GetFunctionFrame</c>).
/// </summary>
public class XsltException : XPathException
{
    /// <summary>
    /// The <code>xsl:function</code> an error was raised in: its name, arity and
    /// the location of its declaration.
    /// </summary>
    public sealed record FunctionFrameInfo(XdmQName Name, int Arity, string? ModuleUri, int Line, int Column)
    {}

    /// <summary>The URI of the stylesheet module of the error, or <code>null</code>.</summary>
    private readonly string? moduleUri;
    /// <summary>The 1-based line of the error, 0 if unknown.</summary>
    private readonly int line;
    /// <summary>The 1-based column of the error, 0 if unknown.</summary>
    private readonly int column;
    /// <summary>The messages the transformation produced before it failed with this error.</summary>
    private readonly List<XsltMessage> collectedMessages = new();
    /// <summary>The innermost xsl:function the error was raised in, set once.</summary>
    private FunctionFrameInfo? functionFrame;

    /// <summary>Create an error with an explicit location.</summary>
    public XsltException(string code, string message, string? moduleUri, int line, int column)
        : base(code, message)
    {
        this.moduleUri = moduleUri;
        this.line = line;
        this.column = column;
    }

    /// <summary>
    /// Wrap an XPath error with the stylesheet location of the instruction it was
    /// raised in. Error code (as QName), description and error object are kept,
    /// and so are the collected messages and the function frame of an
    /// XsltException.
    /// </summary>
    public XsltException(XPathException cause, string? moduleUri, int line, int column)
        : base(cause.CodeName, cause.Description, cause.ErrorObject, cause)
    {
        this.moduleUri = moduleUri!;
        this.line = line;
        this.column = column;
        if (cause is XsltException xCause)
        {
            this.collectedMessages.AddAll(xCause.collectedMessages);
            this.functionFrame = xCause.functionFrame;
        }
    }

    /// <summary>Create an error with an explicit location and a cause.</summary>
    public XsltException(string code, string message, string? moduleUri, int line, int column, Exception? cause)
        : base(code, message, cause)
    {
        this.moduleUri = moduleUri!;
        this.line = line;
        this.column = column;
    }

    /// <summary>Create an error located at a stylesheet node, caused by another error.</summary>
    internal static XsltException At(AbstractXslNode? node, string code, string message, Exception? cause)
    {
        if (node == null)
            return new XsltException(code, message, null, 0, 0, cause);
        return new XsltException(code, message, node.Module.Uri, node.Line, node.Column, cause);
    }

    /// <summary>Create an error located at a stylesheet node.</summary>
    internal static XsltException At(AbstractXslNode? node, string code, string message)
    {
        if (node == null)
            return new XsltException(code, message, null, 0, 0);
        return new XsltException(code, message, node.Module.Uri, node.Line, node.Column);
    }

    /// <summary>
    /// Attach a stylesheet location to an error unless it already has one. An
    /// error without location (an XPath error, or an XsltException that is not
    /// located) is wrapped in a new XsltException that keeps its code,
    /// description and error object and has it as cause.
    /// </summary>
    /// <summary>
    /// Whether <c>Locate</c> would add a location: the filter of the catch blocks that locate an error, so that an error
    /// already located passes the outer ones without being caught and thrown again (each throw from a catch block runs
    /// on top of the stack of the first one: a deep recursion would overflow it).
    /// </summary>
    internal static bool NeedsLocation(XPathException ex, AbstractXslNode? node)
    {
        return node != null && !(ex is XsltException xEx && xEx.IsLocated);
    }

    internal static XPathException Locate(XPathException ex, AbstractXslNode? node)
    {
        if (node == null || (ex is XsltException xEx && xEx.IsLocated))
            return ex;
        return new XsltException(ex, node.Module.Uri, node.Line, node.Column);
    }

    /// <summary>Check whether the error has a stylesheet location.</summary>
    public bool IsLocated => this.line > 0 || this.moduleUri != null;

    /// <summary>Get the URI of the stylesheet module of the error.</summary>
    public string? ModuleUri => this.moduleUri;

    /// <summary>Get the line of the error.</summary>
    public int Line => this.line;

    /// <summary>Get the column of the error.</summary>
    public int Column => this.column;

    /// <summary>Get the messages produced before the error.</summary>
    public List<XsltMessage> CollectedMessages => this.collectedMessages.Clone;

    /// <summary>Get the stylesheet function the error was raised in.</summary>
    public FunctionFrameInfo? FunctionFrame => this.functionFrame;

    /// <summary>
    /// Attach the <code>xsl:function</code> whose body raised an error, unless
    /// an inner function is already attached. A plain XPathException is
    /// wrapped in an unlocated XsltException (code, description, error
    /// object and cause kept), so that the calling instruction still adds its
    /// location. Called by the engine; not meant to be called by users.
    /// </summary>
    internal static bool NeedsFunctionFrame(XPathException ex)
    {
        return !(ex is XsltException xEx && xEx.functionFrame != null);
    }

    /// <summary>Attach the function frame (see above): <c>NeedsFunctionFrame</c> filters the catch blocks that call it.</summary>
    internal static XsltException WithFunctionFrame(XPathException ex, FunctionFrameInfo frame)
    {
        XsltException ret = ex is XsltException xEx ? xEx : new XsltException(ex, null, 0, 0);
        if (ret.functionFrame == null)
            ret.functionFrame = frame;
        return ret;
    }

    /// <summary>
    /// Add the messages of the transformation this error ends, in front of those
    /// already attached (by a nested transformation the error comes from).
    /// Called by the engine when the error leaves a transformation; not meant
    /// to be called by users.
    /// </summary>
    internal void InternalAddOuterMessages(List<XsltMessage> messages)
    {
        this.collectedMessages.InsertRange(0, messages);
    }
}
