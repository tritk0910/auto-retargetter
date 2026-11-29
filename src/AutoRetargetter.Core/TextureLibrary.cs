using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using SoulsFormats;

namespace AutoRetargetter.Core;

/// <summary>A texture ready for upload: DXGI format + mip chain (block-compressed data as stored in the DDS).</summary>
public sealed class TextureData
{
    public string Name;
    public int Width, Height;
    public DDS.DXGI_FORMAT Format;
    public List<byte[]> Mips = new();
}

/// <summary>Preview material of one FLVER material: albedo texture name and alpha test.</summary>
public sealed class PreviewMaterial
{
    public string Mtd;
    public string Albedo;
    /// <summary>Alpha test threshold 0..1 (0 = opaque).</summary>
    public float AlphaRef;
}

/// <summary>
/// Finds the albedo texture of every FLVER material for the preview, the way Sekiro does it:
/// FLVER material → .mtd (in <c>mtd\allmaterialbnd.mtdbnd.dcx</c>) → texture path
/// (<c>…\chr\c5409\tex\c5409_body_a.tif</c>) → DDS in <c>chr\c5409.texbnd.dcx</c>.
/// Looks next to the model first (mod folder), then in the game folder.
/// </summary>
public static class TextureLibrary
{
    private static readonly ConcurrentDictionary<string, Dictionary<string, byte[]>> sMtdBnds = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, Dictionary<string, TPF.Texture>> sTexBnds = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Regex ChrId = new(@"(?<![a-z0-9])c\d{4}(?![0-9])", RegexOptions.IgnoreCase);

    /// <summary>Resolves materials and loads their albedo textures. Never throws; problems go to <paramref name="warnings"/>.</summary>
    public static (List<PreviewMaterial> Materials, Dictionary<string, TextureData> Textures) Load(
        FLVER2 flver, string modelPath, string chrId, List<string> warnings)
    {
        var materials = new List<PreviewMaterial>();
        var textures = new Dictionary<string, TextureData>(StringComparer.OrdinalIgnoreCase);
        try
        {
            string dir = Path.GetDirectoryName(modelPath);
            var roots = CharacterAssets.RootSearchFolders(dir);
            var mtds = roots.Select(r => Path.Combine(r, "mtd", "allmaterialbnd.mtdbnd.dcx")).Where(File.Exists)
                .Select(LoadMtdBnd).ToList();

            var wantedChrs = new List<string>();
            void Want(string id) { if (!string.IsNullOrEmpty(id) && !wantedChrs.Contains(id, StringComparer.OrdinalIgnoreCase)) wantedChrs.Add(id); }
            Want(chrId);

            foreach (var mat in flver.Materials)
            {
                var pm = new PreviewMaterial { Mtd = Path.GetFileName(mat.MTD ?? "") };
                var slots = mat.Textures.Select(t => (Type: t.ParamName ?? "", Path: t.Path ?? "")).ToList();
                var mtd = FindMtd(mtds, pm.Mtd);
                if (mtd != null)
                {
                    // MTD paths fill the slots the FLVER leaves empty.
                    foreach (var t in mtd.Textures)
                    {
                        int i = slots.FindIndex(s => s.Type.Equals(t.Type, StringComparison.OrdinalIgnoreCase));
                        if (i < 0) slots.Add((t.Type, t.Path ?? ""));
                        else if (string.IsNullOrEmpty(slots[i].Path)) slots[i] = (t.Type, t.Path ?? "");
                    }
                    var aref = mtd.Params.FirstOrDefault(p => p.Name == "g_AlphaRef")?.Value;
                    var blend = mtd.Params.FirstOrDefault(p => p.Name == "g_BlendMode")?.Value;
                    float r = aref switch { int[] a when a.Length > 0 => a[0], int a => a, _ => 0 } / 255f;
                    if (blend is int b && b != 0) r = Math.Max(r, 0.3f);
                    pm.AlphaRef = Math.Clamp(r, 0, 0.95f);
                }
                pm.Albedo = PickAlbedo(slots);
                if (pm.Albedo != null)
                {
                    var src = slots.First(s => TexName(s.Path) == pm.Albedo).Path;
                    Want(ChrId.Matches(src).Select(m => m.Value).LastOrDefault());
                    Want(ChrId.Match(pm.Albedo).Value);
                }
                materials.Add(pm);
            }
            if (mtds.Count == 0) warnings.Add("textures: mtd\\allmaterialbnd.mtdbnd.dcx not found (set the Sekiro folder)");

            // Texture archives: cXXXX.texbnd(.dcx) of the character and of every chr id the textures point at.
            var tpfs = new List<Dictionary<string, TPF.Texture>>();
            foreach (var id in wantedChrs)
            {
                var path = CharacterAssets.FindChrFile(dir, id, ".texbnd");
                if (path != null) tpfs.Add(LoadTexBnd(path));
            }
            // Some characters keep their .tpf inside the chrbnd.
            if (modelPath != null && modelPath.Contains(".chrbnd", StringComparison.OrdinalIgnoreCase)) tpfs.Add(LoadTexBnd(modelPath));
            // Shared character textures (FC_A_0000_* hair, fabric, leather…).
            foreach (var r in roots)
            {
                var common = Path.Combine(r, "parts", "common_body.tpf.dcx");
                if (File.Exists(common)) tpfs.Add(LoadTexBnd(common));
            }

            foreach (var name in materials.Select(m => m.Albedo).Where(n => n != null).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                var tex = tpfs.Select(t => t.GetValueOrDefault(name)).FirstOrDefault(t => t != null);
                if (tex == null) continue;
                try
                {
                    var data = Decode(tex);
                    if (data != null) textures[name] = data;
                }
                catch (Exception ex) { warnings.Add($"texture {name}: {ex.Message}"); }
            }
            int missing = materials.Count(m => m.Albedo != null && !textures.ContainsKey(m.Albedo));
            if (missing > 0) warnings.Add($"{missing} material textures not found (looked in {string.Join(", ", wantedChrs.Select(c => c + ".texbnd"))}, parts/common_body.tpf)");
        }
        catch (Exception ex)
        {
            warnings.Add("textures: " + ex.Message);
        }
        return (materials, textures);
    }

