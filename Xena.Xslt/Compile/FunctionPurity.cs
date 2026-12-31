// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using Xena.XPath.Ast;
using Xena.XPath.Context;
using Xena.XPath.Fn;
using Xena.XPath.Xdm;
using Xena.Xslt.Instr;
using Xena.Xslt.Model;
using Xena.Xslt.Tree;
using static Xena.XPath.Fn.FunctionLibrary;

namespace Xena.Xslt.Compile;

/// <summary>
/// Decides which stylesheet functions are pure (see IXPathFunction.isDeterministic()): for
/// the same arguments the same value everywhere within a transformation, no side effects, no new
/// nodes. It fails closed:
/// <ul>
/// <li>The body may only consist of <code>xsl:sequence</code> (with <code>select</code>, or with
/// content of the same kind), <code>xsl:variable</code> with <code>select</code> and without content
/// (content would build a temporary tree), <code>xsl:choose</code>/<code>xsl:when</code>/
/// <code>xsl:otherwise</code> and <code>xsl:if</code>; no literal result element, no text (except
/// whitespace that is stripped), no other instruction (node construction, <code>xsl:message</code>,
/// <code>xsl:result-document</code>, ...).</li>
/// <li>Every expression of the body must pass
/// java.util.function.Predicate):
/// static calls only of the listed built-in functions (resolving to the implementation of the
/// shared default library) or of other pure functions; no function items, dynamic calls or
/// lookups. The body of a stylesheet function has no focus, so a focus-dependent expression only
/// raises an error, which is never kept.</li>
/// <li>A function that calls itself, directly or through other functions, is not pure (the walk does
/// not look for a fixpoint).</li>
/// </ul>
/// </summary>
public sealed class FunctionPurity
{
    /// <summary>The maximum length of a chain of calls that is followed.</summary>
    private const int MaxDepth = 256;

    /// <summary>
    /// The listed built-in functions whose value is the same within a run but not between runs (the
    /// implicit timezone and the default language are recorded with a kept value instead).
    /// </summary>
    private static readonly HashSet<string> RunDependentFunctions = ["current-dateTime", "current-date", "current-time"];

    private static readonly FunctionPurity Instance = new FunctionPurity();

    private FunctionPurity()
    {}

    private static bool IsPureInstruction(XslElement el)
    {
        if (!el.IsInXslNamespace)
            return false;
        return (el.LocalName) switch
        {
            "sequence" => true,
            // Content would build a temporary tree
            "variable" => el.HasAttr("select") && el.Children .IsEmpty,
                "choose" or "when" or "otherwise" or "if" => true,
                _ => false,
        };
    }

    private static bool HasPureContent(XslElement parent, bool maps)
    {
        Stack<AbstractXslNode> stack = new();
        foreach (var child in parent.Children)
            if (!(child is XslElement el && el.IsXsl("param")))
                stack.Push(child);
        while (!stack.IsEmpty)
        {
            AbstractXslNode node = stack.Pop();
            if (node is XslText text)
            {
                // Whitespace that is not stripped is a text node of the result
                if (!text.IsWhitespaceOnly || text.IsXmlSpacePreserve)
                    return false;
            }
            else
                if (node is XslElement el)
                {
                    if (!IsPureInstruction(el) && !(maps && (el.IsXsl("map") || el.IsXsl("map-entry"))))
                        return false;
                    foreach (var child in el.Children)
                        stack.Push(child);
                }
                else
                    return false;
        }
        return true;
    }

    /// <summary>
    /// Check the structure of the value of a local xsl:variable, without its expressions: a select
    /// expression without content, or content with an <code>as</code> attribute (without one it
    /// would build a temporary tree, a new node on every evaluation) made only of the instructions of
    /// a pure function, <code>xsl:map</code> and <code>xsl:map-entry</code>.
    /// </summary>
    public static bool IsInvariantVariableStructure(XslElement variable)
    {
        if (!variable.IsXsl("variable"))
            return false;
        if (variable.HasAttr("select"))
            return variable.Children .IsEmpty;
        return variable.HasAttr("as") && HasPureContent(variable, true);
    }

