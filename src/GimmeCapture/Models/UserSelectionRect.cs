using Avalonia;
using ReactiveUI;
using ReactiveUI.Reactive;

namespace GimmeCapture.Models;

/// <summary>
/// 翻譯模式下的操作工具類型
/// </summary>
public enum TranslationTool
{
    Cursor, // 一般模式 (編輯與功能選單模式)
    Single, // 單選模式 (截圖模式一致)
    Multi,  // 多選模式
    Audio   // 音訊模式（固定翻譯框）
}

/// <summary>
/// 翻譯模式下使用者圈選的矩形區域
/// </summary>
public class UserSelectionRect : TranslationBox
{
    private bool _isAutoDetectEnabled;
    public bool IsAutoDetectEnabled
    {
        get => _isAutoDetectEnabled;
        set => this.RaiseAndSetIfChanged(ref _isAutoDetectEnabled, value);
    }

    private string _lastOcrText = string.Empty;
    public string LastOcrText
    {
        get => _lastOcrText;
        set => this.RaiseAndSetIfChanged(ref _lastOcrText, value);
    }
    
    private byte[]? _lastPixels;
    public byte[]? LastPixels
    {
        get => _lastPixels;
        set => this.RaiseAndSetIfChanged(ref _lastPixels, value);
    }

    private int _lastPixelWidth;
    public int LastPixelWidth
    {
        get => _lastPixelWidth;
        set => this.RaiseAndSetIfChanged(ref _lastPixelWidth, value);
    }

    private int _lastPixelHeight;
    public int LastPixelHeight
    {
        get => _lastPixelHeight;
        set => this.RaiseAndSetIfChanged(ref _lastPixelHeight, value);
    }

    private int _consecutiveTranslationMisses;
    public int ConsecutiveTranslationMisses
    {
        get => _consecutiveTranslationMisses;
        set => this.RaiseAndSetIfChanged(ref _consecutiveTranslationMisses, value);
    }
}
