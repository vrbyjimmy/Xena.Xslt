// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using System.Diagnostics.CodeAnalysis;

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

        /// <summary>The element at an index.</summary>
        public T Get(int index) => list[index];

        /// <summary>Append all elements.</summary>
        public void AddAll(IEnumerable<T> items) => list.AddRange(items);

        /// <summary>Remove and return the last element.</summary>
        public T RemoveLast()
        {
            var ret = list[^1];
            list.RemoveAt(list.Count - 1);
            return ret;
        }

        /// <summary>A copy of the elements from <paramref name="from"/> (inclusive) to <paramref name="to"/> (exclusive).</summary>
        public List<T> SubList(int from, int to) => list.GetRange(from, to - from);

        /// <summary>Whether an element matches.</summary>
        public bool ContainsAny(Predicate<T> filter) => list.Exists(filter);

        /// <summary>Whether no element matches.</summary>
        public bool ContainsNone(Predicate<T> filter) => !list.Exists(filter);

        /// <summary>The first element, or the default if the list is empty.</summary>
        [return: MaybeNull]
        public T FirstOrNull() => list.Count == 0 ? default : list[0];

        /// <summary>The last element, or the default if the list is empty.</summary>
        [return: MaybeNull]
        public T LastOrNull() => list.Count == 0 ? default : list[^1];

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
    {
        /// <summary>Whether the map has no entry.</summary>
        public bool IsEmpty => map.Count == 0;

        /// <summary>Whether the map has an entry.</summary>
        public bool IsNotEmpty => map.Count > 0;

        /// <summary>The value of a key, or the default if there is none.</summary>
        [return: MaybeNull]
        public TValue Get(TKey key) => map.TryGetValue(key, out var ret) ? ret : default;

        /// <summary>Set the value of a key; the previous value, or the default if there was none.</summary>
        [return: MaybeNull]
        public TValue Put(TKey key, TValue value)
        {
            map.TryGetValue(key, out var ret);
            map[key] = value;
            return ret;
        }

        /// <summary>Set the value of a key that has none; the existing value, or the default if it was set.</summary>
        [return: MaybeNull]
        public TValue PutIfAbsent(TKey key, TValue value)
        {
            if (map.TryGetValue(key, out var ret))
                return ret;
            map[key] = value;
            return default;
        }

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
        [return: MaybeNull]
        public TValue FirstValue() => map.Count == 0 ? default : map.GetAt(0).Value;
    }

    extension(string text)
    {
        /// <summary>Whether the string is empty.</summary>
        public bool IsEmpty => text.Length == 0;

        /// <summary>Whether the string is not empty.</summary>
        public bool IsNotEmpty => text.Length > 0;
    }
}
