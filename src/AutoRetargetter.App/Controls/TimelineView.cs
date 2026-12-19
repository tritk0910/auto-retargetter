using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using AutoRetargetter.App.ViewModels;

namespace AutoRetargetter.App.Controls;

/// <summary>
/// Timeline: frame ruler with the export range flags, one layer row per sequence item (After Effects style)
/// and the playhead.
/// <list type="bullet">
/// <item>Ruler: click/drag scrubs; drag a blue flag to move the export range.</item>
/// <item>Layer: the played part is solid, the trimmed-away part of the clip is a faint "ghost". Drag an edge to
/// trim the item's start/end frame, Alt+drag the bar to slip (move start and end together), click to select
/// the item and scrub.</item>
/// </list>
/// During a trim drag the frame scale is frozen, so the layout doesn't rescale under the mouse while the
/// sequence gets longer or shorter.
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
    public static readonly DependencyProperty SelectedIndexProperty = Reg(nameof(SelectedIndex), -1);

    /// <summary>Frames with a per-frame pose adjustment of the selected bone (drawn as diamonds).</summary>
    public List<int> Keys { get => (List<int>)GetValue(KeysProperty); set => SetValue(KeysProperty, value); }
    /// <summary>Selected sequence item (outlined).</summary>
    public int SelectedIndex { get => (int)GetValue(SelectedIndexProperty); set => SetValue(SelectedIndexProperty, value); }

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
    /// <summary>A sequence item was clicked.</summary>
    public event Action<int> SegmentClicked;
    /// <summary>A trim/slip drag started on item (index, edge).</summary>
    public event Action<int, MainViewModel.TrimEdge> TrimStarted;
    /// <summary>New clip start/end frames of the dragged item.</summary>
    public event Action<int, float, float> TrimChanged;
    public event Action TrimEnded;

    private const double Pad = 10;
    private const double RulerH = 18;
    private const double EdgeGrab = 5;
    private enum Drag { None, Scrub, RangeStart, RangeEnd, TrimStart, TrimEnd, Slip }
    private Drag mDrag;
    // Trim drag state: the item as it was when the drag started, the frozen scale, the mouse-down frame.
    private TimelineSegment mDragSeg;
    private double mFrozenLast;
    private float mDownFrame;
    private float mDragStart, mDragEnd;   // current clip start/end of the dragged item
    private int mHoverRow = -1;
    private Drag mHoverPart;

    private static readonly Brush BgBrush = Frozen(new SolidColorBrush(Color.FromRgb(0x25, 0x27, 0x2A)));
    private static readonly Brush RulerBrush = Frozen(new SolidColorBrush(Color.FromRgb(0x1E, 0x20, 0x23)));
    private static readonly Brush RangeBrush = Frozen(new SolidColorBrush(Color.FromArgb(0x30, 0x4A, 0xA3, 0xFF)));
    private static readonly Brush OutBrush = Frozen(new SolidColorBrush(Color.FromArgb(0x80, 0x10, 0x10, 0x12)));
    private static readonly Brush TickBrush = Frozen(new SolidColorBrush(Color.FromRgb(0x5A, 0x5E, 0x66)));
    private static readonly Brush TextBrush = Frozen(new SolidColorBrush(Color.FromRgb(0x9D, 0xA0, 0xA8)));
    private static readonly Brush MarkerBrush = Frozen(new SolidColorBrush(Color.FromRgb(0x4A, 0xA3, 0xFF)));
    private static readonly Brush HeadBrush = Frozen(new SolidColorBrush(Color.FromRgb(0xFF, 0xC8, 0x3A)));
    private static readonly Brush BlendBrush = Frozen(new SolidColorBrush(Color.FromArgb(0xA0, 0xE0, 0x8A, 0x30)));
    private static readonly Brush KeyBrush = Frozen(new SolidColorBrush(Color.FromRgb(0xFF, 0xB0, 0x3B)));
    private static readonly Brush EdgeBrush = Frozen(new SolidColorBrush(Color.FromArgb(0xE0, 0xFF, 0xFF, 0xFF)));
    private static readonly Brush ReadoutBg = Frozen(new SolidColorBrush(Color.FromArgb(0xE0, 0x10, 0x11, 0x13)));
    private static readonly Color[] SourceColors =
    {
        Color.FromRgb(0x2F, 0x5A, 0x88), Color.FromRgb(0x3C, 0x6E, 0x4E), Color.FromRgb(0x6A, 0x4A, 0x82), Color.FromRgb(0x7A, 0x5A, 0x34),
    };
    private static readonly Color TargetColor = Color.FromRgb(0x8A, 0x3A, 0x48);   // target animations (not retargeted)
    private static readonly Pen TickPen = Frozen(new Pen(TickBrush, 1));
    private static readonly Pen HeadPen = Frozen(new Pen(HeadBrush, 2));
    private static readonly Pen MarkerPen = Frozen(new Pen(MarkerBrush, 1.5));
    private static readonly Pen SelectedPen = Frozen(new Pen(Brushes.White, 1.5));
    private static readonly Typeface Face = new("Segoe UI");
    private static readonly Typeface Mono = new("Consolas");

    private static T Frozen<T>(T f) where T : Freezable { f.Freeze(); return f; }

    public TimelineView()
    {
        Focusable = false;
        ClipToBounds = true;
        Cursor = Cursors.Hand;
    }

    private int Last => Math.Max(1, FrameCount - 1);

    /// <summary>Frames shown: the clip, plus room for the last item's trimmed tail (so it can be extended). Frozen while trimming.</summary>
    private double ViewLast
    {
        get
        {
            if (mDragSeg != null) return mFrozenLast;
            double last = Last;
            var segs = Segments;
            if (segs is { Count: > 0 } && segs[^1].ClipFrames > 1)
                last = Math.Max(last, segs[^1].OutputFrame(segs[^1].ClipFrames - 1));
            return last;
        }
    }

    private double X(double frame) => Pad + frame / ViewLast * Math.Max(1, ActualWidth - 2 * Pad);
    private double FrameAt(double x) => (x - Pad) / Math.Max(1, ActualWidth - 2 * Pad) * ViewLast;
    private float ScrubFrame(double x) => (float)Math.Clamp(Math.Round(FrameAt(x)), 0, Last);

    private double RowsTop => RulerH + 2;
    private int RowCount => Math.Max(1, Segments?.Count ?? 0);
    private double RowH => Math.Max(6, (ActualHeight - RowsTop - 2) / RowCount);
    private int RowAt(double y) => y < RowsTop ? -1 : Math.Clamp((int)((y - RowsTop) / RowH), 0, RowCount - 1);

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
        double view = ViewLast;

        // ruler
        dc.DrawRectangle(RulerBrush, null, new Rect(0, 0, w, RulerH));
        int step = NiceStep((int)Math.Ceiling(view), (w - 2 * Pad) / 50);
        for (int f = 0; f <= view; f += Math.Max(1, step / 5))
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
        // past the end of the animation (room for extending the last item)
        if (view > Last) dc.DrawRectangle(OutBrush, null, new Rect(X(Last), RulerH, Math.Max(0, w - X(Last)), h - RulerH));

        // layers
        var segs = Segments;
        if (segs is { Count: > 0 })
            for (int i = 0; i < segs.Count; i++) DrawLayer(dc, segs[i], i, dpi);
        else
            dc.DrawRectangle(new SolidColorBrush(SourceColors[0]), null, new Rect(X(0), RowsTop + 1, X(Last) - X(0), RowH - 2));

        // export range: shade the rest, flags on the ruler
        double rs = X(RangeStart ?? 0), re = X(RangeEnd ?? Last);
        dc.DrawRectangle(OutBrush, null, new Rect(0, RowsTop, Math.Max(0, rs), h - RowsTop));
        dc.DrawRectangle(OutBrush, null, new Rect(re, RowsTop, Math.Max(0, Math.Min(w, X(Last)) - re), h - RowsTop));
        dc.DrawRectangle(RangeBrush, null, new Rect(rs, RulerH - 4, Math.Max(0, re - rs), 4));
        DrawFlag(dc, rs, true);
        DrawFlag(dc, re, false);

        // pose adjustment keys of the selected bone (on the ruler)
        if (Keys != null)
            foreach (int k in Keys)
            {
                if (k < 0 || k > Last) continue;
                double kx = X(k), ky = RulerH - 6;
                var dia = new StreamGeometry();
                using (var g = dia.Open())
                {
                    g.BeginFigure(new Point(kx, ky - 4), true, true);
                    g.LineTo(new Point(kx + 4, ky), false, false);
                    g.LineTo(new Point(kx, ky + 4), false, false);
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

        if (mDragSeg != null) DrawReadout(dc, dpi);
    }

    private void DrawLayer(DrawingContext dc, TimelineSegment s, int row, double dpi)
    {
        double top = RowsTop + row * RowH + 1, rh = RowH - 2;
        var color = s.FromTarget ? TargetColor : SourceColors[s.Index % SourceColors.Length];
        bool dragged = mDragSeg != null && mDragSeg.Index == s.Index;

        // The dragged layer is drawn from the drag state (edge under the mouse); the others from the last build.
        float clipStart = dragged ? mDragStart : s.ClipStart, clipEnd = dragged ? mDragEnd : s.ClipEnd;
        double start = s.OutputFrame(clipStart), end = s.OutputFrame(clipEnd);

        // ghost = whole clip
        if (s.ClipFrames > 1)
        {
            double g0 = X(s.OutputFrame(0)), g1 = X(s.OutputFrame(s.ClipFrames - 1));
            var ghost = new SolidColorBrush(Color.FromArgb(0x48, color.R, color.G, color.B));
            ghost.Freeze();
            dc.DrawRectangle(ghost, null, new Rect(g0, top + rh * 0.2, Math.Max(0, g1 - g0), rh * 0.6));
        }

        double x0 = X(start), x1 = Math.Max(x0 + 1, X(end));
        var bar = new SolidColorBrush(color);
        bar.Freeze();
        dc.DrawRectangle(bar, null, new Rect(x0, top, x1 - x0, rh));

        if (!dragged && s.BlendEnd > s.Start)
        {
            double xb = X(s.BlendEnd);
            var geo = new StreamGeometry();
            using (var g = geo.Open())
            {
                g.BeginFigure(new Point(x0, top + rh), true, true);
                g.LineTo(new Point(xb, top), false, false);
                g.LineTo(new Point(x0, top), false, false);
            }
            geo.Freeze();
            dc.DrawGeometry(BlendBrush, null, geo);
        }

        if (s.Index == SelectedIndex) dc.DrawRectangle(null, SelectedPen, new Rect(x0 + 0.75, top + 0.75, Math.Max(0, x1 - x0 - 1.5), Math.Max(0, rh - 1.5)));

        // edge handles: shown on hover / while dragging
        bool hover = mHoverRow == row && mDrag == Drag.None;
        if ((hover && mHoverPart == Drag.TrimStart) || (dragged && mDrag is Drag.TrimStart or Drag.Slip))
            dc.DrawRectangle(EdgeBrush, null, new Rect(x0, top, 3, rh));
        if ((hover && mHoverPart == Drag.TrimEnd) || (dragged && mDrag is Drag.TrimEnd or Drag.Slip))
            dc.DrawRectangle(EdgeBrush, null, new Rect(x1 - 3, top, 3, rh));

        if (rh >= 11)
        {
            string tag = s.Tag ?? (s.FromTarget ? "T" : "S");
            string range = $"{clipStart:0.##}–{clipEnd:0.##} / {Math.Max(0, s.ClipFrames - 1)}";
            var label = Text($"{s.Index + 1} {tag}  {s.Label}   {range}", Math.Min(11, rh - 3), dpi, Brushes.White);
            if (label.Width > x1 - x0 - 6) label = Text($"{s.Index + 1} {tag} {s.Label}", Math.Min(11, rh - 3), dpi, Brushes.White);
            if (label.Width <= x1 - x0 - 6)
                dc.DrawText(label, new Point(x0 + 4, top + (rh - label.Height) / 2));
        }
    }

    private void DrawReadout(DrawingContext dc, double dpi)
    {
        var s = mDragSeg;
        string text = mDrag switch
        {
            Drag.TrimStart => $"Start {mDragStart:0.##}",
            Drag.TrimEnd => $"End {mDragEnd:0.##}",
            _ => $"{mDragStart:0.##} – {mDragEnd:0.##}",
        } + $"   ({mDragEnd - mDragStart:0.##} frames, clip 0–{Math.Max(0, s.ClipFrames - 1)})";
        var t = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Mono, 11, Brushes.White, dpi);
        double edge = X(s.OutputFrame(mDrag == Drag.TrimEnd ? mDragEnd : mDragStart));
        double x = Math.Clamp(edge + 8, 2, Math.Max(2, ActualWidth - t.Width - 10));
        double y = RowsTop + mDragSeg.Index * RowH + (RowH - t.Height) / 2;
        y = Math.Clamp(y, RowsTop, Math.Max(RowsTop, ActualHeight - t.Height - 2));
        dc.DrawRectangle(ReadoutBg, null, new Rect(x - 4, y - 1, t.Width + 8, t.Height + 2));
        dc.DrawText(t, new Point(x, y));
    }

    private static void DrawFlag(DrawingContext dc, double x, bool start)
    {
        dc.DrawLine(MarkerPen, new Point(x, 0), new Point(x, RulerH));
        var geo = new StreamGeometry();
        using (var g = geo.Open())
        {
            double d = start ? 7 : -7;
            g.BeginFigure(new Point(x, 0), true, true);
            g.LineTo(new Point(x + d, 0), false, false);
            g.LineTo(new Point(x, 8), false, false);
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

    // ------------------------------------------------------------------ hit testing

    private TimelineSegment SegAtRow(int row) => Segments is { Count: > 0 } segs && row >= 0 && row < segs.Count ? segs[row] : null;

    /// <summary>What a press at <paramref name="p"/> would grab.</summary>
    private Drag HitTest(Point p, out int row)
    {
        row = RowAt(p.Y);
        if (row < 0)
        {
            double rs = X(RangeStart ?? 0), re = X(RangeEnd ?? Last);
            if (Math.Abs(p.X - rs) <= EdgeGrab && (Math.Abs(p.X - re) > EdgeGrab || p.X <= rs)) return Drag.RangeStart;
            if (Math.Abs(p.X - re) <= EdgeGrab) return Drag.RangeEnd;
            return Drag.Scrub;
        }
        var s = SegAtRow(row);
        if (s == null) return Drag.Scrub;
        double x0 = X(s.Start), x1 = X(s.End);
        bool nearStart = Math.Abs(p.X - x0) <= EdgeGrab, nearEnd = Math.Abs(p.X - x1) <= EdgeGrab;
        if (nearStart && nearEnd) return p.X < (x0 + x1) / 2 ? Drag.TrimStart : Drag.TrimEnd;
        if (nearStart) return Drag.TrimStart;
        if (nearEnd) return Drag.TrimEnd;
        if (p.X > x0 && p.X < x1 && Keyboard.Modifiers.HasFlag(ModifierKeys.Alt)) return Drag.Slip;
        return Drag.Scrub;
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        if (FrameCount <= 0) return;
        var p = e.GetPosition(this);
        mDrag = HitTest(p, out int row);
        var s = SegAtRow(row);
        switch (mDrag)
        {
            case Drag.TrimStart or Drag.TrimEnd or Drag.Slip when s != null:
                mFrozenLast = ViewLast;
                mDragSeg = s;
                mDragStart = s.ClipStart;
                mDragEnd = s.ClipEnd;
                mDownFrame = (float)FrameAt(p.X);
                TrimStarted?.Invoke(s.Index, mDrag switch { Drag.TrimStart => MainViewModel.TrimEdge.Start, Drag.TrimEnd => MainViewModel.TrimEdge.End, _ => MainViewModel.TrimEdge.Slip });
                break;
            case Drag.Scrub:
                if (s != null) SegmentClicked?.Invoke(s.Index);
                ScrubStarted?.Invoke(this, EventArgs.Empty);
                CurrentFrame = ScrubFrame(p.X);
                break;
        }
        CaptureMouse();
        InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var p = e.GetPosition(this);
        if (mDrag == Drag.None)
        {
            int row = -1;
            var part = FrameCount > 0 ? HitTest(p, out row) : Drag.None;
            Cursor = part switch
            {
                Drag.RangeStart or Drag.RangeEnd or Drag.TrimStart or Drag.TrimEnd => Cursors.SizeWE,
                Drag.Slip => Cursors.ScrollWE,
                _ => Cursors.Hand,
            };
            if (row != mHoverRow || part != mHoverPart) { mHoverRow = row; mHoverPart = part; InvalidateVisual(); }
            return;
        }
        double f = FrameAt(p.X);
        switch (mDrag)
        {
            case Drag.Scrub: CurrentFrame = ScrubFrame(p.X); break;
            case Drag.RangeStart: RangeStart = (int)Math.Min(ScrubFrame(p.X), RangeEnd ?? Last); break;
            case Drag.RangeEnd: RangeEnd = (int)Math.Max(ScrubFrame(p.X), RangeStart ?? 0); break;
            case Drag.TrimStart or Drag.TrimEnd or Drag.Slip: DragTrim(f); break;
        }
    }

    private void DragTrim(double mouseFrame)
    {
        var s = mDragSeg;
        int clipLast = Math.Max(1, s.ClipFrames - 1);
        float start = s.ClipStart, end = s.ClipEnd;
        switch (mDrag)
        {
            case Drag.TrimStart:
                start = MathF.Round(s.ClipFrame((float)mouseFrame));
                start = Math.Clamp(start, 0, end - 1);
                break;
            case Drag.TrimEnd:
                end = MathF.Round(s.ClipFrame((float)mouseFrame));
                end = Math.Max(end, start + 1);
                if (end > clipLast && !LoopAllowed(s)) end = clipLast;
                break;
            case Drag.Slip:
                float d = MathF.Round(((float)mouseFrame - mDownFrame) / Math.Max(1e-6f, s.Scale));
                float len = end - start;
                d = Math.Clamp(d, -start, Math.Max(-start, clipLast - end));
                start = s.ClipStart + d;
                end = start + len;
                break;
        }
        if (start == mDragStart && end == mDragEnd) return;
        mDragStart = start;
        mDragEnd = end;
        TrimChanged?.Invoke(s.Index, start, end);
        InvalidateVisual();
    }

    /// <summary>Only a looping item may play past its clip end (its stored end was already past it).</summary>
    private static bool LoopAllowed(TimelineSegment s) => s.ClipEnd > s.ClipFrames - 1;

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        bool trim = mDragSeg != null;
        mDrag = Drag.None;
        mDragSeg = null;
        ReleaseMouseCapture();
        if (trim) TrimEnded?.Invoke();
        InvalidateVisual();
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        if (mDragSeg != null) { mDragSeg = null; mDrag = Drag.None; TrimEnded?.Invoke(); InvalidateVisual(); }
        else mDrag = Drag.None;
        base.OnLostMouseCapture(e);
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        if (mHoverRow != -1) { mHoverRow = -1; InvalidateVisual(); }
        base.OnMouseLeave(e);
    }
}
