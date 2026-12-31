// Licensed under the Apache License, Version 2.0 (see LICENSE and NOTICE): a .NET port of phoxtrot, Copyright 2026 Philip Helger.
using System.Runtime.ExceptionServices;

namespace Xena.Xslt;

/// <summary>Runs a compilation or a transformation on a thread with a large stack (see <see cref="XsltThreading"/>).</summary>
public static class LargeStackRunner
{
    /// <summary>The stack size of the threads started, 256 MB.</summary>
    public const int StackSize = 256 * 1024 * 1024;

    /// <summary>Run an action on the thread the threading selects and return its result; its exception is rethrown as it is.</summary>
    public static T Run<T>(Func<T> action, string threadName, XsltThreading threading)
    {
        ArgumentNullException.ThrowIfNull(action);
        if (threading == XsltThreading.CallingThread)
            return action();
        T result = default!;
        ExceptionDispatchInfo? error = null;
        var thread = new Thread(
            () =>
            {
                try
                {
                    result = action();
                }
                catch (Exception ex)
                {
                    error = ExceptionDispatchInfo.Capture(ex);
                }
            },
            StackSize)
        {
            Name = threadName,
            IsBackground = true,
            CurrentCulture = Thread.CurrentThread.CurrentCulture,
            CurrentUICulture = Thread.CurrentThread.CurrentUICulture,
        };
        thread.Start();
        thread.Join();
        error?.Throw();
        return result;
    }
}
