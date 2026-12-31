// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using Xena.XPath.Xdm;

namespace Xena.Xslt;

/// <summary>
/// Follows the execution of one transformation (see
/// XsltTransformRequest.setTraceListener(IXsltTraceListener)): the start
/// and end of the run, every invoked template rule, named template and
/// stylesheet function, and on request every executed instruction. All methods
/// do nothing by default, so an implementation overrides only what it needs.
///
/// The methods are called synchronously on the thread that runs the
/// transformation: normally the large-stack worker thread of
/// com.helger.phoxtrot.xpath.LargeStackRunner, not the thread
/// that called <code>transform</code> (see com.helger.phoxtrot.xpath.EThreading). A listener
/// is used by one transformation at a time unless the implementation is
/// thread-safe. A runtime exception thrown by a method ends the transformation
/// and reaches the caller of <code>transform</code>; an exception thrown by an
/// enter method is not followed by the matching leave call.
///
/// Every enter call is followed by exactly one leave call for the same
/// template, function or instruction, also when its body ends with a dynamic
/// error (an error caught by an enclosing <code>xsl:try</code>, a terminating
/// <code>xsl:message</code>, a failed <code>xsl:assert</code>), so the calls
/// nest like the invocations and can be paired with a stack. The calls in
/// detail:
/// <ul>
/// <li>.onTransformStart() and .onTransformEnd() enclose a
/// complete run, including the evaluation of global variables and the
/// serialisation of the principal result. A transformation started by
/// <code>fn:transform</code> uses the listener of its caller, so its start and
/// end calls are nested inside the template or function of the caller that
/// evaluated <code>fn:transform</code>.</li>
/// <li>Template rules are reported for <code>xsl:apply-templates</code>,
/// <code>xsl:next-match</code>, <code>xsl:apply-imports</code> and the initial
/// mode, named templates for <code>xsl:call-template</code> and the initial
/// template. The built-in template rules (on-no-match) are not reported; the
/// template rules they invoke for children are. The enter call comes after
/// the rule was selected and before the parameters are evaluated.</li>
/// <li>Stylesheet functions are reported for every evaluation of their body,
/// including calls through a function item and the initial function. A call
/// answered from the cache of a memoised function (<code>cache="yes"</code>,
/// <code>new-each-time="no"</code>) runs no body and is not reported.</li>
/// <li>Instructions are only reported when .isTraceInstructions()
/// returns <code>true</code> at the start of the run: every instruction of
/// every sequence constructor, including <code>xsl:variable</code> and
/// <code>xsl:param</code> in a sequence constructor and literal result elements,
/// but not text nodes and not the attribute value templates of an element. A
/// local variable whose value is evaluated lazily may do its work after its
/// leave call. Instruction tracing calls the listener for every executed
/// instruction and can slow a transformation down considerably.</li>
/// <li>A streamed run (a principal source read as a stream) reports the
/// templates applied to the streamed nodes like any other. The context item is
/// then a node of a streamed document
/// (com.helger.phoxtrot.xdm.XdmDocumentNode.isStreamed()): only the
/// current record and its ancestors are available, and its subtree may be
/// dropped after the leave call.</li>
/// <li>Expressions are only reported when .isTraceExpressions()
/// returns <code>true</code> at the start of the run: every match attempt of a
/// template rule pattern, every evaluation of an XPath expression of the
/// stylesheet (attributes, attribute and text value templates) and the
/// evaluation of every global variable and parameter. These calls nest like
/// the others: an expression evaluated while a pattern is matched or a global
/// variable is evaluated is reported inside its enter and leave calls, and a
/// global variable is reported inside the expression that first reads it. The
/// leave calls carry the steps counted in between (see
/// long)), so a listener gets
/// the exclusive cost of a call by subtracting the steps of the calls nested in
/// it.</li>
/// </ul>
/// Not reported as templates or functions: the bodies of keys, accumulators
/// and attribute sets (their instructions are reported with instruction
/// tracing, their expressions with expression tracing).
/// </summary>
public interface IXsltTraceListener
{
    /// <summary>Called once when a transformation starts, before any other call.</summary>
      void OnTransformStart()
    {}

    /// <summary>
    /// Called once when a transformation ends, after all other calls, also when
    /// it ends with an error.
    /// </summary>
      void OnTransformEnd()
    {}

    /// <summary>Called when a template rule is invoked for an item.</summary>
      void OnTemplateRuleEnter(XsltTraceTemplate template, IXdmItem contextItem)
    {}

    /// <summary>
    /// Called when a template rule ends, normally or with an error. Paired with
    /// the preceding IXdmItem)
    /// with the same arguments.
    /// </summary>
      void OnTemplateRuleLeave(XsltTraceTemplate template, IXdmItem contextItem)
    {}

