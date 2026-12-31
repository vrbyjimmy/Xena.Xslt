// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using Xena.XPath;
using Xena.XPath.Context;
using Xena.XPath.Value;
using Xena.XPath.Xdm;
using Xena.Xslt.Runtime;

namespace Xena.Xslt;

/// <summary>
/// One invocation of a compiled stylesheet (XSLT 3.0 section 2.3). Exactly one
/// way of starting is used: an initial template, an initial function, or apply
/// templates to the initial match selection in the initial mode (the default
/// when nothing else is set and a source is given).
/// </summary>
public sealed class XsltTransformRequest
{
    /// <summary>
    /// The value of .setMaxSteps(long) for "no step limit": the
    /// transformation may execute any number of instructions. The nesting depth
    /// limit (.setMaxDepth(int)) and the interrupt hook still apply.
    /// </summary>
    public static readonly long UnlimitedSteps = long.MaxValue;
    /// <summary>
    /// The value of .setMaxDepth(int) for "no depth limit": templates and
    /// functions may nest as deep as the stack of the thread allows; a stack
    /// overflow still ends the transformation with XPDY0130.
    /// </summary>
    public static readonly int UnlimitedDepth = int.MaxValue;

    /// <summary>A template parameter of the initial template or initial mode.</summary>
    public sealed record TemplateParam(XdmQName Name, XdmSequence Value, bool Tunnel)
    {}

    private IXdmItem? globalContextItem;
    private XdmSequence? initialMatchSelection;
    private XdmQName? initialMode;
    private XdmQName? initialTemplate;
    private XdmQName? initialFunction;
    private readonly List<XdmSequence> functionArgs = new();
    private OrderedDictionary<XdmQName, XdmSequence> @params = new();
    private readonly List<TemplateParam> templateParams = new();
    private OrderedDictionary<string, string> outputOverrides = new();
    private string? baseOutputUri;
    private IResourceResolver? resolver;
    private System.Xml.XmlResolver? parseXmlEntityResolver;
    private DateTimeOffset? currentDateTime;
    private Func<bool>? interrupt;
    private IXsltMessageListener? messageListener;
    private IXsltTraceListener? traceListener;
    private long maxSteps;
    private int maxDepth;
    private ExecutionBudget? sharedBudget;
    private bool rawDelivery;
    private bool principalTreeOnly;
    private bool sourceStreamed;
    private string? streamedSourceUri;
    private XsltThreading threading = XsltThreading.NewThread;

    /// <summary>Create a new instance with the default settings.</summary>
    public XsltTransformRequest()
    {}

    /// <summary>Get the global context item.</summary>
    public IXdmItem? GlobalContextItem => this.globalContextItem;

    /// <summary>Set the global context item.</summary>
    public XsltTransformRequest SetGlobalContextItem(IXdmItem? item)
    {
        this.globalContextItem = item!;
        return this;
    }

    /// <summary>Get the initial match selection.</summary>
    public XdmSequence? InitialMatchSelection => this.initialMatchSelection;

    /// <summary>Set the initial match selection.</summary>
    public XsltTransformRequest SetInitialMatchSelection(XdmSequence? seq)
    {
        this.initialMatchSelection = seq;
        return this;
    }

    /// <summary>Get the initial mode.</summary>
    public XdmQName? InitialMode => this.initialMode;

    /// <summary>Set the initial mode.</summary>
    public XsltTransformRequest SetInitialMode(XdmQName? mode)
    {
        this.initialMode = mode;
        return this;
    }

    /// <summary>Get the initial named template.</summary>
    public XdmQName? InitialTemplate => this.initialTemplate;

    /// <summary>Set the initial named template.</summary>
    public XsltTransformRequest SetInitialTemplate(XdmQName? name)
    {
        this.initialTemplate = name;
        return this;
    }

    /// <summary>Get the initial function.</summary>
    public XdmQName? InitialFunction => this.initialFunction;

