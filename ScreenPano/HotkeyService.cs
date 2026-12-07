using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Input;

namespace ScreenPano;

public sealed class HotkeyService : IDisposable
{
    public const int ModAlt = 0x0001;
    private const int ModControl = 0x0002;
    private const int ModShift = 0x0004;
    private const int ModWin = 0x0008;
    private const int ModNoRepeat = 0x4000;
    private const int FirstHotkeyId = 0x5343;
    private const int WmHotkey = 0x0312;
    private readonly HwndSource _source;
    private readonly Action _callback;
    private bool _registered;
    private int _registeredId;
    private int _registeredModifiers;
    private int _registeredVirtualKey;
    private int _nextId = FirstHotkeyId;

    public HotkeyService(Window window, Action callback)
    {
        ArgumentNullException.ThrowIfNull(window);
        _callback = callback ?? throw new ArgumentNullException(nameof(callback));
        var handle = new WindowInteropHelper(window).EnsureHandle();
        _source = HwndSource.FromHwnd(handle) ?? throw new InvalidOperationException("Could not access the application window.");
        _source.AddHook(WindowHook);
    }

    public void Register(HotkeyBinding binding)
    {
        ArgumentNullException.ThrowIfNull(binding);
        if (binding.VirtualKey is < 1 or > 254 || (binding.Modifiers & (ModAlt | ModControl | ModShift | ModWin)) == 0)
        {
            throw new ArgumentException("A shortcut must have a valid key and at least one modifier.", nameof(binding));
        }

        if (_registered && _registeredModifiers == binding.Modifiers &&
            _registeredVirtualKey == binding.VirtualKey)
        {
            return;
        }

        var newId = _nextId++;
        if (!RegisterHotKey(_source.Handle, newId, binding.Modifiers | ModNoRepeat, binding.VirtualKey))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(),
                $"Could not register {binding.Display}. The shortcut may already be in use.");
        }

        if (_registered)
        {
            UnregisterHotKey(_source.Handle, _registeredId);
        }

        _registeredId = newId;
        _registeredModifiers = binding.Modifiers;
        _registeredVirtualKey = binding.VirtualKey;
        _registered = true;
    }

    public void Dispose()
    {
        Unregister();
        _source.RemoveHook(WindowHook);
    }

    public static int ToNativeModifiers(ModifierKeys modifiers)
    {
        var native = 0;
        if ((modifiers & ModifierKeys.Alt) != 0) native |= ModAlt;
        if ((modifiers & ModifierKeys.Control) != 0) native |= ModControl;
        if ((modifiers & ModifierKeys.Shift) != 0) native |= ModShift;
        if ((modifiers & ModifierKeys.Windows) != 0) native |= ModWin;
        return native;
    }

    private IntPtr WindowHook(IntPtr window, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message == WmHotkey && _registered && wParam.ToInt32() == _registeredId)
        {
            handled = true;
            _callback();
        }

        return IntPtr.Zero;
    }

    private void Unregister()
    {
        if (_registered)
        {
            UnregisterHotKey(_source.Handle, _registeredId);
            _registered = false;
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterHotKey(IntPtr window, int id, int modifiers, int virtualKey);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterHotKey(IntPtr window, int id);
}
