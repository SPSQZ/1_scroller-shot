using Microsoft.Win32;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace ScreenPano;

public partial class MainWindow : Window
{
    private static readonly TimeSpan CaptureInterval = TimeSpan.FromMilliseconds(50);
    private const double MinimumImmediateCommitStep = 14.0;
    private const int PendingIdleTicksBeforeCommit = 2;

    private BitmapSource? _capturedImage;
    private HotkeyService? _hotkeyService;
    private HotkeyBinding _hotkeyBinding = HotkeyBinding.Default;
    private StaticRegionMode _staticRegionMode = StaticRegionMode.KeepStaticFrame;
    private readonly FrameRegistrar _frameRegistrar = new();
    private DispatcherTimer? _captureTimer;
    private PanoramaBuilder? _panoramaBuilder;
    private PanoramaBuilder? _completedPanoramaBuilder;
    private BitmapSource? _lastAcceptedFrame;
    private BitmapSource? _pendingFrame;
    private FrameRegistration? _pendingRegistration;
    private int _pendingIdleTicks;
    private CaptureToolbarWindow? _captureToolbar;
    private CaptureRegionOverlay? _captureRegionOverlay;
    private Int32Rect _captureRegion;
    private bool _isCapturing;
    private bool _sampleInProgress;
    private bool _wasVisibleBeforeCapture;
    private bool _suppressStaticModeChange;

