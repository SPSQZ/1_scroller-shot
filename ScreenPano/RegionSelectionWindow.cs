using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace ScreenPano;

public sealed class RegionSelectionWindow : Window
{
    private readonly Canvas _canvas;
    private readonly Rectangle _selection;
    private Point _dragStart;
    private bool _isSelecting;

    public RegionSelectionWindow()
    {
        Title = "Select capture area";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        Background = new SolidColorBrush(Color.FromArgb(150, 10, 15, 25));
        ShowInTaskbar = false;
        Topmost = true;
        Cursor = Cursors.Cross;
        Left = 0;
        Top = 0;
        Width = SystemParameters.PrimaryScreenWidth;
        Height = SystemParameters.PrimaryScreenHeight;

        _canvas = new Canvas();
        _selection = new Rectangle
        {
            Stroke = new SolidColorBrush(Color.FromRgb(91, 146, 255)),
            StrokeThickness = 2,
            Fill = new SolidColorBrush(Color.FromArgb(35, 91, 146, 255)),
            Visibility = Visibility.Collapsed,
            IsHitTestVisible = false
        };

        var instructions = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(225, 20, 28, 43)),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(14, 9, 14, 9),
            Child = new TextBlock
            {
                Text = "Drag to select an area  •  Esc to cancel",
                Foreground = Brushes.White,
                FontSize = 14
            },
            IsHitTestVisible = false
        };
        Canvas.SetLeft(instructions, 20);
        Canvas.SetTop(instructions, 20);

        _canvas.Children.Add(_selection);
        _canvas.Children.Add(instructions);
        Content = _canvas;

        MouseLeftButtonDown += OnMouseLeftButtonDown;
        MouseMove += OnMouseMove;
        MouseLeftButtonUp += OnMouseLeftButtonUp;
        KeyDown += OnKeyDown;
    }

    public Int32Rect? SelectedRegion { get; private set; }
    public double SelectionDpiScaleX { get; private set; } = 1;
    public double SelectionDpiScaleY { get; private set; } = 1;

    private void OnMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _dragStart = e.GetPosition(_canvas);
        _isSelecting = true;
        _selection.Visibility = Visibility.Visible;
        CaptureMouse();
        UpdateSelection(e.GetPosition(_canvas));
    }

    private void OnMouseMove(object sender, MouseEventArgs e)
    {
        if (_isSelecting)
        {
            UpdateSelection(e.GetPosition(_canvas));
        }
    }

    private void OnMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isSelecting)
        {
            return;
        }

        UpdateSelection(e.GetPosition(_canvas));
        _isSelecting = false;
        ReleaseMouseCapture();

        if (_selection.Width < 2 || _selection.Height < 2)
        {
            _selection.Visibility = Visibility.Collapsed;
            return;
        }

        var dpi = VisualTreeHelper.GetDpi(this);
        SelectionDpiScaleX = dpi.DpiScaleX;
        SelectionDpiScaleY = dpi.DpiScaleY;
        var left = (int)Math.Round(Canvas.GetLeft(_selection) * dpi.DpiScaleX);
        var top = (int)Math.Round(Canvas.GetTop(_selection) * dpi.DpiScaleY);
        var width = (int)Math.Round(_selection.Width * dpi.DpiScaleX);
        var height = (int)Math.Round(_selection.Height * dpi.DpiScaleY);

        SelectedRegion = new Int32Rect(left, top, width, height);
        DialogResult = true;
    }

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            DialogResult = false;
        }
    }

    private void UpdateSelection(Point current)
    {
        var left = Math.Min(_dragStart.X, current.X);
        var top = Math.Min(_dragStart.Y, current.Y);
        _selection.Width = Math.Abs(current.X - _dragStart.X);
        _selection.Height = Math.Abs(current.Y - _dragStart.Y);
        Canvas.SetLeft(_selection, left);
        Canvas.SetTop(_selection, top);
    }
}
