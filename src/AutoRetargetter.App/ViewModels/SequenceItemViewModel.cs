using CommunityToolkit.Mvvm.ComponentModel;
using AutoRetargetter.Core;

namespace AutoRetargetter.App.ViewModels;

/// <summary>Editable wrapper of a <see cref="SequenceItem"/> (one combo entry).</summary>
public sealed class SequenceItemViewModel : ObservableObject
{
    private readonly Action<SequenceItemViewModel> mChanged;

    public SequenceItemViewModel(SequenceItem model, Action<SequenceItemViewModel> changed)
    {
        Model = model;
        mChanged = changed;
    }

    public SequenceItem Model { get; }

    private int mIndex;
    public int Index { get => mIndex; set => SetProperty(ref mIndex, value); }

    public string Animation
    {
        get => Model.Animation;
        set { if (Model.Animation != value) { Model.Animation = value?.Trim(); Changed(); } }
    }

    public float StartFrame
    {
        get => Model.StartFrame;
        set { value = Math.Max(0, value); if (Model.StartFrame != value) { Model.StartFrame = value; Changed(); } }
    }

    /// <summary>Blank = clip end.</summary>
    public float? EndFrame
    {
        get => Model.EndFrame;
        set { if (value < 0) value = null; if (Model.EndFrame != value) { Model.EndFrame = value; Changed(); } }
    }

    public float BlendFrames
    {
        get => Model.BlendFrames;
        set { value = Math.Max(0, value); if (Model.BlendFrames != value) { Model.BlendFrames = value; Changed(); } }
    }

    public float Weight
    {
        get => Model.Weight;
        set { value = Math.Clamp(value, 0, 1); if (Model.Weight != value) { Model.Weight = value; Changed(); } }
    }

    public bool IsLoop
    {
        get => Model.IsLoop;
        set { if (Model.IsLoop != value) { Model.IsLoop = value; Changed(); } }
    }

    private void Changed()
    {
        OnPropertyChanged(string.Empty);
        mChanged?.Invoke(this);
    }
}
