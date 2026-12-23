using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using GimmeCapture.Services.Interop;
using Xunit;

namespace GimmeCapture.Tests;

/// <summary>
/// <see cref="Win32Helpers.CloakWindow"/> on a window whose own thread is stuck, which is what it is for: hiding that
/// window, or moving it, sends its thread a message and waits. The window is never shown.
/// </summary>
public sealed class CloakStuckWindowTests
{
    [WindowsFact]
    public void AWindowWhoseThreadIsStuck_IsCloakedAtOnce_FromAnotherThread()
    {
        using var stuck = new ManualResetEventSlim();
        IntPtr window = IntPtr.Zero;
        var created = new ManualResetEventSlim();
        var owner = new Thread(() =>
        {
            window = CreateWindowExW(0, "STATIC", "stuck", 0x80000000 /* WS_POPUP */, -20000, -20000, 50, 50, 0, 0, 0, 0);
            created.Set();
            stuck.Wait(); // pumps no message from here on
            DestroyWindow(window);
        });
        owner.Start();
        try
        {
            Assert.True(created.Wait(TimeSpan.FromSeconds(10)));
            Assert.NotEqual(IntPtr.Zero, window);

            bool cloaked = false;
            var other = new Thread(() => cloaked = Win32Helpers.CloakWindow(window));
            var watch = Stopwatch.StartNew();
            other.Start();

            Assert.True(other.Join(TimeSpan.FromSeconds(10)), "cloaking the window waited for its stuck thread");
            Assert.True(cloaked);
            Assert.NotEqual(0, Cloaked(window));

            Win32Helpers.UncloakWindow(window);
            Assert.Equal(0, Cloaked(window));
        }
        finally
        {
            stuck.Set();
            owner.Join(TimeSpan.FromSeconds(10));
        }
    }

    [WindowsFact]
    public void AWindowThatIsGone_IsReportedAsNotCloaked()
    {
        Assert.False(Win32Helpers.CloakWindow(IntPtr.Zero));
        Assert.False(Win32Helpers.CloakWindow(0x7FFFFFF0));
    }

    private static int Cloaked(IntPtr window)
    {
        Assert.Equal(0, DwmGetWindowAttribute(window, 14 /* DWMWA_CLOAKED */, out int cloaked, sizeof(int)));
        return cloaked;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateWindowExW(
        uint exStyle, string className, string name, uint style, int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);

    [DllImport("user32.dll")]
    private static extern bool DestroyWindow(IntPtr window);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr window, int attribute, out int value, int size);
}
