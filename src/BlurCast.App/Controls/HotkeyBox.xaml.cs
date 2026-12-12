using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using BlurCast.Core.Models;

namespace BlurCast.App.Controls;

public partial class HotkeyBox : UserControl
{
    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(
        nameof(Value), typeof(HotkeyBinding), typeof(HotkeyBox),
        new FrameworkPropertyMetadata(HotkeyBinding.None, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnValueChanged));

    private bool _capturing;
    private string _error = string.Empty;

    public HotkeyBox()
    {
        InitializeComponent();
    }

    public HotkeyBinding Value
    {
        get => (HotkeyBinding)GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    public event EventHandler? CaptureStarted;
    public event EventHandler? CaptureEnded;
    public event EventHandler? HotkeyChanged;

    private static void OnValueChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is HotkeyBox box && !box._capturing)
            box.UpdateVisualState();
    }

    private void Root_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        Focus();
        e.Handled = true;
    }

    private void Root_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (_capturing) return;
        _capturing = true;
        _error = string.Empty;
        CaptureStarted?.Invoke(this, EventArgs.Empty);
        UpdateVisualState();
        HintText.Text = "Press new shortcut…";
        HintText.FontFamily = (FontFamily)FindResource("BodyFont");
        HintText.FontSize = 10;
        HintText.Foreground = (Brush)FindResource("AccentBrightBrush");
    }

    private void Root_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        EndCapture();
    }

    private void Root_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (!_capturing) return;
        e.Handled = true;

        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift
            or Key.LWin or Key.RWin)
        {
            HintText.Text = FormatModifiers(Keyboard.Modifiers) + (Keyboard.Modifiers == ModifierKeys.None ? "…" : string.Empty);
            return;
        }

        if (key == Key.Escape)
        {
            EndCapture();
            Keyboard.ClearFocus();
            return;
        }

        if (key == Key.Tab)
        {
            EndCapture();
            return;
        }

        var modifiers = ToHotkeyModifiers(Keyboard.Modifiers);
        var virtualKey = (uint)KeyInterop.VirtualKeyFromKey(key);
        if (virtualKey == 0)
        {
            HintText.Text = "Unsupported key";
            return;
        }

        var binding = new HotkeyBinding(virtualKey, modifiers);
        if (!binding.IsSafeGlobalHotkey)
        {
            _error = "Add Ctrl, Alt, Shift or Win";
            HintText.Text = _error;
            HintText.Foreground = (Brush)FindResource("WarningBrush");
            return;
        }

        SetCurrentValue(ValueProperty, binding);
        HotkeyChanged?.Invoke(this, EventArgs.Empty);
        EndCapture();
        Keyboard.ClearFocus();
    }

    private void EndCapture()
    {
        if (!_capturing) return;
        _capturing = false;
        CaptureEnded?.Invoke(this, EventArgs.Empty);
        UpdateVisualState();
    }

    private void UpdateVisualState()
    {
        Surface.BorderBrush = _capturing ? (Brush)FindResource("AccentBrush") : (Brush)FindResource("BorderBrush");
        Surface.Background = _capturing ? (Brush)FindResource("Surface3Brush") : (Brush)FindResource("Surface2Brush");
        ValueText.Text = Value.IsEmpty ? "Not set" : Value.DisplayName;
        HintText.Text = string.IsNullOrEmpty(_error) ? "\uE70F" : _error;
        HintText.FontFamily = string.IsNullOrEmpty(_error) ? (FontFamily)FindResource("IconFont") : (FontFamily)FindResource("BodyFont");
        HintText.FontSize = string.IsNullOrEmpty(_error) ? 11 : 9.5;
        HintText.Foreground = string.IsNullOrEmpty(_error)
            ? (Brush)FindResource("TextFaintBrush")
            : (Brush)FindResource("WarningBrush");
    }

    private static HotkeyModifiers ToHotkeyModifiers(ModifierKeys modifiers)
    {
        var result = HotkeyModifiers.None;
        if (modifiers.HasFlag(ModifierKeys.Control)) result |= HotkeyModifiers.Control;
        if (modifiers.HasFlag(ModifierKeys.Alt)) result |= HotkeyModifiers.Alt;
        if (modifiers.HasFlag(ModifierKeys.Shift)) result |= HotkeyModifiers.Shift;
        if (modifiers.HasFlag(ModifierKeys.Windows)) result |= HotkeyModifiers.Win;
        return result;
    }

    private static string FormatModifiers(ModifierKeys modifiers)
    {
        var parts = new List<string>();
        if (modifiers.HasFlag(ModifierKeys.Control)) parts.Add("Ctrl");
        if (modifiers.HasFlag(ModifierKeys.Alt)) parts.Add("Alt");
        if (modifiers.HasFlag(ModifierKeys.Shift)) parts.Add("Shift");
        if (modifiers.HasFlag(ModifierKeys.Windows)) parts.Add("Win");
        return string.Join(" + ", parts);
    }
}
