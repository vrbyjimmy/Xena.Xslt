// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using System.Runtime.ExceptionServices;
using System.Xml;
using Xena.XPath;
using Xena.XPath.Context;
using Xena.XPath.Eval;
using Xena.XPath.Serialize;
using Xena.XPath.Value;
using Xena.XPath.Xdm;
using Xena.Xslt;
using Xena.Xslt.Compile;
using Xena.Xslt.Ext.Accumulator;
using Xena.Xslt.Model;
using Xena.Xslt.Pkg;
using Xena.Xslt.Streaming;
using Xena.Xslt.Tree;

namespace Xena.Xslt.Runtime;

/// <summary>
/// Runs one transformation (XSLT 3.0 section 2.3): sets up the engine, invokes
/// the initial function, initial template or initial? mode, builds the
/// principal result tree and serializes it.
///
/// The principal result can be written to a writer or output stream instead of
/// being returned as a string. Where the output definition allows it, it is
/// then also written while it is built (ResultDrain): the stylesheet is
/// not schema-aware, the method is stated by the unnamed xsl:output, no
/// xsl:result-document could redirect the principal output, a tree is built,
/// and the serialization parameters do not need content not seen yet
/// (<c>XdmIncrementalSerializer.IsSupported</c>).
/// Otherwise the tree is built in full and then written, with the same
/// characters as the returned string.
///
/// The principal result tree can also be passed to an XmlWriter. It is
/// then passed on while it is built under the same conditions, except that the
/// method and the serialization parameters do not matter (only that a tree is
/// built); otherwise the tree is built in full and then passed on. The events
/// are the same either way.
/// </summary>
internal sealed class XsltTransformer
{
    private static readonly XdmQName InitialTemplate = new XdmQName(XsltNames.NsXsl, "initial-template");
    private const string NsXhtml = "http://www.w3.org/1999/xhtml";

    private readonly CompiledStylesheet sheet;
    private readonly XsltTransformRequest request;
    // The XML writer of a run started by RunTo(XmlWriter)
    private XmlWriter? xmlTarget;
    // The drain of the current run, if its result is written while it is built
    private ResultDrain? drain;
    // The engine of the current run, for the messages of a failed run
    private Engine? engine;

    // The reader of a streamed principal source while a run uses it
    private XdmStreamReader? openReader;

    /// <summary>
    /// Prepare one run; nothing happens before <c>Run</c> or a
    /// <code>runTo</code> method is called.
    /// </summary>
    public XsltTransformer(CompiledStylesheet sheet, XsltTransformRequest request)
    {
        this.sheet = sheet;
        this.request = request;
    }


    private static List<ParamValue> GetTemplateParams(XsltTransformRequest request)
    {
        List<ParamValue> ret = new();
        foreach (var param in request.TemplateParams())
            ret.Add(new ParamValue(param.Name, param.Value, param.Tunnel));
        return ret;
    }

    /// <summary>
    /// In an xsl:package only public or final named templates can be the initial
    /// template.
    /// </summary>
    private bool IsPublic(Template template)
    {
        if (!this.sheet.IsPackage)
            return true;
        // A template of a used package is an entry point only if the principal
        // package accepted it explicitly
        if (this.sheet.IsMultiPackage &&
            !this.sheet.Packages!.IsInPrincipal(template.Element) &&
            !this.sheet.Packages.IsAcceptedExplicitly(PackageComponent.GetSymbolicName("template", template.Name, 0)))
            return false;
        // An explicit name in xsl:expose takes precedence over the declared
        // visibility (XSLT 3.0 section 3.5.3.1)
        if (this.sheet.PrivateTemplates().Contains(template.Name!))
            return false;
        string? vis = template.Element.GetAttr("visibility");
        if (vis != null)
            return "public".Equals(vis.JavaTrim()) || "final".Equals(vis.JavaTrim());
        return this.sheet.ExposedTemplates().Contains(null!) || this.sheet.ExposedTemplates().Contains(template.Name!);
    }

