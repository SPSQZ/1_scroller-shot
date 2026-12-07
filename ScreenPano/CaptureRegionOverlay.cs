using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;

namespace ScreenPano;

public sealed class CaptureRegionOverlay : Window
{
    private const int GwlExStyle = -20;
    private const int WsExTransparent = 0x00000020;
    private const int WsExNoActivate = 0x08000000;
    private const double BorderPixels = 3;

    public CaptureRegionOverlay(Int32Rect region, double dpiScaleX, double dpiScaleY)
    {
        if (region.Width <= 0 || region.Height <= 0 || dpiScaleX <= 0 || dpiScaleY <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(region), "The capture region and DPI scale must be positive.");
        }

        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        Left = (region.X - BorderPixels) / dpiScaleX;
        Top = (region.Y - BorderPixels) / dpiScaleY;
        var horizontalBorder = BorderPixels / dpiScaleX;
        var verticalBorder = BorderPixels / dpiScaleY;
        var contentWidth = (region.Width + BorderPixels * 2) / dpiScaleX;
        var contentHeight = (region.Height + BorderPixels * 2) / dpiScaleY;
        Width = contentWidth;
        Height = contentHeight;

        var canvas = new System.Windows.Controls.Canvas
        {
            Width = contentWidth,
            Height = contentHeight
        };
        var color = new SolidColorBrush(Color.FromRgb(91, 146, 255));
        AddBorder(canvas, color, 0, 0, contentWidth, verticalBorder);
        AddBorder(canvas, color, 0, contentHeight - verticalBorder, contentWidth, verticalBorder);
        AddBorder(canvas, color, 0, 0, horizontalBorder, contentHeight);
        AddBorder(canvas, color, contentWidth - horizontalBorder, 0, horizontalBorder, contentHeight);
        Content = canvas;

        SourceInitialized += (_, _) =>
        {
            var handle = new WindowInteropHelper(this).Handle;
            var extendedStyle = GetWindowLongPtr(handle, GwlExStyle).ToInt64();
            SetWindowLongPtr(handle, GwlExStyle,
                new IntPtr(extendedStyle | WsExTransparent | WsExNoActivate));
            CaptureExclusion.Apply(this);
        };
    }

    private static void AddBorder(System.Windows.Controls.Canvas canvas, Brush brush,
        double x, double y, double width, double height)
    {
        var rectangle = new Rectangle
        {
            Width = width,
            Height = height,
            Fill = brush,
            IsHitTestVisible = false
        };
        System.Windows.Controls.Canvas.SetLeft(rectangle, x);
        System.Windows.Controls.Canvas.SetTop(rectangle, y);
        canvas.Children.Add(rectangle);
    }

    private static IntPtr GetWindowLongPtr(IntPtr window, int index) =>
        IntPtr.Size == 8 ? GetWindowLongPtr64(window, index) : new IntPtr(GetWindowLong32(window, index));

    private static IntPtr SetWindowLongPtr(IntPtr window, int index, IntPtr value) =>
        IntPtr.Size == 8 ? SetWindowLongPtr64(window, index, value) : new IntPtr(SetWindowLong32(window, index, value.ToInt32()));

    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr GetWindowLongPtr64(IntPtr window, int index);

    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr SetWindowLongPtr64(IntPtr window, int index, IntPtr value);

    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "GetWindowLongW", SetLastError = true)]
    private static extern int GetWindowLong32(IntPtr window, int index);

    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "SetWindowLongW", SetLastError = true)]
    private static extern int SetWindowLong32(IntPtr window, int index, int value);
}

