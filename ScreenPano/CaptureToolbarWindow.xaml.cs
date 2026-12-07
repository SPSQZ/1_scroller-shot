using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace ScreenPano;

public partial class CaptureToolbarWindow : Window
{
    private const int GwlExStyle = -20;
    private const int WsExNoActivate = 0x08000000;
    private readonly Action _finish;
    private readonly Action _cancel;
    private readonly Func<StaticRegionMode> _toggleStaticMode;
    private bool _sessionIsClosing;

    public CaptureToolbarWindow(
        Action finish,
        Action cancel,
        StaticRegionMode initialMode,
        Func<StaticRegionMode> toggleStaticMode)
    {
        InitializeComponent();
        _finish = finish;
        _cancel = cancel;
        _toggleStaticMode = toggleStaticMode;
        UpdateStaticModeButton(initialMode);
        SourceInitialized += OnSourceInitialized;
    }

    public void SetStatus(string message)
    {
        StatusText.Text = message;
    }

    public void UpdateStaticModeButton(StaticRegionMode mode)
    {
        StaticModeButton.Content = mode == StaticRegionMode.KeepStaticFrame
            ? "Keep UI"
            : "Moving only";
    }

    public void CloseFromSession()
    {
        _sessionIsClosing = true;
        Close();
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        if (!_sessionIsClosing)
        {
            e.Cancel = true;
            _sessionIsClosing = true;
            _cancel();
            return;
        }

        base.OnClosing(e);
    }

    private void StaticModeButton_Click(object sender, RoutedEventArgs e)
    {
        var updated = _toggleStaticMode();
        UpdateStaticModeButton(updated);
    }

    private void FinishButton_Click(object sender, RoutedEventArgs e)
    {
        _sessionIsClosing = true;
        _finish();
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        _sessionIsClosing = true;
        _cancel();
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        var handle = new WindowInteropHelper(this).Handle;
        var style = GetWindowLongPtr(handle, GwlExStyle).ToInt64();
        SetWindowLongPtr(handle, GwlExStyle, new IntPtr(style | WsExNoActivate));
        CaptureExclusion.Apply(this);
    }

    private static IntPtr GetWindowLongPtr(IntPtr window, int index) =>
        IntPtr.Size == 8
            ? GetWindowLongPtr64(window, index)
            : new IntPtr(GetWindowLong32(window, index));

    private static IntPtr SetWindowLongPtr(IntPtr window, int index, IntPtr value) =>
        IntPtr.Size == 8
            ? SetWindowLongPtr64(window, index, value)
            : new IntPtr(SetWindowLong32(window, index, value.ToInt32()));

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr GetWindowLongPtr64(IntPtr window, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr SetWindowLongPtr64(IntPtr window, int index, IntPtr value);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW", SetLastError = true)]
    private static extern int GetWindowLong32(IntPtr window, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW", SetLastError = true)]
    private static extern int SetWindowLong32(IntPtr window, int index, int value);
}