    /// <summary>
    /// The output method when no xsl:output states one, decided from the result
    /// tree: the first element child of the document node decides if no text
    /// node with non-whitespace content comes before it (XSLT 3.0 section 26.1).
    /// The local name "html" in any case gives the html method in no namespace,
    /// the lower-case "html" in the XHTML namespace gives the xhtml method,
    /// unless the tree is the implicit principal result of a stylesheet whose
    /// principal module has an outermost element with effective version 1.0
    /// (any value below 2.0, see <c>XslElement.IsXslt10Version</c>), which
    /// gives xml; everything else (another element, a non-whitespace text
    /// before it, no element at all, no tree) gives xml.
    /// </summary>
    private static string DetectMethod(IXdmNode? tree, bool xhtmlAllowed)
    {
        if (tree != null)
            for (int i = 0; i < tree.ChildCount; ++i)
            {
                IXdmNode child = tree.GetChildAtIndex(i);
                if (child.IsElement)
                {
                    XdmQName? name = child.Name;
                    if (!name!.HasNamespace && "html".Equals(name.LocalName.ToLowerInvariant()))
                        return SerializationParams.MethodHtml;
                    if (NsXhtml.Equals(name.NamespaceUri) && "html".Equals(name.LocalName) && xhtmlAllowed)
                        return SerializationParams.MethodXhtml;
                    return SerializationParams.MethodXml;
                }
                if (child.IsText && !XsltNames.IsWhitespaceOnly(child.Value))
                    return SerializationParams.MethodXml;
            }
        return SerializationParams.MethodXml;
    }

    /// <summary>
    /// Walks the ancestor path of the node from the root down: an attribute is
    /// found by its name, a namespace node by its prefix, a child by counting
    /// the kept children before it.
    /// </summary>
    private static IXdmNode? MapToStripped(IXdmNode root, IXdmNode strippedRoot, IXdmNode node)
    {
        List<IXdmNode> path = new();
        for (IXdmNode? cur = node; cur != null && cur != root; cur = cur.Parent)
            path.Add(cur);
        IXdmNode orig = root;
        IXdmNode copy = strippedRoot;
        for (int level = path.Count - 1; level >= 0; --level)
        {
            IXdmNode wanted = path.Get(level);
            IXdmNode? found = null;
            if (wanted.IsAttribute)
                found = copy.GetAttribute(wanted.Name!.NamespaceUri, wanted.Name.LocalName)!;
            else
                if (wanted.Kind == XdmNodeKind.Namespace)
                {
                    foreach (var ns in copy.GetNamespaceNodes())
                        if (Equals(ns.Name, wanted.Name))
                            found = ns;
                }
                else
                {
                    int copyIdx = 0;
                    for (int i = 0; i < orig.ChildCount; ++i)
                    {
                        IXdmNode child = orig.GetChildAtIndex(i);
                        bool kept = !child.IsText ||
                            (copyIdx < copy.ChildCount && copy.GetChildAtIndex(copyIdx).IsText);
                        if (child == wanted)
                        {
                            if (kept && copyIdx < copy.ChildCount)
                                found = copy.GetChildAtIndex(copyIdx);
                            break;
                        }
                        if (kept)
                            copyIdx++;
                    }
                }
            if (found == null)
                return null;
            orig = wanted;
            copy = found;
        }
        return copy;
    }

    /// <summary>
    /// Map a node to its counterpart in the whitespace-stripped copy of its tree
    /// (xsl:strip-space). Only trees rooted at a document node are stripped; the
    /// stripped copy of each root is made once by
    /// <c>Engine.StripWhitespace</c> and cached in the map. If
    /// stripping leaves the tree unchanged (the same root is returned), the node
    /// itself is used.
    /// </summary>
    private static IXdmNode? ToStripped(Engine engine, Dictionary<IXdmNode, IXdmNode> strippedRoots, IXdmNode node)
    {
        IXdmNode root = node.Root;
        if (!root.IsDocument)
            return node;
        IXdmNode stripped = strippedRoots.ComputeIfAbsent(root, engine.StripWhitespace);
        if (stripped == root)
            return node;
        return MapToStripped(root, stripped, node);
    }

    /// <summary>
    /// Set up the global context item of a new engine as a transformation does:
    /// whitespace stripping of its tree, the checks of xsl:global-context-item,
    /// the registration as source document and the check of the global
    /// parameters.
    /// </summary>
    private static IXdmItem? InitGlobalContextItemImpl(Engine engine, Dictionary<IXdmNode, IXdmNode> strippedRoots, IXdmItem? suppliedItem)
    {
        // Whitespace stripping applies to the trees of the global context item
        // and of the initial match selection; a node that is stripped itself is
        // gone (strip-space-023, mode-1802)
        IXdmItem? globalItem = suppliedItem;
        if (globalItem is IXdmNode node)
            globalItem = ToStripped(engine, strippedRoots, node)!;
        CompiledStylesheet.GlobalContextItemDecl? gci = engine.Stylesheet.GlobalContextItem;
        if (gci != null)
        {
            if ("required".Equals(gci.Use) && globalItem == null)
                throw new XsltException("XTDE3086", "The stylesheet requires a global context item", null, 0, 0);
            if ("absent".Equals(gci.Use))
                globalItem = null;
            if (globalItem != null && gci.As != null && !SequenceTypeMatcher.Matches(XdmSequence.Of(globalItem), gci.As))
                throw new XsltException("XTTE0590", "The global context item does not match the declared type", null, 0, 0);
        }
        engine.SetGlobalContextItem(globalItem);
        if (globalItem is IXdmNode globalNode)
            engine.RegisterSourceDocument(globalNode);
        engine.CheckGlobalParams();
        return globalItem;
    }

