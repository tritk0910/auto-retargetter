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
    /// <summary>Animations shown in the list: in the selected TAE category and matching <see cref="Filter"/>.</summary>
    public IReadOnlyList<string> FilteredAnimations { get; private set; } = new List<string>();

    /// <summary>TAE categories of the character (aXXX prefix, e.g. a020), first "All".</summary>
    public List<CategoryOption> Categories { get; private set; } = new() { CategoryOption.All };
    /// <summary>The category picker is shown only when there is more than one category.</summary>
    public bool HasCategories => Categories.Count > 2;
    [ObservableProperty] private CategoryOption selectedCategory = CategoryOption.All;
    partial void OnSelectedCategoryChanged(CategoryOption value) => ApplyFilter();

    public bool IsLoaded => Assets != null;
    public Skeleton Skeleton => Assets?.Skeleton;

    partial void OnFilterChanged(string value) => ApplyFilter();

    partial void OnAssetsChanged(CharacterAssets value)
    {
        AllAnimations = value?.Animations.Select(a => a.Name).ToList() ?? new List<string>();
        Categories = new List<CategoryOption> { CategoryOption.All };
        if (value != null)
            Categories.AddRange(value.Categories.Select(c => new CategoryOption(c.Category, $"{(c.Category.Length > 0 ? c.Category : "(other)")}  ({c.Count})")));
        OnPropertyChanged(nameof(Categories));
        OnPropertyChanged(nameof(HasCategories));
        // Keep the category across reloads of the same character when it still exists.
        SelectedCategory = Categories.FirstOrDefault(c => c.Key == SelectedCategory?.Key) ?? CategoryOption.All;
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
        string cat = SelectedCategory?.Key;
        FilteredAnimations = AllAnimations
            .Where(a => (cat == null || AnimationSourceFile.CategoryOf(a) == cat) && (f.Length == 0 || a.Contains(f, StringComparison.OrdinalIgnoreCase)))
            .ToList();
        OnPropertyChanged(nameof(FilteredAnimations));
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

/// <summary>An entry of the TAE category picker (Key null = all animations).</summary>
public sealed record CategoryOption(string Key, string Label)
{
    public static readonly CategoryOption All = new(null, "All categories");
    public override string ToString() => Label;
}
