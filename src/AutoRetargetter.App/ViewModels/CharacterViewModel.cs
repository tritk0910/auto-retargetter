using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using AutoRetargetter.Core;

namespace AutoRetargetter.App.ViewModels;

/// <summary>Source or target character panel: path, compendium override, animation list, preview model.</summary>
public sealed partial class CharacterViewModel : ObservableObject
{
    public CharacterViewModel(string role) => Role = role;

    public string Role { get; }

    [ObservableProperty] private string path;
    [ObservableProperty] private string compendiumPath;
    [ObservableProperty] private CharacterAssets assets;
    [ObservableProperty] private FlverModel model;
    [ObservableProperty] private string info = "Not loaded";
    [ObservableProperty] private string modelInfo = "";
    [ObservableProperty] private string filter = "";

    /// <summary>Completes when the preview model has been loaded (or failed). Null before any load.</summary>
    public Task ModelTask { get; set; }

    /// <summary>Hierarchy depth per skeleton bone.</summary>
    public int[] Depths { get; private set; } = Array.Empty<int>();

    public List<string> AllAnimations { get; private set; } = new();
    public ObservableCollection<string> FilteredAnimations { get; } = new();

    public bool IsLoaded => Assets != null;
    public Skeleton Skeleton => Assets?.Skeleton;

    partial void OnFilterChanged(string value) => ApplyFilter();

    partial void OnAssetsChanged(CharacterAssets value)
    {
        AllAnimations = value?.Animations.Select(a => a.Name).ToList() ?? new List<string>();
        Depths = value == null ? Array.Empty<int>() : ComputeDepths(value.Skeleton);
        Info = value == null
            ? "Not loaded"
            : $"{value.Name} · {value.Skeleton.BoneCount} bones · {value.Animations.Count} animations" +
              (value.CompendiumBytes != null ? " · compendium" : "") +
              (value.FlverBytes != null ? " · model" : " · no model");
        Model = null;
        ModelInfo = value?.FlverBytes == null ? (value == null ? "" : "No FLVER: skeleton only") : "Loading model…";
        ApplyFilter();
        OnPropertyChanged(nameof(IsLoaded));
        OnPropertyChanged(nameof(Skeleton));
    }

    public void ApplyFilter()
    {
        var f = (Filter ?? "").Trim();
        FilteredAnimations.Clear();
        foreach (var a in AllAnimations)
            if (f.Length == 0 || a.Contains(f, StringComparison.OrdinalIgnoreCase))
                FilteredAnimations.Add(a);
    }

    public static int[] ComputeDepths(Skeleton s)
    {
        var d = new int[s.BoneCount];
        for (int i = 0; i < s.BoneCount; i++)
        {
            int p = s.ParentIndices[i];
            d[i] = p >= 0 && p < i ? d[p] + 1 : p >= 0 ? Depth(s, i) : 0;
        }
        return d;

        static int Depth(Skeleton s, int i)
        {
            int n = 0;
            for (int p = s.ParentIndices[i]; p >= 0 && n < 512; p = s.ParentIndices[p]) n++;
            return n;
        }
    }
}
