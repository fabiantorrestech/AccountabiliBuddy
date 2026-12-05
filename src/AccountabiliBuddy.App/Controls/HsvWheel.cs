using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace AccountabiliBuddy.App.Controls;

/// <summary>
/// A colour wheel: a hue and saturation disc (angle is hue, distance from the centre is saturation) with a brightness bar beside it, drawn
/// by hand. <see cref="Color"/> is the opaque colour and binds two-way. Press or drag on the disc or the bar to pick; with the keyboard,
/// Left/Right move the hue, Up/Down the saturation and PageUp/PageDown the brightness (hold Shift for bigger steps).
/// </summary>
public sealed class HsvWheel : Control
{
    public static readonly StyledProperty<Color> ColorProperty =
        AvaloniaProperty.Register<HsvWheel, Color>(nameof(Color), Colors.White, defaultBindingMode: Avalonia.Data.BindingMode.TwoWay);

    private const double DiscDiameter = 132;
    private const double BarWidth = 18;
    private const double Gap = 14;
    private const double MarkerRadius = 7;

    private double _hue;
    private double _saturation;
    private double _value = 1;
    private bool _setByUser;
    private bool _focusFromKeyboard;
    private DragTarget _dragging = DragTarget.None;
    private WriteableBitmap? _disc;
    private int _discPixels;
    private double _discValue = -1;

    static HsvWheel()
    {
        FocusableProperty.OverrideDefaultValue<HsvWheel>(true);
        AffectsRender<HsvWheel>(ColorProperty);
        AutomationProperties.NameProperty.OverrideDefaultValue<HsvWheel>("Colour wheel");
    }

    private enum DragTarget
    {
        None,
        Disc,
        Bar,
    }

    /// <summary>The picked colour, opaque.</summary>
    public Color Color
    {
        get => GetValue(ColorProperty);
        set => SetValue(ColorProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        return new Size(DiscDiameter + Gap + BarWidth + 2 * MarkerRadius, DiscDiameter + 2 * MarkerRadius);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        // A colour set from outside (a swatch, the hex box) moves the marker. One this control just made keeps its hue: grey and black
        // have none, and rounding to bytes would let the marker wander.
        if (change.Property == ColorProperty && !_setByUser)
        {
            Color color = Color;
            (double hue, double saturation, double value) = ToHsv(color);
            if (saturation > 0 && value > 0)
            {
                _hue = hue;
            }

            if (value > 0)
            {
                _saturation = saturation;
            }

            _value = value;
            InvalidateVisual();
        }
    }

    public override void Render(DrawingContext context)
    {
        Point centre = DiscCentre();
        double radius = DiscDiameter / 2;

        EnsureDisc();
        if (_disc is not null)
        {
            using (context.PushGeometryClip(new EllipseGeometry(new Rect(centre.X - radius, centre.Y - radius, DiscDiameter, DiscDiameter))))
            {
                context.DrawImage(_disc, new Rect(_disc.Size), new Rect(centre.X - radius, centre.Y - radius, DiscDiameter, DiscDiameter));
            }
        }

        IBrush line = Resource("Ab.Line", Brushes.Gray);
        context.DrawEllipse(null, new Pen(line, 1), centre, radius, radius);

        Rect bar = BarRect();
        var gradient = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
            GradientStops =
            [
                new GradientStop(FromHsv(_hue, _saturation, 1), 0),
                new GradientStop(Colors.Black, 1),
            ],
        };
        context.DrawRectangle(gradient, new Pen(line, 1), bar, 4, 4);

        // The bar's marker: a white line with a dark edge, so it shows on any brightness.
        double barY = bar.Top + (1 - _value) * bar.Height;
        var barMarker = new Rect(bar.Left - 2, barY - 2.5, bar.Width + 4, 5);
        context.DrawRectangle(null, new Pen(Brushes.Black, 3), barMarker, 2, 2);
        context.DrawRectangle(null, new Pen(Brushes.White, 1.5), barMarker, 2, 2);

        // The disc's marker: a ring filled with the picked colour.
        double angle = _hue * Math.PI / 180;
        var markerAt = new Point(centre.X + Math.Cos(angle) * _saturation * radius, centre.Y - Math.Sin(angle) * _saturation * radius);
        context.DrawEllipse(new SolidColorBrush(Color), new Pen(Brushes.Black, 3), markerAt, MarkerRadius - 1, MarkerRadius - 1);
        context.DrawEllipse(null, new Pen(Brushes.White, 1.5), markerAt, MarkerRadius - 1, MarkerRadius - 1);

        if (_focusFromKeyboard && IsFocused)
        {
            IBrush ink = Resource("Ab.Ink", Brushes.Black);
            context.DrawEllipse(null, new Pen(ink, 2), centre, radius + 3, radius + 3);
        }
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            return;
        }

