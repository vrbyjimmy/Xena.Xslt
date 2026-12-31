// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using Xena.XPath.Fn;
using Xena.Xslt.Fn;
using Xena.Xslt.Instr;
using Xena.Xslt.Ext.Accumulator;
using Xena.Xslt.Ext.Assertion;
using Xena.Xslt.Ext.CharacterMap;
using Xena.Xslt.Ext.Evaluate;
using Xena.Xslt.Ext.Fork;
using Xena.Xslt.Ext.Grouping;
using Xena.Xslt.Ext.Iterate;
using Xena.Xslt.Ext.Map;
using Xena.Xslt.Ext.Merge;
using Xena.Xslt.Ext.Number;
using Xena.Xslt.Ext.ResultDocument;
using Xena.Xslt.Ext.SourceDocument;
using Xena.Xslt.Ext.Transform;
using Xena.Xslt.Ext.TryCatch;

namespace Xena.Xslt.Compile;

/// <summary>
/// The registry of XSLT instructions, declarations, functions and hooks. The core registers itself
/// first; then every instruction family listed in .EXTENSION_CLASS_NAMES whose class is on
/// the class path is instantiated and registers its own parts. Adding a family therefore needs no
/// change of the core: create the class with the agreed name (or add a name to the list) and
/// register from it.
/// </summary>
public sealed class XsltExtensionRegistry
{
    /// <summary>
    /// The classes of the instruction families, each implementing IXsltExtension. Missing
    /// classes are skipped.
    /// </summary>
    /// <summary>The default extensions, registered in this order.</summary>
    private static readonly Func<IXsltExtension>[] DefaultExtensions =
    [
        () => new NumberExtension(),
        () => new GroupingExtension(),
        () => new MergeExtension(),
        () => new IterateExtension(),
        () => new TryCatchExtension(),
        () => new ResultDocumentExtension(),
        () => new AccumulatorExtension(),
        () => new EvaluateExtension(),
        () => new MapExtension(),
        () => new SourceDocumentExtension(),
        () => new AssertExtension(),
        () => new ForkExtension(),
        () => new CharacterMapExtension(),
        () => new TransformExtension(),
    ];

    /// <summary>Declarations the stylesheet compiler handles itself.</summary>
    private static readonly string[] CoreDeclarations = { "attribute-set",
        "decimal-format",
        "function",
        "global-context-item",
        "import",
        "include",
        "key",
        "mode",
        "namespace-alias",
        "output",
        "param",
        "preserve-space",
        "strip-space",
        "template",
        "variable" };

    private static readonly Lock InstanceLock = new();
    private static volatile XsltExtensionRegistry? instance;

    private readonly ReadWriteLock rWLock = new();

    private Dictionary<string, IInstructionCompiler> instructions = new();
    private Dictionary<string, IDeclarationCompiler> declarations = new();
    private readonly List<Action<FunctionLibrary>> functionContributors = new();
    private readonly List<IOutputCustomizer> outputCustomizers = new();
    private readonly List<ICompileFinisher> finishers = new();
    private readonly HashSet<string> systemPropertiesYes = new();
    // The number of function contributors registered while the registry was built (the run-time XSLT
    // functions and those of the default extensions); the later ones are user extension functions
    private int builtinFunctionContributors;

    private XsltExtensionRegistry()
    {}

    /// <summary>
    /// Build a registry: the core instructions and run-time functions first, then the default
    /// extensions in list order. Exceptions thrown by a <c>Register</c> method (e.g. a duplicate
    /// registration) propagate.
    /// </summary>
    private static XsltExtensionRegistry Create()
    {
        XsltExtensionRegistry ret = new XsltExtensionRegistry();
        CoreInstructions.Register(ret);
        ret.RegisterFunctions(XsltFunctions.RegisterRuntime);
        foreach (var extension in DefaultExtensions)
            extension().Register(ret);
        ret.rWLock.WriteLocked(() => { ret.builtinFunctionContributors = ret.functionContributors.Count; });
        return ret;
    }

    /// <summary>Get the shared registry.</summary>
    public static XsltExtensionRegistry Instance
    {
        get
        {
            XsltExtensionRegistry ret = instance;
            if (ret != null)
                return ret;

            // Created without holding the lock, because it loads and initialises the
            // extension classes; if two threads race, the first published one wins
            XsltExtensionRegistry @new = Create();
            lock (InstanceLock)
            {
                var current = instance;
                if (current == null)
                    instance = current = @new;
                return current;
            }
        }
    }

    /// <summary>Register the compiler of an instruction in the XSLT namespace.</summary>
    public XsltExtensionRegistry RegisterInstruction(string localName, IInstructionCompiler compiler)
    {
        ValueEnforcer.NotEmpty(localName, "LocalName");
        ValueEnforcer.NotNull(compiler, "Compiler");
        this.rWLock.WriteLocked(() => {
            if (this.instructions.ContainsKey(localName))
                throw new InvalidOperationException("The instruction xsl:" + localName + " is already registered");
            this.instructions.Put(localName, compiler);
        });
        return this;
    }

    /// <summary>
    /// Replace the compiler of an instruction the core provides only in a basic form. Unlike
    /// IInstructionCompiler) this never fails: an absent
    /// instruction is simply added.
    /// </summary>
    public XsltExtensionRegistry ReplaceInstruction(string localName, IInstructionCompiler compiler)
    {
        ValueEnforcer.NotEmpty(localName, "LocalName");
        ValueEnforcer.NotNull(compiler, "Compiler");
        this.rWLock.WriteLocked(() => this.instructions.Put(localName, compiler));
        return this;
    }