    /// <summary>
    /// Set up the global context item of a new engine from the global context
    /// item of its request, as <c>Run</c>
    /// does for a transformation: stripping, the xsl:global-context-item checks,
    /// registration as source document and the check of the global parameters.
    /// This is the start-up shared with hosts that evaluate their own XPath
    /// against a stylesheet (<code>IXsltExecutable.createEvaluation</code>).
    /// </summary>
    public static IXdmItem? InitGlobalContextItem(Engine engine, Dictionary<IXdmNode, IXdmNode> strippedRoots)
    {
        return InitGlobalContextItemImpl(engine, strippedRoots, engine.Request.GlobalContextItem);
    }


    private XdmQName GetInitialModeName()
    {
        XdmQName? modeName = this.request.InitialMode;
        if (modeName != null && !modeName.HasNamespace && "#unnamed".Equals(modeName.LocalName))
            return Mode.Unnamed;
        if (modeName == null || (!modeName.HasNamespace && "#default".Equals(modeName.LocalName)))
            return this.sheet.DefaultModeName;
        return modeName;
    }

    /// <summary>
    /// Resolve the initial mode of the request (XSLT 3.0 section 2.3.3). A mode
    /// requested explicitly (any name but <code>#default</code>) that is neither
    /// the unnamed mode nor the default mode must be declared, by xsl:mode or by
    /// a template rule naming it (mode="#all" does not count), and must be
    /// public: not made private by xsl:expose, not declared private or abstract,
    /// and in a package a declared mode without visibility must be exposed.
    /// </summary>
    private Mode ResolveInitialMode()
    {
        XdmQName modeName = GetInitialModeName();
        XdmQName? requested = this.request.InitialMode;
        bool explicitMode = requested != null &&
            !(!requested.HasNamespace && "#default".Equals(requested.LocalName));
        Mode mode = this.sheet.GetMode(modeName)!;
        if (mode == null)
            throw new XsltException("XTDE0045", "The initial mode " + modeName.EQName + " does not exist", null, 0, 0);
        // A named initial mode must be declared, by xsl:mode or by the mode
        // attribute of a template rule (not mode="#all", WG bug 3690); a
        // reference from xsl:apply-templates only does not count
        if (explicitMode &&
            !mode.IsUnnamed &&
            !modeName.Equals(this.sheet.DefaultModeName) &&
            mode.Declaration == null &&
            mode.Rules().ContainsNone(x => !x.Template.IsAllModes))
            throw new XsltException("XTDE0045", "The initial mode " + modeName.EQName + " is not declared", null, 0, 0);
        string? vis = mode.Visibility;
        if (explicitMode &&
            !mode.IsUnnamed &&
            !modeName.Equals(this.sheet.DefaultModeName) &&
            (this.sheet.PrivateModes().Contains(modeName) ||
            "private".Equals(vis) ||
            "abstract".Equals(vis) ||
            (vis == null &&
            this.sheet.IsPackage &&
            mode.Declaration != null &&
            !this.sheet.ExposedModes().Contains(modeName))))
            throw new XsltException("XTDE0045", "The initial mode " + modeName.EQName + " is not public", null, 0, 0);
        return mode;
    }


    private static IXdmNode ReadSource(Engine engine, string uri)
    {
        IXdmNode? ret = engine.GetDocument(engine.CreateRootContext(), ResourceUri.Of(uri));
        if (ret == null)
            throw new XPathException("FODC0002", "The source '" + uri + "' identifies no node");
        return ret;
    }