    /// <summary>
    /// Called when a named template is invoked by
    /// <code>xsl:call-template</code> or as initial template.
    /// </summary>
      void OnNamedTemplateEnter(XsltTraceTemplate template, IXdmItem? contextItem)
    {}

    /// <summary>
    /// Called when a named template ends, normally or with an error. Paired with
    /// the preceding IXdmItem)
    /// with the same arguments.
    /// </summary>
      void OnNamedTemplateLeave(XsltTraceTemplate template, IXdmItem? contextItem)
    {}

    /// <summary>Called when the body of a stylesheet function starts.</summary>
      void OnFunctionEnter(XsltTraceFunction function)
    {}

    /// <summary>
    /// Called when the body of a stylesheet function ends, normally or with an
    /// error, before its result is converted to the declared type. Paired with
    /// the preceding .onFunctionEnter(XsltTraceFunction) with the same
    /// argument.
    /// </summary>
      void OnFunctionLeave(XsltTraceFunction function)
    {}

    /// <summary>Asked once at the start of each run.</summary>
      bool IsTraceInstructions => false;

    /// <summary>
    /// Called before an instruction runs, if .isTraceInstructions()
    /// returned <code>true</code>.
    /// </summary>
      void OnInstructionEnter(XsltTraceInstruction instruction)
    {}

    /// <summary>
    /// Called after an instruction ran, normally or with an error. Paired with
    /// the preceding .onInstructionEnter(XsltTraceInstruction) with the
    /// same argument.
    /// </summary>
      void OnInstructionLeave(XsltTraceInstruction instruction)
    {}

    /// <summary>Asked once at the start of each run.</summary>
      bool IsTraceExpressions => false;

    /// <summary>
    /// Called before the pattern of a template rule is matched against an item,
    /// if .isTraceExpressions() returned <code>true</code>. Only the
    /// rules that are really tested are reported: the rules are tested in the
    /// order of their import precedence and priority until one matches, and
    /// rules that the rule index of a mode excludes for the item (by node kind or
    /// name) are not tested at all. With <code>on-multiple-match="fail"</code> or
    /// <code>warning-on-multiple-match="yes"</code> the following rules of the
    /// same precedence and priority are tested and reported as well.
    /// </summary>
      void OnPatternMatchEnter(XsltTraceTemplate template, IXdmItem item)
    {}

    /// <summary>
    /// Called after the pattern of a template rule was matched against an item,
    /// also when the match ended with an error. Paired with the preceding
    /// IXdmItem) with the same
    /// template and item.
    /// </summary>
      void OnPatternMatchLeave(XsltTraceTemplate template, IXdmItem item, bool matched, long steps)
    {}

    /// <summary>
    /// Called before an XPath expression of the stylesheet is evaluated, if
    /// .isTraceExpressions() returned <code>true</code>. Reported are the
    /// evaluations of the expressions in attributes of instructions and
    /// declarations (also a default expression of an absent attribute), and of
    /// the expression parts of attribute and text value templates. Not reported:
    /// the predicates of patterns (they are part of the pattern match), static
    /// expressions (<code>use-when</code>, static variables and shadow
    /// attributes, evaluated at compile time), the expression of
    /// <code>xsl:evaluate</code> (its <code>xpath</code> attribute is reported),
    /// and the predicates of a path that a streamed run tests on each record. A
    /// local variable or parameter whose value is evaluated lazily is reported
    /// where its value is first needed, inside the expression or instruction
    /// that reads it.
    /// </summary>
      void OnExpressionEnter(XsltTraceExpression expression)
    {}

    /// <summary>
    /// Called after an XPath expression of the stylesheet was evaluated, also
    /// when the evaluation ended with an error. Paired with the preceding
    /// .onExpressionEnter(XsltTraceExpression) with the same argument.
    /// </summary>
      void OnExpressionLeave(XsltTraceExpression expression, long steps)
    {}

    /// <summary>
    /// Called before a global variable or parameter is evaluated, if
    /// .isTraceExpressions() returned <code>true</code>. A global
    /// variable is evaluated once per run, when it is first read (or at the start
    /// of the run for the global parameters, which are all checked), so this is
    /// nested inside the expression or instruction that first reads it. Static
    /// variables and parameters are evaluated at compile time and not reported.
    /// </summary>
      void OnGlobalVariableEnter(XsltTraceVariable variable)
    {}

    /// <summary>
    /// Called after a global variable or parameter was evaluated, also when the
    /// evaluation ended with an error. Paired with the preceding
    /// .onGlobalVariableEnter(XsltTraceVariable) with the same argument.
    /// </summary>
      void OnGlobalVariableLeave(XsltTraceVariable variable, long steps)
    {}
}