        Point at = e.GetPosition(this);
        if (BarRect().Inflate(4).Contains(at))
        {
            _dragging = DragTarget.Bar;
        }
        else if (Math.Sqrt(Math.Pow(at.X - DiscCentre().X, 2) + Math.Pow(at.Y - DiscCentre().Y, 2)) <= DiscDiameter / 2 + 4)
        {
            _dragging = DragTarget.Disc;
        }
        else
        {
            return;
        }

        e.Pointer.Capture(this);
        Focus();
        PickAt(at);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_dragging != DragTarget.None)
        {
            PickAt(e.GetPosition(this));
            e.Handled = true;
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_dragging != DragTarget.None)
        {
            _dragging = DragTarget.None;
            e.Pointer.Capture(null);
            e.Handled = true;
        }
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        _dragging = DragTarget.None;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _disc?.Dispose();
        _disc = null;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        double big = e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? 5 : 1;
        switch (e.Key)
        {
            case Key.Left:
                Apply((_hue - 3 * big + 360) % 360, _saturation, _value);
                break;
            case Key.Right:
                Apply((_hue + 3 * big) % 360, _saturation, _value);
                break;
            case Key.Up:
                Apply(_hue, Math.Min(1, _saturation + 0.02 * big), _value);
                break;
            case Key.Down:
                Apply(_hue, Math.Max(0, _saturation - 0.02 * big), _value);
                break;
            case Key.PageUp:
                Apply(_hue, _saturation, Math.Min(1, _value + 0.03 * big));
                break;
            case Key.PageDown:
                Apply(_hue, _saturation, Math.Max(0, _value - 0.03 * big));
                break;
            default:
                return;
        }

        e.Handled = true;
    }

    protected override void OnGotFocus(FocusChangedEventArgs e)
    {
        base.OnGotFocus(e);
        _focusFromKeyboard = e.NavigationMethod is NavigationMethod.Tab or NavigationMethod.Directional;
        InvalidateVisual();
    }

    protected override void OnLostFocus(FocusChangedEventArgs e)
    {
        base.OnLostFocus(e);
        InvalidateVisual();
    }

    private Point DiscCentre()
    {
        return new Point(MarkerRadius + DiscDiameter / 2, MarkerRadius + DiscDiameter / 2);
    }

    private Rect BarRect()
    {
        return new Rect(2 * MarkerRadius + DiscDiameter + Gap, MarkerRadius, BarWidth, DiscDiameter);
    }

    private void PickAt(Point at)
    {
        if (_dragging == DragTarget.Bar)
        {
            Rect bar = BarRect();
            Apply(_hue, _saturation, Math.Clamp(1 - (at.Y - bar.Top) / bar.Height, 0, 1));
            return;
        }

        Point centre = DiscCentre();
        double dx = at.X - centre.X;
        double dy = centre.Y - at.Y;
        double saturation = Math.Min(1, Math.Sqrt(dx * dx + dy * dy) / (DiscDiameter / 2));
        double hue = (Math.Atan2(dy, dx) * 180 / Math.PI + 360) % 360;
        Apply(hue, saturation, _value);
    }

    private void Apply(double hue, double saturation, double value)
    {
        _hue = hue;
        _saturation = saturation;
        _value = value;
        _setByUser = true;
        Color = FromHsv(hue, saturation, value);
        _setByUser = false;
        InvalidateVisual();
    }

    private IBrush Resource(string key, IBrush fallback)
    {
        return this.TryFindResource(key, ActualThemeVariant, out object? found) && found is IBrush brush ? brush : fallback;
    }

    // The hue and saturation disc, drawn into a bitmap again only when the brightness or the pixel size changes.
    private void EnsureDisc()
    {
        double scale = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1.0;
        int pixels = Math.Max(2, (int)Math.Round(DiscDiameter * scale));
        if (_disc is not null && pixels == _discPixels && Math.Abs(_value - _discValue) < 0.0001)
        {
            return;
        }

        _disc?.Dispose();
        _disc = new WriteableBitmap(new PixelSize(pixels, pixels), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
        var buffer = new int[pixels * pixels];
        double half = pixels / 2.0;
        for (int y = 0; y < pixels; y++)
        {
            for (int x = 0; x < pixels; x++)
            {
                double dx = x + 0.5 - half;
                double dy = half - (y + 0.5);
                double distance = Math.Sqrt(dx * dx + dy * dy);
                double coverage = Math.Clamp(half - distance, 0, 1);
                if (coverage <= 0)
                {
                    continue;
                }

                double hue = (Math.Atan2(dy, dx) * 180 / Math.PI + 360) % 360;
                Color pixel = FromHsv(hue, Math.Min(1, distance / half), _value);
                int alpha = (int)Math.Round(coverage * 255);
                buffer[y * pixels + x] = (alpha << 24) | (Premultiply(pixel.R, alpha) << 16) | (Premultiply(pixel.G, alpha) << 8) | Premultiply(pixel.B, alpha);
            }
        }

        using (ILockedFramebuffer frame = _disc.Lock())
        {
            for (int y = 0; y < pixels; y++)
            {
                Marshal.Copy(buffer, y * pixels, frame.Address + y * frame.RowBytes, pixels);
            }
        }

        _discPixels = pixels;
        _discValue = _value;
    }

    private static int Premultiply(byte channel, int alpha)
    {
        return channel * alpha / 255;
    }

    private static Color FromHsv(double hue, double saturation, double value)
    {
        double chroma = value * saturation;
        double sector = hue / 60 % 6;
        double second = chroma * (1 - Math.Abs(sector % 2 - 1));
        (double r, double g, double b) = (int)sector switch
        {
            0 => (chroma, second, 0.0),
            1 => (second, chroma, 0.0),
            2 => (0.0, chroma, second),
            3 => (0.0, second, chroma),
            4 => (second, 0.0, chroma),
            _ => (chroma, 0.0, second),
        };
        double shift = value - chroma;
        return Color.FromRgb(ToByte(r + shift), ToByte(g + shift), ToByte(b + shift));
    }

    private static byte ToByte(double channel)
    {
        return (byte)Math.Round(Math.Clamp(channel, 0, 1) * 255);
    }

    private static (double Hue, double Saturation, double Value) ToHsv(Color color)
    {
        double r = color.R / 255.0;
        double g = color.G / 255.0;
        double b = color.B / 255.0;
        double max = Math.Max(r, Math.Max(g, b));
        double delta = max - Math.Min(r, Math.Min(g, b));
        double hue = delta == 0 ? 0
            : max == r ? 60 * (((g - b) / delta + 6) % 6)
            : max == g ? 60 * ((b - r) / delta + 2)
            : 60 * ((r - g) / delta + 4);
        return (hue, max == 0 ? 0 : delta / max, max);
    }
}
