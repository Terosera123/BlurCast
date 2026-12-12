using System.Runtime.InteropServices;
using BlurCast.Core.Interop;
using BlurCast.Core.Models;
using BlurCast.Core.Services;
using static BlurCast.Core.Interop.NativeMethods;

namespace BlurCast.Core.Services;

public enum HotkeyAction
{
    ToggleBlur,
    ToggleStream,
    MaxBlur,
    ToggleVirtualDisplay
}

public sealed record HotkeyRegistrationResult(HotkeyAction Action, HotkeyBinding Binding, bool Registered, string? Error);

/// <summary>
/// Global hotkeys through RegisterHotKey. A dedicated message-only window receives WM_HOTKEY.
/// Conflicts are reported rather than silently ignored, and buttons remain available as a fallback.
/// </summary>
public sealed class HotkeyService : IDisposable
{
    private const int IdToggleBlur = 1;
    private const int IdToggleStream = 2;
    private const int IdMaxBlur = 3;
    private const int IdToggleVirtualDisplay = 4;

    private readonly string _className = "BlurCastHotkeyWindow_" + Guid.NewGuid().ToString("N");
    private readonly WndProc _wndProc;
    private readonly IntPtr _instance;
    private IntPtr _hwnd;
    private bool _classRegistered;
    private bool _suspended;
    private bool _disposed;
    private AppSettings? _settings;
    private readonly List<HotkeyBinding> _fallbackBindings = new();
    private readonly LowLevelKeyboardProc _keyboardHookProc;
    private IntPtr _keyboardHook;

    public HotkeyService()
    {
        _wndProc = WndProcImpl;
        _keyboardHookProc = KeyboardHookImpl;
        _instance = GetModuleHandle(null);
    }

    public event Action<HotkeyAction>? HotkeyPressed;
    public IReadOnlyList<HotkeyRegistrationResult> LastResults { get; private set; } = Array.Empty<HotkeyRegistrationResult>();
    public bool IsSuspended => _suspended;
    public bool FallbackActive => _keyboardHook != IntPtr.Zero;

    public bool Initialize()
    {
        if (_hwnd != IntPtr.Zero) return true;
        try
        {
            var wc = new WNDCLASSEX
            {
                cbSize = Marshal.SizeOf<WNDCLASSEX>(),
                style = 0,
                lpfnWndProc = _wndProc,
                hInstance = _instance,
                lpszClassName = _className
            };
            if (RegisterClassEx(ref wc) == 0)
            {
                var err = Marshal.GetLastWin32Error();
                AppLog.Warn($"RegisterClassEx for hotkeys failed with {err}.");
                return false;
            }
            _classRegistered = true;

            // Message-only window: never visible, no taskbar presence, receives global hotkey messages.
            _hwnd = CreateWindowEx(0, _className, "BlurCast Hotkeys", 0, 0, 0, 0, 0, HWND_MESSAGE, IntPtr.Zero, _instance, IntPtr.Zero);
            if (_hwnd == IntPtr.Zero)
            {
                AppLog.Warn($"Could not create hotkey message window (error {Marshal.GetLastWin32Error()}).");
                return false;
            }
            AppLog.Info("Hotkey message window created.");
            return true;
        }
        catch (Exception ex)
        {
            AppLog.Error("Hotkey service initialization failed.", ex);
            return false;
        }
    }

    public IReadOnlyList<HotkeyRegistrationResult> RegisterAll(AppSettings settings)
    {
        _settings = settings;
        if (_suspended) return LastResults;
        if (!Initialize())
        {
            LastResults = BuildFailedResults(settings, "Global hotkey subsystem could not initialize.");
            return LastResults;
        }

        UnregisterAllCore();

        var results = new List<HotkeyRegistrationResult>(4)
        {
            RegisterOne(HotkeyAction.ToggleBlur, IdToggleBlur, settings.ToggleBlurKey),
            RegisterOne(HotkeyAction.ToggleStream, IdToggleStream, settings.ToggleStreamKey),
            RegisterOne(HotkeyAction.MaxBlur, IdMaxBlur, settings.MaxBlurKey),
            RegisterOne(HotkeyAction.ToggleVirtualDisplay, IdToggleVirtualDisplay, settings.ToggleVirtualDisplayKey)
        };
        LastResults = results;
        UpdateFallbackHook(results);
        foreach (var result in results)
        {
            if (result.Registered)
                AppLog.Info($"Global hotkey registered: {result.Action} = {result.Binding.DisplayName}.");
            else
                AppLog.Warn($"Global hotkey conflict: {result.Binding.DisplayName} for {result.Action}: {result.Error}");
        }
        return LastResults;
    }

