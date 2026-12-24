using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Threading;
using System.Threading.Tasks;
using GimmeCapture.Services.Interop;

namespace GimmeCapture.Services.Core.Infrastructure;

/// <summary>
/// Keeps what a capture uses in memory while the app sits in the tray. After hours of that, Windows has given the app's
/// memory to other programs, and the next capture read it back from the page file and the app's own files a fault at a
/// time: on 2026-12-19 and -20, 17 and 7 hours after the capture before, the overlay took 1.6 and 3.4 s to open instead of
/// 0.1, the UI thread waiting at 2% of a processor through 27,000 page faults. Read in one request the same memory takes a
/// tenth of the time: 60 MB of pages off that hard disk took 9.6-11.5 s a fault at a time and 1.0 s at once
/// (<c>ReadBackProbeTests</c>).
/// <para>
/// So after a capture this notes which pages the app has in memory, and from then on looks every
/// <see cref="Interval"/> for the ones it has lost and asks for them all together. That only brings them back into memory
/// Windows may still take, and none are asked for while the machine is short of it (<see cref="BusyMemoryLoad"/>); a
/// hotkey press after a long idle asks whatever the load. Windows only: nothing else here has been seen to need it.
/// </para>
/// </summary>
internal static class MemoryReadBack
{
    /// <summary>How often the idle app looks. Pages Windows has only set aside cost nothing to ask for again.</summary>
    internal static readonly TimeSpan Interval = TimeSpan.FromMinutes(5);

    /// <summary>The share of the machine's memory in use, in percent, from which the app leaves the rest to others.</summary>
    internal const int BusyMemoryLoad = 90;

    /// <summary>
    /// How many looks after a use write the pages down instead: OCR is unloaded 2 minutes after one, and the idle trim,
    /// which moves the managed heap, runs 5 minutes after that.
    /// </summary>
    internal const int SettlingLooks = 2;

    /// <summary>Looks without a use after which a press asks for the pages itself: half an hour.</summary>
    internal const int LongIdleLooks = 6;

    private const int PageSize = 4096;
    private static readonly TimeSpan WorthALine = TimeSpan.FromMilliseconds(100);
    private static readonly object Gate = new();
    private static List<PageRun> _pages = new();
    private static Timer? _timer;
    private static int _looks;
    private static int _reading;