    /// <summary>
    /// Check the structure of the body of a stylesheet function, without its expressions. Works
    /// iteratively.
    /// </summary>
    public static bool IsPureStructure(XslElement function)
    {
        return HasPureContent(function, false);
    }

    private static bool IsBuiltIn(IExpr. FunctionCallExpr call, FunctionLibrary lib)
    {
        int arity = call.Args .Count;
        FunctionDef? def = call.Site .GetFunction(lib, call.Name, arity);
        if (def == null)
            return false;
        FunctionDef? @default = FunctionLibrary.Default .GetFunction(call.Name, arity);
        return @default != null && @default.Impl == def.Impl;
    }

    private static bool IsRunIndependentBuiltIn(IExpr. FunctionCallExpr call, FunctionLibrary lib)
    {
        return !RunDependentFunctions.Contains(call.Name .LocalName) && IsBuiltIn(call, lib);
    }

    private static bool ReferencesGlobalVariable(XPathExpr expr)
    {
        StaticContext @static = expr.StaticContext;
        foreach (var name in ExprWalker.GetAllVariableReferences(expr.Expression))
            if (@static.GetFrameVariable(name) == null && @static.IsVariableDeclared(name))
                return true;
        return false;
    }

    /// <summary>
    /// Decide whether one pure function is run-independent: its body references no global variable
    /// or parameter, calls none of .RUN_DEPENDENT_FUNCTIONS and calls only built-in functions
    /// and other run-independent stylesheet functions (no extension function, which only promises the
    /// same value within one run).
    /// </summary>
    private static bool IsRunIndependentRecursive(UserFunction function, Dictionary<UserFunction, bool> decided, int depth)
    {
        bool? known = decided.Get(function);
        if (known != null)
            return known.Value;
        List<XPathExpr>? exprs = function.BodyExpressions;
        if (!function.IsDeterministic || exprs == null || depth > MaxDepth)
        {
            decided.Put(function, false);
            return false;
        }
        decided.Put(function, false);
        bool runIndependent = true;
        foreach (var expr in exprs)
        {
            if (!IsRunIndependentExpr(expr, x => IsRunIndependentRecursive(x, decided, depth + 1)))
            {
                runIndependent = false;
                break;
            }
        }
        decided.Put(function, (runIndependent));
        return runIndependent;
    }

    private static bool IsRunIndependentExpr(XPathExpr expr, Predicate<UserFunction> runIndependentFunction)
    {
        if (ReferencesGlobalVariable(expr))
            return false;
        FunctionLibrary lib = expr.StaticContext .FunctionLibrary;
        return ExprWalker.IsDeterminedByContextItem(expr.Expression, x => IsRunIndependentBuiltIn(x, lib), x => {
                                                                                                      FunctionDef? def = x.Site
                                                                                                          .GetFunction(lib, x.Name, x.Args .Count);
                                                                                                      return def != null &&
                                                                                                          def.Impl.Target is UserFunction called &&
                                                                                                          runIndependentFunction(called);
                                                                                                  });
    }

    /// <summary>Decide whether one function is pure.</summary>
    private static bool IsPureRecursive(UserFunction function, Dictionary<UserFunction, bool> decided, int depth)
    {
        bool? known = decided.Get(function);
        if (known != null)
            return known.Value;
        List<XPathExpr>? exprs = function.BodyExpressions;
        if (exprs == null || depth > MaxDepth)
        {
            decided.Put(function, false);
            return false;
        }
        // While it is decided, a call of itself counts as not pure
        decided.Put(function, false);
        bool pure = true;
        foreach (var expr in exprs)
        {
            FunctionLibrary lib = expr.StaticContext .FunctionLibrary;
            pure = ExprWalker.IsDeterminedByContextItem(expr.Expression, x => IsBuiltIn(x, lib), x => {
                FunctionDef? def = x.Site .GetFunction(lib, x.Name, x.Args .Count);
                if (def == null)
                    return false;
                XPathFunction impl = def.Impl;
                if (impl.Target is UserFunction called)
                    return IsPureRecursive(called, decided, depth + 1);
                return XPathFunctionTraits.IsDeterministic(impl);
            });
            if (!pure)
                break;
        }
        decided.Put(function, (pure));
        return pure;
    }