    /// <summary>
    /// Read the rest of a streamed source into a complete tree and dispose the
    /// reader in any case.
    /// </summary>
    /// <exception cref="XPathException">FODC0002 if the source cannot be parsed.</exception>
    private static IXdmNode ReadAll(XdmStreamReader reader)
    {
        try
        {
            return reader.ReadAll();
        }
        catch (Exception ex) when (ex is XmlException or IOException)
        {
            throw new XPathException("FODC0002", "The source cannot be read: " + ex.Message);
        }
        finally
        {
            reader.Dispose();
        }
    }

    /// <summary>
    /// Plan a streamed run of the principal source: find the template rule of
    /// the mode for the (still empty) document node and, in its body, the one
    /// consuming instruction (StreamPlanner.FindConsumer) that
    /// StreamConsumer can execute. Returns <c>null</c> if the template rule for the
    /// document node does not have the shape the dispatcher runs (the reader is still
    /// open and nothing was read).
    /// </summary>
    private StreamedRun? PlanStreamedRun(Engine engine, Mode mode, XdmStreamReader reader)
    {
        XsltContext ctx = engine.CreateRootContext();
        TemplateRule? rule = engine.FindRule(mode, reader.Document, ctx.WithState(ctx.State.WithCurrentRule(null, mode)));
        if (rule == null)
            return null;
        XslElement? consumer = StreamPlanner.FindConsumer(rule.Template.Element, this.sheet.StreamVerdicts);
        if (consumer == null || !StreamConsumer.IsConsumer(this.sheet, consumer))
            return null;
        return new StreamedRun(reader, consumer);
    }

    /// <summary>
    /// Apply the templates of the initial mode to the streamed document node:
    /// the run is made active on the engine, the streamed accumulators are
    /// started, and the template rule executes, during which the consumer reads
    /// the stream. Afterwards the run is deactivated and the reader disposed, also
    /// on error.
    /// </summary>
    /// <exception cref="InvalidOperationException">The planned consumer was never reached (the planner and the execution disagree).</exception>
    private void ApplyStreamed(Engine engine, StreamedRun run, XsltContext ctx, Mode mode, IXsltOutput @out)
    {
        run.Push(engine);
        try
        {
            run.SetAccumulators(AccumulatorExtension.StartStreamed(ctx, run.Reader.Document, mode));
            engine.ApplyTemplates(ctx.WithState(ctx.State.WithCurrentRule(null, mode)), XdmSequence.Of(run.Reader.Document), mode, GetTemplateParams(this.request), @out);
            if (!run.IsDriven)
                throw new InvalidOperationException("The consumer of the streamed source was not executed");
        }
        finally
        {
            run.Pop(engine);
            run.Reader.Dispose();
        }
    }

    private OutputDefinition WithOverridesImpl(OutputDefinition outputDef)
    {
        try
        {
            return outputDef.GetWithOverrides(this.request.OutputOverrides());
        }
        catch (ArgumentException ex)
        {
            throw new XsltException("SEPM0016", "Invalid serialization parameter supplied by the API: " + ex.Message, null, 0, 0);
        }
    }


    private SerializationParams CreateSerializationParamsImpl(OutputDefinition outputDef, string method)
    {
        SerializationParams ret = outputDef.CreateSerializationParams(method);
        foreach (var customizer in XsltExtensionRegistry.Instance.AllOutputCustomizers)
            customizer(this.sheet, outputDef, ret);
        return ret;
    }

    private static bool HasItemSeparator(OutputDefinition outputDef)
    {
        return outputDef.GetValue("item-separator") != null && !"#absent".Equals(outputDef.GetValue("item-separator"));
    }

    /// <summary>
    /// Create the drain for a target when the principal result can be written
    /// while it is built: not schema-aware, a method stated by the unnamed
    /// output definition that builds a tree, no item-separator, no
    /// xsl:result-document anywhere, and parameters the incremental serialiser
    /// supports. Invalid serialisation parameters also mean no? drain, so that
    /// the error is raised by the serialisation after the run as usual. On
    /// success the target is opened with the parameters.
    /// </summary>
    private ResultDrain? CreateDrain(ResultTarget target)
    {
        // Schema-aware: validation may change or check a tree after it was built
        if (this.sheet.IsSchemaAware)
            return null;
        OutputDefinition outputDef = WithOverridesImpl(this.sheet.Output);
        string? method = outputDef.Method;
        // The method must be known before the first character is written
        if (method == null || !outputDef.IsBuildTree(method) || HasItemSeparator(outputDef) || this.sheet.HasResultDocument)
            return null;
        SerializationParams @params = CreateSerializationParamsImpl(outputDef, method);
        if (!XdmIncrementalSerializer.IsSupported(@params))
            return null;
        try
        {
            SerializationChecks.Check(@params, null);
            XdmIncrementalSerializer.CheckParams(@params);
        }
        catch (XPathException)
        {
            // Raised by the serialization after the run, as without a drain
            return null;
        }
        return ResultDrain.CreateSerializing(@params, target.Open(@params));
    }