    /// <summary>
    /// A capture has ended, or the overlay's idle warm-up: the pages in memory now are the ones the next needs. Never
    /// blocks.
    /// </summary>
    internal static void NoteUse()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        Volatile.Write(ref _looks, 0);
        lock (Gate)
        {
            _timer ??= new Timer(static _ => Look(), null, Interval, Interval);
        }
    }

    /// <summary>From the hotkey thread, at a press: after a long idle, asks for what the capture is about to need.</summary>
    internal static void OnPress()
    {
        if (OperatingSystem.IsWindows() && Volatile.Read(ref _looks) >= LongIdleLooks)
        {
            Task.Run(ReadBackAtPress).Forget("MemoryReadBack.Press");
        }
    }

    [SupportedOSPlatform("windows")]
    private static void ReadBackAtPress() => ReadBack(whateverTheLoad: true);

    private static void Look()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        try
        {
            int look = Interlocked.Increment(ref _looks);
            if (look > SettlingLooks)
            {
                ReadBack(whateverTheLoad: false);
                return;
            }

            var pages = PageRuns.From(PagesInMemory());
            lock (Gate)
            {
                // The first replaces what an earlier use left. The second adds to it, so a page lost in between stays.
                _pages = look == 1 ? pages : PageRuns.Union(_pages, pages);
            }
        }
        catch (Exception ex)
        {
            // Any failure at all: an exception left on a timer's thread would end the process.
            AppLog.Debug("MemoryReadBack.Look", ex);
        }
    }

    [SupportedOSPlatform("windows")]
    private static void ReadBack(bool whateverTheLoad)
    {
        if ((!whateverTheLoad && MemoryLoad() >= BusyMemoryLoad) || Interlocked.Exchange(ref _reading, 1) != 0)
        {
            return;
        }

        try
        {
            List<PageRun> pages;
            lock (Gate)
            {
                pages = _pages;
            }

            var lost = Lost(pages);
            long started = Stopwatch.GetTimestamp();
            long bytes = Request(lost);
            TimeSpan took = Stopwatch.GetElapsedTime(started);
            if (took >= WorthALine)
            {
                AppLog.Information(
                    "MemoryReadBack",
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"{bytes / (1024.0 * 1024.0):F0} MB in {took.TotalMilliseconds:F0} ms {(whateverTheLoad ? "at a press" : "while idle")}"));
            }
        }
        finally
        {
            Volatile.Write(ref _reading, 0);
        }
    }

    /// <summary>The numbers of the pages this process has in memory, in no order.</summary>
    [SupportedOSPlatform("windows")]
    internal static unsafe ulong[] PagesInMemory()
    {
        // The first entry is their count. More can come in between two calls, so there is room for some.
        nuint entries = (nuint)(Environment.WorkingSet / PageSize) + 4096;
        for (int attempt = 0; attempt < 4; attempt++, entries += entries / 2)
        {
            ulong* buffer = (ulong*)NativeMemory.Alloc(entries, sizeof(ulong));
            try
            {
                if (K32QueryWorkingSet(Kernel32.GetCurrentProcess(), buffer, checked((uint)(entries * sizeof(ulong)))))
                {
                    var pages = new ulong[(int)buffer[0]];
                    for (int i = 0; i < pages.Length; i++)
                    {
                        pages[i] = buffer[i + 1] >> 12;
                    }

                    return pages;
                }
            }
            finally
            {
                NativeMemory.Free(buffer);
            }
        }

        return Array.Empty<ulong>();
    }

    /// <summary>The pages of <paramref name="runs"/> no longer in this process's memory.</summary>
    [SupportedOSPlatform("windows")]
    internal static unsafe List<PageRun> Lost(IReadOnlyList<PageRun> runs)
    {
        const int batch = 256;
        var lost = new List<PageRun>();
        var asked = stackalloc WorkingSetExInformation[batch];
        foreach (var run in runs)
        {
            for (ulong done = 0; done < run.Count;)
            {
                int count = (int)Math.Min(batch, run.Count - done);
                for (int i = 0; i < count; i++)
                {
                    asked[i] = new WorkingSetExInformation { Address = (nuint)((run.First + done + (ulong)i) * PageSize) };
                }

                if (K32QueryWorkingSetEx(Kernel32.GetCurrentProcess(), asked, (uint)(count * sizeof(WorkingSetExInformation))))
                {
                    for (int i = 0; i < count; i++)
                    {
                        if ((asked[i].Attributes & 1) == 0)
                        {
                            PageRuns.Add(lost, run.First + done + (ulong)i, 1);
                        }
                    }
                }

                done += (ulong)count;
            }
        }

        return lost;
    }

    /// <summary>
    /// Asks for <paramref name="runs"/> in one go and waits for the disk; returns how many bytes that was. What has been
    /// freed since is left out.
    /// </summary>
    [SupportedOSPlatform("windows")]
    internal static unsafe long Request(IReadOnlyList<PageRun> runs)
    {
        var ranges = new List<MemoryRange>(runs.Count);
        long bytes = 0;
        foreach (var run in runs)
        {
            nuint address = (nuint)(run.First * PageSize);
            nuint end = address + (nuint)(run.Count * PageSize);
            while (address < end
                && VirtualQuery(address, out var region, (nuint)sizeof(MemoryBasicInformation)) != 0)
            {
                nuint regionEnd = Math.Min(region.BaseAddress + region.RegionSize, end);
                const uint committed = 0x1000;
                if (region.State == committed)
                {
                    ranges.Add(new MemoryRange { Address = address, Bytes = regionEnd - address });
                    bytes += (long)(regionEnd - address);
                }

                address = regionEnd;
            }
        }

        if (ranges.Count == 0)
        {
            return 0;
        }

        fixed (MemoryRange* first = CollectionsMarshal.AsSpan(ranges))
        {
            return PrefetchVirtualMemory(Kernel32.GetCurrentProcess(), (nuint)ranges.Count, first, 0) ? bytes : 0;
        }
    }

    /// <summary>How much of the machine's memory is in use, in percent; 0 when Windows does not say.</summary>
    [SupportedOSPlatform("windows")]
    internal static unsafe uint MemoryLoad()
    {
        var status = new MemoryStatus { Length = (uint)sizeof(MemoryStatus) };
        return GlobalMemoryStatusEx(ref status) ? status.Load : 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WorkingSetExInformation
    {
        public nuint Address;
        public nuint Attributes;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryRange
    {
        public nuint Address;
        public nuint Bytes;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryBasicInformation
    {
        public nuint BaseAddress;
        public nuint AllocationBase;
        public uint AllocationProtect;
        public ushort PartitionId;
        public nuint RegionSize;
        public uint State;
        public uint Protect;
        public uint Type;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        public uint Length;
        public uint Load;
        public ulong TotalPhysical;
        public ulong AvailablePhysical;
        public ulong TotalPageFile;
        public ulong AvailablePageFile;
        public ulong TotalVirtual;
        public ulong AvailableVirtual;
        public ulong AvailableExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern unsafe bool K32QueryWorkingSet(IntPtr process, ulong* pages, uint bytes);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern unsafe bool K32QueryWorkingSetEx(IntPtr process, WorkingSetExInformation* pages, uint bytes);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nuint VirtualQuery(nuint address, out MemoryBasicInformation region, nuint length);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern unsafe bool PrefetchVirtualMemory(IntPtr process, nuint count, MemoryRange* ranges, uint flags);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);
}

/// <summary>A stretch of memory pages: the first one's number and how many.</summary>
internal readonly record struct PageRun(ulong First, ulong Count);

/// <summary>Stretches of pages, kept in order, apart from one another and never touching.</summary>
internal static class PageRuns
{
    /// <summary>The stretches <paramref name="pages"/>, in any order, make up. Sorts the array it is given.</summary>
    internal static List<PageRun> From(ulong[] pages)
    {
        Array.Sort(pages);
        var runs = new List<PageRun>();
        foreach (ulong page in pages)
        {
            Add(runs, page, 1);
        }

        return runs;
    }

    internal static List<PageRun> Union(IReadOnlyList<PageRun> left, IReadOnlyList<PageRun> right)
    {
        var runs = new List<PageRun>();
        int l = 0;
        int r = 0;
        while (l < left.Count || r < right.Count)
        {
            var next = r == right.Count || (l < left.Count && left[l].First <= right[r].First) ? left[l++] : right[r++];
            Add(runs, next.First, next.Count);
        }

        return runs;
    }

    /// <summary>Adds a stretch that begins no earlier than the last of <paramref name="runs"/>.</summary>
    internal static void Add(List<PageRun> runs, ulong first, ulong count)
    {
        if (runs.Count > 0 && first <= runs[^1].First + runs[^1].Count)
        {
            ulong end = Math.Max(runs[^1].First + runs[^1].Count, first + count);
            runs[^1] = new PageRun(runs[^1].First, end - runs[^1].First);
        }
        else
        {
            runs.Add(new PageRun(first, count));
        }
    }
}
