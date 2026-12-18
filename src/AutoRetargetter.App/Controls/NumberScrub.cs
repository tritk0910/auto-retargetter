using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;

namespace AutoRetargetter.App.Controls;

/// <summary>
/// After Effects style "scrubby" numbers for a TextBox: press and drag left/right to change the value
/// (Shift = ×10, Ctrl = ×0.1), click without dragging to type. Enter commits, Esc cancels typing.
/// <code>&lt;TextBox ctl:NumberScrub.Step="1" ctl:NumberScrub.Minimum="0" Text="{Binding ...}" /&gt;</code>
/// The value is pushed to the binding source while dragging (live preview); repeated edits of the same
/// field coalesce into one undo step in the view model.
/// </summary>
public static class NumberScrub
{
    public static readonly DependencyProperty StepProperty = DependencyProperty.RegisterAttached(
        "Step", typeof(double), typeof(NumberScrub), new PropertyMetadata(0.0, OnStepChanged));
    public static readonly DependencyProperty MinimumProperty = DependencyProperty.RegisterAttached(
        "Minimum", typeof(double), typeof(NumberScrub), new PropertyMetadata(double.NegativeInfinity));
    public static readonly DependencyProperty MaximumProperty = DependencyProperty.RegisterAttached(
        "Maximum", typeof(double), typeof(NumberScrub), new PropertyMetadata(double.PositiveInfinity));
    /// <summary>Screen pixels per step (default 4).</summary>
    public static readonly DependencyProperty PixelsPerStepProperty = DependencyProperty.RegisterAttached(
        "PixelsPerStep", typeof(double), typeof(NumberScrub), new PropertyMetadata(4.0));
    /// <summary>Value used when the box is empty (e.g. blank = default).</summary>
    public static readonly DependencyProperty EmptyValueProperty = DependencyProperty.RegisterAttached(
        "EmptyValue", typeof(double), typeof(NumberScrub), new PropertyMetadata(0.0));

    public static double GetStep(DependencyObject d) => (double)d.GetValue(StepProperty);
    public static void SetStep(DependencyObject d, double v) => d.SetValue(StepProperty, v);
    public static double GetMinimum(DependencyObject d) => (double)d.GetValue(MinimumProperty);
    public static void SetMinimum(DependencyObject d, double v) => d.SetValue(MinimumProperty, v);
    public static double GetMaximum(DependencyObject d) => (double)d.GetValue(MaximumProperty);
    public static void SetMaximum(DependencyObject d, double v) => d.SetValue(MaximumProperty, v);
    public static double GetPixelsPerStep(DependencyObject d) => (double)d.GetValue(PixelsPerStepProperty);
    public static void SetPixelsPerStep(DependencyObject d, double v) => d.SetValue(PixelsPerStepProperty, v);
    public static double GetEmptyValue(DependencyObject d) => (double)d.GetValue(EmptyValueProperty);
    public static void SetEmptyValue(DependencyObject d, double v) => d.SetValue(EmptyValueProperty, v);

    private sealed class State
    {
        public bool Pressed, Dragging;
        public Point Down;
        public double StartValue, LastValue;
        public string StartText;
    }

    private static readonly DependencyProperty StateProperty = DependencyProperty.RegisterAttached(
        "ScrubState", typeof(State), typeof(NumberScrub));

    private const double DragThreshold = 3;