    /// <summary>
    /// Create the drain for an XmlWriter when the principal result tree can be
    /// passed on while it is built: not schema-aware, no xsl:result-document
    /// anywhere and an output definition that builds a tree (for the xml method
    /// if it states none). Unlike ._createDrain(ResultTarget) neither the
    /// method nor the serialization parameters matter: no serialization happens.
    /// </summary>
    private ResultDrain? CreateXmlWriterDrain()
    {
        // Schema-aware: validation may change or check a tree after it was built
        if (this.sheet.IsSchemaAware || this.sheet.HasResultDocument)
            return null;
        OutputDefinition outputDef = WithOverridesImpl(this.sheet.Output);
        string? method = outputDef.Method;
        if (!outputDef.IsBuildTree(method != null ? method : SerializationParams.MethodXml))
            return null;
        return ResultDrain.CreateXmlWriter(this.xmlTarget!, this.request.BaseOutputUri);
    }

    /// <summary>
    /// One complete run on the current thread (XSLT 3.0 section 2.3).
    /// <ol>
    /// <li>For a principal source given as a stream URI and an initial mode
    /// whose streamability and accumulators allow it, the source is read as a
    /// stream; otherwise it is read in full and also serves as global context
    /// item unless one is supplied. A source declared streamed for a streamable
    /// initial mode makes global variables run without focus.</li>
    /// <li>The global context item is set up, the initial match selection is
    /// mapped to the stripped trees (stripped nodes are dropped) and defaults to
    /// the principal source.</li>
    /// <li>The principal output is a ResultDrain when the target allows
    /// it, otherwise a buffer.</li>
    /// <li>Invocation: an initial function (public or final, the arguments
    /// converted to the declared types, XTDE0041 if there is none), else an
    /// initial named template (it must exist and be public, XTDE0040), else
    /// apply-templates of the initial mode to the initial match selection
    /// (falling back to the global context item); without any selection
    /// xsl:initial-template is called (XTDE0040 if it is absent or not public;
    /// XTDE0044 if an initial mode was requested).</li>
    /// <li>Post-processing: with a drain only the rest is written. Otherwise
    /// XTDE1490 if content followed an xsl:result-document that wrote the
    /// principal result; the output definition of that xsl:result-document or
    /// the unnamed one applies; unless the request asks for the raw result only
    /// (and there is no target), a result tree is built if build-tree allows
    /// (SENR0001 for attributes, namespaces, maps and functions at the top
    /// level); the method comes from the definition or
    /// boolean); and the tree (or the raw sequence, with
    /// an item-separator or without a tree) is serialised to the target or a
    /// string.</li>
    /// </ol>
    /// </summary>
    private XsltTransformResult RunImpl(ResultTarget? target)
    {
        try
        {
            return RunCore(target);
        }
        finally
        {
            this.openReader?.Dispose();
            this.openReader = null;
        }
    }

