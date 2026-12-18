using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using OpenChute.Core;

namespace OpenChute;

internal sealed class DrawingOverlay : Window
{
    private readonly Canvas canvas = new();
    private IReadOnlyList<ScreenAnnotation> current = [];

    internal DrawingOverlay()
    {
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        ShowActivated = false;
        ShowInTaskbar = false;
        Topmost = true;
        Focusable = false;
        Background = Brushes.Transparent;
        Content = canvas;
        SourceInitialized += (_, _) =>
        {
            nint handle = new WindowInteropHelper(this).Handle;
            Native.SetWindowLong(handle, -20, Native.GetWindowLong(handle, -20) | 0x20 | 0x08000000 | 0x80);
        };
        SizeChanged += (_, _) => Redraw();
    }

    internal bool HasDrawings => current.Count != 0;

    internal void Set(IReadOnlyList<ScreenAnnotation> annotations)
    {
        current = annotations.ToArray();
        Redraw();
    }

    internal void Position(PixelBounds bounds)
    {
        if (!HasDrawings)
            return;

        if (!IsVisible)
            Show();

        nint handle = new WindowInteropHelper(this).EnsureHandle();
        Native.SetWindowPos(handle, -1, bounds.Left, bounds.Top, bounds.Width, bounds.Height, 0x0010 | 0x0040);
    }

    internal void Clear()
    {
        current = [];
        canvas.Children.Clear();
        Hide();
    }

    private void Redraw()
    {
        canvas.Children.Clear();
        double width = ActualWidth, height = ActualHeight;
        if (width < 5 || height < 5)
            return;

        foreach (var annotation in current)
        {
            var rectangle = annotation.Rectangle;
            double x = width * rectangle.X / 1000, y = height * rectangle.Y / 1000;
            double w = width * rectangle.Width / 1000, h = height * rectangle.Height / 1000;
            Brush color = BrushFor(annotation.Color);
            switch (annotation.Kind)
            {
                case "rectangle":
                case "circle":
                    Shape shape = annotation.Kind == "circle" ? new Ellipse() : new Rectangle { RadiusX = 4, RadiusY = 4 };
                    shape.Width = w; shape.Height = h; shape.Stroke = color; shape.StrokeThickness = 3;
                    Add(shape, x, y);
                    if (!string.IsNullOrWhiteSpace(annotation.Text))
                        Add(Note(annotation.Text, color, Math.Max(w, 100)), x, Math.Max(0, y - 32));
                    break;
                case "arrow" when annotation.End is { } end:
                    double x2 = width * end.X / 1000, y2 = height * end.Y / 1000;
                    double x1 = x + w / 2, y1 = y + h / 2;
                    canvas.Children.Add(new Line { X1 = x1, Y1 = y1, X2 = x2, Y2 = y2, Stroke = color, StrokeThickness = 3 });
                    double angle = Math.Atan2(y2 - y1, x2 - x1);
                    var head = new Polygon { Fill = color, Points = new PointCollection
                    {
                        new(x2, y2), new(x2 - 15 * Math.Cos(angle - .45), y2 - 15 * Math.Sin(angle - .45)),
                        new(x2 - 15 * Math.Cos(angle + .45), y2 - 15 * Math.Sin(angle + .45))
                    } };
                    canvas.Children.Add(head);
                    if (annotation.Text is { Length: > 0 } caption)
                        Add(Note(caption, color, Math.Max(w, 100)), x, y);
                    break;
                case "text":
                case "checklist":
                    Add(Note(annotation.Text ?? "", color, Math.Max(w, 100)), x, y);
                    break;
            }
        }
    }

    private void Add(UIElement element, double x, double y)
    {
        Canvas.SetLeft(element, x);
        Canvas.SetTop(element, y);
        canvas.Children.Add(element);
    }

    private static Border Note(string text, Brush color, double width) => new()
    {
        MaxWidth = width,
        Background = new SolidColorBrush(Color.FromArgb(238, 25, 59, 48)),
        BorderBrush = color,
        BorderThickness = new Thickness(2),
        CornerRadius = new CornerRadius(4),
        Padding = new Thickness(6),
        Child = new TextBlock { Text = text, Foreground = Brushes.White, FontSize = 13, TextWrapping = TextWrapping.Wrap }
    };

    private static Brush BrushFor(string? name) => name switch
    {
        "green" => Brushes.MediumSeaGreen,
        "blue" => Brushes.DeepSkyBlue,
        "red" => Brushes.Tomato,
        "white" => Brushes.White,
        _ => Brushes.OrangeRed
    };
}
