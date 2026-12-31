// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
namespace Xena.Xslt.Util;

/// <summary>A reader/writer lock that runs actions under its read or write lock.</summary>
internal sealed class ReadWriteLock
{
    private readonly ReaderWriterLockSlim rwLock = new(LockRecursionPolicy.SupportsRecursion);

    /// <summary>Run an action under the write lock.</summary>
    public void WriteLocked(Action action)
    {
        this.rwLock.EnterWriteLock();
        try
        {
            action();
        }
        finally
        {
            this.rwLock.ExitWriteLock();
        }
    }

    /// <summary>Compute a value under the write lock.</summary>
    public T WriteLockedGet<T>(Func<T> action)
    {
        this.rwLock.EnterWriteLock();
        try
        {
            return action();
        }
        finally
        {
            this.rwLock.ExitWriteLock();
        }
    }

    /// <summary>Compute a value under the read lock.</summary>
    public T ReadLockedGet<T>(Func<T> action)
    {
        this.rwLock.EnterReadLock();
        try
        {
            return action();
        }
        finally
        {
            this.rwLock.ExitReadLock();
        }
    }

    /// <summary>Compute a boolean under the read lock.</summary>
    public bool ReadLockedBoolean(Func<bool> action) => this.ReadLockedGet(action);
}