    public void Suspend()
    {
        if (_suspended) return;
        _suspended = true;
        UnregisterAllCore();
        RemoveFallbackHook();
        AppLog.Info("Global hotkeys suspended while capturing a new shortcut.");
    }

    public void Resume()
    {
        if (!_suspended) return;
        _suspended = false;
        if (_settings is not null) RegisterAll(_settings);
    }

    private HotkeyRegistrationResult RegisterOne(HotkeyAction action, int id, HotkeyBinding binding)
    {
        if (binding.IsEmpty)
            return new HotkeyRegistrationResult(action, binding, false, "Shortcut is not set.");
        if (!binding.IsSafeGlobalHotkey)
            return new HotkeyRegistrationResult(action, binding, false, "Add Ctrl, Alt, Shift or Win to avoid hijacking normal typing.");

        var modifiers = ModifiersToWin32(binding.Modifiers) | MOD_NOREPEAT;
        if (!RegisterHotKey(_hwnd, id, modifiers, binding.VirtualKey))
        {
            var error = Marshal.GetLastWin32Error();
            var text = error == ERROR_HOTKEY_ALREADY_REGISTERED
                ? "Already used by another application."
                : $"Windows error {error}.";
            return new HotkeyRegistrationResult(action, binding, false, text);
        }
        return new HotkeyRegistrationResult(action, binding, true, null);
    }

    private void UnregisterAllCore()
    {
        if (_hwnd == IntPtr.Zero) return;
        UnregisterHotKey(_hwnd, IdToggleBlur);
        UnregisterHotKey(_hwnd, IdToggleStream);
        UnregisterHotKey(_hwnd, IdMaxBlur);
        UnregisterHotKey(_hwnd, IdToggleVirtualDisplay);
    }

    private void UpdateFallbackHook(IReadOnlyList<HotkeyRegistrationResult> results)
    {
        _fallbackBindings.Clear();
        foreach (var failed in results.Where(r => !r.Registered && !r.Binding.IsEmpty))
            _fallbackBindings.Add(failed.Binding);

        RemoveFallbackHook();
        if (_fallbackBindings.Count == 0 || _suspended || _disposed) return;
        _keyboardHook = SetWindowsHookEx(WH_KEYBOARD_LL, _keyboardHookProc, _instance, 0);
        if (_keyboardHook == IntPtr.Zero)
        {
            AppLog.Warn($"Low-level hotkey fallback could not be installed (error {Marshal.GetLastWin32Error()}).");
            return;
        }
        AppLog.Info($"Low-level hotkey fallback active for: {string.Join(", ", _fallbackBindings.Select(b => b.DisplayName))}.");
    }

    private void RemoveFallbackHook()
    {
        if (_keyboardHook == IntPtr.Zero) return;
        try { UnhookWindowsHookEx(_keyboardHook); } catch { /* ignore */ }
        _keyboardHook = IntPtr.Zero;
        AppLog.Info("Low-level hotkey fallback removed.");
    }

