using System.Threading;
using GimmeCapture.Services.Core.Infrastructure;
using Xunit;

namespace GimmeCapture.Tests;

/// <summary>The threads a user waits on run ahead of other programs' work (<see cref="UiPriority"/>).</summary>
public sealed class UiPriorityTests
{
    [WindowsFact]
    public void AThreadRaisedForItsWork_IsPutBackAfterIt()
    {
        ThreadPriority during = default, after = default;
        var thread = new Thread(() =>
        {
            using (UiPriority.RaiseFor())
            {
                during = Thread.CurrentThread.Priority;
            }

            after = Thread.CurrentThread.Priority;
        });
        thread.Start();
        thread.Join();

        Assert.Equal(ThreadPriority.Highest, during);
        Assert.Equal(ThreadPriority.Normal, after);
    }

    [WindowsFact]
    public void AThreadCalledBackOn_IsRaisedFromItsFirstCall()
    {
        ThreadPriority first = default, second = default;
        var thread = new Thread(() =>
        {
            UiPriority.EnsureThisThreadRaised();
            first = Thread.CurrentThread.Priority;
            UiPriority.EnsureThisThreadRaised();
            second = Thread.CurrentThread.Priority;
        });
        thread.Start();
        thread.Join();

        Assert.Equal(ThreadPriority.Highest, first);
        Assert.Equal(ThreadPriority.Highest, second);
    }

    [WindowsFact]
    public void AThreadOfTheUisOwn_StaysRaised()
    {
        ThreadPriority priority = default;
        var thread = new Thread(() =>
        {
            UiPriority.RaiseThisThread();
            priority = Thread.CurrentThread.Priority;
        });
        thread.Start();
        thread.Join();

        Assert.Equal(ThreadPriority.Highest, priority);
    }
}