    public MainWindow()
    {
        InitializeComponent();
        try
        {
            var settings = SettingsStore.LoadSettings();
            _hotkeyBinding = settings.Hotkey;
            _staticRegionMode = settings.StaticMode;
        }
        catch (InvalidOperationException exception)
        {
            StatusText.Text = exception.Message;
            MessageBox.Show(this, exception.Message, "ScreenPano settings error",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }

        SyncStaticModeComboBox();
        SourceInitialized += OnSourceInitialized;
        Closed += (_, _) => _hotkeyService?.Dispose();
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        _hotkeyService = new HotkeyService(this, OnHotkeyPressed);
        try
        {
            RegisterHotkey(_hotkeyBinding);
        }
        catch (System.ComponentModel.Win32Exception)
        {
            // The user can choose a different shortcut in settings.
        }
    }

    private void OnHotkeyPressed()
    {
        if (_isCapturing)
        {
            FinishCapture();
            return;
        }

        SelectAreaButton_Click(this, new RoutedEventArgs());
    }

    private void SelectAreaButton_Click(object sender, RoutedEventArgs e)
    {
        _wasVisibleBeforeCapture = IsVisible;
        Hide();

        var selection = new RegionSelectionWindow();
        bool selected;
        try
        {
            selected = selection.ShowDialog() == true && selection.SelectedRegion is not null;
        }
        catch
        {
            ShowMainWindow();
            throw;
        }

        if (!selected || selection.SelectedRegion is not { } region)
        {
            StatusText.Text = "Capture cancelled.";
            ShowMainWindow();
            return;
        }

        var targetFocused = ActivateTargetAt(region);
        StartCapture(region, selection.SelectionDpiScaleX, selection.SelectionDpiScaleY);
        if (_isCapturing && !targetFocused)
        {
            SetCaptureStatus("Click the target window to focus it, then scroll or pan");
        }
    }

    private void StartCapture(Int32Rect region, double dpiScaleX, double dpiScaleY)
    {
        var toolbarPosition = FindToolbarPosition(region, dpiScaleX, dpiScaleY);
        if (toolbarPosition is null)
        {
            StatusText.Text = "Choose a smaller area so the capture controls can stay outside it.";
            MessageBox.Show(this, StatusText.Text, "Capture area too large",
                MessageBoxButton.OK, MessageBoxImage.Information);
            ShowMainWindow();
            return;
        }

        try
        {
            var initialFrame = ScreenCaptureService.Capture(region);
            _completedPanoramaBuilder = null;
            _panoramaBuilder = new PanoramaBuilder();
            _panoramaBuilder.AddInitialFrame(initialFrame);
            _lastAcceptedFrame = initialFrame;
            ClearPendingFrame();
            _captureRegion = region;
            _captureToolbar = new CaptureToolbarWindow(
                FinishCapture, CancelCapture, _staticRegionMode, ToggleStaticRegionMode)
            {
                Left = toolbarPosition.Value.X,
                Top = toolbarPosition.Value.Y
            };
            _captureToolbar.Show();
            _captureRegionOverlay = new CaptureRegionOverlay(region, dpiScaleX, dpiScaleY);
            _captureRegionOverlay.Show();
            _captureTimer = new DispatcherTimer { Interval = CaptureInterval };
            _captureTimer.Tick += CaptureTimer_Tick;
            _captureTimer.Start();
            _isCapturing = true;
            SetCaptureStatus("Sampling up to 20 fps · click the target, then scroll or pan");
        }
        catch (Exception exception)
        {
            _captureToolbar?.CloseFromSession();
            _captureToolbar = null;
            _captureRegionOverlay?.Close();
            _captureRegionOverlay = null;
            _panoramaBuilder = null;
            _lastAcceptedFrame = null;
            ClearPendingFrame();
            StatusText.Text = "Could not start the capture session.";
            ShowMainWindow();
            MessageBox.Show(this, exception.Message, "ScreenPano capture error",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async void CaptureTimer_Tick(object? sender, EventArgs e)
    {
        if (!_isCapturing || _sampleInProgress || _lastAcceptedFrame is null || _panoramaBuilder is null)
        {
            return;
        }

        _sampleInProgress = true;
        try
        {
            var anchorFrame = _lastAcceptedFrame;
            var (currentFrame, registration) = await Task.Run(() =>
            {
                var frame = ScreenCaptureService.Capture(_captureRegion);
                return (frame, _frameRegistrar.Register(anchorFrame, frame));
            });
            if (!_isCapturing || _panoramaBuilder is null)
            {
                return;
            }

            if (!registration.IsAccepted)
            {
                SetCaptureStatus($"Frame skipped: {registration.RejectionReason}");
                return;
            }

            var stepMagnitude = Math.Abs(registration.MovementX) + Math.Abs(registration.MovementY);
            if (stepMagnitude == 0)
            {
                // Keep _lastAcceptedFrame anchored so slow scrolling accumulates across ticks.
                if (_pendingFrame is not null && _pendingRegistration is not null)
                {
                    _pendingIdleTicks++;
                    if (_pendingIdleTicks >= PendingIdleTicksBeforeCommit)
                    {
                        CommitPendingFrame();
                    }
                }
                else
                {
                    SetCaptureStatus($"No movement detected · {_panoramaBuilder.FrameCount} views");
                }

                return;
            }

            if (stepMagnitude >= MinimumImmediateCommitStep)
            {
                var added = _panoramaBuilder.AddFrame(currentFrame, registration.MovementX, registration.MovementY);
                if (added)
                {
                    _lastAcceptedFrame = currentFrame;
                }

                ClearPendingFrame();
                SetCaptureStatus(added
                    ? $"Aligned · {_panoramaBuilder.FrameCount} views"
                    : $"No movement detected · {_panoramaBuilder.FrameCount} views");
                return;
            }

            // Small valid displacement (< 14 px): hold pending until movement grows or pauses.
            if (_pendingFrame is not null && _pendingRegistration is not null &&
                Math.Abs(registration.MovementX - _pendingRegistration.MovementX) <= 1.5 &&
                Math.Abs(registration.MovementY - _pendingRegistration.MovementY) <= 1.5)
            {
                _pendingIdleTicks++;
                if (_pendingIdleTicks >= PendingIdleTicksBeforeCommit)
                {
                    CommitPendingFrame();
                }
            }
            else
            {
                _pendingFrame = currentFrame;
                _pendingRegistration = registration;
                _pendingIdleTicks = 0;
                SetCaptureStatus($"Tracking small scroll · {_panoramaBuilder.FrameCount} views");
            }
        }
        catch (Exception exception)
        {
            SetCaptureStatus($"Capture paused: {exception.Message}");
            _captureTimer?.Stop();
        }
        finally
        {
            _sampleInProgress = false;
        }
    }

    private void CommitPendingFrame()
    {
        if (_panoramaBuilder is null || _pendingFrame is null || _pendingRegistration is null)
        {
            return;
        }

        var added = _panoramaBuilder.AddFrame(
            _pendingFrame, _pendingRegistration.MovementX, _pendingRegistration.MovementY);
        if (added)
        {
            _lastAcceptedFrame = _pendingFrame;
            SetCaptureStatus($"Aligned · {_panoramaBuilder.FrameCount} views");
        }

        ClearPendingFrame();
    }

    private void ClearPendingFrame()
    {
        _pendingFrame = null;
        _pendingRegistration = null;
        _pendingIdleTicks = 0;
    }

    private StaticRegionMode ToggleStaticRegionMode()
    {
        _staticRegionMode = _staticRegionMode == StaticRegionMode.KeepStaticFrame
            ? StaticRegionMode.MovingContentOnly
            : StaticRegionMode.KeepStaticFrame;
        SyncStaticModeComboBox();
        SaveCurrentSettings();
        return _staticRegionMode;
    }

    private void StaticModeComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressStaticModeChange || StaticModeComboBox.SelectedItem is not ComboBoxItem item)
        {
            return;
        }

        _staticRegionMode = string.Equals(item.Tag as string, nameof(StaticRegionMode.MovingContentOnly), StringComparison.Ordinal)
            ? StaticRegionMode.MovingContentOnly
            : StaticRegionMode.KeepStaticFrame;
        _captureToolbar?.UpdateStaticModeButton(_staticRegionMode);
        SaveCurrentSettings();

        if (_completedPanoramaBuilder is not null)
        {
            RebuildCompletedPreview();
        }
    }

    private void SyncStaticModeComboBox()
    {
        _suppressStaticModeChange = true;
        try
        {
            StaticModeComboBox.SelectedIndex = _staticRegionMode == StaticRegionMode.MovingContentOnly ? 1 : 0;
        }
        finally
        {
            _suppressStaticModeChange = false;
        }
    }

    private void SaveCurrentSettings()
    {
        try
        {
            SettingsStore.SaveSettings(new AppSettings(_hotkeyBinding, _staticRegionMode));
        }
        catch (InvalidOperationException)
        {
            // Non-fatal if settings path is temporarily unavailable.
        }
    }

    private void SetCaptureStatus(string message)
    {
        StatusText.Text = message;
        _captureToolbar?.SetStatus(message);
    }

    private void FinishCapture()
    {
        if (!_isCapturing || _panoramaBuilder is null)
        {
            return;
        }

        _isCapturing = false;
        StopCaptureTimer();
        _captureToolbar?.CloseFromSession();
        _captureToolbar = null;
        _captureRegionOverlay?.Close();
        _captureRegionOverlay = null;

        try
        {
            CommitPendingFrame();
            _completedPanoramaBuilder = _panoramaBuilder;
            RebuildCompletedPreview();
        }
        catch (Exception exception)
        {
            _completedPanoramaBuilder = null;
            StatusText.Text = "Could not build the panorama.";
            MessageBox.Show(this, exception.Message, "ScreenPano stitching error",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            _panoramaBuilder = null;
            _lastAcceptedFrame = null;
            ClearPendingFrame();
        }

        ShowMainWindow();
    }

    private void RebuildCompletedPreview()
    {
        if (_completedPanoramaBuilder is null)
        {
            return;
        }

        _capturedImage = _completedPanoramaBuilder.Build(_staticRegionMode);
        PreviewImage.Source = _capturedImage;
        PreviewPlaceholder.Visibility = Visibility.Collapsed;
        ImageSizeText.Text = $"{_capturedImage.PixelWidth} × {_capturedImage.PixelHeight} px";
        SaveButton.IsEnabled = true;
        var modeLabel = _staticRegionMode == StaticRegionMode.KeepStaticFrame
            ? "static UI pinned"
            : "moving area only";
        StatusText.Text = $"Panorama ready · {_completedPanoramaBuilder.FrameCount} aligned views ({modeLabel}).";
    }

    private void CancelCapture()
    {
        if (!_isCapturing)
        {
            return;
        }

        _isCapturing = false;
        StopCaptureTimer();
        _captureToolbar?.CloseFromSession();
        _captureToolbar = null;
        _captureRegionOverlay?.Close();
        _captureRegionOverlay = null;
        _panoramaBuilder = null;
        _lastAcceptedFrame = null;
        ClearPendingFrame();
        StatusText.Text = "Capture cancelled; no panorama was saved.";
        ShowMainWindow();
    }

    private void ShowMainWindow()
    {
        if (!_wasVisibleBeforeCapture)
        {
            return;
        }

        if (!IsVisible)
        {
            Show();
        }

        WindowState = WindowState.Normal;
        Activate();
    }

    private void StopCaptureTimer()
    {
        if (_captureTimer is null)
        {
            return;
        }

        _captureTimer.Stop();
        _captureTimer.Tick -= CaptureTimer_Tick;
        _captureTimer = null;
    }

    private static Point? FindToolbarPosition(Int32Rect region, double dpiScaleX, double dpiScaleY)
    {
        var screen = ScreenCaptureService.GetPrimaryScreenSize();
        const double toolbarWidth = 380;
        const double toolbarHeight = 96;
        const double margin = 12;
        var toolbarWidthPixels = toolbarWidth * dpiScaleX;
        var toolbarHeightPixels = toolbarHeight * dpiScaleY;

        double Clamp(double value, double maximum) => Math.Max(0, Math.Min(value, maximum));

        if (screen.Width - (region.X + region.Width) >= toolbarWidthPixels + margin)
        {
            return new Point((region.X + region.Width + margin) / dpiScaleX,
                Clamp(region.Y, screen.Height - toolbarHeightPixels) / dpiScaleY);
        }

        if (region.X >= toolbarWidthPixels + margin)
        {
            return new Point((region.X - toolbarWidthPixels - margin) / dpiScaleX,
                Clamp(region.Y, screen.Height - toolbarHeightPixels) / dpiScaleY);
        }

        if (screen.Height - (region.Y + region.Height) >= toolbarHeightPixels + margin)
        {
            return new Point(Clamp(region.X, screen.Width - toolbarWidthPixels) / dpiScaleX,
                (region.Y + region.Height + margin) / dpiScaleY);
        }

        if (region.Y >= toolbarHeightPixels + margin)
        {
            return new Point(Clamp(region.X, screen.Width - toolbarWidthPixels) / dpiScaleX,
                (region.Y - toolbarHeightPixels - margin) / dpiScaleY);
        }

        var overlayX = Clamp(region.X + margin, screen.Width - toolbarWidthPixels);
        var overlayY = Clamp(region.Y + margin, screen.Height - toolbarHeightPixels);
        return new Point(overlayX / dpiScaleX, overlayY / dpiScaleY);
    }

    private static bool ActivateTargetAt(Int32Rect region)
    {
        var targetPoint = new NativePoint
        {
            X = region.X + (region.Width / 2),
            Y = region.Y + (region.Height / 2)
        };
        var target = WindowFromPoint(targetPoint);
        if (target == IntPtr.Zero)
        {
            return false;
        }

        var root = GetAncestor(target, GetAncestorRoot);
        return root != IntPtr.Zero && SetForegroundWindow(root);
    }

    private const uint GetAncestorRoot = 2;

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr WindowFromPoint(NativePoint point);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr GetAncestor(IntPtr window, uint flags);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr window);

    private void SaveButton_Click(object sender, RoutedEventArgs e)
    {
        if (_capturedImage is null)
        {
            return;
        }

        var dialog = new SaveFileDialog
        {
            Title = "Save ScreenPano image",
            Filter = "PNG image (*.png)|*.png",
            DefaultExt = ".png",
            AddExtension = true,
            FileName = "ScreenPano.png"
        };

        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        try
        {
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(_capturedImage));
            using var stream = File.Create(dialog.FileName);
            encoder.Save(stream);
            StatusText.Text = $"Saved image to {dialog.FileName}";
        }
        catch (Exception exception)
        {
            StatusText.Text = "Could not save the image.";
            MessageBox.Show(this, exception.Message, "ScreenPano save error",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void SettingsButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SettingsWindow(_hotkeyBinding) { Owner = this };
        if (dialog.ShowDialog() != true)
        {
            return;
        }

        var previousBinding = _hotkeyBinding;
        try
        {
            RegisterHotkey(dialog.UpdatedBinding);
            _hotkeyBinding = dialog.UpdatedBinding;
            SaveCurrentSettings();
            StatusText.Text = $"Launch shortcut set to {_hotkeyBinding.Display}.";
        }
        catch (Exception exception)
        {
            try
            {
                RegisterHotkey(previousBinding);
            }
            catch (Exception rollbackException)
            {
                exception = new AggregateException(
                    "The shortcut update failed and the previous shortcut could not be restored.",
                    exception,
                    rollbackException);
            }

            StatusText.Text = "Could not update the launch shortcut.";
            MessageBox.Show(this, exception.Message, "ScreenPano shortcut error",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void RegisterHotkey(HotkeyBinding binding)
    {
        try
        {
            _hotkeyService?.Register(binding);
            if (_hotkeyService is not null)
            {
                StatusText.Text = $"Ready. Press {binding.Display} to select an area.";
            }
        }
        catch (System.ComponentModel.Win32Exception exception)
        {
            StatusText.Text = exception.Message;
            if (_hotkeyBinding == HotkeyBinding.Default)
            {
                MessageBox.Show(this, exception.Message, "ScreenPano shortcut unavailable",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            }

            throw;
        }
    }
}
