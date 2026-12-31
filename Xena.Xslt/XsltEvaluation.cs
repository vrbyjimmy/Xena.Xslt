// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using Xena.XPath.Context;
using Xena.XPath.Xdm;
using Xena.Xslt.Model;
using Xena.Xslt.Runtime;

namespace Xena.Xslt;

/// <summary>
/// The evaluation of standalone XPath expressions and patterns of a host
/// against one source document, using the declarations of a compiled
/// stylesheet (functions, keys, global variables and parameters). Created by
/// IXsltExecutable.createEvaluation(XsltTransformRequest); compile the
/// expressions against IXsltExecutable.createStaticContext().
///
/// Global variables, key indexes and documents loaded with
/// <code>doc()</code> are computed on first use and kept for the lifetime of
/// this object, so use one instance per source document. Not thread-safe.
/// Unlike a transformation, evaluation runs on the calling thread, so deep
/// recursion in stylesheet functions is limited by its stack.
///
/// A com.helger.phoxtrot.xpath.CompiledXPath is always evaluated with its own
/// static context. A pattern has none, so it is matched with the static
/// context of the dynamic context passed in: the ones created here carry
/// IXsltExecutable.createStaticContext(). That only matters for what is
/// looked up at run time, such as a decimal format name or a lexical QName
/// passed to a function.
/// </summary>
public sealed class XsltEvaluation
{
    private readonly Engine engine;
    private readonly StaticContext staticContext;
    private readonly IXdmItem? globalContextItem;

    /// <summary>Use IXsltExecutable.createEvaluation(XsltTransformRequest).</summary>
    public XsltEvaluation(CompiledStylesheet sheet, XsltTransformRequest request)
    {
        this.engine = new Engine(sheet, request);
        this.staticContext = sheet.CreateStaticContext();
        this.globalContextItem = XsltTransformer.InitGlobalContextItem(this.engine, new())!;
    }

    /// <summary>Get the global context item of the evaluation.</summary>
    public IXdmItem? GlobalContextItem => this.globalContextItem;

    /// <summary>
    /// Create a dynamic context for evaluating XPath expressions of the host
    /// against the stylesheet.
    /// </summary>
    public DynamicContext CreateDynamicContext()
    {
        DynamicContext ret = this.engine.CreateRootContext().DynamicContext .WithStaticContext(this.staticContext);
        if (this.globalContextItem == null)
            return ret;
        return ret.WithFocus(this.globalContextItem, 1, 1).WithCurrentItem(this.globalContextItem);
    }

    /// <summary>Get the texts of the messages produced so far.</summary>
    public List<string> Messages => this.engine.MessageTexts;
}
