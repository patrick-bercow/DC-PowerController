using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace Riden.Desktop.Controls;

/// <summary>A dependency-free realtime chart with independent voltage/current axes.</summary>
public sealed class RealtimeChart : FrameworkElement
{
    public static readonly DependencyProperty ShowVoltageProperty = DependencyProperty.Register(
        nameof(ShowVoltage), typeof(bool), typeof(RealtimeChart),
        new FrameworkPropertyMetadata(true, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ShowCurrentProperty = DependencyProperty.Register(
        nameof(ShowCurrent), typeof(bool), typeof(RealtimeChart),
        new FrameworkPropertyMetadata(true, FrameworkPropertyMetadataOptions.AffectsRender));

    private static readonly Brush PlotBackground = Frozen(new SolidColorBrush(Color.FromRgb(248, 250, 253)));
    private static readonly Brush GridBrush = Frozen(new SolidColorBrush(Color.FromRgb(234, 240, 247)));
    private static readonly Brush AxisBrush = Frozen(new SolidColorBrush(Color.FromRgb(203, 213, 225)));
    private static readonly Brush LabelBrush = Frozen(new SolidColorBrush(Color.FromRgb(100, 116, 139)));
    private static readonly Brush VoltageBrush = Frozen(new SolidColorBrush(Color.FromRgb(37, 99, 235)));
    private static readonly Brush CurrentBrush = Frozen(new SolidColorBrush(Color.FromRgb(217, 119, 6)));
    private static readonly Brush EmptyBrush = Frozen(new SolidColorBrush(Color.FromRgb(148, 163, 184)));
    private static readonly Pen GridPen = FrozenPen(GridBrush, 1);
    private static readonly Pen AxisPen = FrozenPen(AxisBrush, 1.2);
    private static readonly Pen VoltagePen = FrozenPen(VoltageBrush, 2.2);
    private static readonly Pen CurrentPen = FrozenDashedPen(CurrentBrush, 2.2);
    private static readonly Typeface Face = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
    private static readonly Typeface SmallFace = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
    private readonly List<ChartPoint> _points = [];
    private const int Capacity = 600;

    public RealtimeChart()
    {
        SnapsToDevicePixels = true;
        ClipToBounds = true;
    }

    public bool ShowVoltage
    {
        get => (bool)GetValue(ShowVoltageProperty);
        set => SetValue(ShowVoltageProperty, value);
    }

    public bool ShowCurrent
    {
        get => (bool)GetValue(ShowCurrentProperty);
        set => SetValue(ShowCurrentProperty, value);
    }

    public int PointCount => _points.Count;

    public void AddSample(int number, double voltage, double current)
    {
        _points.Add(new ChartPoint(number, voltage, current));
        if (_points.Count > Capacity) _points.RemoveRange(0, _points.Count - Capacity);
        InvalidateVisual();
    }

    public void Clear()
    {
        _points.Clear();
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        var width = ActualWidth;
        var height = ActualHeight;
        if (width < 80 || height < 80) return;

        var full = new Rect(0, 0, width, height);
        dc.DrawRoundedRectangle(PlotBackground, null, full, 8, 8);
        var left = 49.0;
        var right = 58.0;
        var top = 16.0;
        var bottom = 27.0;
        var plot = new Rect(left, top, Math.Max(10, width - left - right), Math.Max(10, height - top - bottom));

        if (_points.Count == 0)
        {
            DrawGrid(dc, plot, 4, 6);
            DrawCentered(dc, "等待采样…连接设备或启动模拟器后显示实时曲线", plot, 13, EmptyBrush);
            DrawCentered(dc, "电压 V（左轴，青色）     电流 A（右轴，橙色）", new Rect(plot.Left, plot.Bottom - 24, plot.Width, 20), 11, EmptyBrush);
            return;
        }

        var maxV = Math.Max(1.0, _points.Max(p => p.Voltage) * 1.15);
        var maxI = Math.Max(0.1, _points.Max(p => p.Current) * 1.15);
        maxV = NiceCeiling(maxV);
        maxI = NiceCeiling(maxI);

        DrawGrid(dc, plot, 4, 6);
        DrawAxisLabels(dc, plot, maxV, maxI);

        if (ShowVoltage)
        {
            DrawSeries(dc, plot, _points, p => p.Voltage / maxV, VoltageBrush, VoltagePen);
            DrawDots(dc, plot, _points, p => p.Voltage / maxV, VoltageBrush);
        }
        if (ShowCurrent)
        {
            DrawSeries(dc, plot, _points, p => p.Current / maxI, CurrentBrush, CurrentPen);
            DrawDots(dc, plot, _points, p => p.Current / maxI, CurrentBrush);
        }

        // X-axis sample labels.
        var first = _points[0].Number;
        var last = _points[^1].Number;
        DrawText(dc, $"#{first}", new Point(plot.Left, plot.Bottom + 4), 10.5, LabelBrush);
        var lastText = MakeText($"#{last}", 10.5, LabelBrush, Face);
        dc.DrawText(lastText, new Point(plot.Right - lastText.Width, plot.Bottom + 4));
        if (_points.Count > 2)
        {
            var midText = MakeText($"#{_points[_points.Count / 2].Number}", 10.5, LabelBrush, Face);
            dc.DrawText(midText, new Point(plot.Left + plot.Width / 2 - midText.Width / 2, plot.Bottom + 4));
        }
    }

    private static void DrawGrid(DrawingContext dc, Rect plot, int rows, int columns)
    {
        for (var i = 0; i <= rows; i++)
        {
            var y = plot.Top + plot.Height * i / rows;
            dc.DrawLine(GridPen, new Point(plot.Left, y), new Point(plot.Right, y));
        }
        for (var i = 0; i <= columns; i++)
        {
            var x = plot.Left + plot.Width * i / columns;
            dc.DrawLine(GridPen, new Point(x, plot.Top), new Point(x, plot.Bottom));
        }
        dc.DrawRectangle(null, AxisPen, plot);
    }

    private void DrawAxisLabels(DrawingContext dc, Rect plot, double maxV, double maxI)
    {
        for (var i = 0; i <= 4; i++)
        {
            var value = maxV * (4 - i) / 4.0;
            var text = MakeText(value >= 10 ? value.ToString("F0", CultureInfo.InvariantCulture) : value.ToString("F1", CultureInfo.InvariantCulture), 10.5, VoltageBrush, Face);
            var y = plot.Top + plot.Height * i / 4.0 - text.Height / 2;
            dc.DrawText(text, new Point(plot.Left - text.Width - 7, y));

            var current = maxI * (4 - i) / 4.0;
            var currentText = MakeText(current >= 10 ? current.ToString("F1", CultureInfo.InvariantCulture) : current.ToString("F2", CultureInfo.InvariantCulture), 10.5, CurrentBrush, Face);
            dc.DrawText(currentText, new Point(plot.Right + 7, y));
        }
    }

    private static void DrawSeries(DrawingContext dc, Rect plot, List<ChartPoint> points, Func<ChartPoint, double> valueSelector, Brush brush, Pen pen)
    {
        if (points.Count == 0) return;
        var geometry = new StreamGeometry();
        using (var ctx = geometry.Open())
        {
            for (var i = 0; i < points.Count; i++)
            {
                var x = points.Count == 1 ? plot.Left + plot.Width / 2 : plot.Left + plot.Width * i / (points.Count - 1);
                var y = plot.Bottom - Math.Clamp(valueSelector(points[i]), 0, 1.15) * plot.Height;
                if (i == 0) ctx.BeginFigure(new Point(x, y), false, false);
                else ctx.LineTo(new Point(x, y), true, true);
            }
        }
        geometry.Freeze();

        // A subtle area under the line adds depth without hiding the grid.
        if (points.Count > 1)
        {
            var area = new StreamGeometry();
            using (var ctx = area.Open())
            {
                for (var i = 0; i < points.Count; i++)
                {
                    var x = plot.Left + plot.Width * i / (points.Count - 1);
                    var y = plot.Bottom - Math.Clamp(valueSelector(points[i]), 0, 1.15) * plot.Height;
                    if (i == 0) ctx.BeginFigure(new Point(x, plot.Bottom), true, true);
                    ctx.LineTo(new Point(x, y), true, false);
                }
                ctx.LineTo(new Point(plot.Right, plot.Bottom), true, false);
            }
            area.Freeze();
            var areaBrush = new SolidColorBrush(Color.FromArgb(20, ((SolidColorBrush)brush).Color.R, ((SolidColorBrush)brush).Color.G, ((SolidColorBrush)brush).Color.B));
            areaBrush.Freeze();
            dc.DrawGeometry(areaBrush, null, area);
        }
        dc.DrawGeometry(null, pen, geometry);
    }

    private static void DrawDots(DrawingContext dc, Rect plot, List<ChartPoint> points, Func<ChartPoint, double> valueSelector, Brush brush)
    {
        if (points.Count is 0 or > 80) return;
        for (var i = 0; i < points.Count; i++)
        {
            var x = points.Count == 1 ? plot.Left + plot.Width / 2 : plot.Left + plot.Width * i / (points.Count - 1);
            var y = plot.Bottom - Math.Clamp(valueSelector(points[i]), 0, 1.15) * plot.Height;
            dc.DrawEllipse(brush, null, new Point(x, y), 2.2, 2.2);
        }
    }

    private void DrawCentered(DrawingContext dc, string text, Rect area, double fontSize, Brush brush)
    {
        var formatted = MakeText(text, fontSize, brush, Face);
        dc.DrawText(formatted, new Point(area.Left + (area.Width - formatted.Width) / 2, area.Top + (area.Height - formatted.Height) / 2));
    }

    private void DrawText(DrawingContext dc, string text, Point point, double size, Brush brush)
        => dc.DrawText(MakeText(text, size, brush, Face), point);

    private FormattedText MakeText(string text, double size, Brush brush, Typeface face)
        => new(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, face, size, brush, VisualTreeHelper.GetDpi(this).PixelsPerDip);

    private static double NiceCeiling(double value)
    {
        if (value <= 0) return 1;
        var exponent = Math.Floor(Math.Log10(value));
        var fraction = value / Math.Pow(10, exponent);
        double nice = fraction <= 1 ? 1 : fraction <= 2 ? 2 : fraction <= 5 ? 5 : 10;
        return nice * Math.Pow(10, exponent);
    }

    private static Brush Frozen(Brush brush)
    {
        brush.Freeze();
        return brush;
    }

    private static Pen FrozenPen(Brush brush, double thickness)
    {
        var pen = new Pen(brush, thickness) { LineJoin = PenLineJoin.Round };
        pen.Freeze();
        return pen;
    }

    private static Pen FrozenDashedPen(Brush brush, double thickness)
    {
        var pen = new Pen(brush, thickness)
        {
            LineJoin = PenLineJoin.Round,
            DashStyle = new DashStyle([5.5, 3.5], 0),
        };
        pen.Freeze();
        return pen;
    }

    private readonly record struct ChartPoint(int Number, double Voltage, double Current);
}
