using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;

namespace ChestCounter.App;

/// <summary>
/// A system-wide keyboard shortcut, registered with Windows itself (RegisterHotKey).
/// It works while Fortnite is in front, without touching the game process.
/// </summary>
public sealed class GlobalHotkey : IDisposable
{
    private const int WmHotkey = 0x0312;
    private const uint ModAlt = 0x1, ModControl = 0x2, ModShift = 0x4, ModNoRepeat = 0x4000;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    private readonly IntPtr _hwnd;
    private readonly HwndSource _source;
    private readonly int _id;
    private readonly Action _onPressed;

    public bool IsRegistered { get; }
    public string Description { get; }

    public GlobalHotkey(Window window, ModifierKeys modifiers, Key key, Action onPressed, int id = 0xC0DE)
    {
        _onPressed = onPressed;
        _id = id;
        _hwnd = new WindowInteropHelper(window).EnsureHandle();
        _source = HwndSource.FromHwnd(_hwnd);
        _source.AddHook(WndProc);

        uint mods = ModNoRepeat;
        if (modifiers.HasFlag(ModifierKeys.Control)) mods |= ModControl;
        if (modifiers.HasFlag(ModifierKeys.Alt)) mods |= ModAlt;
        if (modifiers.HasFlag(ModifierKeys.Shift)) mods |= ModShift;

        IsRegistered = RegisterHotKey(_hwnd, _id, mods, (uint)KeyInterop.VirtualKeyFromKey(key));
        Description = string.Join("+", new[]
        {
            modifiers.HasFlag(ModifierKeys.Control) ? "Ctrl" : null,
            modifiers.HasFlag(ModifierKeys.Alt) ? "Alt" : null,
            modifiers.HasFlag(ModifierKeys.Shift) ? "Shift" : null,
            key.ToString(),
        }.Where(s => s != null));
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmHotkey && wParam.ToInt32() == _id)
        {
            _onPressed();
            handled = true;
        }
        return IntPtr.Zero;
    }

    public void Dispose()
    {
        if (IsRegistered) UnregisterHotKey(_hwnd, _id);
        _source.RemoveHook(WndProc);
    }
}
