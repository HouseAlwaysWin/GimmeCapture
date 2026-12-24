namespace GimmeCapture.Models;

/// <summary>A translation box left on the desktop after the overlay closed.</summary>
public sealed class TranslationResultItem : TranslationBox
{
    public static TranslationResultItem FromSelection(UserSelectionRect selection)
    {
        var item = new TranslationResultItem
        {
            Bounds = selection.SourceBounds,
            IsTranslated = selection.IsTranslated,
            IsAudioPanel = selection.IsAudioPanel,
            TranslatedText = selection.TranslatedText,
            OriginalText = selection.OriginalText,
            InferredFontSize = selection.InferredFontSize,
            ChosenFontSize = selection.ChosenFontSize,
            DisplayFontSize = selection.DisplayFontSize,
            EstimatedTextHeight = selection.EstimatedTextHeight,
            IsTextOverflowing = selection.IsTextOverflowing
        };
        item.GrowTo(selection.Bounds);
        return item;
    }
}
