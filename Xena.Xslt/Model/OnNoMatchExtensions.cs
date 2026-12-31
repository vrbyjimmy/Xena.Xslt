// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
namespace Xena.Xslt.Model;

/// <summary>The attribute values of <see cref="OnNoMatch"/>.</summary>
internal static class OnNoMatchExtensions
{
    private static readonly string[] Ids = ["deep-copy", "shallow-copy", "deep-skip", "shallow-skip", "text-only-copy", "fail"];

    extension(OnNoMatch value)
    {
        /// <summary>Get the value of the on-no-match attribute this constant stands for.</summary>
        public string ID => Ids[(int)value];
    }

    extension(OnNoMatch)
    {
        /// <summary>Find the constant for an on-no-match attribute value.</summary>
        public static OnNoMatch? GetFromIDOrNull(string? id)
        {
            var index = Array.IndexOf(Ids, id);
            return index < 0 ? null : (OnNoMatch)index;
        }
    }
}