    /// <summary>The run of <see cref="RunImpl"/>, which closes the stream of the principal source it may leave open.</summary>
    private XsltTransformResult RunCore(ResultTarget? target)
    {
        Engine engine = new Engine(this.sheet, this.request);
        this.engine = engine;
        Dictionary<IXdmNode, IXdmNode> strippedRoots = new();
        // A principal source to read as a stream: the initial match selection
        string? streamedUri = this.request.StreamedSourceUri;
        bool initialMode = this.request.InitialFunction == null && this.request.InitialTemplate == null;
        var verdicts = this.sheet.StreamVerdicts;
        Mode? streamableMode = null;
        // Only when the source is the initial match selection: a supplied selection is applied as it is
        if (streamedUri != null && initialMode && verdicts != null && this.request.InitialMatchSelection == null)
        {
            Mode candidate = ResolveInitialMode();
            if (verdicts.IsModeStreamable(candidate.Name) && AccumulatorExtension.IsStreamable(this.sheet, candidate))
                streamableMode = candidate;
        }
        // A principal source declared streamed for a streamable initial mode gives
        // global variables no context item
        if (initialMode && verdicts != null && (this.request.IsSourceStreamed || (streamedUri != null && this.request.InitialMatchSelection == null)))
        {
            Mode? declared = this.sheet.GetMode(GetInitialModeName());
            if (declared != null && declared.IsStreamable)
                engine.SetGlobalVariablesWithoutFocus(true);
        }
        IXdmNode? streamedSource = null;
        IXdmItem? globalItem;
        if (streamedUri != null && streamableMode == null)
        {
            // Read in full, and the global context item unless one is supplied
            streamedSource = ReadSource(engine, streamedUri);
            IXdmItem? supplied = this.request.GlobalContextItem;
            globalItem = InitGlobalContextItemImpl(engine, strippedRoots, supplied != null ? supplied : streamedSource);
        }
        else
            globalItem = InitGlobalContextItem(engine, strippedRoots)!;
        StreamedRun? streamedRun = null;
        if (streamableMode != null)
        {
            XdmStreamReader? reader = engine.OpenStreamedDocument(ResourceUri.Of(streamedUri!));
            if (reader == null)
                streamedSource = ReadSource(engine, streamedUri!);
            else
            {
                // Disposed at the end of the run, also when it fails before the source is read
                this.openReader = reader;
                streamedRun = PlanStreamedRun(engine, streamableMode, reader);
                streamedSource = streamedRun != null ? reader.Document : ReadAll(reader);
            }
        }
        XdmSequence? matchSelection = this.request.InitialMatchSelection;
        if (matchSelection != null)
        {
            XdmSequence.Builder @new = new XdmSequence.Builder();
            foreach (var item in matchSelection)
            {
                IXdmItem? mapped = item is IXdmNode node ? ToStripped(engine, strippedRoots, node) : item;
                if (mapped != null)
                    @new.Add(mapped);
            }
            matchSelection = @new.Build();
        }
        if (matchSelection == null && streamedSource != null)
        {
            matchSelection = XdmSequence.Of(streamedSource);
            // The initial match tree of an initial mode, also when it is no global context item
            if (initialMode)
                engine.SetStreamedPrincipalSource(streamedSource);
        }

        XsltContext ctx = engine.CreateRootContext();
        if (globalItem != null)
            ctx = ctx.WithFocus(globalItem, 1, 1);
        if (target != null)
            this.drain = CreateDrain(target);
        else
            this.drain = this.xmlTarget != null ? CreateXmlWriterDrain() : null!;
        BufferedOutput? buffer = this.drain == null ? new BufferedOutput() : null;
        IXsltOutput? principal = this.drain != null ? drain.Output : buffer;
        engine.SetPrincipalOutput(principal);
        if (this.request.InitialFunction != null)
        {
            XdmQName name = this.request.InitialFunction;
            int arity = this.request.FunctionArgs().Count;
            UserFunction? func = null;
            foreach (var cand in this.sheet.GetFunctionsByName(name))
                if (cand.Arity == arity)
                {
                    string? vis = cand.Visibility;
                    // The default visibility of a function is private
                    if ("public".Equals(vis) || "final".Equals(vis))
                        func = cand;
                }
            if (func == null)
                throw new XsltException("XTDE0041", "There is no public function " + name.EQName + "#" + arity, null, 0, 0);
            List<XdmSequence> args = new();
            var def = this.sheet.FunctionLibrary.GetFunction(name, arity);
            for (int i = 0; i < arity; ++i)
                args.Add(SequenceTypeMatcher.Convert(this.request.FunctionArgs().Get(i), def!.ParamTypes.Get(i), ctx.DynamicContext, "XPTY0004"));
            principal!.AppendAll(func.Invoke(engine.CreateRootContext(), args));
        }
        else
            if (this.request.InitialTemplate != null)
            {
                Template? template = this.sheet.GetNamedTemplate(this.request.InitialTemplate);
                if (template == null || !IsPublic(template))
                    throw new XsltException("XTDE0040", "There is no template named " + this.request.InitialTemplate.EQName, null, 0, 0);
                engine.CallTemplate(ctx, template, GetTemplateParams(this.request), principal!);
            }
            else
            {
                if (matchSelection == null)
                    matchSelection = globalItem != null ? XdmSequence.Of(globalItem) : null!;
                if (matchSelection == null)
                {
                    Template? initial = this.sheet.GetNamedTemplate(InitialTemplate);
                    if (initial != null && !IsPublic(initial))
                        throw new XsltException("XTDE0040", "The template xsl:initial-template is not public", null, 0, 0);
                    // XSLT 3.0 section 2.3.3: an initial mode needs a match selection
                    if (this.request.InitialMode != null)
                        throw new XsltException("XTDE0044", "An initial mode is requested, but there is no initial match selection", null, 0, 0);
                    if (initial == null)
                        throw new XsltException("XTDE0040", "There is no initial match selection and no xsl:initial-template", null, 0, 0);
                    engine.CallTemplate(ctx, initial, GetTemplateParams(this.request), principal!);
                }
                else
                {
                    Mode mode = ResolveInitialMode();
                    if (streamedRun != null)
                        ApplyStreamed(engine, streamedRun, ctx, mode, principal!);
                    else
                        engine.ApplyTemplates(ctx.WithState(ctx.State.WithCurrentRule(null, mode)), matchSelection, mode, GetTemplateParams(this.request), principal!);
                }
            }

        if (this.drain != null)
        {
            this.drain.Finish();
            return new XsltTransformResult(XdmSequence.Empty, null, "", engine.SecondaryResults.Clone, engine.MessageTexts, WithOverridesImpl(this.sheet.Output).Method, false);
        }

        // The principal result; an xsl:result-document without href may have
        // written it with its own output definition
        if (engine.PrincipalSealedSize >= 0 && buffer!.Count > engine.PrincipalSealedSize)
            throw new XsltException("XTDE1490", "Content was written to the principal result after an xsl:result-document had produced it", null, 0, 0);
        OutputDefinition outputDef = WithOverridesImpl(engine.PrincipalOutputDefinition != null ? engine.PrincipalOutputDefinition
            : this.sheet.Output);
        string? declaredMethod = outputDef.Method;
        // Raw delivery does not apply when the result is written to a target
        bool rawOnly = target == null && this.xmlTarget == null && this.request.IsRawDelivery;
        bool buildTree = !rawOnly &&
            outputDef.IsBuildTree(declaredMethod != null ? declaredMethod : SerializationParams.MethodXml);
        XdmSequence raw;
        IXdmNode? tree = null;
        if (buildTree)
        {
            List<IXdmItem> items = new();
            for (int i = 0; i < buffer!.Count; ++i)
            {
                IXdmItem item = buffer.Get(i);
                // Result tree construction is sequence normalization (XSLT 3.0
                // section 2.3.6.1), which rejects attribute and namespace nodes
                if (ResultDrain.IsNormalizationError(item))
                    throw new XPathException("SENR0001", "The principal result contains an attribute or namespace node, a map or a function");
                items.Add(item);
            }
            tree = IXdmNode.CreateDocument();
            if (this.request.BaseOutputUri != null)
                tree.BaseUri = this.request.BaseOutputUri;
            ContentOutput content = new ContentOutput(tree);
            buffer.ReplayAll(content);
            content.FinishTree();
            raw = XdmSequence.Of(items);
        }
        else
            raw = buffer!.Sequence;
        // XSLT 3.0 section 26.1: the implicit result of a 1.0 stylesheet is never
        // xhtml by default
        XslElement? principalRoot = this.sheet.PrincipalModule.Root;
        bool xhtmlAllowed = engine.PrincipalOutputDefinition != null ||
            principalRoot == null ||
            !principalRoot.IsXslt10Version;
        string method = declaredMethod != null ? declaredMethod : DetectMethod(tree, xhtmlAllowed);
        if (rawOnly)
            return new XsltTransformResult(raw, null, "", engine.SecondaryResults.Clone, engine.MessageTexts, method, false);
        if (this.xmlTarget != null)
        {
            // The complete tree goes to the handlers, with the events of the drain
            if (tree == null)
                throw new InvalidOperationException("The principal result is no tree (build-tree is \"no\" or the method is json or adaptive)");
            var sink = new XmlWriterResultSink(this.xmlTarget);
            sink.WriteNode(tree);
            sink.Finish();
            return new XsltTransformResult(XdmSequence.Empty, null, "", engine.SecondaryResults.Clone, engine.MessageTexts, method, false);
        }
        // Shortcut: a caller that only uses the tree (a DOM result) gets no
        // serialization it would never read
        if (target == null && this.request.IsPrincipalTreeOnly)
            return new XsltTransformResult(raw, tree, "", engine.SecondaryResults.Clone, engine.MessageTexts, method, false);
        SerializationParams @params = CreateSerializationParamsImpl(outputDef, method);
        SerializationChecks.Check(@params, tree);
        // With an item separator the raw sequence is serialized, so that the
        // separator comes between its items
        bool serializeRaw = tree == null || HasItemSeparator(outputDef);
        XdmSequence toSerialize = serializeRaw ? raw : XdmSequence.Of(tree!);
        if (target != null)
        {
            XdmSerializer.Serialize(toSerialize, @params, target.Open(@params));
            return new XsltTransformResult(XdmSequence.Empty, null, "", engine.SecondaryResults.Clone, engine.MessageTexts, method, @params.IsIndent);
        }
        string serialized = XdmSerializer.Serialize(toSerialize, @params);
        return new XsltTransformResult(raw, tree, serialized, engine.SecondaryResults.Clone, engine.MessageTexts, method, @params.IsIndent);
    }