    /// <summary>Set the initial function (XSLT 3.0 section 2.3.5), see .getInitialFunction().</summary>
    public XsltTransformRequest SetInitialFunction(XdmQName? name)
    {
        this.initialFunction = name;
        return this;
    }

    /// <summary>Get the arguments of the initial function.</summary>
    public List<XdmSequence> FunctionArgs()
    {
        return this.functionArgs;
    }

    /// <summary>Get the stylesheet parameter values.</summary>
    public OrderedDictionary<XdmQName, XdmSequence> Params()
    {
        return this.@params;
    }

    /// <summary>Get the parameters of the initial template or mode.</summary>
    public List<TemplateParam> TemplateParams()
    {
        return this.templateParams;
    }

    /// <summary>
    /// Serialization parameters supplied by the calling application for the
    /// principal result, which override those of the output definition the
    /// principal result is serialized with (XSLT 3.0 section 26.1 lets the
    /// invocation API supply them). The keys are the attribute names of
    /// xsl:output (e.g. <code>indent</code>, <code>method</code>,
    /// <code>encoding</code>), the values their lexical form; see
    /// com.helger.phoxtrot.xslt.model.OutputDefinition.getWithOverrides(java.util.Map)
    /// for the accepted names and the form of name lists. They apply only where
    /// the principal result is serialized; secondary results and the raw
    /// result are not affected.
    /// </summary>
    public OrderedDictionary<string, string> OutputOverrides()
    {
        return this.outputOverrides;
    }

    /// <summary>Get the base output URI.</summary>
    public string? BaseOutputUri => this.baseOutputUri;

    /// <summary>Set the base output URI (XSLT 3.0 sections 25.1 and 25.3).</summary>
    public XsltTransformRequest SetBaseOutputUri(string? uri)
    {
        this.baseOutputUri = uri;
        return this;
    }

    /// <summary>Get the resolver of the transformation.</summary>
    public IResourceResolver? Resolver => this.resolver;

    /// <summary>Set the resolver for fn:doc, document(), unparsed-text etc.</summary>
    public XsltTransformRequest SetResolver(IResourceResolver? resolver)
    {
        this.resolver = resolver;
        return this;
    }

    /// <summary>Get the entity resolver of <code>fn:parse-xml</code>.</summary>
    public System.Xml.XmlResolver? ParseXmlEntityResolver => this.parseXmlEntityResolver;

    /// <summary>
    /// Set the entity resolver of <code>fn:parse-xml</code> (see
    /// com.helger.phoxtrot.xpath.context.DynamicContext.setParseXmlEntityResolver(System.Xml.XmlResolver)):
    /// the external DTD subset and external entities of a parsed string are read
    /// only through it. A nested <code>fn:transform</code> inherits it.
    /// </summary>
    public XsltTransformRequest SetParseXmlEntityResolver(System.Xml.XmlResolver? entityResolver)
    {
        this.parseXmlEntityResolver = entityResolver;
        return this;
    }

    /// <summary>Get the value of fn:current-dateTime() for the transformation.</summary>
    public DateTimeOffset? CurrentDateTime => this.currentDateTime;

    /// <summary>
    /// Set the value of fn:current-dateTime() for the transformation; its offset is also the implicit
    /// timezone.
    /// </summary>
    public XsltTransformRequest SetCurrentDateTime(DateTimeOffset? value)
    {
        this.currentDateTime = value;
        return this;
    }

    /// <summary>Get the interrupt hook.</summary>
    public Func<bool>? Interrupt => this.interrupt;

    /// <summary>
    /// Set a hook polled during evaluation (in loops and calls); when it returns <code>true</code>,
    /// the transformation ends with FOER0000.
    /// </summary>
    public XsltTransformRequest SetInterrupt(Func<bool>? interrupt)
    {
        this.interrupt = interrupt;
        return this;
    }

    /// <summary>Get the message listener.</summary>
    public IXsltMessageListener? MessageListener => this.messageListener;

