using Avalonia;
using ReactiveUI;
using ReactiveUI.Reactive;

namespace GimmeCapture.Models;

/// <summary>
/// What a translation box on the overlay (<see cref="UserSelectionRect"/>) and one left on the desktop
/// (<see cref="TranslationResultItem"/>) have in common: where it is, its text and the size the text is shown at.
/// </summary>
public abstract class TranslationBox : ReactiveObject
{
    /// <summary>The narrowest and lowest box its buttons fit in; a smaller one has them in its right-click menu only.</summary>
    private const double ToolsWidth = 116;
    private const double ToolsHeight = 28;

    private Rect _bounds;
    private Rect? _source;
    private bool _isTranslated;
    private bool _isAudioPanel;
    private string _translatedText = string.Empty;
    private string _originalText = string.Empty;
    private double _inferredFontSize = 12.0;
    private double _displayFontSize = 12.0;
    private double _estimatedTextHeight;
    private bool _isTextOverflowing;

    public Rect Bounds
    {
        get => _bounds;
        set
        {
            // Moved, the box still reads an area of the size that was drawn. Resized by hand, it reads what it covers.
            _source = _source is { } source && value.Size == _bounds.Size
                ? source.Translate(value.Position - _bounds.Position)
                : null;
            SetBounds(value);
        }
    }

    /// <summary>
    /// The area the text is read from: the box as it was drawn. A box that grew to hold its translation covers more of
    /// the screen than that, and reading all of it again would add whatever stands next to the text.
    /// </summary>
    public Rect SourceBounds => _source ?? _bounds;

    /// <summary>Makes the box larger, or smaller again, for its text; <see cref="SourceBounds"/> stays.</summary>
    public void GrowTo(Rect bounds)
    {
        var source = SourceBounds;
        SetBounds(bounds);
        _source = source;
    }

    private void SetBounds(Rect value)
    {
        bool hadRoom = HasRoomForTools;
        this.RaiseAndSetIfChanged(ref _bounds, value, nameof(Bounds));
        if (hadRoom != HasRoomForTools)
        {
            this.RaisePropertyChanged(nameof(HasRoomForTools));
        }
    }

    public bool HasRoomForTools => _bounds.Width >= ToolsWidth && _bounds.Height >= ToolsHeight;

    public bool IsTranslated
    {
        get => _isTranslated;
        set => this.RaiseAndSetIfChanged(ref _isTranslated, value);
    }

    public bool IsAudioPanel
    {
        get => _isAudioPanel;
        set => this.RaiseAndSetIfChanged(ref _isAudioPanel, value);
    }

    public string TranslatedText
    {
        get => _translatedText;
        set => this.RaiseAndSetIfChanged(ref _translatedText, value);
    }

    public string OriginalText
    {
        get => _originalText;
        set => this.RaiseAndSetIfChanged(ref _originalText, value);
    }

    public string PrimaryText => !string.IsNullOrWhiteSpace(TranslatedText) ? TranslatedText : OriginalText;

    /// <summary>The size of the text that was read, guessed from the height of its lines.</summary>
    public double InferredFontSize
    {
        get => _inferredFontSize;
        set => this.RaiseAndSetIfChanged(ref _inferredFontSize, value);
    }

    /// <summary>The size the user set with the box's buttons; null while the box chooses its own.</summary>
    public double? ChosenFontSize { get; set; }

    public double DisplayFontSize
    {
        get => _displayFontSize;
        set => this.RaiseAndSetIfChanged(ref _displayFontSize, value);
    }

    public double EstimatedTextHeight
    {
        get => _estimatedTextHeight;
        set => this.RaiseAndSetIfChanged(ref _estimatedTextHeight, value);
    }

    public bool IsTextOverflowing
    {
        get => _isTextOverflowing;
        set => this.RaiseAndSetIfChanged(ref _isTextOverflowing, value);
    }
}
