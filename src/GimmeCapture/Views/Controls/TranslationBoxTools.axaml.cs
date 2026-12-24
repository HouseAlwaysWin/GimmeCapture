using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.VisualTree;

namespace GimmeCapture.Views.Controls;

/// <summary>
/// The buttons of a translation box, on the overlay and on the desktop: smaller and larger text, copy, close. Each
/// command gets the box, which is this control's DataContext.
/// </summary>
public partial class TranslationBoxTools : UserControl
{
    public static readonly StyledProperty<ICommand?> SmallerCommandProperty =
        AvaloniaProperty.Register<TranslationBoxTools, ICommand?>(nameof(SmallerCommand));

    public ICommand? SmallerCommand
    {
        get => GetValue(SmallerCommandProperty);
        set => SetValue(SmallerCommandProperty, value);
    }

    public static readonly StyledProperty<ICommand?> LargerCommandProperty =
        AvaloniaProperty.Register<TranslationBoxTools, ICommand?>(nameof(LargerCommand));

    public ICommand? LargerCommand
    {
        get => GetValue(LargerCommandProperty);
        set => SetValue(LargerCommandProperty, value);
    }

    public static readonly StyledProperty<ICommand?> CopyCommandProperty =
        AvaloniaProperty.Register<TranslationBoxTools, ICommand?>(nameof(CopyCommand));

    public ICommand? CopyCommand
    {
        get => GetValue(CopyCommandProperty);
        set => SetValue(CopyCommandProperty, value);
    }

    public static readonly StyledProperty<ICommand?> CloseCommandProperty =
        AvaloniaProperty.Register<TranslationBoxTools, ICommand?>(nameof(CloseCommand));

    public ICommand? CloseCommand
    {
        get => GetValue(CloseCommandProperty);
        set => SetValue(CloseCommandProperty, value);
    }

    public TranslationBoxTools()
    {
        InitializeComponent();
    }

    /// <summary>
    /// Whether a press there is for a button or the scroll bar in a box. Both windows drag the box by any other press.
    /// </summary>
    public static bool TakesPress(Control? source)
        => source is Button or ScrollBar
            || source?.FindAncestorOfType<TranslationBoxTools>() != null
            || source?.FindAncestorOfType<ScrollBar>() != null;
}
