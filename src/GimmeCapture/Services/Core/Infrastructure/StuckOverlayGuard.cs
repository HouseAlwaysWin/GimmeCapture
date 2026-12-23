using System;
using System.Threading;
using Avalonia.Threading;
using GimmeCapture.Services.Interop;

namespace GimmeCapture.Services.Core.Infrastructure;

/// <summary>
/// Gives the desktop back when the UI thread stops answering under the capture overlay. The overlay lies over every
/// screen, above everything, and only the UI thread can close it: while that thread is stuck, no click reaches any program
/// and nothing closes it. So the stall watchdog takes the overlay off the screen from its own thread, by having Windows
/// cloak it, which needs nothing of the stuck thread and lets the mouse through to what is under it at once
/// (hiding a window sends that thread a message and waits). After <see cref="ReleaseAfter"/>, or
/// <see cref="ReleaseAfterCloseKey"/> once the user has pressed the key that closes the overlay. The overlay hears of it on
/// the UI thread, when that is back.
/// </summary>
internal sealed class StuckOverlayGuard
{
    /// <summary>Several times the longest an overlay took to answer with every processor busy (0.9 s).</summary>
    internal static readonly TimeSpan ReleaseAfter = TimeSpan.FromSeconds(5);

    internal static readonly TimeSpan ReleaseAfterCloseKey = TimeSpan.FromSeconds(1);

    internal static StuckOverlayGuard Shared { get; } = new(
        User32.IsWindowVisible,
        Win32Helpers.CloakWindow,
        static action => Dispatcher.UIThread.Post(action, DispatcherPriority.Send));

    private readonly object _gate = new();
    private readonly Func<IntPtr, bool> _isShown;
    private readonly Func<IntPtr, bool> _cloak;
    private readonly Action<Action> _postToUi;
    private Watched? _overlay;
    private TimeSpan? _shownSince;
    private bool _closeKeyPressed;

    private sealed record Watched(IntPtr Window, Action OnUiThreadBack);

    /// <param name="isShown">Whether a window is shown; asked on the watchdog's thread.</param>
    /// <param name="cloak">Takes a window off the screen without its thread, and says whether that worked.</param>
    /// <param name="postToUi">Queues a call on the UI thread, which runs it once it answers again.</param>
    internal StuckOverlayGuard(Func<IntPtr, bool> isShown, Func<IntPtr, bool> cloak, Action<Action> postToUi)
    {
        _isShown = isShown;
        _cloak = cloak;
        _postToUi = postToUi;
    }

    /// <summary>
    /// UI thread, before the overlay is shown, as showing it can be what gets stuck. Until the result is disposed.
    /// </summary>
    /// <param name="onUiThreadBack">Run on the UI thread once it answers again after the overlay was taken off the
    /// screen. The overlay is no longer watched by then.</param>
    internal IDisposable Watch(IntPtr window, Action onUiThreadBack)
    {
        var overlay = new Watched(window, onUiThreadBack);
        lock (_gate)
        {
            _overlay = overlay;
            _shownSince = null;
            _closeKeyPressed = false;
        }

        return System.Reactive.Disposables.Disposable.Create(() =>
        {
            lock (_gate)
            {
                if (ReferenceEquals(_overlay, overlay))
                {
                    _overlay = null;
                }
            }
        });
    }

    /// <summary>The keyboard hook's thread: the UI thread did not answer the key that closes the overlay.</summary>
    internal void CloseKeyUnanswered()
    {
        lock (_gate)
        {
            _closeKeyPressed = true;
        }
    }

    /// <summary>The watchdog's thread, every beat.</summary>
    /// <param name="uiThreadWaiting">How long the UI thread has not answered for, zero when it does.</param>
    /// <param name="now">The time on any clock that only runs forward.</param>
    internal void Beat(TimeSpan uiThreadWaiting, TimeSpan now)
    {
        Watched overlay;
        TimeSpan stuck;
        bool closeKeyPressed;
        lock (_gate)
        {
            if (uiThreadWaiting <= TimeSpan.Zero)
            {
                _closeKeyPressed = false;
            }

            if (_overlay == null || !_isShown(_overlay.Window))
            {
                _shownSince = null;
                return;
            }

            // An overlay slow to be built has not been in anyone's way until it shows.
            _shownSince ??= now;
            TimeSpan shownFor = now - _shownSince.Value;
            stuck = uiThreadWaiting < shownFor ? uiThreadWaiting : shownFor;
            closeKeyPressed = _closeKeyPressed;
            if (stuck < (closeKeyPressed ? ReleaseAfterCloseKey : ReleaseAfter) || !_cloak(_overlay.Window))
            {
                return;
            }

            overlay = _overlay;
            _overlay = null;
        }

        _postToUi(overlay.OnUiThreadBack);
        AppLog.Warning(
            "SnipOverlay.TakenOffScreen",
            $"The UI thread had not answered for {stuck.TotalMilliseconds:F0} ms under the capture overlay"
            + $"{(closeKeyPressed ? ", the key that closes it included" : string.Empty)}, so the desktop was given back.");
    }
}
