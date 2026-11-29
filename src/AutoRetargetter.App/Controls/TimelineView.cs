using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using AutoRetargetter.App.ViewModels;

namespace AutoRetargetter.App.Controls;

/// <summary>
/// Timeline scrubber: frame ruler, sequence segments with blend windows, export range markers
/// (draggable) and the playhead. Click/drag scrubs; drag a range marker to move it.
/// </summary>
public sealed class TimelineView : FrameworkElement
{
    public static readonly DependencyProperty FrameCountProperty = Reg(nameof(FrameCount), 0);
    public static readonly DependencyProperty CurrentFrameProperty = DependencyProperty.Register(nameof(CurrentFrame), typeof(float), typeof(TimelineView),
        new FrameworkPropertyMetadata(0f, FrameworkPropertyMetadataOptions.AffectsRender | FrameworkPropertyMetadataOptions.BindsTwoWayByDefault));
    public static readonly DependencyProperty RangeStartProperty = DependencyProperty.Register(nameof(RangeStart), typeof(int?), typeof(TimelineView),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender | FrameworkPropertyMetadataOptions.BindsTwoWayByDefault));
    public static readonly DependencyProperty RangeEndProperty = DependencyProperty.Register(nameof(RangeEnd), typeof(int?), typeof(TimelineView),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender | FrameworkPropertyMetadataOptions.BindsTwoWayByDefault));
    public static readonly DependencyProperty SegmentsProperty = DependencyProperty.Register(nameof(Segments), typeof(List<TimelineSegment>), typeof(TimelineView),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty FpsProperty = Reg(nameof(Fps), 30f);
    public static readonly DependencyProperty KeysProperty = DependencyProperty.Register(nameof(Keys), typeof(List<int>), typeof(TimelineView),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    /// <summary>Frames with a per-frame pose adjustment of the selected bone (drawn as diamonds).</summary>
    public List<int> Keys { get => (List<int>)GetValue(KeysProperty); set => SetValue(KeysProperty, value); }
    private static readonly Brush KeyBrush = Freeze(new SolidColorBrush(Color.FromRgb(0xFF, 0xB0, 0x3B)));
    private static Brush Freeze(Brush b) { b.Freeze(); return b; }

    private static DependencyProperty Reg<T>(string name, T def) =>
        DependencyProperty.Register(name, typeof(T), typeof(TimelineView), new FrameworkPropertyMetadata(def, FrameworkPropertyMetadataOptions.AffectsRender));

    public int FrameCount { get => (int)GetValue(FrameCountProperty); set => SetValue(FrameCountProperty, value); }
    public float CurrentFrame { get => (float)GetValue(CurrentFrameProperty); set => SetValue(CurrentFrameProperty, value); }
    public int? RangeStart { get => (int?)GetValue(RangeStartProperty); set => SetValue(RangeStartProperty, value); }
    public int? RangeEnd { get => (int?)GetValue(RangeEndProperty); set => SetValue(RangeEndProperty, value); }
    public List<TimelineSegment> Segments { get => (List<TimelineSegment>)GetValue(SegmentsProperty); set => SetValue(SegmentsProperty, value); }
    public float Fps { get => (float)GetValue(FpsProperty); set => SetValue(FpsProperty, value); }

    /// <summary>Raised when the user starts scrubbing (the host pauses playback).</summary>
    public event EventHandler ScrubStarted;

    private const double Pad = 10;
    private const double RulerH = 16;
    private enum Drag { None, Scrub, Start, End }
    private Drag mDrag;

    private static readonly Brush BgBrush = Frozen(new SolidColorBrush(Color.FromRgb(0x25, 0x27, 0x2A)));
    private static readonly Brush RangeBrush = Frozen(new SolidColorBrush(Color.FromArgb(0x40, 0x4A, 0xA3, 0xFF)));
    private static readonly Brush OutBrush = Frozen(new SolidColorBrush(Color.FromArgb(0x70, 0x10, 0x10, 0x12)));
    private static readonly Brush TickBrush = Frozen(new SolidColorBrush(Color.FromRgb(0x5A, 0x5E, 0x66)));
    private static readonly Brush TextBrush = Frozen(new SolidColorBrush(Color.FromRgb(0x9D, 0xA0, 0xA8)));
    private static readonly Brush MarkerBrush = Frozen(new SolidColorBrush(Color.FromRgb(0x4A, 0xA3, 0xFF)));
    private static readonly Brush HeadBrush = Frozen(new SolidColorBrush(Color.FromRgb(0xFF, 0xC8, 0x3A)));
    private static readonly Brush BlendBrush = Frozen(new SolidColorBrush(Color.FromArgb(0xC0, 0xE0, 0x8A, 0x30)));
    private static readonly Brush[] SegBrushes =
    {
        Frozen(new SolidColorBrush(Color.FromRgb(0x2F, 0x5A, 0x88))),
        Frozen(new SolidColorBrush(Color.FromRgb(0x3C, 0x6E, 0x4E))),
        Frozen(new SolidColorBrush(Color.FromRgb(0x6A, 0x4A, 0x82))),
        Frozen(new SolidColorBrush(Color.FromRgb(0x7A, 0x5A, 0x34))),
    };
    private static readonly Pen TickPen = Frozen(new Pen(TickBrush, 1));
    private static readonly Pen HeadPen = Frozen(new Pen(HeadBrush, 2));
    private static readonly Pen MarkerPen = Frozen(new Pen(MarkerBrush, 1.5));
    private static readonly Typeface Face = new("Segoe UI");

    private static T Frozen<T>(T f) where T : Freezable { f.Freeze(); return f; }

    public TimelineView()
    {
        Focusable = false;
        ClipToBounds = true;
        Cursor = Cursors.Hand;
    }

    private int Last => Math.Max(1, FrameCount - 1);
    private double X(double frame) => Pad + frame / Last * Math.Max(1, ActualWidth - 2 * Pad);
    private float Frame(double x) => (float)Math.Clamp((x - Pad) / Math.Max(1, ActualWidth - 2 * Pad) * Last, 0, Last);

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        dc.DrawRectangle(BgBrush, null, new Rect(0, 0, w, h));
        if (FrameCount <= 0)
        {
            var t = Text("No animation", 11);
            dc.DrawText(t, new Point(Pad, (h - t.Height) / 2));
            return;
        }
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;

        // ruler
        int step = NiceStep(Last, (w - 2 * Pad) / 50);
        for (int f = 0; f <= Last; f += Math.Max(1, step / 5))
        {
            bool major = f % step == 0;
            double x = X(f);
            dc.DrawLine(TickPen, new Point(x, RulerH - (major ? 7 : 3)), new Point(x, RulerH));
            if (major)
            {
                var t = Text(f.ToString(CultureInfo.InvariantCulture), 10, dpi);
                dc.DrawText(t, new Point(Math.Min(x + 2, w - t.Width - 1), 0));
            }
        }
        dc.DrawLine(TickPen, new Point(0, RulerH), new Point(w, RulerH));

        // sequence segments
        double segTop = RulerH + 3, segH = Math.Max(10, h - segTop - 4);
        var segs = Segments;
        if (segs != null && segs.Count >= 2)
        {
            foreach (var s in segs)
            {
                double x0 = X(s.Start), x1 = Math.Max(x0 + 1, X(s.End));
                dc.DrawRectangle(SegBrushes[s.Index % SegBrushes.Length], null, new Rect(x0, segTop, x1 - x0, segH));
                if (s.BlendEnd > s.Start)
                {
                    double xb = X(s.BlendEnd);
                    var geo = new StreamGeometry();
                    using (var g = geo.Open())
                    {
                        g.BeginFigure(new Point(x0, segTop + segH), true, true);
                        g.LineTo(new Point(xb, segTop), false, false);
                        g.LineTo(new Point(x0, segTop), false, false);
                    }
                    geo.Freeze();
                    dc.DrawGeometry(BlendBrush, null, geo);
                }
                var label = Text($"{s.Index + 1}: {s.Label}", 10, dpi, Brushes.White);
                if (label.Width < x1 - x0 - 6)
                    dc.DrawText(label, new Point(x0 + 4, segTop + (segH - label.Height) / 2));
            }
        }
        else
        {
            dc.DrawRectangle(SegBrushes[0], null, new Rect(X(0), segTop, X(Last) - X(0), segH));
        }

        // export range
        double rs = X(RangeStart ?? 0), re = X(RangeEnd ?? Last);
        if (RangeStart != null || RangeEnd != null)
        {
            dc.DrawRectangle(OutBrush, null, new Rect(0, segTop, Math.Max(0, rs), segH));
            dc.DrawRectangle(OutBrush, null, new Rect(re, segTop, Math.Max(0, w - re), segH));
            dc.DrawRectangle(RangeBrush, null, new Rect(rs, segTop, Math.Max(0, re - rs), segH));
        }
        DrawMarker(dc, rs, segTop, segH, true);
        DrawMarker(dc, re, segTop, segH, false);

        // pose adjustment keys of the selected bone
        if (Keys != null)
            foreach (int k in Keys)
            {
                if (k < 0 || k > Last) continue;
                double kx = X(k), ky = RulerH + 6;
                var dia = new StreamGeometry();
                using (var g = dia.Open())
                {
                    g.BeginFigure(new Point(kx, ky - 5), true, true);
                    g.LineTo(new Point(kx + 4, ky), false, false);
                    g.LineTo(new Point(kx, ky + 5), false, false);
                    g.LineTo(new Point(kx - 4, ky), false, false);
                }
                dia.Freeze();
                dc.DrawGeometry(KeyBrush, null, dia);
            }

        // playhead
        double xh = X(Math.Clamp(CurrentFrame, 0, Last));
        dc.DrawLine(HeadPen, new Point(xh, 0), new Point(xh, h));
        var head = new StreamGeometry();
        using (var g = head.Open())
        {
            g.BeginFigure(new Point(xh - 5, 0), true, true);
            g.LineTo(new Point(xh + 5, 0), false, false);
            g.LineTo(new Point(xh, 7), false, false);
        }
        head.Freeze();
        dc.DrawGeometry(HeadBrush, null, head);
    }

    private static void DrawMarker(DrawingContext dc, double x, double top, double h, bool start)
    {
        dc.DrawLine(MarkerPen, new Point(x, top), new Point(x, top + h));
        var geo = new StreamGeometry();
        using (var g = geo.Open())
        {
            double d = start ? 7 : -7;
            g.BeginFigure(new Point(x, top + h), true, true);
            g.LineTo(new Point(x + d, top + h), false, false);
            g.LineTo(new Point(x, top + h - 8), false, false);
        }
        geo.Freeze();
        dc.DrawGeometry(MarkerBrush, null, geo);
    }

    private FormattedText Text(string s, double size, double dpi = 1, Brush brush = null) =>
        new(s, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Face, size, brush ?? TextBrush, dpi);

    private static int NiceStep(int frames, double maxLabels)
    {
        foreach (var s in new[] { 1, 2, 5, 10, 20, 25, 50, 100, 200, 250, 500, 1000, 2000, 5000 })
            if (frames / (double)s <= Math.Max(1, maxLabels)) return s;
        return 10000;
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        if (FrameCount <= 0) return;
        var p = e.GetPosition(this);
        double segTop = RulerH + 3;
        double rs = X(RangeStart ?? 0), re = X(RangeEnd ?? Last);
        if (p.Y > segTop && Math.Abs(p.X - rs) <= 5 && (RangeStart != null || Math.Abs(p.X - re) > 5)) mDrag = Drag.Start;
        else if (p.Y > segTop && Math.Abs(p.X - re) <= 5) mDrag = Drag.End;
        else
        {
            mDrag = Drag.Scrub;
            ScrubStarted?.Invoke(this, EventArgs.Empty);
            CurrentFrame = MathF.Round(Frame(p.X));
        }
        CaptureMouse();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var p = e.GetPosition(this);
        if (mDrag == Drag.None)
        {
            if (FrameCount > 0 && p.Y > RulerH + 3 &&
                (Math.Abs(p.X - X(RangeStart ?? 0)) <= 5 || Math.Abs(p.X - X(RangeEnd ?? Last)) <= 5))
                Cursor = Cursors.SizeWE;
            else Cursor = Cursors.Hand;
            return;
        }
        int f = (int)MathF.Round(Frame(p.X));
        switch (mDrag)
        {
            case Drag.Scrub: CurrentFrame = f; break;
            case Drag.Start: RangeStart = f == 0 ? null : Math.Min(f, RangeEnd ?? Last); break;
            case Drag.End: RangeEnd = f >= Last ? null : Math.Max(f, RangeStart ?? 0); break;
        }
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        mDrag = Drag.None;
        ReleaseMouseCapture();
    }
}
