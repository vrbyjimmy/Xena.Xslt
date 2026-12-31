// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using System.Diagnostics.CodeAnalysis;
using Xena.XPath.Numerics;

namespace Xena.Xslt.Util;

/// <summary>Short forms of collection operations the engine uses throughout (the collection API of phoxtrot).</summary>
internal static class CollectionExtensions
{
    extension<T>(IReadOnlyCollection<T> collection)
    {
        /// <summary>Whether the collection has no element.</summary>
        public bool IsEmpty => collection.Count == 0;

        /// <summary>Whether the collection has an element.</summary>
        public bool IsNotEmpty => collection.Count > 0;
    }

    extension<T>(List<T> list)
    {
        /// <summary>Whether the list has no element.</summary>
        public bool IsEmpty => list.Count == 0;

        /// <summary>Whether the list has an element.</summary>
        public bool IsNotEmpty => list.Count > 0;

        /// <summary>A shallow copy of the list.</summary>
        public List<T> Clone => new(list);

        /// <summary>Append all elements.</summary>
        public void AddAll(IEnumerable<T> items) => list.AddRange(items);

        /// <summary>A copy of the elements from <paramref name="from"/> (inclusive) to <paramref name="to"/> (exclusive).</summary>
        public List<T> SubList(int from, int to) => list.GetRange(from, to - from);

        /// <summary>Whether an element matches.</summary>
        public bool ContainsAny(Predicate<T> filter) => list.Exists(filter);

        /// <summary>Whether no element matches.</summary>
        public bool ContainsNone(Predicate<T> filter) => !list.Exists(filter);

        /// <summary>The first element, or the default if the list is empty.</summary>
        public T? FirstOrNull => list.Count == 0 ? default : list[0];

        /// <summary>The last element, or the default if the list is empty.</summary>
        public T? LastOrNull => list.Count == 0 ? default : list[^1];

        /// <summary>Remove and return the last element, or the default if the list is empty.</summary>
        [return: MaybeNull]
        public T RemoveLastOrNull() => list.Count == 0 ? default : list.RemoveLast();

        /// <summary>The elements that match.</summary>
        public List<T> GetAll(Predicate<T> filter) => list.FindAll(filter);

        /// <summary>The mapped elements.</summary>
        public List<TResult> GetAllMapped<TResult>(Func<T, TResult> mapper) => list.ConvertAll(x => mapper(x));

        /// <summary>Replace the element at an index; the previous element.</summary>
        public T Set(int index, T value)
        {
            var ret = list[index];
            list[index] = value;
            return ret;
        }
    }

    extension<T>(IReadOnlyList<T> list)
    {
        /// <summary>The item at the index.</summary>
        public T Get(int index) => list[index];
    }

    extension<T>(HashSet<T> set)
    {
        /// <summary>Whether the set has no element.</summary>
        public bool IsEmpty => set.Count == 0;

        /// <summary>Whether the set has an element.</summary>
        public bool IsNotEmpty => set.Count > 0;

        /// <summary>Remove the elements that match; whether the set changed.</summary>
        public bool RemoveIf(Predicate<T> filter) => set.RemoveWhere(filter) > 0;

        /// <summary>Run an action for every element.</summary>
        public void ForEach(Action<T> action)
        {
            foreach (var item in set)
                action(item);
        }

        /// <summary>Add all elements; whether the set changed.</summary>
        public bool AddAll(IEnumerable<T> items)
        {
            var ret = false;
            foreach (var item in items)
                ret |= set.Add(item);
            return ret;
        }
    }

    extension<TKey, TValue>(IDictionary<TKey, TValue> map)
        where TKey : notnull
        where TValue : class?
    {
        /// <summary>The value of a key, or <c>null</c> if there is none.</summary>
        public TValue? Get(TKey key) => map.TryGetValue(key, out var ret) ? ret : null;

        /// <summary>Set the value of a key; the previous value, or <c>null</c> if there was none.</summary>
        public TValue? Put(TKey key, TValue value)
        {
            map.TryGetValue(key, out var ret);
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

    extension<TKey, TValue>(IDictionary<TKey, TValue> map)
        where TKey : notnull
    {
        /// <summary>The value of a key, computed and set first if there is none.</summary>
        public TValue ComputeIfAbsent(TKey key, Func<TKey, TValue> factory)
        {
            if (!map.TryGetValue(key, out var ret))
            {
                ret = factory(key);
                map[key] = ret;
            }
            return ret;
        }

        /// <summary>Set all entries of another map.</summary>
        public void PutAll(IEnumerable<KeyValuePair<TKey, TValue>> entries)
        {
            foreach (var entry in entries)
                map[entry.Key] = entry.Value;
        }

        /// <summary>The entries of the map.</summary>
        public IEnumerable<KeyValuePair<TKey, TValue>> EntrySet() => map;

        /// <summary>The keys of the map.</summary>
        public ICollection<TKey> KeySet() => map.Keys;
    }

    extension<TKey, TValue>(OrderedDictionary<TKey, TValue> map)
        where TKey : notnull
    {
        /// <summary>A shallow copy of the map, in the same order.</summary>
        public OrderedDictionary<TKey, TValue> Clone => new(map);

        /// <summary>The value of the first entry, or the default if the map is empty.</summary>
        public TValue? FirstValue => map.Count == 0 ? default : map.GetAt(0).Value;
    }

    extension(string text)
    {
        /// <summary>Whether the string is empty.</summary>
        public bool IsEmpty => text.Length == 0;

        /// <summary>Whether the string is not empty.</summary>
        public bool IsNotEmpty => text.Length > 0;

        /// <summary>The text without the characters up to U+0020 at both ends (String.trim of Java).</summary>
        public string JavaTrim() => JavaText.TrimControl(text);

        /// <summary>Whether the text is empty or white space only (String.isBlank of Java).</summary>
        public bool IsBlank => JavaText.Strip(text).Length == 0;

        /// <summary>Whether the whole text matches a regular expression (String.matches of Java).</summary>
        public bool Matches(string regex) => System.Text.RegularExpressions.Regex.IsMatch(text, "^(?:" + regex + ")\\z", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

        /// <summary>Replace every match of a regular expression (String.replaceAll of Java).</summary>
        public string ReplaceAll(string regex, string replacement) => System.Text.RegularExpressions.Regex.Replace(text, regex, replacement, System.Text.RegularExpressions.RegexOptions.CultureInvariant);

        /// <summary>Whether the text has the prefix at the offset (ordinal); false for an offset outside the text.</summary>
        public bool StartsWithAt(string prefix, int offset) => offset >= 0 && offset <= text.Length && text.AsSpan(offset).StartsWith(prefix, StringComparison.Ordinal);

        /// <summary>The number of code points between two UTF-16 indexes.</summary>
        public int CodePointCount(int from, int to) => Arith.CodePointCount(text[from..to]);
    }
}
