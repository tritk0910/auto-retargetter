using CommunityToolkit.Mvvm.ComponentModel;
using AutoRetargetter.Core;

namespace AutoRetargetter.App.ViewModels;

/// <summary>Editable wrapper of a <see cref="SequenceItem"/> (one combo entry).</summary>
public sealed class SequenceItemViewModel : ObservableObject
{
    private readonly Action<SequenceItemViewModel> mChanged;
    private readonly Action<SequenceItemViewModel, string> mBeforeEdit;
    private readonly Func<IReadOnlyList<string>> mFromChoices;

    /// <param name="beforeEdit">Called before a property changes (undo), with the property name.</param>
    /// <param name="fromChoices">Labels of the source characters followed by "Target" (see <see cref="From"/>).</param>
    public SequenceItemViewModel(SequenceItem model, Action<SequenceItemViewModel> changed, Action<SequenceItemViewModel, string> beforeEdit = null,
        Func<IReadOnlyList<string>> fromChoices = null)
    {
        Model = model;
        mChanged = changed;
        mBeforeEdit = beforeEdit;
        mFromChoices = fromChoices ?? (() => new[] { "Source", "Target" });
    }

    public SequenceItem Model { get; }

    private int mIndex;
    public int Index { get => mIndex; set => SetProperty(ref mIndex, value); }

    private int? mClipLast;
    /// <summary>Last frame of the item's clip (known after a preview build); null = unknown.</summary>
    public int? ClipLast
    {
        get => mClipLast;
        set { if (SetProperty(ref mClipLast, value)) { OnPropertyChanged(nameof(EndFrame)); OnPropertyChanged(nameof(Range)); } }
    }

    /// <summary>
    /// Which character the animation comes from: one of the source characters (retargeted with its bone map)
    /// or the last choice, "Target" (the target's own animation, played as is).
    /// </summary>
    public string From
    {
        get
        {
            var c = mFromChoices();
            if (Model.FromTarget) return c[^1];
            return Model.SourceIndex >= 0 && Model.SourceIndex < c.Count - 1 ? c[Model.SourceIndex] : $"Source {Model.SourceIndex + 1}?";
        }
        set
        {
            var c = mFromChoices();
            int i = value == null ? -1 : c.ToList().IndexOf(value);
            if (i < 0) return;
            bool target = i == c.Count - 1;
            int source = target ? Model.SourceIndex : i;
            if (Model.FromTarget == target && Model.SourceIndex == source) return;
            Before(nameof(From));
            Model.FromTarget = target;
            Model.SourceIndex = source;
            ClipLast = null;
            Changed();
        }
    }

    /// <summary>The From labels changed (a source character was loaded / added / removed).</summary>
    public void RefreshFrom() { OnPropertyChanged(nameof(From)); OnPropertyChanged(nameof(Tag)); }

    public bool FromTarget => Model.FromTarget;
    public int SourceIndex => Model.SourceIndex;
    /// <summary>Short label for the grid: "T" (target), "S1", "S2"…</summary>
    public string Tag => Model.FromTarget ? "T" : $"S{Model.SourceIndex + 1}";

    public string Animation
    {
        get => Model.Animation;
        set
        {
            value = value?.Trim();
            if (Model.Animation == value) return;
            Before(nameof(Animation));
            Model.Animation = value;
            ClipLast = null;
            Changed();
        }
    }

    public float StartFrame
    {
        get => Model.StartFrame;
        set
        {
            float end = Model.EndFrame ?? ClipLast ?? float.MaxValue;
            value = Math.Clamp(MathF.Round(value, 2), 0, Math.Max(0, end - 1));
            if (Model.StartFrame == value) return;
            Before(nameof(StartFrame));
            Model.StartFrame = value;
            Changed();
        }
    }

    /// <summary>Shows the real end frame (stored as null = clip end, so it follows the clip).</summary>
    public float? EndFrame
    {
        get => Model.EndFrame ?? ClipLast;
        set
        {
            if (value is float v)
            {
                v = MathF.Round(v, 2);
                v = Math.Max(v, Model.StartFrame + 1);
                // Past the clip end only makes sense for a looping item.
                if (ClipLast is int last && !Model.IsLoop && v >= last) value = null;
                else value = v;
            }
            if (value < 0) value = null;
            if (Model.EndFrame == value) return;
            Before(nameof(EndFrame));
            Model.EndFrame = value;
            Changed();
        }
    }

    /// <summary>Sets start and end together (timeline trim / slip).</summary>
    public void SetRange(float start, float end)
    {
        start = MathF.Round(Math.Max(0, start), 2);
        end = MathF.Round(Math.Max(end, start + 1), 2);
        float? e = ClipLast is int last && !Model.IsLoop && end >= last ? null : end;
        if (Model.StartFrame == start && Model.EndFrame == e) return;
        Before("Range");
        Model.StartFrame = start;
        Model.EndFrame = e;
        Changed();
    }

    public string Range => $"{Model.StartFrame:0.##}–{(Model.EndFrame ?? ClipLast)?.ToString("0.##") ?? "end"}";

    private TimelineSegment mSegment;
    /// <summary>Where the item sits on the timeline (after a preview build).</summary>
    public TimelineSegment Segment
    {
        get => mSegment;
        set { mSegment = value; OnPropertyChanged(nameof(BlendFrom)); OnPropertyChanged(nameof(BlendTo)); OnPropertyChanged(nameof(HasBlend)); }
    }

    /// <summary>Sets the blend window (output frames) of this item; supplied by the main view model.</summary>
    public Action<SequenceItemViewModel, float, float> BlendWindowSetter { get; set; }

    /// <summary>False for the first item (nothing to blend from).</summary>
    public bool HasBlend => mSegment != null && mSegment.Index > 0;

    /// <summary>Output frame where the blend from the previous item starts (= the previous item's end on the timeline).</summary>
    public float? BlendFrom
    {
        get => HasBlend ? MathF.Round(mSegment.Start, 2) : null;
        set { if (HasBlend && value is float v && BlendTo is float to) BlendWindowSetter?.Invoke(this, v, Math.Max(v, to)); }
    }

    /// <summary>Output frame where the blend is complete (only this item plays after it).</summary>
    public float? BlendTo
    {
        get => HasBlend ? MathF.Round(mSegment.BlendEnd, 2) : null;
        set { if (HasBlend && value is float v && BlendFrom is float from) BlendWindowSetter?.Invoke(this, from, v); }
    }

    public float BlendFrames
    {
        get => Model.BlendFrames;
        set { value = Math.Max(0, value); if (Model.BlendFrames != value) { Before(nameof(BlendFrames)); Model.BlendFrames = value; Changed(); } }
    }

    public float Weight
    {
        get => Model.Weight;
        set { value = Math.Clamp(value, 0, 1); if (Model.Weight != value) { Before(nameof(Weight)); Model.Weight = value; Changed(); } }
    }

    public bool IsLoop
    {
        get => Model.IsLoop;
        set { if (Model.IsLoop != value) { Before(nameof(IsLoop)); Model.IsLoop = value; Changed(); } }
    }

    private void Before(string property) => mBeforeEdit?.Invoke(this, property);

    private void Changed()
    {
        OnPropertyChanged(string.Empty);
        mChanged?.Invoke(this);
    }
}
