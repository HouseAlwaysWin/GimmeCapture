using System;
using System.Threading;
using System.Threading.Tasks;
using GimmeCapture.Services.Core.Infrastructure;

namespace GimmeCapture.Tests;

/// <summary>
/// The gate that stops a shared native resource being disposed while it is in use. This exists because the OCR
/// runtime disposed its ONNX sessions on a language switch while another thread was mid-inference on them, which
/// killed the process with an access violation (0xC0000005) — an unrecoverable native fault, not a catchable
/// exception. Every rule below is what prevents that.
/// </summary>
public class ResourceUseGateTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan Settle = TimeSpan.FromMilliseconds(150);

    [Fact]
    public void BeginUse_AllowsConcurrentUsers()
    {
        var gate = new ResourceUseGate();

        using var first = gate.BeginUse();
        using var second = gate.BeginUse();

        Assert.Equal(2, gate.ActiveUses);
    }

    [Fact]
    public void EndingAUse_ReleasesIt()
    {
        var gate = new ResourceUseGate();

        using (gate.BeginUse())
        {
            Assert.Equal(1, gate.ActiveUses);
        }

        Assert.Equal(0, gate.ActiveUses);
    }

    [Fact]
    public void DisposingAUseTwice_DoesNotDoubleRelease()
    {
        var gate = new ResourceUseGate();

        var use = gate.BeginUse();
        use.Dispose();
        use.Dispose();

        Assert.Equal(0, gate.ActiveUses);
    }

    [Fact]
    public Task TryBeginExclusive_WaitsForAnInFlightUseToFinish() => OwnThread.Run(() =>
    {
        // The crash: exclusive access is "dispose the sessions", so it must never start while an inference holds them.
        var gate = new ResourceUseGate();
        var use = gate.BeginUse();

        var exclusive = OwnThread.Run(() =>
        {
            bool acquired = gate.TryBeginExclusive(Timeout, out var scope);
            scope?.Dispose();
            return acquired;
        });

        Assert.False(EndsWithin(exclusive, Settle), "exclusive access started while a use was still in flight");

        use.Dispose();

        Assert.True(EndsWithin(exclusive, Timeout) && exclusive.Result);
    });

    [Fact]
    public async Task BeginUse_BlocksWhileExclusiveIsHeld()
    {
        var gate = new ResourceUseGate();
        Assert.True(gate.TryBeginExclusive(Timeout, out var exclusive));

        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var use = OwnThread.Run(() =>
        {
            using var scope = gate.BeginUse();
            started.TrySetResult();
        });

        var finished = await Task.WhenAny(started.Task, OwnThread.Delay(Settle));
        Assert.False(finished == started.Task, "a use started while the resource was being swapped out");

        exclusive!.Dispose();

        await use.WaitAsync(Timeout);
    }

    [Fact]
    public Task TryBeginExclusive_IsMutuallyExclusive() => OwnThread.Run(() =>
    {
        var gate = new ResourceUseGate();
        Assert.True(gate.TryBeginExclusive(Timeout, out var first));

        var second = OwnThread.Run(() =>
        {
            bool acquired = gate.TryBeginExclusive(Timeout, out var scope);
            scope?.Dispose();
            return acquired;
        });

        Assert.False(EndsWithin(second, Settle));

        first!.Dispose();

        Assert.True(EndsWithin(second, Timeout) && second.Result);
    });

    [Fact]
    public async Task TryBeginExclusive_TimesOut_AndLeavesTheGateUsable()
    {
        // A wedged inference must degrade to "skip the swap", never to "block every future use forever".
        var gate = new ResourceUseGate();
        using var stuck = gate.BeginUse();

        Assert.False(gate.TryBeginExclusive(TimeSpan.FromMilliseconds(100), out var scope));
        Assert.Null(scope);

        var laterUse = OwnThread.Run(() =>
        {
            using var use = gate.BeginUse();
            return true;
        });

        Assert.True(await laterUse.WaitAsync(Timeout));
    }

    [Fact]
    public void TryBeginExclusive_WhenIdle_SucceedsImmediately()
    {
        var gate = new ResourceUseGate();

        Assert.True(gate.TryBeginExclusive(TimeSpan.Zero, out var scope));

        scope!.Dispose();
        Assert.True(gate.TryBeginExclusive(TimeSpan.Zero, out var again));
        again!.Dispose();
    }

    // On a thread of its own from start to finish. The swap gives up after its timeout, and that ran out while the test,
    // resuming on the pool after an await, waited for a thread there under the full suite's load: the use it had to end
    // was still going, with nothing wrong with the gate.
    [Fact]
    public Task ExclusiveAccess_TakesPriorityOverNewUses() => OwnThread.Run(() =>
    {
        // Without writer preference a steady stream of captures could starve the swap indefinitely.
        var gate = new ResourceUseGate();
        var firstUse = gate.BeginUse();

        var exclusive = OwnThread.Run(() =>
        {
            bool acquired = gate.TryBeginExclusive(Timeout, out var scope);
            Thread.Sleep(50);
            scope?.Dispose();
            return acquired;
        });

        // The exclusive waiter claims the gate before a new use arrives. A fixed 150 ms pause stood in for that, and
        // under the full suite's load it was not enough: the waiter's thread had not run yet, and the use went in.
        Assert.True(SpinWait.SpinUntil(() => gate.IsExclusiveClaimed, Timeout), "the swap never claimed the gate");

        var queuedUse = OwnThread.Run(() =>
        {
            using var scope = gate.BeginUse();
            return true;
        });

        Assert.False(EndsWithin(queuedUse, Settle), "a new use jumped ahead of a waiting swap");

        firstUse.Dispose();

        Assert.True(EndsWithin(exclusive, Timeout) && exclusive.Result, "the swap did not get the gate");
        Assert.True(EndsWithin(queuedUse, Timeout) && queuedUse.Result, "the queued use never got in");
    });

    private static bool EndsWithin(Task task, TimeSpan time) => task.Wait(time);
}
