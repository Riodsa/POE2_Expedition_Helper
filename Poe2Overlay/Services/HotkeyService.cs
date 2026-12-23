using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Input;
using Poe2Overlay.Native;

namespace Poe2Overlay.Services;

public record ParsedHotkey(bool Ctrl, bool Alt, bool Shift, uint VkCode)
{
    public static ParsedHotkey? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        bool ctrl = false, alt = false, shift = false;
        uint vk = 0;

        foreach (string rawPart in text.Split('+', StringSplitOptions.RemoveEmptyEntries))
        {
            string p = rawPart.Trim().ToLowerInvariant();
            switch (p)
            {
                case "ctrl":
                case "control":
                    ctrl = true;
                    break;
                case "alt":
                    alt = true;
                    break;
                case "shift":
                    shift = true;
                    break;
                case "esc":
                case "escape":
                    vk = 0x1B;
                    break;
                default:
                    if (Enum.TryParse<Key>(rawPart.Trim(), true, out var wpfKey))
                        vk = (uint)KeyInterop.VirtualKeyFromKey(wpfKey);
                    break;
            }
        }

        return vk != 0 ? new ParsedHotkey(ctrl, alt, shift, vk) : null;
    }
}

public class HotkeyService : IDisposable
{
    private readonly SettingsService _settings;
    private Win32Api.LowLevelKeyboardProc? _hookProc;
    private IntPtr _hookId = IntPtr.Zero;
    private DateTime _lastTriggerUtc = DateTime.MinValue;

    private ParsedHotkey? _hkQuickSearch;
    private ParsedHotkey? _hkScanExpedition;
    private ParsedHotkey? _hkToggleAutoScan;
    private ParsedHotkey? _hkCalibrateRegion;
    private ParsedHotkey? _hkClearOverlay;

    public event Action? QuickSearchTriggered;
    public event Action? ScanExpeditionTriggered;
    public event Action? ToggleAutoScanTriggered;
    public event Action? CalibrateRegionTriggered;
    public event Action? ClearOverlayTriggered;

    public HotkeyService(SettingsService settings)
    {
        _settings = settings;
        ReloadHotkeys();
        _settings.SettingsChanged += _ => ReloadHotkeys();
    }

    public void ReloadHotkeys()
    {
        var hk = _settings.Current.Hotkeys;
        _hkQuickSearch = ParsedHotkey.Parse(hk.QuickSearch);
        _hkScanExpedition = ParsedHotkey.Parse(hk.ScanExpedition);
        _hkToggleAutoScan = ParsedHotkey.Parse(hk.ToggleAutoScan);
        _hkCalibrateRegion = ParsedHotkey.Parse(hk.CalibrateRegion);
        _hkClearOverlay = ParsedHotkey.Parse(hk.ClearOverlay);
    }

    public void Start()
    {
        if (_hookId != IntPtr.Zero) return;
        _hookProc = HookCallback;
        using var curProcess = Process.GetCurrentProcess();
        using var curModule = curProcess.MainModule;
        _hookId = Win32Api.SetWindowsHookEx(
            Win32Api.WH_KEYBOARD_LL,
            _hookProc,
            Win32Api.GetModuleHandle(curModule?.ModuleName),
            0);
    }

    public void Stop()
    {
        if (_hookId != IntPtr.Zero)
        {
            Win32Api.UnhookWindowsHookEx(_hookId);
            _hookId = IntPtr.Zero;
        }
    }

    private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0 && (wParam == (IntPtr)Win32Api.WM_KEYDOWN || wParam == (IntPtr)Win32Api.WM_SYSKEYDOWN))
        {
            var kb = Marshal.PtrToStructure<Win32Api.KBDLLHOOKSTRUCT>(lParam);
            uint vk = kb.vkCode;

            bool ctrl = Win32Api.IsKeyDown(Win32Api.VK_CONTROL);
            bool alt = Win32Api.IsKeyDown(Win32Api.VK_MENU);
            bool shift = Win32Api.IsKeyDown(Win32Api.VK_SHIFT);

            // Always allow Escape to dismiss OCR overlays cleanly WITHOUT blocking Escape from PoE2
            if (Matches(_hkClearOverlay, vk, ctrl, alt, shift))
            {
                DispatchAsync(() => ClearOverlayTriggered?.Invoke());
                return Win32Api.CallNextHookEx(_hookId, nCode, wParam, lParam);
            }

            if ((DateTime.UtcNow - _lastTriggerUtc).TotalMilliseconds > 180)
            {
                // Quick Price Search (Alt+F) works both inside PoE2 and on Desktop
                if (Matches(_hkQuickSearch, vk, ctrl, alt, shift))
                {
                    _lastTriggerUtc = DateTime.UtcNow;
                    DispatchAsync(() => QuickSearchTriggered?.Invoke());
                    return (IntPtr)1;
                }

                // Gate in-game OCR hotkeys to PoE2 focus when enabled (allow ToggleAutoScan from our own window too)
                bool poeFocused = !_settings.Current.OnlyWhenPoe2Focused || Win32Api.IsPathOfExile2Focused(out _);
                bool canToggleAuto = poeFocused || IsOwnProcessFocused();

                if (canToggleAuto && Matches(_hkToggleAutoScan, vk, ctrl, alt, shift))
                {
                    _lastTriggerUtc = DateTime.UtcNow;
                    DispatchAsync(() => ToggleAutoScanTriggered?.Invoke());
                    return (IntPtr)1;
                }

                if (poeFocused)
                {
                    if (Matches(_hkCalibrateRegion, vk, ctrl, alt, shift))
                    {
                        _lastTriggerUtc = DateTime.UtcNow;
                        DispatchAsync(() => CalibrateRegionTriggered?.Invoke());
                        return (IntPtr)1;
                    }
                    if (Matches(_hkScanExpedition, vk, ctrl, alt, shift))
                    {
                        _lastTriggerUtc = DateTime.UtcNow;
                        DispatchAsync(() => ScanExpeditionTriggered?.Invoke());
                        return (IntPtr)1;
                    }
                }
            }
        }

        return Win32Api.CallNextHookEx(_hookId, nCode, wParam, lParam);
    }

    private static bool IsOwnProcessFocused()
    {
        IntPtr fg = Win32Api.GetForegroundWindow();
        if (fg == IntPtr.Zero) return false;
        Win32Api.GetWindowThreadProcessId(fg, out uint pid);
        return pid == (uint)Environment.ProcessId;
    }

    private static bool Matches(ParsedHotkey? target, uint vk, bool ctrl, bool alt, bool shift)
    {
        return target != null &&
               target.VkCode == vk &&
               target.Ctrl == ctrl &&
               target.Alt == alt &&
               target.Shift == shift;
    }

    private static void DispatchAsync(Action action)
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher != null)
            dispatcher.BeginInvoke(action);
        else
            Task.Run(action);
    }

    public void Dispose() => Stop();
}