    /// <summary>
    /// ._run(ResultTarget) enclosed in the start and end calls of the
    /// trace listener of the request, if there is one; the end call also happens
    /// when the run ends with an error.
    /// </summary>
    private XsltTransformResult RunTraced(ResultTarget? target)
    {
        IXsltTraceListener? trace = this.request.TraceListener;
        if (trace == null)
            return RunImpl(target);
        trace.OnTransformStart();
        try
        {
            return RunImpl(target);
        }
        finally
        {
            trace.OnTransformEnd();
        }
    }

    /// <summary>
    /// Attach the messages of the failed run to its error: an
    /// XsltException gets them in front of the messages it may carry
    /// from a nested run already, any other XPath error is wrapped in an
    /// XsltException without location that keeps its code, description
    /// and error object and has it as cause.
    /// </summary>
    private XsltException WithMessages(XPathException ex)
    {
        XsltException ret = ex is XsltException xEx ? xEx : new XsltException(ex, null, 0, 0);
        if (this.engine != null)
            ret.InternalAddOuterMessages(this.engine.Messages);
        return ret;
    }

    /// <summary>
    /// Run the transformation on the thread the request selects
    /// (<c>XsltTransformRequest.GetThreading</c>), by default a worker thread
    /// with a large stack.
    /// </summary>
    public XsltTransformResult Run()
    {
        try
        {
            return LargeStackRunner.Run(() => RunTraced(null), "xena-xslt-transform", this.request.Threading);
        }
        catch (XPathException ex)
        {
            throw WithMessages(ex);
        }
    }