    /// <summary>
    /// Decide for the local variables of a compilation whether their value is the same everywhere
    /// within a transformation, and set the result (LocalVariable.setInvariant(boolean)):
    /// the structure must pass .isInvariantVariableStructure(XslElement), and every expression
    /// of the value must be focus-independent
    /// (java.util.function.Predicate):
    /// the listed built-in functions and pure functions only) and reference no local variable or
    /// parameter other than one bound to a literal (global variables and parameters, and the
    /// variables an expression binds itself, are the same within a transformation). A variable bound
    /// to a literal is left as it is. An invariant variable is also run-independent
    /// (LocalVariable.setRunIndependent(boolean), its value kept for all runs of the
    /// stylesheet) if its expressions reference no global variable or parameter and call none of
    /// .RUN_DEPENDENT_FUNCTIONS and no stylesheet function that is not run-independent. Called
    /// once at the end of the compilation, after .decide(List).
    /// </summary>
    public static void DecideInvariantVariables(List<LocalVariable> variables)
    {
        Dictionary<VariableSlot, LocalVariable> bySlot = new();
        foreach (var variable in variables)
            bySlot.Put(variable.Slot, variable);
        foreach (var variable in variables)
        {
            List<XPathExpr>? exprs = variable.ValueExpressions;
            if (exprs == null || variable.IsConstant)
                continue;
            bool invariant = true;
            foreach (var expr in exprs)
            {
                StaticContext @static = expr.StaticContext;
                FunctionLibrary lib = @static.FunctionLibrary;
                if (!ExprWalker.IsFocusIndependent(expr.Expression, x => IsBuiltIn(x, lib), x => {
                    FunctionDef? def = x.Site .GetFunction(lib, x.Name, x.Args .Count);
                    return def != null && XPathFunctionTraits.IsDeterministic(def.Impl);
                }))
                {
                    invariant = false;
                    break;
                }
                foreach (var name in ExprWalker.GetAllVariableReferences(expr.Expression))
                {
                    // A local variable or parameter of the stylesheet: only one bound to a literal
                    VariableSlot? slot = @static.GetFrameVariable(name);
                    if (slot != null)
                    {
                        LocalVariable? @ref = bySlot.Get(slot);
                        if (@ref == null || !@ref.IsConstant)
                        {
                            invariant = false;
                            break;
                        }
                    }
                }
                if (!invariant)
                    break;
            }
            variable.SetInvariant(invariant);
            if (invariant)
            {
                // The value is focus-independent (checked above); the walk only adds the stricter
                // conditions on variables and calls
                bool runIndependent = true;
                foreach (var expr in exprs)
                    if (!IsRunIndependentExpr(expr, f => f.IsRunIndependentFunction))
                    {
                        runIndependent = false;
                        break;
                    }
                variable.SetRunIndependent(runIndependent);
            }
            else
                variable.SetRunIndependent(false);
        }
    }

    /// <summary>
    /// Decide for all stylesheet functions of a compilation whether they are pure, and set the
    /// result (UserFunction.setDeterministic(boolean)), then whether the pure ones are
    /// run-independent (UserFunction.setRunIndependent(boolean)). Called once at the end of
    /// the compilation, when the function libraries are complete.
    /// </summary>
    public static void Decide(List<UserFunction> functions)
    {
        Dictionary<UserFunction, bool> decided = new();
        foreach (var function in functions)
            function.SetDeterministic(IsPureRecursive(function, decided, 0));
        // Second pass, once every function's purity is known
        Dictionary<UserFunction, bool> runIndependent = new();
        foreach (var function in functions)
            function.SetRunIndependent(IsRunIndependentRecursive(function, runIndependent, 0));
    }
}