    public static string TexName(string path) => string.IsNullOrEmpty(path) ? null : Path.GetFileNameWithoutExtension(path.Replace('\\', '/').Split('/').Last());

    /// <summary>Main albedo slot: "…AlbedoMap_0" first, else the albedo slot with the lowest Texture2D index.</summary>
    private static string PickAlbedo(List<(string Type, string Path)> slots)
    {
        var albedo = slots.Where(s => !string.IsNullOrEmpty(s.Path) &&
                                      (s.Type.Contains("Albedo", StringComparison.OrdinalIgnoreCase) || s.Type.Contains("Diffuse", StringComparison.OrdinalIgnoreCase)))
            .ToList();
        if (albedo.Count == 0) return null;
        var best = albedo.FirstOrDefault(s => s.Type.EndsWith("AlbedoMap_0", StringComparison.OrdinalIgnoreCase));
        if (best.Path == null)
            best = albedo.OrderBy(s => { var m = Regex.Match(s.Type, @"Texture2D_(\d+)_"); return m.Success ? int.Parse(m.Groups[1].Value) : 999; }).First();
        return TexName(best.Path);
    }

    private static MTD FindMtd(List<Dictionary<string, byte[]>> bnds, string name)
    {
        if (string.IsNullOrEmpty(name)) return null;
        foreach (var b in bnds)
            if (b.TryGetValue(name, out var bytes))
                try { return MTD.Read(bytes); } catch { }
        return null;
    }