    /// <summary>
    /// Set a listener for the messages (<code>xsl:message</code>, failed
    /// <code>xsl:assert</code>) and processor warnings of the transformation. It
    /// is called synchronously in the order the messages are produced, on the
    /// thread that runs the transformation (normally the large-stack worker
    /// thread, see IXsltMessageListener). The messages are still
    /// collected in XsltTransformResult.messages() and, when the
    /// transformation fails, in XsltException.getCollectedMessages().
    /// A transformation started by <code>fn:transform</code> reports its
    /// messages to the listener of its caller, unless the
    /// <code>enable-messages</code> option is false. Without a listener nothing
    /// changes.
    /// </summary>
    public XsltTransformRequest SetMessageListener(IXsltMessageListener? messageListener)
    {
        this.messageListener = messageListener;
        return this;
    }

    /// <summary>Get the trace listener.</summary>
    public IXsltTraceListener? TraceListener => this.traceListener;

    /// <summary>
    /// Set a listener that follows the execution of the transformation: its
    /// start and end, every template rule, named template and stylesheet
    /// function, and every instruction if the listener asks for it (see
    /// IXsltTraceListener for what is reported). It is called
    /// synchronously on the thread that runs the transformation, and every enter
    /// call is followed by its leave call, also when the body ends with an error.
    /// A transformation started by <code>fn:transform</code> reports to the
    /// listener of its caller. Without a listener (the default) the
    /// transformation does nothing extra.
    /// </summary>
    public XsltTransformRequest SetTraceListener(IXsltTraceListener? traceListener)
    {
        this.traceListener = traceListener;
        return this;
    }

    /// <summary>Get the step limit.</summary>
    public long MaxSteps => this.maxSteps;

    /// <summary>
    /// Set the maximum number of instructions the transformation may execute;
    /// the instruction that exceeds it fails the transformation with XPDY0130.
    /// One step is counted for each instruction of a sequence constructor that
    /// is executed (so a loop body of three instructions counts three per
    /// iteration) and for each accumulator rule applied; the XPath evaluation
    /// inside an instruction is not counted.
    /// <ul>
    /// <li>0 (the initial value) or a negative value: the default of
    /// Engine.DEFAULT_MAX_STEPS (20,000,000) instructions.</li>
    /// <li>.UNLIMITED_STEPS (Long.MAX_VALUE): no step limit. The
    /// nesting depth limit and the interrupt hook still apply, so a run that
    /// never ends can only be stopped by .setInterrupt(BooleanSupplier).</li>
    /// <li>Any other positive value: that number of instructions.</li>
    /// </ul>
    /// The limit is ignored when a shared budget is set
    /// (.setSharedBudget(ExecutionBudget)), as for a transformation run by
    /// <code>fn:transform</code>, which spends from the budget of its caller;
    /// <code>xsl:evaluate</code> also counts against the budget of the
    /// transformation it runs in.
    /// </summary>
    public XsltTransformRequest SetMaxSteps(long maxSteps)
    {
        this.maxSteps = maxSteps;
        return this;
    }

    /// <summary>Get the nesting depth limit.</summary>
    public int MaxDepth => this.maxDepth;

    /// <summary>
    /// Set the maximum nesting depth of templates and functions; the invocation
    /// that exceeds it fails the transformation with XPDY0130.
    /// <ul>
    /// <li>0 (the initial value) or a negative value: the default of
    /// Engine.DEFAULT_MAX_DEPTH (10,000) levels.</li>
    /// <li>.UNLIMITED_DEPTH (Integer.MAX_VALUE): no depth limit,
    /// only the stack of the thread (see .setThreading(EThreading)); a
    /// stack overflow is XPDY0130 as well.</li>
    /// <li>Any other positive value: that number of levels, also above the
    /// default.</li>
    /// </ul>
    /// The limit is ignored when a shared budget is set
    /// (.setSharedBudget(ExecutionBudget)).
    /// </summary>
    public XsltTransformRequest SetMaxDepth(int maxDepth)
    {
        this.maxDepth = maxDepth;
        return this;
    }

