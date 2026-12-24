using System;
using System.Threading;
using System.Threading.Tasks;
using GimmeCapture.Models;

namespace GimmeCapture.Services.Core.Interfaces;

public interface ITranslationEngine
{
    TranslationEngine EngineType { get; }

    /// <param name="onPartial">
    /// Given the translation so far, now and then while the rest is made, on the thread that makes it. An engine that
    /// cannot tell it apart from the rest of what its model writes never calls it.
    /// </param>
    Task<string> TranslateAsync(
        string text,
        OCRLanguage sourceLang,
        TranslationLanguage targetLang,
        CancellationToken ct = default,
        Action<string>? onPartial = null);
}
