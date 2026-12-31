// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of ph-unittest-property of ph-commons, Copyright 2015-2026 Philip Helger.
namespace Xena.Xslt.Tests.Property;

/// <summary>
/// Shrinks a failing choice sequence: shorter is simpler, and of the same length the lexicographically
/// smaller one. The passes delete chunks, zero chunks, minimise single values (binary search) and move
/// amounts to later values, until none of them improves the sequence or the attempts are used up.
/// </summary>
internal sealed class ChoiceShrinker
{
    private static readonly int[] ChunkSizes = [8, 4, 3, 2, 1];
    private const int RedistributeWindow = 8;

    private readonly Func<long[], long[]?> test;
    private readonly int maxAttempts;
    private long[] best = [];

    /// <param name="test">Runs a candidate: the choices it actually used if it still fails the same way, else null.</param>
    /// <param name="maxAttempts">The maximum number of candidates to run.</param>
    internal ChoiceShrinker(Func<long[], long[]?> test, int maxAttempts)
    {
        this.test = test;
        this.maxAttempts = maxAttempts;
    }

    internal int Steps { get; private set; }

    internal int Attempts { get; private set; }

    internal long[] Shrink(long[] failingChoices)
    {
        this.best = failingChoices;
        var improved = true;
        while (improved && this.Attempts < this.maxAttempts)
        {
            improved = false;
            if (this.PassDeleteChunks())
                improved = true;
            if (this.PassZeroChunks())
                improved = true;
            if (this.PassMinimiseValues())
                improved = true;
            if (!improved && this.PassRedistribute())
                improved = true;
        }

        return this.best;
    }

    private static bool IsSmaller(long[] candidate, long[] reference)
    {
        if (candidate.Length != reference.Length)
            return candidate.Length < reference.Length;
        return ((ReadOnlySpan<long>)candidate).SequenceCompareTo(reference) < 0;
    }

    private bool TryCandidate(long[] candidate)
    {
        if (this.Attempts >= this.maxAttempts || !IsSmaller(candidate, this.best))
            return false;
        this.Attempts++;
        var used = this.test(candidate);
        if (used == null || !IsSmaller(used, this.best))
            return false;
        this.best = used;
        this.Steps++;
        return true;
    }

    private static long[] WithoutChunk(long[] src, int index, int size)
    {
        var ret = new long[src.Length - size];
        Array.Copy(src, 0, ret, 0, index);
        Array.Copy(src, index + size, ret, index, src.Length - index - size);
        return ret;
    }

    private bool PassDeleteChunks()
    {
        var improved = false;
        foreach (var size in ChunkSizes)
        {
            var index = this.best.Length - size;
            while (index >= 0 && this.Attempts < this.maxAttempts)
            {
                if (this.TryCandidate(WithoutChunk(this.best, index, size)))
                {
                    improved = true;
                    index = Math.Min(index, this.best.Length - size);
                }
                else
                {
                    index--;
                }
            }
        }

        return improved;
    }

    private bool PassZeroChunks()
    {
        var improved = false;
        foreach (var size in ChunkSizes)
        {
            for (var index = 0; index + size <= this.best.Length && this.Attempts < this.maxAttempts; ++index)
            {
                var allZero = true;
                for (var i = index; i < index + size; ++i)
                {
                    if (this.best[i] != 0)
                    {
                        allZero = false;
                        break;
                    }
                }

                if (!allZero)
                {
                    var candidate = (long[])this.best.Clone();
                    Array.Fill(candidate, 0, index, size);
                    if (this.TryCandidate(candidate))
                        improved = true;
                }
            }
        }

        return improved;
    }

    private static long[] WithValue(long[] src, int index, long value)
    {
        var ret = (long[])src.Clone();
        ret[index] = value;
        return ret;
    }

    private bool PassMinimiseValues()
    {
        var improved = false;
        for (var index = 0; index < this.best.Length && this.Attempts < this.maxAttempts; ++index)
        {
            if (this.best[index] == 0)
                continue;
            if (this.TryCandidate(WithValue(this.best, index, 0)))
            {
                improved = true;
                continue;
            }

            long lo = 0;
            var hi = this.best[index];
            while (lo + 1 < hi && index < this.best.Length && this.Attempts < this.maxAttempts)
            {
                var mid = lo + ((hi - lo) / 2);
                if (this.TryCandidate(WithValue(this.best, index, mid)))
                {
                    improved = true;
                    hi = index < this.best.Length ? this.best[index] : 0;
                }
                else
                {
                    lo = mid;
                }
            }
        }

        return improved;
    }

    private static long[] WithMovedAmount(long[] src, int from, int to, long amount)
    {
        var ret = (long[])src.Clone();
        ret[from] -= amount;
        ret[to] += amount;
        return ret;
    }

    private bool PassRedistribute()
    {
        var improved = false;
        for (var from = 0; from < this.best.Length && this.Attempts < this.maxAttempts; ++from)
        {
            for (var to = from + 1; to < Math.Min(this.best.Length, from + 1 + RedistributeWindow) && this.Attempts < this.maxAttempts; ++to)
            {
                var amount = Math.Min(this.best[from], long.MaxValue - this.best[to]);
                while (amount > 0 && to < this.best.Length && this.Attempts < this.maxAttempts)
                {
                    if (this.TryCandidate(WithMovedAmount(this.best, from, to, amount)))
                    {
                        improved = true;
                        if (to >= this.best.Length)
                            break;
                        amount = Math.Min(amount, Math.Min(this.best[from], long.MaxValue - this.best[to]));
                    }
                    else
                    {
                        amount /= 2;
                    }
                }
            }
        }

        return improved;
    }
}
