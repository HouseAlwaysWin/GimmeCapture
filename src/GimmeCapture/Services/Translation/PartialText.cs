using System;
using System.Diagnostics;
using System.Text;

namespace GimmeCapture.Services.Translation;

/// <summary>Shows a translation while its model still writes it.</summary>
internal static class PartialText
{
    /// <summary>Often enough to read along with; every token would lay the box out again 20-60 times a second.</summary>
    internal static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(120);

    /// <summary>
    /// What to call after each token with all the text so far: <paramref name="show"/> gets the first and then at most one
    /// every <paramref name="interval"/>, cleaned as the finished translation is. Null when there is nobody to show it to.
    /// </summary>
    internal static Action<StringBuilder>? Every(TimeSpan interval, Action<string>? show)
    {
        if (show == null)
        {
            return null;
        }

        long shownAt = 0;
        return text =>
        {
            if (shownAt != 0 && Stopwatch.GetElapsedTime(shownAt) < interval)
            {
                return;
            }

            string part = LlamaSharpTranslationEngine.CleanupTranslationResult(text.ToString());
            if (part.Length > 0)
            {
                shownAt = Stopwatch.GetTimestamp();
                show(part);
            }
        };
    }
}