    /// <summary>
    /// ._runTraced(ResultTarget) on the thread the request selects, by
    /// default a large-stack worker thread; on an error what was written so far
    /// is flushed to the target before the error is rethrown with the messages of the run (see
    /// ._withMessages(XPathException)).
    /// </summary>
    private XsltTransformResult RunToImpl(ResultTarget target)
    {
        try
        {
            return LargeStackRunner.Run(() => {
                try
                {
                    return RunTraced(target);
                }
                catch (Exception)
                {
                    // What was written so far is the caller's to discard
                    if (this.drain != null)
                        this.drain.FlushQuietly();
                    target.FlushQuietly();
                    throw;
                }
            }, "xena-xslt-transform", this.request.Threading);
        }
        catch (XPathException ex)
        {
            throw WithMessages(ex);
        }
    }

    /// <summary>
    /// Run the transformation on the thread the request selects and pass the
    /// principal result tree to an XmlWriter (see the class description for when
    /// it is passed on while it is built). An exception of the writer
    /// stops the transformation at once and is thrown as it is.
    /// </summary>
    public XsltTransformResult RunTo(XmlWriter writer)
    {
        ArgumentNullException.ThrowIfNull(writer);
        this.xmlTarget = writer;
        try
        {
            return LargeStackRunner.Run(() => RunTraced(null), "xena-xslt-transform", this.request.Threading);
        }
        catch (XmlWriterResultSink.HandlerException ex)
        {
            ExceptionDispatchInfo.Throw(ex.InnerException!);
            throw;
        }
        catch (XPathException ex)
        {
            throw WithMessages(ex);
        }
    }

    /// <summary>
    /// Run the transformation on the thread the request selects and write
    /// the serialized principal result to an output stream, encoded with the
    /// encoding of its output definition. The stream is flushed, not closed.
    /// </summary>
    public XsltTransformResult RunTo(Stream os)
    {
        return RunToImpl(ResultTarget.Of(os));
    }

    /// <summary>
    /// Run the transformation on the thread the request selects and write
    /// the serialized principal result to a writer, with the characters
    /// <c>Run</c> would return. The writer is flushed, not closed.
    /// </summary>
    public XsltTransformResult RunTo(TextWriter writer)
    {
        return RunToImpl(ResultTarget.Of(writer));
    }
}
