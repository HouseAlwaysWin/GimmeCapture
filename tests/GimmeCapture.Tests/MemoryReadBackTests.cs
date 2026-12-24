using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using GimmeCapture.Services.Core.Infrastructure;

namespace GimmeCapture.Tests;

public sealed class MemoryReadBackTests
{
    private const int PageSize = 4096;
    private const int Pages = 512;

    [Fact]
    public void PagesInAnyOrder_BecomeStretches()
    {
        Assert.Equal(
            [new PageRun(3, 3), new PageRun(9, 1), new PageRun(11, 2)],
            PageRuns.From([12, 4, 3, 9, 5, 11, 4]));
        Assert.Empty(PageRuns.From([]));
    }

    [Fact]
    public void AUnion_HoldsBothSets_WithNothingTwice()
    {
        PageRun[] left = [new(1, 4), new(20, 2), new(40, 10)];
        PageRun[] right = [new(3, 5), new(22, 1), new(42, 2), new(60, 1)];

        PageRun[] both = [new(1, 7), new(20, 3), new(40, 10), new(60, 1)];
        Assert.Equal(both, PageRuns.Union(left, right));
        Assert.Equal(both, PageRuns.Union(right, left));
        Assert.Equal(left, PageRuns.Union(left, []));
    }

    [WindowsFact]
    [SupportedOSPlatform("windows")]
    public void PagesTakenOutOfMemory_AreFound_AndAskedForAgain()
    {
        nint block = VirtualAlloc(0, Pages * PageSize, 0x3000, 0x04);
        Assert.NotEqual(0, block);
        ulong first = (ulong)block / PageSize;
        try
        {
            for (int i = 0; i < Pages; i++)
            {
                Marshal.WriteByte(block, i * PageSize, 7);
            }

            var known = PageRuns.From(MemoryReadBack.PagesInMemory());
            Assert.Contains(known, run => run.First <= first && run.First + run.Count >= first + Pages);

            // Unlocking a page that is not locked takes it out of the process's memory.
            VirtualUnlock(block, Pages / 2 * PageSize);

            PageRun[] ours = [new(first, Pages)];
            Assert.Equal([new PageRun(first, Pages / 2)], MemoryReadBack.Lost(ours));
            Assert.Equal(Pages / 2 * PageSize, MemoryReadBack.Request(MemoryReadBack.Lost(ours)));
            Assert.Equal(7, Marshal.ReadByte(block));
        }
        finally
        {
            VirtualFree(block, 0, 0x8000);
        }
    }

    // The heap gives memory back between the capture that used it and the look that asks for it.
    [WindowsFact]
    [SupportedOSPlatform("windows")]
    public void MemoryFreedSince_IsLeftOut()
    {
        nint block = VirtualAlloc(0, Pages * PageSize, 0x3000, 0x04);
        Assert.NotEqual(0, block);
        ulong first = (ulong)block / PageSize;
        try
        {
            VirtualFree(block + (Pages / 4 * PageSize), Pages / 4 * PageSize, 0x4000); // the second quarter

            Assert.Equal(Pages / 4 * 3 * PageSize, MemoryReadBack.Request([new PageRun(first, Pages)]));
            Assert.Equal(0, MemoryReadBack.Request([new PageRun(first + (Pages / 4), Pages / 4)]));
        }
        finally
        {
            VirtualFree(block, 0, 0x8000);
        }
    }

    [DllImport("kernel32.dll")]
    private static extern nint VirtualAlloc(nint address, nint size, uint type, uint protect);

    [DllImport("kernel32.dll")]
    private static extern bool VirtualFree(nint address, nint size, uint type);

    [DllImport("kernel32.dll")]
    private static extern bool VirtualUnlock(nint address, nint size);
}
