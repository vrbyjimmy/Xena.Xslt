// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
namespace Xena.Xslt.Model;

/// <summary>
/// Where the definition appears. Each kind carries the error code for a
/// value that cannot be converted to the declared type: XTTE0570 for
/// variables, XTTE0590 for parameters (XSLT 3.0 sections 9.1 and 9.2),
/// XTTE0790 for function parameters (an XSLT 2.0 code that XSLT 3.0 no
/// longer lists; stylesheet function arguments are converted by the XPath
/// function call instead).
/// </summary>
internal enum VariableKind
{
    /// <summary>A global xsl:variable</summary>
    GlobalVariable,

    /// <summary>A global xsl:param</summary>
    GlobalParam,

    /// <summary>A local xsl:variable</summary>
    LocalVariable,

    /// <summary>An xsl:param of a template</summary>
    TemplateParam,

    /// <summary>An xsl:param of a stylesheet function</summary>
    FunctionParam,

    /// <summary>An xsl:with-param</summary>
    WithParam,

    /// <summary>Parameters of other constructs (xsl:iterate, ...)</summary>
    OtherParam,
}
