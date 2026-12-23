using System;
using System.Threading;
using System.Threading.Tasks;
using GimmeCapture.Services.Core.Media.NativeFFmpeg;
using Xunit;

namespace GimmeCapture.Tests;

/// <summary>
/// A recording reads the screen at its own rate and loses what it is late for: at normal priority, behind two busy programs
/// to each processor, a 30 fps recording got 20 frames a second.
/// </summary>
public sealed class RecordingThreadPriorityTests
{
    [WindowsFact]
    public async Task TheCaptureRunsAheadOfOtherPrograms()
    {
        using var session = new FakeSession();
        ThreadPriority during = default;

        bool started = await session.Run((_, firstFrame) =>
        {
            during = Thread.CurrentThread.Priority;
            firstFrame.TrySetResult(true);
        });
        await session.StopAsync();

        Assert.True(started);
        Assert.Equal(ThreadPriority.Highest, during);
    }

    private sealed class FakeSession : LibavRecordingSession
    {
        protected override TimeSpan StartupGateTimeout => TimeSpan.FromSeconds(20);

        protected override TimeSpan DisposeWait => TimeSpan.FromSeconds(5);

        protected override bool OnStartupGateTimedOut() => false;

        public Task<bool> Run(Action<CancellationToken, TaskCompletionSource<bool>> transcode) => StartWorker(transcode);
    }
}
