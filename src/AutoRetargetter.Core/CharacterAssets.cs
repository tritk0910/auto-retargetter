using System.Text.RegularExpressions;
using SoulsFormats;

namespace AutoRetargetter.Core;

/// <summary>An animation file available for a character (lazy: bytes are read on demand).</summary>
public sealed class AnimationSourceFile
{
    public string Name { get; init; }           // e.g. "a000_003026"
    public string Origin { get; init; }         // path of the loose file or the bnd it came from
    public Func<byte[]> ReadBytes { get; init; }
    /// <summary>
    /// Compendium of the file this animation came from, when it differs from the character's (Elden Ring /
    /// Nightreign split anibnds: c0000_a0x.anibnd… each have their own). Null = <see cref="CharacterAssets.CompendiumBytes"/>.
    /// </summary>
    public byte[] Compendium { get; init; }
    /// <summary>Name of the anibnd it came from (e.g. "c0000_a2x"); null for the main one or loose files.</summary>
    public string Package { get; init; }

    /// <summary>
    /// TAE category: the "aXXX" part of the name. FromSoftware's TAE files group animations this way
    /// (Elden Ring / Nightreign a20.tae holds a020_*; Sekiro enemies keep everything in a000).
    /// </summary>
    public string Category => CategoryOf(Name);

    public static string CategoryOf(string name) =>
        name != null && name.Length > 4 && name[0] is 'a' or 'A' && name.IndexOf('_') is int u and > 1 ? name[..u].ToLowerInvariant() : "";

    public override string ToString() => Name;
}

/// <summary>
/// Everything needed for one character: skeleton, compendium, animations and (optionally) the
/// model for preview. Loaded from a character's anibnd(.dcx) — with its chrbnd next to it — or
/// from a folder of loose .hkx files.
/// </summary>
public sealed class CharacterAssets
{
    public string Name { get; init; }
    public string SourcePath { get; init; }
    public Skeleton Skeleton { get; init; }
    public byte[] CompendiumBytes { get; init; }
    /// <summary>Compendium written to a temp file (the exporter's type-reference API is path based).</summary>
    public string CompendiumPath { get; init; }
    public List<AnimationSourceFile> Animations { get; init; } = new();
    public byte[] FlverBytes { get; set; }

    public AnimationClip LoadAnimation(AnimationSourceFile file)
    {
        var bytes = file.ReadBytes();
        // Dark Souls III / Bloodborne: Havok 2014 packfiles (read only).
        var clip = Havok.Packfile.IsPackfile(bytes)
            ? Havok.Packfile.Read(bytes).ReadAnimation(Skeleton)
            : AnimationClip.FromRoot(Havok.HkFile.Load(bytes, file.Compendium ?? CompendiumBytes), Skeleton);
        clip.Name = file.Name;
        return clip;
    }

    /// <summary>Compendium file (path) for an animation: its own package's when it has one.</summary>
    public string CompendiumPathFor(AnimationSourceFile file) =>
        file?.Compendium == null ? CompendiumPath
        : WriteTemp(Path.Combine(TempDir, $"{Name}_{file.Package ?? "anim"}.compendium"), file.Compendium);

