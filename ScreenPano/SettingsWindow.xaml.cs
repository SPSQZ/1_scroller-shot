using System.Windows;
using System.Windows.Input;

namespace ScreenPano;

public partial class SettingsWindow : Window
{
    private bool _isCapturingShortcut;

    public SettingsWindow(HotkeyBinding binding)
    {
        InitializeComponent();
        ShortcutTextBox.Text = binding.Display;
        UpdatedBinding = binding;
    }

    public HotkeyBinding UpdatedBinding { get; private set; }

    private void ChangeButton_Click(object sender, RoutedEventArgs e)
    {
        _isCapturingShortcut = true;
        ShortcutTextBox.Text = "Press a shortcut...";
        ShortcutTextBox.Focus();
    }

    private void ShortcutTextBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (!_isCapturingShortcut)
        {
            return;
        }

        e.Handled = true;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or
            Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin)
        {
            return;
        }

        var modifiers = Keyboard.Modifiers;
        if (modifiers == ModifierKeys.None)
        {
            ShortcutTextBox.Text = "Use at least one modifier key";
            return;
        }

        UpdatedBinding = HotkeyBinding.FromKey(key, modifiers);
        ShortcutTextBox.Text = UpdatedBinding.Display;
        _isCapturingShortcut = false;
    }

    private void SaveButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isCapturingShortcut)
        {
            MessageBox.Show(this, "Press a valid shortcut or cancel changing it.",
                "Shortcut required", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        DialogResult = true;
    }
}
