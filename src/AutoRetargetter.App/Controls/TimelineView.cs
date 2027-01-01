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
/// <item>Blend bar (TAE style, upper half of a layer from the second one on): the previous item plays alone
/// until its left edge, both blend until its right edge. Drag an edge to move it, drag the bar to move both.
/// The previous item's tail that keeps playing during the blend is drawn fading out in its row.</item>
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
    /// <summary>A blend drag started on item index.</summary>
    public event Action<int> BlendStarted;
    /// <summary>New blend window (output frames) of the item; true when the right edge is the one dragged.</summary>
    public event Action<int, float, float, bool> BlendChanged;
    public event Action BlendEnded;

    private const double Pad = 10;
    private const double RulerH = 18;
    private const double EdgeGrab = 5;
    private enum Drag { None, Scrub, RangeStart, RangeEnd, TrimStart, TrimEnd, Slip, BlendStart, BlendEnd, BlendMove }
    private Drag mDrag;
    // Trim drag state: the item as it was when the drag started, the frozen scale, the mouse-down frame.
    private TimelineSegment mDragSeg;
    private double mFrozenLast;
    private float mDownFrame;
    private float mDragStart, mDragEnd;   // current clip start/end of the dragged item
    // Blend drag state: the item, the window at mouse-down and now (output frames).
    private TimelineSegment mBlendSeg;
    private float mBlendFrom0, mBlendTo0, mBlendFrom, mBlendTo;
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
    private static readonly Brush BlendBrush = Frozen(new SolidColorBrush(Color.FromArgb(0xD8, 0x3A, 0x5F, 0xB8)));
    private static readonly Pen BlendPen = Frozen(new Pen(new SolidColorBrush(Color.FromRgb(0xC8, 0xD8, 0xFF)), 1));
    private static readonly Pen BlendHotPen = Frozen(new Pen(Brushes.White, 2));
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
            if (mDragSeg != null || mBlendSeg != null) return mFrozenLast;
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

        if (mDragSeg != null || mBlendSeg != null) DrawReadout(dc, dpi);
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

        // The previous item keeps playing while this one blends in: its tail fades out in its own row.
        var next = NextOf(s);
        if (!dragged && next != null && BlendWindow(next) is var (nf, nt) && nt > nf)
        {
            double t0 = X(nf), t1 = X(nt);
            var fade = new LinearGradientBrush(Color.FromArgb(0xC0, color.R, color.G, color.B), Color.FromArgb(0x10, color.R, color.G, color.B), 0);
            fade.Freeze();
            dc.DrawRectangle(fade, null, new Rect(t0, top + rh * 0.5, Math.Max(0, t1 - t0), rh * 0.5));
        }

        if (s.Index == SelectedIndex) dc.DrawRectangle(null, SelectedPen, new Rect(x0 + 0.75, top + 0.75, Math.Max(0, x1 - x0 - 1.5), Math.Max(0, rh - 1.5)));

        // edge handles: shown on hover / while dragging
        bool hover = mHoverRow == row && mDrag == Drag.None;
        if ((hover && mHoverPart == Drag.TrimStart) || (dragged && mDrag is Drag.TrimStart or Drag.Slip))
            dc.DrawRectangle(EdgeBrush, null, new Rect(x0, top, 3, rh));
        if ((hover && mHoverPart == Drag.TrimEnd) || (dragged && mDrag is Drag.TrimEnd or Drag.Slip))
            dc.DrawRectangle(EdgeBrush, null, new Rect(x1 - 3, top, 3, rh));

        DrawBlendBar(dc, s, row, dpi);

        if (rh >= 11)
        {
            string tag = s.Tag ?? (s.FromTarget ? "T" : "S");
            string range = $"{clipStart:0.##}–{clipEnd:0.##} / {Math.Max(0, s.ClipFrames - 1)}";
            // After the blend bar, so they don't overlap.
            double lx = BlendWindow(s) is var (_, bto) ? Math.Max(x0, Math.Max(X(s.Start) + 6, X(bto))) : x0;
            var label = Text($"{s.Index + 1} {tag}  {s.Label}   {range}", Math.Min(11, rh - 3), dpi, Brushes.White);
            if (label.Width > x1 - lx - 6) label = Text($"{s.Index + 1} {tag} {s.Label}", Math.Min(11, rh - 3), dpi, Brushes.White);
            if (label.Width <= x1 - lx - 6)
                dc.DrawText(label, new Point(lx + 4, top + (rh - label.Height) / 2));
        }
    }

    private TimelineSegment NextOf(TimelineSegment s) =>
        Segments is { } segs && s.Index + 1 < segs.Count ? segs[s.Index + 1] : null;

    private TimelineSegment PrevOf(TimelineSegment s) =>
        Segments is { } segs && s.Index > 0 && s.Index - 1 < segs.Count ? segs[s.Index - 1] : null;

    /// <summary>Blend window of an item (output frames), from the drag state while it is dragged.</summary>
    private (float From, float To)? BlendWindow(TimelineSegment s)
    {
        if (s.Index <= 0) return null;
        if (mBlendSeg != null && mBlendSeg.Index == s.Index) return (mBlendFrom, mBlendTo);
        return (s.Start, Math.Max(s.Start, s.BlendEnd));
    }

    private (double Top, double Height) BlendBarRect(int row) => (RowsTop + row * RowH + 2, Math.Max(5, (RowH - 2) * 0.45));

    /// <summary>TAE-style "Blend N" bar in the item's row.</summary>
    private void DrawBlendBar(DrawingContext dc, TimelineSegment s, int row, double dpi)
    {
        if (BlendWindow(s) is not var (from, to)) return;
        var (top, bh) = BlendBarRect(row);
        double x0 = X(from), x1 = Math.Max(x0 + 6, X(to));
        bool hot = (mBlendSeg != null && mBlendSeg.Index == s.Index) ||
                   (mDrag == Drag.None && mHoverRow == row && mHoverPart is Drag.BlendStart or Drag.BlendEnd or Drag.BlendMove);
        dc.DrawRoundedRectangle(BlendBrush, hot ? BlendHotPen : BlendPen, new Rect(x0, top, x1 - x0, bh), 3, 3);
        if (bh >= 9)
        {
            var t = Text($"Blend {to - from:0.#}", Math.Min(10.5, bh - 1), dpi, Brushes.White);
            if (t.Width <= x1 - x0 - 4) dc.DrawText(t, new Point(x0 + 3, top + (bh - t.Height) / 2));
        }
    }

    private void DrawReadout(DrawingContext dc, double dpi)
    {
        if (mBlendSeg != null)
        {
            var bt = new FormattedText($"Blend {mBlendFrom:0} → {mBlendTo:0}   ({mBlendTo - mBlendFrom:0} frames)", CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight, Mono, 11, Brushes.White, dpi);
            double bx = Math.Clamp(X(mDrag == Drag.BlendStart ? mBlendFrom : mBlendTo) + 8, 2, Math.Max(2, ActualWidth - bt.Width - 10));
            double by = Math.Clamp(RowsTop + mBlendSeg.Index * RowH + (RowH - bt.Height) / 2, RowsTop, Math.Max(RowsTop, ActualHeight - bt.Height - 2));
            dc.DrawRectangle(ReadoutBg, null, new Rect(bx - 4, by - 1, bt.Width + 8, bt.Height + 2));
            dc.DrawText(bt, new Point(bx, by));
            return;
        }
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
        // Blend bar (upper part of the row) before the trim edges.
        if (BlendWindow(s) is var (bf, bt))
        {
            var (top, bh) = BlendBarRect(row);
            double b0 = X(bf), b1 = Math.Max(b0 + 6, X(bt));
            if (p.Y >= top - 1 && p.Y <= top + bh + 1 && p.X >= b0 - EdgeGrab && p.X <= b1 + EdgeGrab)
            {
                if (bt <= bf) return p.X >= b0 ? Drag.BlendEnd : Drag.BlendStart;   // zero length: drag out to the right
                if (Math.Abs(p.X - b0) <= EdgeGrab) return Drag.BlendStart;
                if (Math.Abs(p.X - b1) <= EdgeGrab) return Drag.BlendEnd;
                return Drag.BlendMove;
            }
        }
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
            case Drag.BlendStart or Drag.BlendEnd or Drag.BlendMove when s != null && BlendWindow(s) is var (f0, t0):
                mFrozenLast = ViewLast;
                mBlendSeg = s;
                mBlendFrom0 = mBlendFrom = f0;
                mBlendTo0 = mBlendTo = t0;
                mDownFrame = (float)FrameAt(p.X);
                BlendStarted?.Invoke(s.Index);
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
                Drag.RangeStart or Drag.RangeEnd or Drag.TrimStart or Drag.TrimEnd or Drag.BlendStart or Drag.BlendEnd => Cursors.SizeWE,
                Drag.BlendMove => Cursors.SizeAll,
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
            case Drag.BlendStart or Drag.BlendEnd or Drag.BlendMove: DragBlend(f); break;
        }
    }

    private void DragBlend(double mouseFrame)
    {
        var s = mBlendSeg;
        var prev = PrevOf(s);
        if (prev == null) return;
        float from = mBlendFrom0, to = mBlendTo0;
        switch (mDrag)
        {
            case Drag.BlendStart: from = (float)Math.Round(mouseFrame); to = Math.Max(to, from); break;   // the right edge stays put
            case Drag.BlendEnd: to = (float)Math.Round(mouseFrame); break;
            default:
                float d = (float)Math.Round(mouseFrame - mDownFrame);
                from += d; to += d;
                break;
        }
        (from, to) = TimelineSegment.ClampBlend(prev, s, from, to);
        if (mDrag == Drag.BlendMove && to - from < mBlendTo0 - mBlendFrom0) to = Math.Min(from + (mBlendTo0 - mBlendFrom0), TimelineSegment.ClampBlend(prev, s, from, float.MaxValue).To);
        if (from == mBlendFrom && to == mBlendTo) return;
        mBlendFrom = from;
        mBlendTo = to;
        BlendChanged?.Invoke(s.Index, from, to, mDrag == Drag.BlendEnd);
        InvalidateVisual();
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
        bool trim = mDragSeg != null, blend = mBlendSeg != null;
        mDrag = Drag.None;
        mDragSeg = null;
        mBlendSeg = null;
        ReleaseMouseCapture();
        if (trim) TrimEnded?.Invoke();
        if (blend) BlendEnded?.Invoke();
        InvalidateVisual();
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        if (mDragSeg != null) { mDragSeg = null; mDrag = Drag.None; TrimEnded?.Invoke(); InvalidateVisual(); }
        else if (mBlendSeg != null) { mBlendSeg = null; mDrag = Drag.None; BlendEnded?.Invoke(); InvalidateVisual(); }
        else mDrag = Drag.None;
        base.OnLostMouseCapture(e);
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        if (mHoverRow != -1) { mHoverRow = -1; InvalidateVisual(); }
        base.OnMouseLeave(e);
    }
}