    private static void OnStepChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not TextBox tb) return;
        bool was = (double)e.OldValue > 0, now = (double)e.NewValue > 0;
        if (was == now) return;
        if (now)
        {
            tb.SetValue(StateProperty, new State());
            tb.PreviewMouseLeftButtonDown += OnDown;
            tb.PreviewMouseMove += OnMove;
            tb.PreviewMouseLeftButtonUp += OnUp;
            tb.LostMouseCapture += OnLostCapture;
            tb.PreviewKeyDown += OnKey;
            tb.GotKeyboardFocus += OnFocusChanged;
            tb.LostKeyboardFocus += OnFocusChanged;
            tb.Cursor = Cursors.SizeWE;
            if (tb.ToolTip == null) tb.ToolTip = "Drag left/right to change (Shift ×10, Ctrl ×0.1) · click to type";
        }
        else
        {
            tb.PreviewMouseLeftButtonDown -= OnDown;
            tb.PreviewMouseMove -= OnMove;
            tb.PreviewMouseLeftButtonUp -= OnUp;
            tb.LostMouseCapture -= OnLostCapture;
            tb.PreviewKeyDown -= OnKey;
            tb.GotKeyboardFocus -= OnFocusChanged;
            tb.LostKeyboardFocus -= OnFocusChanged;
            tb.ClearValue(FrameworkElement.CursorProperty);
        }
    }

    private static void OnFocusChanged(object sender, KeyboardFocusChangedEventArgs e)
    {
        var tb = (TextBox)sender;
        tb.Cursor = tb.IsKeyboardFocusWithin ? Cursors.IBeam : Cursors.SizeWE;
    }

    private static bool TryParse(TextBox tb, out double v)
    {
        var text = tb.Text?.Trim();
        if (string.IsNullOrEmpty(text)) { v = GetEmptyValue(tb); return true; }
        return double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out v) ||
               double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out v);
    }

    private static void OnDown(object sender, MouseButtonEventArgs e)
    {
        var tb = (TextBox)sender;
        if (tb.IsKeyboardFocusWithin || !tb.IsEnabled || tb.IsReadOnly) return;   // typing: normal text box
        if (!TryParse(tb, out double v)) return;
        var st = (State)tb.GetValue(StateProperty);
        st.Pressed = true;
        st.Dragging = false;
        st.Down = tb.PointToScreen(e.GetPosition(tb));
        st.StartValue = st.LastValue = v;
        st.StartText = tb.Text;
        tb.CaptureMouse();
        SelectRow(tb);
        e.Handled = true;
    }

    private static void OnMove(object sender, MouseEventArgs e)
    {
        var tb = (TextBox)sender;
        var st = (State)tb.GetValue(StateProperty);
        if (!st.Pressed || !tb.IsMouseCaptured) return;
        var p = tb.PointToScreen(e.GetPosition(tb));
        double dx = p.X - st.Down.X;
        if (!st.Dragging)
        {
            if (Math.Abs(dx) < DragThreshold) return;
            st.Dragging = true;
        }
        double step = GetStep(tb);
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) step *= 10;
        else if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) step *= 0.1;
        double v = st.StartValue + Math.Round(dx / Math.Max(1, GetPixelsPerStep(tb))) * step;
        // Snap to the step so values stay round (e.g. whole frames).
        v = Math.Round(v / step) * step;
        v = Math.Clamp(v, GetMinimum(tb), GetMaximum(tb));
        if (v == st.LastValue) return;
        st.LastValue = v;
        tb.Text = Format(v, step);
        tb.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
        e.Handled = true;
    }

    private static string Format(double v, double step)
    {
        int decimals = step >= 1 ? 0 : Math.Clamp((int)Math.Ceiling(-Math.Log10(step) - 1e-9), 0, 6);
        return v.ToString("F" + decimals, CultureInfo.CurrentCulture);
    }

    private static void OnUp(object sender, MouseButtonEventArgs e)
    {
        var tb = (TextBox)sender;
        var st = (State)tb.GetValue(StateProperty);
        if (!st.Pressed) return;
        bool dragged = st.Dragging;
        st.Pressed = st.Dragging = false;
        tb.ReleaseMouseCapture();
        e.Handled = true;
        if (!dragged)
        {
            // Plain click: type a value.
            tb.Focus();
            tb.SelectAll();
        }
    }

    private static void OnLostCapture(object sender, MouseEventArgs e)
    {
        var st = (State)((TextBox)sender).GetValue(StateProperty);
        st.Pressed = st.Dragging = false;
    }

    private static void OnKey(object sender, KeyEventArgs e)
    {
        var tb = (TextBox)sender;
        if (e.Key == Key.Enter)
        {
            tb.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
            tb.SelectAll();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            tb.GetBindingExpression(TextBox.TextProperty)?.UpdateTarget();
            Keyboard.ClearFocus();
            e.Handled = true;
        }
        else if (e.Key is Key.Up or Key.Down && TryParse(tb, out double v))
        {
            // Arrow keys nudge by one step while typing.
            double step = GetStep(tb) * (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 10 : 1);
            v = Math.Clamp(v + (e.Key == Key.Up ? step : -step), GetMinimum(tb), GetMaximum(tb));
            tb.Text = Format(v, step);
            tb.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
            tb.SelectAll();
            e.Handled = true;
        }
    }

    /// <summary>Inside a DataGrid: select the row being scrubbed (the press doesn't reach the grid).</summary>
    private static void SelectRow(DependencyObject d)
    {
        for (var p = d; p != null; p = VisualTreeHelper.GetParent(p))
            if (p is DataGridRow row) { row.IsSelected = true; return; }
    }
}