    /// <summary>TAE categories (see <see cref="AnimationSourceFile.Category"/>) with their animation counts, in order.</summary>
    public List<(string Category, int Count)> Categories =>
        Animations.GroupBy(a => a.Category).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => (g.Key, g.Count())).ToList();

    public AnimationSourceFile FindAnimation(string name) =>
        Animations.FirstOrDefault(a => a.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    /// <summary>Writes an animation's bytes to a temp file (for use as an export template).</summary>
    public string MaterializeAnimation(AnimationSourceFile file)
    {
        if (File.Exists(file.Origin) && file.Origin.EndsWith(".hkx", StringComparison.OrdinalIgnoreCase)) return file.Origin;
        return WriteTemp(Path.Combine(TempDir, $"{Name}_{file.Name}.hkx"), file.ReadBytes());
    }

    /// <summary>
    /// Writes a temp file that several loads (threads, the app and the CLI) may want at the same time: an existing
    /// file with the same bytes is reused; otherwise it is written aside and moved in, or, when the file is
    /// in use, the aside copy is used instead. Returns the path holding the bytes.
    /// </summary>
    private static string WriteTemp(string path, byte[] bytes)
    {
        try
        {
            if (File.Exists(path) && new FileInfo(path).Length == bytes.Length && File.ReadAllBytes(path).AsSpan().SequenceEqual(bytes))
                return path;
        }
        catch (IOException) { }
        var aside = $"{path}.{Guid.NewGuid():N}.tmp";
        File.WriteAllBytes(aside, bytes);
        try { File.Move(aside, path, overwrite: true); return path; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return aside; }
    }

    private static string TempDir
    {
        get
        {
            var d = Path.Combine(Path.GetTempPath(), "AutoRetargetter");
            Directory.CreateDirectory(d);
            return d;
        }
    }

    // ------------------------------------------------------------------ loading

    /// <summary>Loads from an .anibnd(.dcx), a .chrbnd(.dcx), a skeleton.hkx or a folder.</summary>
    /// <param name="compendiumPath">Optional .compendium for loose files that reference one (vanilla Sekiro files do).</param>
    public static CharacterAssets Load(string path, string compendiumPath = null)
    {
        if (Directory.Exists(path)) return LoadFolder(path, null, compendiumPath);
        var lower = path.ToLowerInvariant();
        if (lower.Contains(".anibnd") || lower.Contains(".chrbnd")) return LoadBnd(path);
        if (lower.EndsWith(".hkx")) return LoadFolder(Path.GetDirectoryName(path), path, compendiumPath);
        throw new NotSupportedException($"Unsupported character source: {path}");
    }

    private static readonly Regex AnimName = new(@"^a\d{3}_\d{6}$", RegexOptions.IgnoreCase);

    public static CharacterAssets LoadFolder(string folder, string skeletonPath = null, string compendiumPath = null)
    {
        skeletonPath ??= Directory.EnumerateFiles(folder, "*.hkx")
            .FirstOrDefault(f => Path.GetFileName(f).Contains("skeleton", StringComparison.OrdinalIgnoreCase))
            ?? throw new FileNotFoundException("No skeleton .hkx found in " + folder);
        var compPath = compendiumPath ?? Directory.EnumerateFiles(folder, "*.compendium").FirstOrDefault();
        byte[] comp = compPath != null ? File.ReadAllBytes(compPath) : null;

        var skel = ReadSkeleton(File.ReadAllBytes(skeletonPath), comp, skeletonPath);
        var anims = Directory.EnumerateFiles(folder, "*.hkx")
            .Where(f => !f.Equals(skeletonPath, StringComparison.OrdinalIgnoreCase) && !Path.GetFileName(f).Contains("skeleton", StringComparison.OrdinalIgnoreCase))
            .OrderBy(f => f)
            .Select(f => new AnimationSourceFile { Name = Path.GetFileNameWithoutExtension(f), Origin = f, ReadBytes = () => File.ReadAllBytes(f) })
            .ToList();

        var flver = Directory.EnumerateFiles(folder, "*.flver").FirstOrDefault()
            ?? Directory.EnumerateFiles(folder, "*.chrbnd*").FirstOrDefault();
        var assets = new CharacterAssets
        {
            Name = skel.Name ?? Path.GetFileName(folder),
            SourcePath = folder,
            Skeleton = skel,
            CompendiumBytes = comp,
            CompendiumPath = compPath,
            Animations = anims,
        };
        if (flver != null) TryAttachModel(assets, flver);
        return assets;
    }

    public static CharacterAssets LoadBnd(string path)
    {
        OodleLocator.EnsureLoaded(Path.GetDirectoryName(path));
        string dir = Path.GetDirectoryName(path);
        string chrId = Regex.Match(Path.GetFileName(path), @"^c\d{4}", RegexOptions.IgnoreCase).Value;

        // If a chrbnd was given, use the anibnd next to it (and vice versa for the model).
        string anibnd = path, chrbnd = null;
        if (path.Contains(".chrbnd", StringComparison.OrdinalIgnoreCase))
        {
            chrbnd = path;
            anibnd = FindSibling(dir, chrId, ".anibnd") ?? throw new FileNotFoundException($"No {chrId}.anibnd(.dcx) next to the chrbnd.");
        }
        else chrbnd = FindChrFile(dir, chrId, ".chrbnd");

        // Elden Ring / Nightreign players keep the skeleton (and TAE) in cXXXX.anibnd and the animations in
        // cXXXX_a0x.anibnd, cXXXX_a00_hi.anibnd…: a split file given directly loads the main one.
        var split = Regex.Match(Path.GetFileName(anibnd), @"^(c\d{4})_[^.]+\.anibnd", RegexOptions.IgnoreCase);
        if (split.Success && FindSibling(dir, split.Groups[1].Value, ".anibnd") is string main) anibnd = main;

        var bnd = BND4.Read(anibnd);
        var skelFile = bnd.Files.FirstOrDefault(f => Path.GetFileName(f.Name).Equals("skeleton.hkx", StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidDataException("No skeleton.hkx in " + Path.GetFileName(anibnd));
        var compFile = bnd.Files.FirstOrDefault(f => f.Name.EndsWith(".compendium", StringComparison.OrdinalIgnoreCase));
        byte[] comp = compFile?.Bytes;
        string compPath = null;
        if (comp != null)
        {
            compPath = WriteTemp(Path.Combine(TempDir, $"{chrId}_{Path.GetFileName(compFile.Name)}"), comp);
        }

        var skel = ReadSkeleton(skelFile.Bytes, comp, anibnd + "|skeleton.hkx");
        var anims = BndAnimations(bnd, anibnd, null, null);
        var names = new HashSet<string>(anims.Select(a => a.Name), StringComparer.OrdinalIgnoreCase);
        foreach (var part in SplitAnibnds(Path.GetDirectoryName(anibnd), chrId, anibnd))
        {
            var pb = BND4.Read(part);
            var pc = pb.Files.FirstOrDefault(f => f.Name.EndsWith(".compendium", StringComparison.OrdinalIgnoreCase))?.Bytes;
            string package = Regex.Replace(Path.GetFileName(part), @"\.anibnd.*$", "", RegexOptions.IgnoreCase);
            foreach (var a in BndAnimations(pb, part, pc, package))
                if (names.Add(a.Name)) anims.Add(a);
        }
        anims.Sort((x, y) => string.Compare(x.Name, y.Name, StringComparison.OrdinalIgnoreCase));

        var assets = new CharacterAssets
        {
            Name = string.IsNullOrEmpty(chrId) ? skel.Name : chrId,
            SourcePath = anibnd,
            Skeleton = skel,
            CompendiumBytes = comp,
            CompendiumPath = compPath,
            Animations = anims,
        };
        if (chrbnd != null) TryAttachModel(assets, chrbnd);
        else assets.ModelError = $"no {chrId}.chrbnd(.dcx) found next to the anibnd or in the game's chr folder";
        return assets;
    }

    private static List<AnimationSourceFile> BndAnimations(BND4 bnd, string origin, byte[] compendium, string package) =>
        bnd.Files
            .Where(f => f.Name.EndsWith(".hkx", StringComparison.OrdinalIgnoreCase) && AnimName.IsMatch(Path.GetFileNameWithoutExtension(Path.GetFileName(f.Name))))
            .Select(f =>
            {
                var bytes = f.Bytes;
                return new AnimationSourceFile
                {
                    Name = Path.GetFileNameWithoutExtension(Path.GetFileName(f.Name)), Origin = origin, ReadBytes = () => bytes,
                    Compendium = compendium, Package = package,
                };
            })
            .ToList();

    /// <summary>
    /// The split animation anibnds next to a main cXXXX.anibnd (cXXXX_a0x, cXXXX_a00_hi…), high-detail ones first
    /// (an animation found in several keeps the first).
    /// </summary>
    private static List<string> SplitAnibnds(string dir, string chrId, string main)
    {
        if (string.IsNullOrEmpty(chrId) || !Directory.Exists(dir)) return new();
        int Rank(string f) => f.Contains("_lo.", StringComparison.OrdinalIgnoreCase) ? 2 : f.Contains("_md.", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
        var rx = new Regex($@"^{chrId}_[^.]+\.anibnd(\.dcx)?$", RegexOptions.IgnoreCase);
        return Directory.EnumerateFiles(dir)
            .Where(f => rx.IsMatch(Path.GetFileName(f)) && !f.Equals(main, StringComparison.OrdinalIgnoreCase))
            // Prefer the .dcx when both a packed and an unpacked copy exist.
            .GroupBy(f => Regex.Replace(Path.GetFileName(f), @"\.dcx$", "", RegexOptions.IgnoreCase), StringComparer.OrdinalIgnoreCase)
            .Select(g => g.OrderByDescending(f => f.EndsWith(".dcx", StringComparison.OrdinalIgnoreCase)).First())
            .OrderBy(Rank).ThenBy(f => f, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>Skeleton from a tagfile (Sekiro, Elden Ring…) or a packfile (Dark Souls III, Bloodborne).</summary>
    private static Skeleton ReadSkeleton(byte[] bytes, byte[] compendium, string sourcePath) =>
        Havok.Packfile.IsPackfile(bytes) ? Havok.Packfile.Read(bytes).ReadSkeleton(sourcePath)
        : Skeleton.FromRoot(LoadHkx(bytes, compendium), sourcePath);

    /// <summary>True when the character's animations are Havok packfiles (DS3…): they can be retargeted from, not exported to.</summary>
    public bool IsPackfile => Animations.FirstOrDefault() is { } a && Havok.Packfile.IsPackfile(a.ReadBytes());

    private static Havoc.Objects.IHkObject LoadHkx(byte[] bytes, byte[] compendium)
    {
        try { return Havok.HkFile.Load(bytes, null); }
        catch when (compendium != null) { return Havok.HkFile.Load(bytes, compendium); }
    }

    private static string FindSibling(string dir, string chrId, string kind)
    {
        foreach (var ext in new[] { kind + ".dcx", kind })
        {
            var p = Path.Combine(dir, chrId + ext);
            if (File.Exists(p)) return p;
        }
        return null;
    }

    /// <summary>
    /// Folders to search for character files, most specific first: the file's own folder, then the
    /// game's chr folder (a mod folder such as <c>Sekiro\mods\X\chr</c> usually only has the anibnd),
    /// then the chr folders of <see cref="OodleLocator.SearchFolders"/> (the Sekiro folder from settings).
    /// </summary>
    public static List<string> ChrSearchFolders(string dir)
    {
        var list = new List<string>();
        if (!string.IsNullOrEmpty(dir)) list.Add(dir);
        for (var d = dir; !string.IsNullOrEmpty(d); d = Path.GetDirectoryName(d))
            if (File.Exists(Path.Combine(d, "sekiro.exe"))) list.Add(Path.Combine(d, "chr"));
        foreach (var f in OodleLocator.SearchFolders) list.Add(Path.Combine(f, "chr"));
        list.Add(Path.Combine(GameRootGuess, "chr"));
        return list.Where(Directory.Exists).Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    private const string GameRootGuess = @"C:\Program Files (x86)\Steam\steamapps\common\Sekiro";

    /// <summary>Game/mod root folders (parents of the chr folders), most specific first.</summary>
    public static List<string> RootSearchFolders(string dir) =>
        ChrSearchFolders(dir).Select(Path.GetDirectoryName).Where(d => d != null).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>Finds cXXXX + kind (e.g. ".chrbnd", ".texbnd") next to the file or in the game's chr folder.</summary>
    public static string FindChrFile(string dir, string chrId, string kind)
    {
        if (string.IsNullOrEmpty(chrId)) return null;
        foreach (var d in ChrSearchFolders(dir))
        {
            var p = FindSibling(d, chrId, kind);
            if (p != null) return p;
        }
        return null;
    }

    /// <summary>Where the model was loaded from (null = no model found).</summary>
    public string ModelPath { get; private set; }
    public string ModelError { get; private set; }

    private static void TryAttachModel(CharacterAssets assets, string path)
    {
        try
        {
            if (path.EndsWith(".flver", StringComparison.OrdinalIgnoreCase)) { assets.FlverBytes = File.ReadAllBytes(path); assets.ModelPath = path; return; }
            OodleLocator.EnsureLoaded(Path.GetDirectoryName(path));
            var bnd = BND4.Read(path);
            var flver = bnd.Files.FirstOrDefault(f => f.Name.EndsWith(".flver", StringComparison.OrdinalIgnoreCase));
            assets.FlverBytes = flver?.Bytes;
            assets.ModelPath = flver != null ? path : null;
            if (flver == null) assets.ModelError = "no .flver in " + Path.GetFileName(path);
        }
        catch (Exception ex)
        {
            // Model is optional (preview only).
            assets.ModelError = $"{Path.GetFileName(path)}: {ex.Message}";
        }
    }
}

/// <summary>Finds and loads oo2core_*_win64.dll (needed for Kraken-compressed .dcx) from the game folder.</summary>
public static class OodleLocator
{
    private static bool sLoaded;
    public static string LoadedFrom { get; private set; }
    /// <summary>Extra folders to search (e.g. the Sekiro install folder from settings).</summary>
    public static List<string> SearchFolders { get; } = new();

    public static void EnsureLoaded(string nearPath = null)
    {
        if (sLoaded) return;
        var candidates = new List<string>();
        candidates.AddRange(SearchFolders);
        // Walk up from the file (chr\ → game root).
        for (var d = nearPath; !string.IsNullOrEmpty(d); d = Path.GetDirectoryName(d)) candidates.Add(d);
        candidates.Add(AppContext.BaseDirectory);
        candidates.Add(@"C:\Program Files (x86)\Steam\steamapps\common\Sekiro");

        foreach (var dir in candidates.Where(Directory.Exists).Distinct())
        {
            foreach (var name in new[] { "oo2core_6_win64.dll", "oo2core_8_win64.dll", "oo2core_9_win64.dll" })
            {
                var p = Path.Combine(dir, name);
                if (!File.Exists(p)) continue;
                try
                {
                    System.Runtime.InteropServices.NativeLibrary.Load(p);
                    sLoaded = true;
                    LoadedFrom = p;
                    return;
                }
                catch { }
            }
        }
    }
}
