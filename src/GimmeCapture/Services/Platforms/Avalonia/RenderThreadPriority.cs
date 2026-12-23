using System.Threading;
using Avalonia;
using Avalonia.Media;
using Avalonia.Rendering.Composition;
using GimmeCapture.Services.Core.Infrastructure;

namespace GimmeCapture.Services.Platforms.Avalonia;

/// <summary>
/// Raises the thread Avalonia renders every window on (<see cref="UiPriority"/>). It is Avalonia's own, so it is reached by
/// a message to a composition visual, which that thread takes. Left at normal priority behind two busy programs to each
/// processor, a frame of the overlay drawn on the processor took 486 ms to reach the screen, against 32.
/// </summary>
internal static class RenderThreadPriority
{
    /// <summary>UI thread, with <paramref name="shown"/> in a window that has been shown.</summary>
    internal static void Raise(Visual shown)
    {
        if (ElementComposition.GetElementVisual(shown) is { } visual)
        {
            visual.Compositor.CreateCustomVisual(new Handler()).SendHandlerMessage(string.Empty);
        }
    }

    private sealed class Handler : CompositionCustomVisualHandler
    {
        public override void OnMessage(object message)
        {
            // A platform that renders from a pool timer has no thread of its own to raise.
            if (!Thread.CurrentThread.IsThreadPoolThread)
            {
                UiPriority.RaiseThisThread();
            }
        }

        public override void OnRender(ImmediateDrawingContext drawingContext)
        {
        }
    }
}
