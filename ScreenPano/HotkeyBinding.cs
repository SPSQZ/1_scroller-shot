using System.Windows.Input;

namespace ScreenPano;

public sealed record HotkeyBinding(int Modifiers, int VirtualKey, string Display)
{
    public static HotkeyBinding Default { get; } =
        new(HotkeyService.ModAlt, 0x2C, "Alt + Print Screen");

    public static HotkeyBinding FromKey(Key key, ModifierKeys modifiers)
    {
        var virtualKey = KeyInterop.VirtualKeyFromKey(key);
        var modifierFlags = HotkeyService.ToNativeModifiers(modifiers);
        return new HotkeyBinding(modifierFlags, virtualKey, FormatDisplay(key, modifiers));
    }

    private static string FormatDisplay(Key key, ModifierKeys modifiers)
    {
        var parts = new List<string>();
        if ((modifiers & ModifierKeys.Control) != 0) parts.Add("Ctrl");
        if ((modifiers & ModifierKeys.Alt) != 0) parts.Add("Alt");
        if ((modifiers & ModifierKeys.Shift) != 0) parts.Add("Shift");
        if ((modifiers & ModifierKeys.Windows) != 0) parts.Add("Win");
        parts.Add(key == Key.Snapshot ? "Print Screen" : key.ToString());
        return string.Join(" + ", parts);
    }
}
