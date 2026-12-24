using System.Diagnostics;
using System.IO.MemoryMappedFiles;
using GimmeCapture.Services.Interop;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Xunit.Abstractions;

namespace GimmeCapture.Tests;

/// <summary>
/// Memory Windows moved to the disk, read back a fault at a time against in one request (PrefetchVirtualMemory). A view
/// of a file nothing has read stands in for it: pages in the page file cannot be made to order without starving the
/// machine of memory, and both are read by the same faults from the same disk. Opt-in (READ_BACK_PROBE=1).
/// </summary>
public sealed class ReadBackProbeTests(ITestOutputHelper output)
{
    private const int Megabytes = 120;

    [OptInFact("READ_BACK_PROBE=1")]
    public unsafe void PagesOnTheDisk_ReadOneFaultAtATime_AgainstAllAtOnce()
    {
        string root = Path.Combine(AppContext.BaseDirectory, "read-back-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            output.WriteLine($"disk: {StartupWaitCounters.DriveKind(root) ?? "unknown"}");
            for (int round = 0; round < 2; round++)
            {
                output.WriteLine($"faults alone: {Touch(ColdFile(root, $"a{round}"), prefetch: false)}");
                output.WriteLine($"prefetched:   {Touch(ColdFile(root, $"b{round}"), prefetch: true)}");
            }
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static string ColdFile(string root, string name)
    {
        string path = Path.Combine(root, name);
        var block = new byte[1 << 20];
        new Random(5).NextBytes(block);
        const FileOptions unbuffered = (FileOptions)0x20000000;
        using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 0, unbuffered | FileOptions.WriteThrough);
        nint raw = Marshal.AllocHGlobal(block.Length + 4096);
        nint aligned = (raw + 4095) & ~4095;
        Marshal.Copy(block, 0, aligned, block.Length);
        unsafe
        {
            for (int i = 0; i < Megabytes; i++)
            {
                RandomAccess.Write(file.SafeFileHandle, new ReadOnlySpan<byte>((void*)aligned, block.Length), (long)i << 20);
            }
        }

        Marshal.FreeHGlobal(raw);
        return path;
    }

    private static unsafe string Touch(string path, bool prefetch)
    {
        using var map = MemoryMappedFile.CreateFromFile(path, FileMode.Open, null, 0, MemoryMappedFileAccess.Read);
        using var view = map.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read);
        byte* start = null;
        view.SafeMemoryMappedViewHandle.AcquirePointer(ref start);
        try
        {
            // What a capture touches after a long idle: stretches of 16 pages here and there, in no order.
            var stretches = Enumerable.Range(0, Megabytes * 16).ToArray();
            new Random(11).Shuffle(stretches);
            var watch = Stopwatch.StartNew();
            double read = 0;
            if (prefetch)
            {
                var range = new Range { Address = (nint)start, Bytes = Megabytes << 20 };
                Assert.True(PrefetchVirtualMemory(-1, 1, ref range, 0));
                read = watch.Elapsed.TotalMilliseconds;
            }

            int sum = 0;
            int used = stretches.Length / 2;
            for (int i = 0; i < used; i++)
            {
                for (int page = 0; page < 16; page++)
                {
                    sum += start[((long)stretches[i] * 16 + page) * 4096];
                }
            }

            GC.KeepAlive(sum);
            return $"{read:0} ms to read back, {watch.Elapsed.TotalMilliseconds:0} ms with {used * 16 / 256} MB of {Megabytes} touched";
        }
        finally
        {
            view.SafeMemoryMappedViewHandle.ReleasePointer();
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Range
    {
        public nint Address;
        public nint Bytes;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool PrefetchVirtualMemory(nint process, nint count, ref Range ranges, uint flags);
}