    private static Dictionary<string, byte[]> LoadMtdBnd(string path) => sMtdBnds.GetOrAdd(path, p =>
    {
        OodleLocator.EnsureLoaded(Path.GetDirectoryName(p));
        var d = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in BND4.Read(p).Files) d[Path.GetFileName(f.Name.Replace('\\', '/'))] = f.Bytes;
        return d;
    });

    private static Dictionary<string, TPF.Texture> LoadTexBnd(string path) => sTexBnds.GetOrAdd(path, p =>
    {
        var d = new Dictionary<string, TPF.Texture>(StringComparer.OrdinalIgnoreCase);
        try
        {
            OodleLocator.EnsureLoaded(Path.GetDirectoryName(p));
            var tpfs = p.Contains(".tpf", StringComparison.OrdinalIgnoreCase)
                ? new[] { TPF.Read(p) }
                : BND4.Read(p).Files.Where(f => f.Name.EndsWith(".tpf", StringComparison.OrdinalIgnoreCase)).Select(f => TPF.Read(f.Bytes)).ToArray();
            foreach (var tpf in tpfs)
                foreach (var t in tpf.Textures)
                    d.TryAdd(t.Name, t);
        }
        catch { }
        return d;
    });

    // ------------------------------------------------------------------ DDS

    /// <summary>Splits a DDS into its mip levels. Returns null for formats the preview can't show (cube maps, exotic formats).</summary>
    public static TextureData Decode(TPF.Texture tex)
    {
        var bytes = tex.Bytes;
        if (bytes == null || bytes.Length < 128 || bytes[0] != 'D' || bytes[1] != 'D' || bytes[2] != 'S') return null;
        var dds = new DDS(bytes);
        var fmt = dds.GetDXGIFormat();
        int block = BlockBytes(fmt);
        if (block == 0) return null;
        bool compressed = block > 0;
        int w = Math.Max(1, dds.dwWidth), h = Math.Max(1, dds.dwHeight);
        int mips = Math.Max(1, dds.dwMipMapCount);
        var data = new TextureData { Name = tex.Name, Width = w, Height = h, Format = fmt };
        int offset = dds.DataOffset;
        for (int m = 0; m < mips; m++)
        {
            int mw = Math.Max(1, w >> m), mh = Math.Max(1, h >> m);
            int size = compressed ? Math.Max(1, (mw + 3) / 4) * Math.Max(1, (mh + 3) / 4) * block : mw * mh * -block;
            if (offset + size > bytes.Length) break;
            data.Mips.Add(bytes.AsSpan(offset, size).ToArray());
            offset += size;
        }
        return data.Mips.Count > 0 ? data : null;
    }

    /// <summary>Bytes per 4×4 block (positive), bytes per pixel (negative) or 0 when unsupported.</summary>
    public static int BlockBytes(DDS.DXGI_FORMAT f) => f switch
    {
        DDS.DXGI_FORMAT.BC1_UNORM or DDS.DXGI_FORMAT.BC1_UNORM_SRGB or DDS.DXGI_FORMAT.BC1_TYPELESS => 8,
        DDS.DXGI_FORMAT.BC4_UNORM or DDS.DXGI_FORMAT.BC4_SNORM or DDS.DXGI_FORMAT.BC4_TYPELESS => 8,
        DDS.DXGI_FORMAT.BC2_UNORM or DDS.DXGI_FORMAT.BC2_UNORM_SRGB or DDS.DXGI_FORMAT.BC2_TYPELESS => 16,
        DDS.DXGI_FORMAT.BC3_UNORM or DDS.DXGI_FORMAT.BC3_UNORM_SRGB or DDS.DXGI_FORMAT.BC3_TYPELESS => 16,
        DDS.DXGI_FORMAT.BC5_UNORM or DDS.DXGI_FORMAT.BC5_SNORM or DDS.DXGI_FORMAT.BC5_TYPELESS => 16,
        DDS.DXGI_FORMAT.BC7_UNORM or DDS.DXGI_FORMAT.BC7_UNORM_SRGB or DDS.DXGI_FORMAT.BC7_TYPELESS => 16,
        DDS.DXGI_FORMAT.B8G8R8A8_UNORM or DDS.DXGI_FORMAT.B8G8R8A8_UNORM_SRGB or DDS.DXGI_FORMAT.R8G8B8A8_UNORM or DDS.DXGI_FORMAT.R8G8B8A8_UNORM_SRGB => -4,
        _ => 0,
    };
}
