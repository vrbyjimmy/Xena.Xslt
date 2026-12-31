// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
namespace Xena.Xslt.Model;

/// <summary>The type error codes of <see cref="VariableKind"/>.</summary>
internal static class VariableKindExtensions
{
    extension(VariableKind kind)
    {
        /// <summary>Get the type error code of this kind.</summary>
        public string TypeErrorCode => kind switch
        {
            VariableKind.FunctionParam => "XTTE0790",
            VariableKind.GlobalVariable or VariableKind.LocalVariable => "XTTE0570",
            _ => "XTTE0590",
        };

        /// <summary>Check whether this kind is a parameter.</summary>
        public bool IsParam => kind is not (VariableKind.GlobalVariable or VariableKind.LocalVariable or VariableKind.WithParam);
    }
}