    /// <summary>Get the shared execution budget.</summary>
    public ExecutionBudget? SharedBudget => this.sharedBudget;

    /// <summary>Set the execution budget to spend from.</summary>
    public XsltTransformRequest SetSharedBudget(ExecutionBudget? budget)
    {
        this.sharedBudget = budget;
        return this;
    }

    /// <summary>Check whether the principal result is delivered raw only.</summary>
    public bool IsRawDelivery => this.rawDelivery;

    /// <summary>Set whether the principal result is delivered raw only.</summary>
    public XsltTransformRequest SetRawDelivery(bool rawDelivery)
    {
        this.rawDelivery = rawDelivery;
        return this;
    }

    /// <summary>Check whether the principal result is wanted as tree only.</summary>
    public bool IsPrincipalTreeOnly => this.principalTreeOnly;

    /// <summary>Set whether the principal result is wanted as tree only.</summary>
    public XsltTransformRequest SetPrincipalTreeOnly(bool principalTreeOnly)
    {
        this.principalTreeOnly = principalTreeOnly;
        return this;
    }

    /// <summary>Check whether the principal source is declared a streamed document.</summary>
    public bool IsSourceStreamed => this.sourceStreamed;

    /// <summary>
    /// Declare that the host supplies the principal source as a streamed document
    /// (XSLT 3.0 leaves it to the host how an input reaches the
    /// processor; the W3C test catalogue says so with
    /// <code>&lt;source streaming="true"/&gt;</code>). The source is still a
    /// complete tree: the flag selects the rules that depend on the declaration
    /// (XTDE3350 for a focus saved in a function item, section 10.3.6; global
    /// variables without context item when the initial mode is streamable). To
    /// have the source read as a stream, use
    /// .setStreamedSourceUri(String).
    /// </summary>
    public XsltTransformRequest SetSourceStreamed(bool sourceStreamed)
    {
        this.sourceStreamed = sourceStreamed;
        return this;
    }

    /// <summary>Get the URI of the principal source to read as a stream.</summary>
    public string? StreamedSourceUri => this.streamedSourceUri;

    /// <summary>
    /// Supply the principal source as a document to be read as a stream: it is
    /// the initial match selection of the initial mode. The document is opened
    /// with the resolver of this request
    /// (java.util.function.Predicate)).
    ///
    /// When the stylesheet claims streaming, the initial mode is declared
    /// streamable and proven guaranteed streamable, and the template rule for the
    /// document node has the shape the dispatcher runs, the document is read one
    /// record at a time and the global context item is only what
    /// .setGlobalContextItem(IXdmItem) supplies (XSLT 3.0 section 2.3:
    /// the two are independent; a streamed document cannot be the context of
    /// global variables). Otherwise the document is read in full
    /// (com.helger.phoxtrot.xpath.context.IResourceResolver.resolveDocument(com.helger.phoxtrot.xpath.context.ResourceUri));
    /// when the initial mode is not streamable it is then also the global context
    /// item if none is supplied, as for a document passed to
    /// .setGlobalContextItem(IXdmItem).
    /// </summary>
    public XsltTransformRequest SetStreamedSourceUri(string? absoluteUri)
    {
        this.streamedSourceUri = absoluteUri;
        return this;
    }

    /// <summary>Get the threading mode of the transformation.</summary>
    public XsltThreading Threading => this.threading;

    /// <summary>
    /// Choose the thread the transformation runs on (see
    /// EThreading): a new thread with a large stack per call (the
    /// default), a thread of a shared pool, which saves the thread start of
    /// many small transformations, or the calling thread, which saves the
    /// thread change as well but must have a stack deep enough for the template
    /// and function nesting the input causes (otherwise XPDY0130 earlier than
    /// .setMaxDepth(int) says).
    /// </summary>
    public XsltTransformRequest SetThreading(XsltThreading threading)
    {
        ValueEnforcer.NotNull(threading, "Threading");
        this.threading = threading;
        return this;
    }
}
