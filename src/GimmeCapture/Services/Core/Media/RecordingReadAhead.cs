using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Threading;
using System.Threading.Tasks;
using GimmeCapture.Services.Core.Media.NativeFFmpeg;
using GimmeCapture.Services.Interop;
using Microsoft.Win32.SafeHandles;

namespace GimmeCapture.Services.Core.Media;

/// <summary>
/// Reads the FFmpeg libraries through once, well after a start from a hard disk, so a run's first recording finds them in
/// memory. Loading them a page fault at a time took 4.7 and 6.4 s of <c>Recording.WarmUp</c> on 2026-12-23 and -20, which a
/// recording started meanwhile waits for. On that disk, cold copies loaded in 6.4-7.3 s, and in 45 ms after one read.
/// The disk serves other programs first (<see cref="SetLowPriority"/>). An SSD needs none of it, and nothing is loaded.
/// </summary>
internal static class RecordingReadAhead
{
    /// <summary>Past the sign-in's other programs, which read the same disk.</summary>
    internal static readonly TimeSpan Delay = TimeSpan.FromMinutes(2);

    private static int _scheduled;

    /// <summary>Once a run, however often it is called. Never blocks.</summary>
    internal static void ScheduleAfterStart()
    {
        if (OperatingSystem.IsWindows() && Interlocked.Exchange(ref _scheduled, 1) == 0)
        {
            RunAsync().Forget("Recording.ReadAhead");
        }
    }

    [SupportedOSPlatform("windows")]
    private static async Task RunAsync()
    {
        await Task.Delay(Delay).ConfigureAwait(false);
        string folder = Path.Combine(AppContext.BaseDirectory, "ffmpeg-lib");
        if (FFmpegRuntime.IsInitialized
            || StartupWaitCounters.DriveKind(folder) != "hdd"
            || MemoryReadBack.MemoryLoad() >= MemoryReadBack.BusyMemoryLoad)
        {
            return;
        }

        long started = Stopwatch.GetTimestamp();
        // A thread of its own: it waits on the disk for seconds.
        long bytes = await Task.Factory.StartNew(
            () => ReadThrough(folder), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default)
            .ConfigureAwait(false);
        AppLog.Information(
            "Recording.ReadAhead",
            string.Create(
                CultureInfo.InvariantCulture,
                $"{bytes / (1024.0 * 1024.0):F0} MB in {Stopwatch.GetElapsedTime(started).TotalMilliseconds:F0} ms"));
    }

    /// <summary>Reads the folder's libraries, one after another; returns how many bytes that was.</summary>
    [SupportedOSPlatform("windows")]
    internal static long ReadThrough(string folder)
    {
        long total = 0;
        var buffer = new byte[1 << 20];
        foreach (string file in Directory.EnumerateFiles(folder, "*.dll"))
        {
            try
            {
                using var handle = File.OpenHandle(
                    file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, FileOptions.SequentialScan);
                SetLowPriority(handle);
                long position = 0;
                int read;
                while ((read = RandomAccess.Read(handle, buffer, position)) > 0)
                {
                    position += read;
                }

                total += position;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // The recording loads it then, as it did before.
                AppLog.Debug("Recording.ReadAhead", ex);
            }
        }

        return total;
    }

    // The reads alone: a thread put in Windows' background mode also marks what it reads as the first to be let go of.
    [SupportedOSPlatform("windows")]
    private static void SetLowPriority(SafeFileHandle file)
    {
        const int ioPriorityHint = 12;
        int low = 1;
        if (!SetFileInformationByHandle(file, ioPriorityHint, ref low, sizeof(int)))
        {
            AppLog.Debug("Recording.ReadAhead", $"no low priority: {Marshal.GetLastPInvokeError()}");
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle file, int kind, ref int information, uint size);
}
