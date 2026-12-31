// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
namespace Xena.Xslt.Util;

/// <summary>The java.util.Map methods of maps of value types: a missing value is <c>null</c>, not the default value.</summary>
internal static class ValueDictionaryExtensions
{
    extension<TKey, TValue>(IDictionary<TKey, TValue> map)
        where TKey : notnull
        where TValue : struct
    {
        /// <summary>The value of a key, or <c>null</c> if there is none.</summary>
        public TValue? Get(TKey key) => map.TryGetValue(key, out var ret) ? ret : null;

        /// <summary>Set the value of a key; the previous value, or <c>null</c> if there was none.</summary>
        public TValue? Put(TKey key, TValue value)
        {
            TValue? ret = map.TryGetValue(key, out var old) ? old : null;
            map[key] = value;
            return ret;
        }

        /// <summary>Set the value of a key that has none; the existing value, or <c>null</c> if it was set.</summary>
        public TValue? PutIfAbsent(TKey key, TValue value)
        {
            if (map.TryGetValue(key, out var ret))
                return ret;
            map[key] = value;
            return null;
        }
    }
}
