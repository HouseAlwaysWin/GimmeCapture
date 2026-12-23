using System;
using System.Collections.Generic;
using GimmeCapture.Services.Core.Infrastructure;
using Xunit;

namespace GimmeCapture.Tests;

/// <summary>
/// The capture overlay lies over every screen, so one whose UI thread is stuck takes the whole desktop with it: no click
/// reached any program and nothing closed it (reported 2026-12-22). <see cref="StuckOverlayGuard"/> takes it off the screen.
/// </summary>
public sealed class StuckOverlayGuardTests
{
    private static readonly IntPtr Window = 42;
    private static readonly TimeSpan Beat = TimeSpan.FromMilliseconds(100);

    private readonly List<IntPtr> _cloaked = [];
    private readonly List<Action> _posted = [];
    private readonly StuckOverlayGuard _guard;
    private bool _shown = true;
    private bool _cloakWorks = true;
    private TimeSpan _now = TimeSpan.FromHours(3);
    private int _back;

    public StuckOverlayGuardTests()
    {
        _guard = new StuckOverlayGuard(
            _ => _shown,
            window =>
            {
                _cloaked.Add(window);
                return _cloakWorks;
            },
            _posted.Add);
    }

    [Fact]
    public void AnOverlayThatAnswers_StaysHoweverLongItIsOpen()
    {
        using var watched = _guard.Watch(Window, () => _back++);

        RunBeats(TimeSpan.FromMinutes(2), stuck: false);

        Assert.Empty(_cloaked);
    }

    [Fact]
    public void AStuckOverlay_IsTakenOffTheScreen_Once_AndHearsOfItWhenTheUiThreadIsBack()
    {
        using var watched = _guard.Watch(Window, () => _back++);

        RunBeats(StuckOverlayGuard.ReleaseAfter - Beat, stuck: true);
        Assert.Empty(_cloaked);
        RunBeats(TimeSpan.FromSeconds(20), stuck: true, from: StuckOverlayGuard.ReleaseAfter - Beat);

        Assert.Equal([Window], _cloaked);
        Assert.Equal(0, _back); // the UI thread is still stuck: only queued for it
        Assert.Single(_posted)();
        Assert.Equal(1, _back);
    }

    [Fact]
    public void TheCloseKeyUnanswered_FreesTheDesktopSooner()
    {
        using var watched = _guard.Watch(Window, () => _back++);
        RunBeats(TimeSpan.FromSeconds(0.5), stuck: true);

        _guard.CloseKeyUnanswered();
        RunBeats(TimeSpan.FromSeconds(1), stuck: true, from: TimeSpan.FromSeconds(0.5));

        Assert.Equal([Window], _cloaked);
    }

    [Fact]
    public void ACloseKeyTheUiThreadHasSinceGotTo_NoLongerCounts()
    {
        using var watched = _guard.Watch(Window, () => _back++);
        _guard.CloseKeyUnanswered();
        RunBeats(Beat, stuck: false);

        RunBeats(TimeSpan.FromSeconds(3), stuck: true);

        Assert.Empty(_cloaked);
    }

    [Fact]
    public void AnOverlaySlowToShow_IsGivenItsTimeFromWhenItShows()
    {
        // The UI thread was stuck building it, with the desktop free all the while.
        _shown = false;
        using var watched = _guard.Watch(Window, () => _back++);
        RunBeats(TimeSpan.FromSeconds(10), stuck: true);

        _shown = true;
        RunBeats(TimeSpan.FromSeconds(4), stuck: true, from: TimeSpan.FromSeconds(10));
        Assert.Empty(_cloaked);
        RunBeats(TimeSpan.FromSeconds(2), stuck: true, from: TimeSpan.FromSeconds(14));

        Assert.Equal([Window], _cloaked);
    }

    [Fact]
    public void AClosedOverlay_IsLeftAlone()
    {
        _guard.Watch(Window, () => _back++).Dispose();

        RunBeats(TimeSpan.FromSeconds(20), stuck: true);

        Assert.Empty(_cloaked);
        Assert.Empty(_posted);
    }

    [Fact]
    public void ClosingAnEarlierOverlay_LeavesTheNextOneWatched()
    {
        var first = _guard.Watch(7, () => { });
        using var second = _guard.Watch(Window, () => _back++);
        first.Dispose();

        RunBeats(TimeSpan.FromSeconds(6), stuck: true);

        Assert.Equal([Window], _cloaked);
    }

    [Fact]
    public void AWindowWindowsWouldNotTakeOff_IsTriedAgain()
    {
        _cloakWorks = false;
        using var watched = _guard.Watch(Window, () => _back++);
        RunBeats(TimeSpan.FromSeconds(6), stuck: true);
        Assert.NotEmpty(_cloaked);
        Assert.Empty(_posted);

        _cloakWorks = true;
        RunBeats(Beat, stuck: true, from: TimeSpan.FromSeconds(6));

        Assert.Single(_posted);
    }

    // The watchdog's beats over `time`; stuck, the UI thread has not answered since `from` before they began.
    private void RunBeats(TimeSpan time, bool stuck, TimeSpan from = default)
    {
        for (TimeSpan t = Beat; t <= time; t += Beat)
        {
            _now += Beat;
            _guard.Beat(stuck ? from + t : TimeSpan.Zero, _now);
        }
    }
}
