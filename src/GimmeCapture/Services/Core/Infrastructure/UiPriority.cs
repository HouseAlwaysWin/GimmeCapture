using System;
using System.Threading;

namespace GimmeCapture.Services.Core.Infrastructure;

/// <summary>
/// The priority of the threads a user waits on: the UI thread, Avalonia's render thread, and a pool thread while the UI
/// thread waits for what it is doing. The capture overlay covers every screen, so while those threads wait for a processor
/// behind other programs, the whole desktop does. At normal priority, with two busy programs to each processor, a run's
/// first overlay took 16 s to open and Esc 2 s to close it, on 0.9 s of processor time, and it looked hung with the mouse
/// under it; above them it took 0.9 s. These threads are idle nearly all the time, so nothing else is held up for long.
/// The work that keeps a processor busy, reading text or encoding, stays at normal priority.
/// <para>A recording's threads as well: they do little, but at their moment. At normal priority under the same load, a
/// 30 fps recording of 1280x720 got 20 frames a second, and stopping it took 7 s.</para>
/// </summary>
internal static class UiPriority
{
    internal const ThreadPriority Level = ThreadPriority.Highest;

    /// <summary>For good: the thread is the UI's or the renderer's own.</summary>
    internal static void RaiseThisThread() => TrySet(Level);

    /// <summary>For a thread some library made and calls back on, cheap enough for every call.</summary>
    internal static void EnsureThisThreadRaised()
    {
        if (Thread.CurrentThread.Priority != Level)
        {
            TrySet(Level);
        }
    }

    /// <summary>Until the result is disposed, on the same thread: for a pool thread, which goes on to other work.</summary>
    internal static Raised RaiseFor()
    {
        ThreadPriority before = Thread.CurrentThread.Priority;
        TrySet(Level);
        return new Raised(before);
    }

    // A thread that cannot be raised works as it did before.
    private static void TrySet(ThreadPriority priority)
    {
        try
        {
            Thread.CurrentThread.Priority = priority;
        }
        catch (Exception ex) when (ex is ThreadStateException or OutOfMemoryException)
        {
            AppLog.Debug("UiPriority.Set", ex);
        }
    }

    internal readonly struct Raised(ThreadPriority before) : IDisposable
    {
        public void Dispose() => TrySet(before);
    }
}
