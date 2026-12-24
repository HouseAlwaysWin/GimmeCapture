using Avalonia;
using Avalonia.Media;
using GimmeCapture.Models;
using GimmeCapture.Services.Core;
using GimmeCapture.Services.Core.Infrastructure;
using ReactiveUI;
using ReactiveUI.Reactive;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Reactive;
using System.Threading.Tasks;

namespace GimmeCapture.ViewModels.Floating;

internal sealed class FloatingTranslationLayerViewModel : ViewModelBase
{
    private PixelPoint _screenOffset;
    private Size _viewportSize;
    private double _visualScaling = 1.0;
    private Color _borderColor = Color.Parse("#00E5FF");

    public ObservableCollection<TranslationResultItem> Items { get; } = new();

    public PixelPoint ScreenOffset
    {
        get => _screenOffset;
        set => this.RaiseAndSetIfChanged(ref _screenOffset, value);
    }

    public Size ViewportSize
    {
        get => _viewportSize;
        set => this.RaiseAndSetIfChanged(ref _viewportSize, value);
    }

    public double VisualScaling
    {
        get => _visualScaling;
        set => this.RaiseAndSetIfChanged(ref _visualScaling, value);
    }

    /// <summary>The screens, in this window's coordinates: a box grows no further than the one it is on.</summary>
    public IReadOnlyList<Rect> Screens { get; set; } = [];

    public Color BorderColor
    {
        get => _borderColor;
        set => this.RaiseAndSetIfChanged(ref _borderColor, value);
    }

    public ReactiveCommand<TranslationResultItem, Unit> CloseItemCommand { get; }
    public ReactiveCommand<object?, Unit> CopyItemTextCommand { get; }
    public ReactiveCommand<TranslationResultItem, Unit> PinItemCommand { get; }
    public ReactiveCommand<TranslationResultItem, Unit> LargerTranslationTextCommand { get; }
    public ReactiveCommand<TranslationResultItem, Unit> SmallerTranslationTextCommand { get; }

    public string MenuCopyTranslation => Localization["CopyTranslation"] ?? "Copy";
    public string MenuPinTranslation => Localization["MenuPinTranslation"] ?? "Pin";
    public string MenuClose => Localization["MenuClose"] ?? "Close";
    public string InputLabel => Localization["Input"] ?? "Input";
    public string OutputLabel => Localization["Output"] ?? "Output";

    public Func<object?, Task>? CopyAction { get; set; }
    public Func<TranslationResultItem, Task>? PinAction { get; set; }

    public FloatingTranslationLayerViewModel()
    {
        CloseItemCommand = ReactiveCommand.Create<TranslationResultItem>(RemoveItem);
        CopyItemTextCommand = ReactiveCommand.CreateFromTask<object?>(ExecuteCopyAsync);
        PinItemCommand = ReactiveCommand.CreateFromTask<TranslationResultItem>(ExecutePinAsync);
        LargerTranslationTextCommand = ReactiveCommand.Create<TranslationResultItem>(item => ChangeTextSize(item, larger: true));
        SmallerTranslationTextCommand = ReactiveCommand.Create<TranslationResultItem>(item => ChangeTextSize(item, larger: false));
    }

    public void AddItems(System.Collections.Generic.IEnumerable<TranslationResultItem> items)
    {
        foreach (var item in items)
        {
            Items.Add(item);
        }
    }

    /// <summary>Fits the text to a box the user just resized; the box keeps the size they gave it.</summary>
    public void FitTextToResizedBox(TranslationResultItem item)
        => TranslationTextLayoutHelper.Fit(item, ScreenOf(item), grow: false);

    private void ChangeTextSize(TranslationResultItem? item, bool larger)
    {
        if (item != null)
        {
            TranslationTextLayoutHelper.ChangeFontSize(item, ScreenOf(item), larger);
        }
    }

    private Rect ScreenOf(TranslationResultItem item)
        => TranslationTextLayoutHelper.ScreenOf(item.SourceBounds, Screens, ViewportSize);

    public void ClearAll()
    {
        Items.Clear();
    }

    private void RemoveItem(TranslationResultItem? item)
    {
        if (item == null)
        {
            return;
        }

        Items.Remove(item);
    }

    private async Task ExecuteCopyAsync(object? item)
    {
        if (CopyAction != null)
        {
            await CopyAction(item);
        }
    }

    private async Task ExecutePinAsync(TranslationResultItem? item)
    {
        if (item == null || PinAction == null)
        {
            return;
        }

        await PinAction(item);
    }
}