    /// <summary>Register the compiler of a top-level declaration in the XSLT namespace.</summary>
    public XsltExtensionRegistry RegisterDeclaration(string localName, IDeclarationCompiler compiler)
    {
        ValueEnforcer.NotEmpty(localName, "LocalName");
        ValueEnforcer.NotNull(compiler, "Compiler");
        this.rWLock.WriteLocked(() => {
            if (this.declarations.ContainsKey(localName))
                throw new InvalidOperationException("The declaration xsl:" + localName + " is already registered");
            this.declarations.Put(localName, compiler);
        });
        return this;
    }

    /// <summary>
    /// Register functions: the contributor is called for the function library of every stylesheet
    /// before any expression of it is compiled. A contributor registered after the registry was built
    /// (every one registered through .getInstance()) is also called for the library of the
    /// static expressions of every compilation (<code>use-when</code>, static variables and
    /// parameters, shadow attributes; see .contributeUserFunctions(FunctionLibrary)), so
    /// <code>function-available</code> gives the same answer there as at run time.
    /// </summary>
    public XsltExtensionRegistry RegisterFunctions(Action<FunctionLibrary> contributor)
    {
        ValueEnforcer.NotNull(contributor, "Contributor");
        this.rWLock.WriteLocked(() => this.functionContributors.Add(contributor));
        return this;
    }

    /// <summary>
    /// Register a customiser that is applied, in registration order, to the serialisation parameters
    /// built from every output definition (principal result, xsl:result-document, fn:transform).
    /// </summary>
    public XsltExtensionRegistry RegisterOutputCustomizer(IOutputCustomizer customizer)
    {
        ValueEnforcer.NotNull(customizer, "Customizer");
        this.rWLock.WriteLocked(() => this.outputCustomizers.Add(customizer));
        return this;
    }

    /// <summary>
    /// Register a check that runs once per stylesheet after all declarations were compiled; finishers
    /// run in registration order.
    /// </summary>
    public XsltExtensionRegistry RegisterCompileFinisher(ICompileFinisher finisher)
    {
        ValueEnforcer.NotNull(finisher, "Finisher");
        this.rWLock.WriteLocked(() => this.finishers.Add(finisher));
        return this;
    }

    /// <summary>
    /// Make system-property() return "yes" for a property in the XSLT namespace (e.g.
    /// <code>supports-dynamic-evaluation</code>).
    /// </summary>
    public XsltExtensionRegistry RegisterSystemPropertyYes(string localName)
    {
        this.rWLock.WriteLocked(() => this.systemPropertiesYes.Add(localName));
        return this;
    }

    /// <summary>Get the compiler of an instruction.</summary>
    public IInstructionCompiler? GetInstructionCompiler(string localName)
    {
        return this.rWLock.ReadLockedGet(() => this.instructions.Get(localName));
    }

    /// <summary>Get the compiler of a declaration.</summary>
    public IDeclarationCompiler? GetDeclarationCompiler(string localName)
    {
        return this.rWLock.ReadLockedGet(() => this.declarations.Get(localName));
    }

    /// <summary>Check whether the processor implements an XSLT element.</summary>
    public bool IsImplemented(string localName)
    {
        if (this.rWLock.ReadLockedBoolean(() => this.instructions.ContainsKey(localName) ||
            this.declarations.ContainsKey(localName)))
            return true;
        foreach (var s in CoreDeclarations)
            if (s.Equals(localName))
                return true;
        return false;
    }

    /// <summary>Check whether a system property is reported as "yes".</summary>
    public bool IsSystemPropertyYes(string localName)
    {
        return this.rWLock.ReadLockedBoolean(() => this.systemPropertiesYes.Contains(localName));
    }

    /// <summary>
    /// Let every registered contributor add its functions to the library, in registration order. The
    /// contributors run on a snapshot of the list, without the lock held.
    /// </summary>
    public void ContributeFunctions(FunctionLibrary library)
    {
        // The contributors are called without holding the lock
        List<Action<FunctionLibrary>> list = this.rWLock.ReadLockedGet(() => this.functionContributors.Clone);
        foreach (var contributor in list)
            contributor(library);
    }

    /// <summary>
    /// Let every contributor registered after the registry was built add its functions to the library,
    /// in registration order: the extension functions of the user, without the run-time XSLT functions
    /// and the functions of the default extensions (which XSLT 3.0 section 9.7 excludes from static
    /// expressions, e.g. <code>current()</code>, <code>key()</code>, <code>current-group()</code>). The
    /// contributors run on a snapshot of the list, without the lock held.
    /// </summary>
    public void ContributeUserFunctions(FunctionLibrary library)
    {
        // The contributors are called without holding the lock
        List<Action<FunctionLibrary>> list = this.rWLock.ReadLockedGet(() => new(this.functionContributors.SubList(this.builtinFunctionContributors, this.functionContributors.Count)));
        foreach (var contributor in list)
            contributor(library);
    }

    /// <summary>Get the output customizers registered with .registerOutputCustomizer(IOutputCustomizer).</summary>
    public List<IOutputCustomizer> AllOutputCustomizers => this.rWLock.ReadLockedGet(() => this.outputCustomizers.Clone);

    /// <summary>Get the compile finishers registered with .registerCompileFinisher(ICompileFinisher).</summary>
    public List<ICompileFinisher> AllCompileFinishers => this.rWLock.ReadLockedGet(() => this.finishers.Clone);
}