    private IntPtr KeyboardHookImpl(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0 && (wParam == WM_KEYDOWN || wParam == WM_SYSKEYDOWN) && _fallbackBindings.Count > 0)
        {
            try
            {
                var info = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);
                foreach (var binding in _fallbackBindings)
                {
                    if (info.vkCode != binding.VirtualKey || !ModifiersCurrentlyPressed(binding.Modifiers)) continue;
                    var action = FindAction(binding);
                    if (action is null) continue;
                    AppLog.Info($"Fallback hotkey pressed: {action} ({binding.DisplayName}).");
                    HotkeyPressed?.Invoke(action.Value);
                    return new IntPtr(1);
                }
            }
            catch (Exception ex)
            {
                AppLog.Error("Low-level hotkey handler failed.", ex);
            }
        }
        return CallNextHookEx(_keyboardHook, nCode, wParam, lParam);
    }

    private HotkeyAction? FindAction(HotkeyBinding binding)
    {
        var settings = _settings;
        if (settings is null) return null;
        if (binding == settings.ToggleBlurKey) return HotkeyAction.ToggleBlur;
        if (binding == settings.ToggleStreamKey) return HotkeyAction.ToggleStream;
        if (binding == settings.MaxBlurKey) return HotkeyAction.MaxBlur;
        if (binding == settings.ToggleVirtualDisplayKey) return HotkeyAction.ToggleVirtualDisplay;
        return null;
    }

    private static bool ModifiersCurrentlyPressed(HotkeyModifiers modifiers)
    {
        var ctrl = (GetAsyncKeyState(VK_CONTROL) & 0x8000) != 0;
        var alt = (GetAsyncKeyState(VK_MENU) & 0x8000) != 0;
        var shift = (GetAsyncKeyState(VK_SHIFT) & 0x8000) != 0;
        var win = ((GetAsyncKeyState(VK_LWIN) & 0x8000) != 0) || ((GetAsyncKeyState(VK_RWIN) & 0x8000) != 0);
        if (ctrl != modifiers.HasFlag(HotkeyModifiers.Control)) return false;
        if (alt != modifiers.HasFlag(HotkeyModifiers.Alt)) return false;
        if (shift != modifiers.HasFlag(HotkeyModifiers.Shift)) return false;
        if (win != modifiers.HasFlag(HotkeyModifiers.Win)) return false;
        return true;
    }
    private IntPtr WndProcImpl(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (msg == WM_HOTKEY)
        {
            try
            {
                var action = wParam.ToInt32() switch
                {
                    IdToggleBlur => HotkeyAction.ToggleBlur,
                    IdToggleStream => HotkeyAction.ToggleStream,
                    IdMaxBlur => HotkeyAction.MaxBlur,
                    IdToggleVirtualDisplay => HotkeyAction.ToggleVirtualDisplay,
                    _ => (HotkeyAction?)null
                };
                if (action is { } value)
                {
                    AppLog.Info($"Global hotkey pressed: {value}.");
                    HotkeyPressed?.Invoke(value);
                }
            }
            catch (Exception ex)
            {
                AppLog.Error("Hotkey handler failed.", ex);
            }
            return IntPtr.Zero;
        }
        return DefWindowProc(hwnd, msg, wParam, lParam);
    }

    private static uint ModifiersToWin32(HotkeyModifiers modifiers)
    {
        uint result = 0;
        if (modifiers.HasFlag(HotkeyModifiers.Alt)) result |= MOD_ALT;
        if (modifiers.HasFlag(HotkeyModifiers.Control)) result |= MOD_CONTROL;
        if (modifiers.HasFlag(HotkeyModifiers.Shift)) result |= MOD_SHIFT;
        if (modifiers.HasFlag(HotkeyModifiers.Win)) result |= MOD_WIN;
        return result;
    }

    private static IReadOnlyList<HotkeyRegistrationResult> BuildFailedResults(AppSettings settings, string reason) => new[]
    {
        new HotkeyRegistrationResult(HotkeyAction.ToggleBlur, settings.ToggleBlurKey, false, reason),
        new HotkeyRegistrationResult(HotkeyAction.ToggleStream, settings.ToggleStreamKey, false, reason),
        new HotkeyRegistrationResult(HotkeyAction.MaxBlur, settings.MaxBlurKey, false, reason),
        new HotkeyRegistrationResult(HotkeyAction.ToggleVirtualDisplay, settings.ToggleVirtualDisplayKey, false, reason)
    };

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        UnregisterAllCore();
        RemoveFallbackHook();
        if (_hwnd != IntPtr.Zero)
        {
            DestroyWindow(_hwnd);
            _hwnd = IntPtr.Zero;
        }
        if (_classRegistered)
        {
            UnregisterClass(_className, _instance);
            _classRegistered = false;
        }
        AppLog.Info("Hotkey service disposed.");
    }
}

