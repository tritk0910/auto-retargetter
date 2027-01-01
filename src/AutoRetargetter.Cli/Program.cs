using AutoRetargetter.Core;
using AutoRetargetter.Core.Havok;

if (args.Length >= 2 && args[0] == "dump")
{
    var root = HkFile.Load(args[1], args.Length > 3 ? args[3] : null);
    HkDump.Write(root, Console.Out, args.Length > 2 ? int.Parse(args[2]) : 8);
    return;
}
if (args.Length >= 2 && args[0] == "skel")
{
    var s = Skeleton.Load(args[1], args.Length > 2 ? args[2] : null);
    Console.WriteLine($"{s.Name}: {s.BoneCount} bones");
    for (int i = 0; i < s.BoneCount; i++)
    {
        var r = s.ReferencePose[i];
        Console.WriteLine($"{i,3} {s.BoneNames[i],-28} p={s.ParentIndices[i],3} t=({r.Translation.X:0.000},{r.Translation.Y:0.000},{r.Translation.Z:0.000}) q=({r.Rotation.X:0.000},{r.Rotation.Y:0.000},{r.Rotation.Z:0.000},{r.Rotation.W:0.000})");
    }
}
if (args.Length >= 2 && args[0] == "bnd")
{
    OodleLocator.EnsureLoaded(Path.GetDirectoryName(Path.GetFullPath(args[1])));
    var bnd = SoulsFormats.BND4.Read(args[1]);
    foreach (var f in bnd.Files.Where(f => args.Length < 3 || f.Name.Contains(args[2], StringComparison.OrdinalIgnoreCase)).Take(40))
        Console.WriteLine($"{f.ID,8} {f.Bytes.Length,9} {f.Name}");
    Console.WriteLine($"total {bnd.Files.Count}");
    if (args.Length >= 4)
    {
        var f = bnd.Files.First(f => f.Name.EndsWith(args[2], StringComparison.OrdinalIgnoreCase));
        File.WriteAllBytes(args[3], f.Bytes);
        Console.WriteLine("extracted " + f.Name);
    }
}
if (args.Length >= 7 && args[0] == "compare")
{
    // compare srcSkel srcComp srcAnim dstSkel dstComp dstAnim
    var ss = Skeleton.Load(args[1], args[2]); var ds = Skeleton.Load(args[4], args[5]);
    var sc = AnimationClip.Load(args[3], ss, args[2]); var dc = AnimationClip.Load(args[6], ds, args[5]);
    Console.WriteLine($"src {sc.FrameCount}f @{sc.FramesPerSecond:0.#}fps dur {sc.Duration:0.###}; dst {dc.FrameCount}f @{dc.FramesPerSecond:0.#}fps dur {dc.Duration:0.###}");
    static float Ang(System.Numerics.Quaternion a, System.Numerics.Quaternion b) { float d = MathF.Abs(System.Numerics.Quaternion.Dot(System.Numerics.Quaternion.Normalize(a), System.Numerics.Quaternion.Normalize(b))); return 2 * MathF.Acos(Math.Min(1, d)) * 180 / MathF.PI; }
    var pairs = Enumerable.Range(0, ds.BoneCount).Select(d => (d, s: Array.FindIndex(ss.BoneNames, n => n.Equals(ds.BoneNames[d], StringComparison.OrdinalIgnoreCase)))).Where(p => p.s >= 0).ToList();
    var sums = new double[6]; int n = 0;
    var perBone = new Dictionary<int, double[]>();
    for (int f = 0; f < dc.FrameCount; f += 5)
    {
        float t = f * dc.FrameDuration; float sf = t / sc.FrameDuration;
        var sp = sc.SamplePose(sf); var dp = dc.Frames[f];
        var (sw, swp) = ss.ToModelSpaceRT(sp); var (dw, dwp) = ds.ToModelSpaceRT(dp);
        var (srw, _) = ss.ToModelSpaceRT(ss.ReferencePose); var (drw, _) = ds.ToModelSpaceRT(ds.ReferencePose);
        foreach (var (d, s) in pairs)
        {
            var I = System.Numerics.Quaternion.Inverse;
            var m = new double[] {
                Ang(sp[s].Rotation, dp[d].Rotation),                                              // 0 local copy
                Ang(sp[s].Rotation * I(ss.ReferencePose[s].Rotation), dp[d].Rotation * I(ds.ReferencePose[d].Rotation)), // 1 local delta (pre)
                Ang(I(ss.ReferencePose[s].Rotation) * sp[s].Rotation, I(ds.ReferencePose[d].Rotation) * dp[d].Rotation), // 2 local delta (post)
                Ang(sw[s], dw[d]),                                                                // 3 world copy
                Ang(sw[s] * I(srw[s]), dw[d] * I(drw[d])),                                        // 4 world delta (pre)
                (sp[s].Translation - dp[d].Translation).Length(),                                  // 5 local translation diff
            };
            if (!perBone.ContainsKey(d)) perBone[d] = new double[8];
            for (int k = 0; k < 6; k++) { sums[k] += m[k]; perBone[d][k] += m[k]; }
            perBone[d][6] += (dp[d].Translation - ds.ReferencePose[d].Translation).Length();
            perBone[d][7]++;
            n++;
        }
    }
    Console.WriteLine("avg deg: localCopy {0:0.00} localDeltaPre {1:0.00} localDeltaPost {2:0.00} worldCopy {3:0.00} worldDelta {4:0.00}  transDiff {5:0.000}", sums.Select(x => x / n).Cast<object>().ToArray());
    Console.WriteLine("bone                          lCopy  lDPre lDPost wCopy wDelta  tDiffSrc tDiffRef");
    foreach (var (d, s) in pairs.Take(int.Parse(args.Length > 7 ? args[7] : "200")))
    {
        var v = perBone[d]; double c = v[7];
        Console.WriteLine($"{ds.BoneNames[d],-28} {v[0]/c,6:0.0} {v[1]/c,6:0.0} {v[2]/c,6:0.0} {v[3]/c,6:0.0} {v[4]/c,6:0.0}  {v[5]/c,7:0.000} {v[6]/c,7:0.000}");
    }
    Console.WriteLine("root motion src last: " + (sc.RootMotion.IsEmpty ? "-" : sc.RootMotion.Samples[^1].ToString()) + " n=" + sc.RootMotion.Samples.Length);
    Console.WriteLine("root motion dst last: " + (dc.RootMotion.IsEmpty ? "-" : dc.RootMotion.Samples[^1].ToString()) + " n=" + dc.RootMotion.Samples.Length);
}
if (args.Length >= 5 && args[0] == "track")
{
    // track skel comp anim boneName [step]
    var s = Skeleton.Load(args[1], args[2]); var c = AnimationClip.Load(args[3], s, args[2]);
    int b = Array.FindIndex(s.BoneNames, n => n.Equals(args[4], StringComparison.OrdinalIgnoreCase));
    int step = args.Length > 5 ? int.Parse(args[5]) : 10;
    for (int f = 0; f < c.FrameCount; f += step)
    {
        var t = c.Frames[f][b]; var (w, wp) = s.ToModelSpaceRT(c.Frames[f]);
        var e = c.SampleRootMotion(f);
        static string Q(System.Numerics.Quaternion q) => $"({q.X,6:0.000},{q.Y,6:0.000},{q.Z,6:0.000},{q.W,6:0.000})";
        Console.WriteLine($"t={f * c.FrameDuration,5:0.00} T=({t.Translation.X,6:0.000},{t.Translation.Y,6:0.000},{t.Translation.Z,6:0.000}) R={Q(t.Rotation)} W={Q(w[b])} WP=({wp[b].X,6:0.000},{wp[b].Y,6:0.000},{wp[b].Z,6:0.000}) RM=({e.X,6:0.000},{e.Y,6:0.000},{e.Z,6:0.000},{e.W,6:0.000})");
    }
}
if (args.Length >= 8 && args[0] == "retarget")
{
    // retarget srcSkel srcComp srcAnim dstSkel dstComp dstBaseAnim out [fps]
    var ss = Skeleton.Load(args[1], args[2]); var ds = Skeleton.Load(args[4], args[5]);
    var src = AnimationClip.Load(args[3], ss, args[2]);
    var baseClip = AnimationClip.Load(args[6], ds, args[5]);
    var map = BoneMapper.AutoMap(ss, ds);
    Console.WriteLine($"mapped {map.Entries.Count(e => e.IsMapped)}/{ds.BoneCount}; fuzzy: " + string.Join(", ", map.Entries.Where(e => e.Match is MatchKind.Fuzzy or MatchKind.Normalized or MatchKind.IgnoreCase).Select(e => $"{e.TargetBone}<-{e.SourceBone}")));
    Console.WriteLine("world-mode: " + string.Join(", ", map.Entries.Where(e => e.Rotation == RotationMode.World).Select(e => e.TargetBone)));
    Console.WriteLine($"height scale {Retargeter.AutoHeightScale(ss, ds):0.000}");
    var sw = System.Diagnostics.Stopwatch.StartNew();
    var rt = Retargeter.Retarget(src, ds, map, new RetargetOptions { BaseAnimation = baseClip });
    var opts = new ExportOptions { Fps = args.Length > 8 ? float.Parse(args[8]) : null };
    var processed = ClipProcessor.Process(rt, opts);
    var res = HkxExporter.Export(processed, args[6], args[5], args[7]);
    Console.WriteLine($"exported {res.Frames}f {res.Tracks} tracks {res.Bytes} bytes in {sw.ElapsedMilliseconds}ms; warnings: {string.Join("; ", res.Warnings)}");
    // verify: reload
    var back = AnimationClip.Load(args[7], ds, args[5]);
    double maxErr = 0, maxT = 0;
    for (int f = 0; f < back.FrameCount; f++)
        for (int b = 0; b < ds.BoneCount; b++)
        {
            var a = processed.Frames[f][b]; var c = back.Frames[f][b];
            double d = 2 * Math.Acos(Math.Min(1, Math.Abs(System.Numerics.Quaternion.Dot(a.Rotation, c.Rotation)))) * 180 / Math.PI;
            maxErr = Math.Max(maxErr, d); maxT = Math.Max(maxT, (a.Translation - c.Translation).Length());
        }
    Console.WriteLine($"roundtrip: {back.FrameCount}f @{back.FramesPerSecond:0.##}fps, max rot err {maxErr:0.0000} deg, max trans err {maxT:0.00000}, rm last {back.RootMotion.Samples[^1]}");
}
if (args.Length >= 5 && args[0] == "motion")
{
    // motion skel comp anim bone1,bone2,...  -> per bone: avg angle to ref, max angle between frames (is it animated?)
    var s = Skeleton.Load(args[1], args[2]); var c = AnimationClip.Load(args[3], s, args[2]);
    static double A(System.Numerics.Quaternion a, System.Numerics.Quaternion b) => 2 * Math.Acos(Math.Min(1, Math.Abs(System.Numerics.Quaternion.Dot(a, b)))) * 180 / Math.PI;
    foreach (var name in args[4].Split(','))
    {
        int b = Array.FindIndex(s.BoneNames, n => n.Equals(name, StringComparison.OrdinalIgnoreCase)); if (b < 0) { Console.WriteLine(name + " ?"); continue; }
        double toRef = 0, range = 0;
        for (int f = 0; f < c.FrameCount; f++) { toRef += A(c.Frames[f][b].Rotation, s.ReferencePose[b].Rotation); range = Math.Max(range, A(c.Frames[f][b].Rotation, c.Frames[0][b].Rotation)); }
        Console.WriteLine($"{name,-20} animated={c.AnimatedBones[b]} avgToRef {toRef / c.FrameCount,6:0.0} maxRange {range,6:0.0}");
    }
}
if (args.Length >= 2 && args[0] == "chr")
{
    var sw = System.Diagnostics.Stopwatch.StartNew();
    var a = CharacterAssets.Load(args[1], args.Length > 2 ? args[2] : null);
    Console.WriteLine($"{a.Name}: {a.Skeleton.BoneCount} bones, {a.Animations.Count} anims, compendium {(a.CompendiumBytes?.Length ?? 0)}B, flver {(a.FlverBytes?.Length ?? 0)}B, oodle {OodleLocator.LoadedFrom} ({sw.ElapsedMilliseconds}ms)");
    if (a.FlverBytes != null)
    {
        var m = FlverModel.Load(a.FlverBytes, a.Skeleton);
        Console.WriteLine($"model: {m.Meshes.Count} meshes, {m.Meshes.Sum(x => x.Positions.Length)} verts, {m.Meshes.Sum(x => x.Indices.Length) / 3} tris, bounds {m.BoundsMin}..{m.BoundsMax}; {string.Join(";", m.Warnings)}");
        // bind-pose sanity: skin with the reference pose and measure how far vertices move
        var skin = m.SkinMatrices(a.Skeleton.ReferenceModelSpace);
        double maxMove = 0;
        foreach (var sm in m.Meshes) { var p = new System.Numerics.Vector3[sm.Positions.Length]; var n = new System.Numerics.Vector3[p.Length]; FlverModel.Skin(sm, skin, p, n); for (int i = 0; i < p.Length; i++) maxMove = Math.Max(maxMove, (p[i] - sm.Positions[i]).Length()); }
        Console.WriteLine($"ref-pose skinning max vertex displacement: {maxMove:0.0000}");
    }
    if (a.Animations.Count > 0) { var c = a.LoadAnimation(a.Animations[0]); Console.WriteLine($"{c.Name}: {c.FrameCount}f {c.FramesPerSecond}fps"); }
}
if (args.Length >= 5 && args[0] == "seq")
{
    // seq srcChr dstChr out anim[:start:end:blend],anim[:start:end:blend]... [base]
    var p = new RetargetProject();
    p.LoadSource(args[1]); p.LoadTarget(args[2]);
    if (args.Length > 5) p.BaseAnimation = args[5];
    foreach (var item in args[4].Split(','))
    {
        var parts = item.Split(':');
        bool fromTarget = parts[0].StartsWith("t:", StringComparison.OrdinalIgnoreCase);   // t:a000_003000 = target animation
        if (fromTarget) parts[0] = parts[0][2..];
        p.Sequence.Add(new SequenceItem { FromTarget = fromTarget, Animation = parts[0], StartFrame = parts.Length > 1 ? float.Parse(parts[1]) : 0, EndFrame = parts.Length > 2 && parts[2] != "" ? float.Parse(parts[2]) : null, BlendFrames = parts.Length > 3 ? float.Parse(parts[3]) : 6 });
    }
    foreach (var s in p.Sequence) { var c = p.GetItemClip(s); Console.WriteLine($"  {(s.FromTarget ? "t:" : "")}{s.Animation}: {c.FrameCount}f {c.FramesPerSecond:0}fps rmEnd {c.RootMotion.Samples.LastOrDefault()}"); }
    var sw = System.Diagnostics.Stopwatch.StartNew();
    var srcClip = p.BuildSourceClip();
    Console.WriteLine($"sequence: {srcClip.FrameCount}f rmEnd {srcClip.RootMotion.Samples[^1]} ({sw.ElapsedMilliseconds}ms)");
    // continuity check: max per-frame pose jump (degrees) across the timeline
    double maxJump = 0; int at = 0;
    for (int f = 1; f < srcClip.FrameCount; f++)
        for (int b = 0; b < srcClip.Skeleton.BoneCount; b++)
        {
            double d = 2 * Math.Acos(Math.Min(1, Math.Abs(System.Numerics.Quaternion.Dot(srcClip.Frames[f][b].Rotation, srcClip.Frames[f - 1][b].Rotation)))) * 180 / Math.PI;
            if (d > maxJump) { maxJump = d; at = f; }
        }
    Console.WriteLine($"max per-frame rotation jump {maxJump:0.0} deg at frame {at}");
    // body-only jump (ignore weapon/storage bones) per frame around the transition
    var body = Enumerable.Range(0, srcClip.Skeleton.BoneCount).Where(b => !System.Text.RegularExpressions.Regex.IsMatch(srcClip.Skeleton.BoneNames[b], "Weapon|Katana|Sheath|Yumi|Ya$|Yadutu|Storage|Saya")).ToArray();
    var line = new List<string>();
    for (int f = 30; f < Math.Min(60, srcClip.FrameCount); f++)
    {
        double m = 0; string mb = "";
        foreach (var b in body) { double d = 2 * Math.Acos(Math.Min(1, Math.Abs(System.Numerics.Quaternion.Dot(srcClip.Frames[f][b].Rotation, srcClip.Frames[f - 1][b].Rotation)))) * 180 / Math.PI; if (d > m) { m = d; mb = srcClip.Skeleton.BoneNames[b]; } }
        line.Add($"{f}:{m:0}");
    }
    Console.WriteLine("body max jump/frame: " + string.Join(" ", line));
    { double m = 0; string mb = ""; for (int b = 0; b < srcClip.Skeleton.BoneCount; b++) { double d = 2 * Math.Acos(Math.Min(1, Math.Abs(System.Numerics.Quaternion.Dot(srcClip.Frames[at][b].Rotation, srcClip.Frames[at - 1][b].Rotation)))) * 180 / Math.PI; if (d > m) { m = d; mb = srcClip.Skeleton.BoneNames[b]; } } Console.WriteLine($"worst bone at {at}: {mb}"); }
    var res = p.ExportTo(args[3]);
    Console.WriteLine($"exported {res.Frames}f {res.Tracks} tracks {res.Bytes}B ({sw.ElapsedMilliseconds}ms) {string.Join(";", res.Warnings)}");
    p.Save(args[3] + ".arproj");
    var re = RetargetProject.Load(args[3] + ".arproj");
    Console.WriteLine($"project reload: {re.Sequence.Count} items, map {re.BoneMap.Entries.Count(e => e.IsMapped)} mapped, export fps {re.Export.Fps}");
}
if (args.Length >= 3 && args[0] == "scales")
{
    // scales <anibnd> <animName> [otherAnibnd]: bones whose scale != 1 in any frame, and whether a bone with that name exists in the other skeleton
    var a = CharacterAssets.Load(args[1]);
    var o = args.Length > 3 ? CharacterAssets.Load(args[3]) : null;
    var c = a.LoadAnimation(a.FindAnimation(args[2]));
    for (int b = 0; b < a.Skeleton.BoneCount; b++)
    {
        float mn = float.MaxValue, mx = float.MinValue;
        foreach (var fr in c.Frames) { var s = fr[b].Scale; mn = MathF.Min(mn, MathF.Min(s.X, MathF.Min(s.Y, s.Z))); mx = MathF.Max(mx, MathF.Max(s.X, MathF.Max(s.Y, s.Z))); }
        var rs = a.Skeleton.ReferencePose[b].Scale;
        if (MathF.Abs(mn - 1) > 1e-3f || MathF.Abs(mx - 1) > 1e-3f || MathF.Abs(rs.X - 1) > 1e-3f)
            Console.WriteLine($"{b,3} {a.Skeleton.BoneNames[b],-28} anim[{mn:0.####}..{mx:0.####}] ref={rs.X:0.####} animated={c.AnimatedBones[b]} inOther={(o == null ? "?" : (o.Skeleton.IndexOf(a.Skeleton.BoneNames[b]) >= 0).ToString())}");
    }
}
if (args.Length >= 5 && args[0] == "rscale")
{
    // rscale <srcAnibnd> <dstAnibnd> <anim> <base>: retarget, then compare each bone's scale with the base animation
    var p = new RetargetProject();
    p.LoadSource(args[1]); p.LoadTarget(args[2]);
    p.Sequence.Add(new SequenceItem { Animation = args[3] });
    p.BaseAnimation = args[4];
    var r = p.BuildFinal();
    var b = p.GetTargetClip(args[4]);
    int bad = 0;
    for (int i = 0; i < r.Skeleton.BoneCount; i++)
    {
        var bs = b.Frames[0][i].Scale; var rs = r.Frames[0][i].Scale;
        var e = p.BoneMap[r.Skeleton.BoneNames[i]];
        if ((bs - rs).Length() > 1e-4f || MathF.Abs(bs.X - 1) > 1e-3f)
        { Console.WriteLine($"{r.Skeleton.BoneNames[i],-28} base={bs.X:0.####} out={rs.X:0.####} src={e?.SourceBone ?? "-"} match={e?.Match}"); if ((bs - rs).Length() > 1e-4f) bad++; }
    }
    Console.WriteLine($"mismatched: {bad}");
}
if (args.Length >= 2 && args[0] == "mat")
{
    // mat <chrbnd> [texbnd]: FLVER materials' texture paths, and TPF texture names/formats
    OodleLocator.EnsureLoaded(Path.GetDirectoryName(Path.GetFullPath(args[1])));
    var bnd = SoulsFormats.BND4.Read(args[1]);
    var fl = SoulsFormats.FLVER2.Read(bnd.Files.First(f => f.Name.EndsWith(".flver")).Bytes);
    foreach (var m in fl.Materials.Take(6))
    {
        Console.WriteLine($"{m.Name}  mtd={m.MTD}");
        foreach (var t in m.Textures) Console.WriteLine($"    {t.ParamName,-28} {t.Path}");
    }
    Console.WriteLine($"materials {fl.Materials.Count}, meshes {fl.Meshes.Count}");
    if (args.Length >= 3)
    {
        var tb = SoulsFormats.BND4.Read(args[2]);
        var tpf = SoulsFormats.TPF.Read(tb.Files.First(f => f.Name.EndsWith(".tpf")).Bytes);
        foreach (var t in tpf.Textures.Take(30)) Console.WriteLine($"  tex {t.Name,-30} fmt={t.Format} {t.Bytes.Length} dxgi={new SoulsFormats.DDS(t.Bytes).GetDXGIFormat()} {new SoulsFormats.DDS(t.Bytes).dwWidth}x{new SoulsFormats.DDS(t.Bytes).dwHeight}");
        Console.WriteLine($"textures {tpf.Textures.Count}");
    }
}
if (args.Length >= 3 && args[0] == "mtd")
{
    // mtd <mtdbnd> <name...>: texture slots of materials
    OodleLocator.EnsureLoaded(Path.GetDirectoryName(Path.GetFullPath(args[1])));
    var bnd = SoulsFormats.BND4.Read(args[1]);
    foreach (var n in args.Skip(2))
    {
        var f = bnd.Files.FirstOrDefault(f => Path.GetFileName(f.Name).Equals(n, StringComparison.OrdinalIgnoreCase));
        if (f == null) { Console.WriteLine("missing " + n); continue; }
        var m = SoulsFormats.MTD.Read(f.Bytes);
        Console.WriteLine($"{n} shader={m.ShaderPath}");
        foreach (var pr in m.Params.Where(pr => pr.Name.Contains("Alpha") || pr.Name.Contains("Blend") || pr.Name.Contains("Light"))) Console.WriteLine($"   param {pr.Name} = {(pr.Value is Array a ? string.Join(",", a.Cast<object>()) : pr.Value)}");
        foreach (var t in m.Textures) Console.WriteLine($"   {t.Type,-30} uv={t.UVNumber} {t.Path}");
    }
}
if (args.Length >= 2 && args[0] == "tex")
{
    // tex <anibnd|chrbnd>: load character + model with textures, report what was found
    var sw = System.Diagnostics.Stopwatch.StartNew();
    var a = CharacterAssets.Load(args[1]);
    Console.WriteLine($"{a.Name}: model={a.ModelPath ?? "(none) " + a.ModelError}");
    if (a.FlverBytes == null) return;
    var m = FlverModel.Load(a.FlverBytes, a.Skeleton, a.ModelPath, a.Name, true);
    foreach (var w in m.Warnings) Console.WriteLine("  warn: " + w);
    for (int i = 0; i < m.Materials.Count; i++)
    {
        var pm = m.Materials[i];
        var t = pm.Albedo != null ? m.Textures.GetValueOrDefault(pm.Albedo) : null;
        Console.WriteLine($"  {i,2} {pm.Mtd,-34} albedo={pm.Albedo ?? "-",-28} {(t != null ? $"{t.Format} {t.Width}x{t.Height} mips={t.Mips.Count}" : "MISSING")} aref={pm.AlphaRef:0.##}");
    }
    Console.WriteLine($"{m.Textures.Count} textures, {sw.ElapsedMilliseconds} ms");
}
if (args.Length >= 4 && args[0] == "rm")
{
    // rm skel comp anim [step] [bones]: root motion samples + model-space position / yaw of root-chain bones
    var s = Skeleton.Load(args[1], args[2]); var c = AnimationClip.Load(args[3], s, args[2]);
    int step = args.Length > 4 ? int.Parse(args[4]) : 10;
    var names = (args.Length > 5 ? args[5] : "Master,Root,Pelvis").Split(',');
    Console.WriteLine($"{c.FrameCount}f @{c.FramesPerSecond:0.#}fps, rm samples {c.RootMotion.Samples.Length}, up={c.RootMotion.Up} fwd={c.RootMotion.Forward}");
    Console.WriteLine("root bones: " + string.Join(",", Enumerable.Range(0, s.BoneCount).Where(b => s.ParentIndices[b] < 0).Select(b => s.BoneNames[b])));
    static float Yaw(System.Numerics.Quaternion q) { var f = System.Numerics.Vector3.Transform(System.Numerics.Vector3.UnitZ, q); return MathF.Atan2(f.X, f.Z) * 180 / MathF.PI; }
    for (int f = 0; f < c.FrameCount; f += step)
    {
        var rm = c.SampleRootMotion(f);
        var (w, p) = s.ToModelSpaceRT(c.Frames[f]);
        var line = $"f{f,4} rm=({rm.X,6:0.00},{rm.Y,5:0.00},{rm.Z,6:0.00}) yaw={rm.W * 180 / MathF.PI,7:0.0}";
        foreach (var n in names) { int b = s.IndexOf(n); if (b >= 0) line += $" | {n} p=({p[b].X,5:0.00},{p[b].Y,5:0.00},{p[b].Z,5:0.00}) yaw={Yaw(w[b]),6:0.0}"; }
        Console.WriteLine(line);
    }
}
if (args.Length >= 3 && args[0] == "rmb")
{
    // rmb <anibnd> <anim> [step] [bones]
    var a = CharacterAssets.Load(args[1]); var s = a.Skeleton; var c = a.LoadAnimation(a.FindAnimation(args[2]));
    int step = args.Length > 3 ? int.Parse(args[3]) : 10;
    var names = (args.Length > 4 ? args[4] : "Master,Pelvis").Split(',');
    Console.WriteLine($"{c.FrameCount}f @{c.FramesPerSecond:0.#}fps dur {c.Duration:0.###}, rm samples {c.RootMotion.Samples.Length}");
    static float Yaw(System.Numerics.Quaternion q) { var f = System.Numerics.Vector3.Transform(System.Numerics.Vector3.UnitZ, q); return MathF.Atan2(f.X, f.Z) * 180 / MathF.PI; }
    for (int f = 0; f < c.FrameCount; f += step)
    {
        var rm = c.SampleRootMotion(f);
        var (w, p) = s.ToModelSpaceRT(c.Frames[f]);
        var line = $"f{f,4} rm=({rm.X,6:0.00},{rm.Y,5:0.00},{rm.Z,6:0.00}) yaw={rm.W * 180 / MathF.PI,7:0.0}";
        foreach (var n in names) { int b = s.IndexOf(n); if (b >= 0) line += $" | {n} p=({p[b].X,5:0.00},{p[b].Y,5:0.00},{p[b].Z,5:0.00}) yaw={Yaw(w[b]),6:0.0}"; }
        Console.WriteLine(line);
    }
}
if (args.Length >= 4 && args[0] == "yaw")
{
    // yaw skel comp anim [bone]: unwrapped yaw curve of a bone (degrees) + its swing (non-yaw part)
    var s = Skeleton.Load(args[1], args[2]); var c = AnimationClip.Load(args[3], s, args[2]);
    var bone = args.Length > 4 ? args[4] : "Master";
    var y = ClipProcessor.BoneYawCurve(c, bone);
    int b = s.IndexOf(bone);
    for (int f = 0; f < c.FrameCount; f += Math.Max(1, c.FrameCount / 40))
    {
        var q = c.Frames[f][b].Rotation;
        Console.WriteLine($"f{f,4} yaw={y[f] * 180 / MathF.PI,8:0.0}  q=({q.X:0.000},{q.Y:0.000},{q.Z:0.000},{q.W:0.000})");
    }
}
if (args.Length >= 2 && args[0] == "decodeall")
{
    // decodeall <anibnd>...: loads each character and decodes every animation; prints failures grouped by message
    foreach (var path in args.Skip(1))
    {
        try
        {
            var chr = CharacterAssets.Load(path);
            var errors = new Dictionary<string, List<string>>();
            int ok = 0;
            foreach (var a in chr.Animations)
            {
                try { var c = chr.LoadAnimation(a); if (c.FrameCount == 0) throw new InvalidDataException("0 frames"); ok++; }
                catch (Exception ex) { var m = ex.GetType().Name + ": " + ex.Message; if (!errors.TryGetValue(m, out var l)) errors[m] = l = new(); l.Add(a.Name); }
            }
            Console.WriteLine($"{Path.GetFileName(path)}: {chr.Skeleton.BoneCount} bones, {ok}/{chr.Animations.Count} decoded, model {(chr.ModelError ?? "ok")}");
            foreach (var (m, l) in errors) Console.WriteLine($"   {l.Count} × {m} (e.g. {string.Join(", ", l.Take(3))})");
        }
        catch (Exception ex) { Console.WriteLine($"{Path.GetFileName(path)}: LOAD FAILED {ex.GetType().Name}: {ex.Message}"); }
    }
}

if (args.Length >= 2 && args[0] == "pack")
{
    // pack <skeleton.hkx> [anim.hkx]: reads Havok packfiles (DS3) and prints what was decoded
    var sk = AutoRetargetter.Core.Havok.Packfile.Read(File.ReadAllBytes(args[1]));
    Console.WriteLine($"{sk.Version}, classes: {string.Join(", ", sk.Classes.Distinct())}");
    var skel = sk.ReadSkeleton(args[1]);
    Console.WriteLine($"skeleton '{skel.Name}': {skel.BoneCount} bones: {string.Join(" ", skel.BoneNames.Take(30))}");
    var (_, pos) = skel.ToModelSpaceRT(skel.ReferencePose);
    foreach (var n in new[] { "Master", "Pelvis", "Head", "R_Hand", "L_Foot" })
        if (skel.IndexOf(n) is int i && i >= 0) Console.WriteLine($"  {n} parent {skel.ParentIndices[i]} model pos {pos[i]}");
    if (args.Length >= 3)
    {
        var an = AutoRetargetter.Core.Havok.Packfile.Read(File.ReadAllBytes(args[2]));
        Console.WriteLine($"anim classes: {string.Join(", ", an.Classes.Distinct())}");
        var clip = an.ReadAnimation(skel);
        Console.WriteLine($"{clip.FrameCount} frames @ {clip.FramesPerSecond:0.#} fps, {clip.AnimatedBones.Count(x => x)} tracks, root motion {clip.RootMotion.Samples.Length} samples, end {(clip.RootMotion.IsEmpty ? default : clip.RootMotion.Samples[^1])}");
        // Smoothness: worst rotation step between frames, and quaternion norms before normalization are not kept; check deltas.
        double worst = 0; string wb = "";
        for (int f = 1; f < clip.FrameCount; f++)
            for (int b = 0; b < skel.BoneCount; b++)
            {
                double a = 2 * Math.Acos(Math.Min(1, Math.Abs(System.Numerics.Quaternion.Dot(clip.Frames[f][b].Rotation, clip.Frames[f - 1][b].Rotation)))) * 180 / Math.PI;
                if (a > worst) { worst = a; wb = $"{skel.BoneNames[b]} @{f}"; }
            }
        Console.WriteLine($"worst per-frame rotation step {worst:0.0}° ({wb})");
        foreach (var bn in new[] { "R_UpperArm", "Root", "Spine" })
        {
            int bi = skel.IndexOf(bn);
            if (bi < 0) continue;
            Console.WriteLine($"{bn} steps: " + string.Join(" ", Enumerable.Range(1, clip.FrameCount - 1).Select(f =>
                (2 * Math.Acos(Math.Min(1, Math.Abs(System.Numerics.Quaternion.Dot(clip.Frames[f][bi].Rotation, clip.Frames[f - 1][bi].Rotation)))) * 180 / Math.PI).ToString("0"))));
            Console.WriteLine($"{bn} translation f0 {clip.Frames[0][bi].Translation} f50 {clip.Frames[Math.Min(50, clip.FrameCount - 1)][bi].Translation}");
        }
        int pel = skel.IndexOf("Pelvis");
        if (pel >= 0) Console.WriteLine($"Pelvis t frame0 {clip.Frames[0][pel].Translation}, last {clip.Frames[^1][pel].Translation}");
    }
}

if (args.Length >= 3 && args[0] == "bndextract")
{
    // bndextract <bnd(.dcx)> <outDir> [nameFilter]: writes the files of a BND4 (DCX handled by SoulsFormats)
    OodleLocator.EnsureLoaded(Path.GetDirectoryName(Path.GetFullPath(args[1])));
    var bnd = SoulsFormats.BND4.Read(args[1]);
    Directory.CreateDirectory(args[2]);
    int n = 0;
    foreach (var f in bnd.Files)
    {
        var name = Path.GetFileName(f.Name.Replace('\\', '/'));
        if (args.Length >= 4 && !name.Contains(args[3], StringComparison.OrdinalIgnoreCase)) continue;
        if (n++ < 40) Console.WriteLine($"{f.ID,8} {f.Bytes.Length,10} {f.Name}");
        File.WriteAllBytes(Path.Combine(args[2], name), f.Bytes);
    }
    Console.WriteLine($"{n} of {bnd.Files.Count} files written");
}

if (args.Length >= 7 && args[0] == "bonescale")
{
    // bonescale <srcAnibnd> <dstAnibnd> <anim> <base> <bone> <scale>: the bone's scale per frame before / after
    var p = new RetargetProject();
    p.LoadSource(args[1]); p.LoadTarget(args[2]);
    p.BaseAnimation = args[4];
    p.Sequence.Add(new SequenceItem { Animation = args[3] });
    var before = p.BuildFinal();
    p.BoneMap[args[5]].Scale = float.Parse(args[6], System.Globalization.CultureInfo.InvariantCulture);
    var after = p.BuildFinal();
    int b = after.Skeleton.IndexOf(args[5]);
    Console.WriteLine($"same skeleton {p.SameSkeleton}; {args[5]} scale X per frame (before → after):");
    Console.WriteLine(string.Join(" ", Enumerable.Range(0, after.FrameCount).Where(f => f % Math.Max(1, after.FrameCount / 12) == 0)
        .Select(f => $"{before.Frames[f][b].Scale.X:0.###}→{after.Frames[f][b].Scale.X:0.###}")));
}

if (args.Length >= 6 && args[0] == "basebones")
{
    // basebones <srcAnibnd> <dstAnibnd> <anim> <ownBase> <boneSubstring>: bones whose name contains the text follow
    // <ownBase> (first frame); prints how far they and the other bones are from the source / that base.
    var p = new RetargetProject();
    p.LoadSource(args[1]); p.LoadTarget(args[2]);
    p.BaseAnimation = args[4];
    p.Sequence.Add(new SequenceItem { Animation = args[3] });
    var sel = p.BoneMap.Entries.Where(e => e.TargetBone.Contains(args[5])).ToList();
    Console.WriteLine($"same skeleton: {p.SameSkeleton}; Base bones from auto-map: {p.BoneMap.Entries.Count(e => e.Rotation == RotationMode.Base)}; selected {sel.Count}: {string.Join(" ", sel.Select(e => e.TargetBone))}");
    foreach (var e in sel) { e.Rotation = RotationMode.Base; e.BaseAnimation = args[4]; e.BaseMode = BasePoseMode.FirstFrame; }
    var clip = p.BuildFinal();
    var src = p.GetSourceClip(args[3]); var bas = p.GetTargetClip(args[4]);
    double selErr = 0, otherErr = 0;
    for (int f = 0; f < Math.Min(clip.FrameCount, src.FrameCount); f++)
        for (int b = 0; b < clip.Skeleton.BoneCount; b++)
        {
            bool isSel = sel.Any(e => e.TargetBone == clip.Skeleton.BoneNames[b]);
            var want = isSel ? bas.Frames[0][b].Rotation : src.Frames[f][src.Skeleton.IndexOf(clip.Skeleton.BoneNames[b])].Rotation;
            double a = 2 * Math.Acos(Math.Min(1, Math.Abs(System.Numerics.Quaternion.Dot(clip.Frames[f][b].Rotation, want)))) * 180 / Math.PI;
            if (isSel) selErr = Math.Max(selErr, a); else otherErr = Math.Max(otherErr, a);
        }
    Console.WriteLine($"{clip.FrameCount} frames: selected bones vs base {selErr:0.000}°, other bones vs source {otherErr:0.000}°");
}

if (args.Length >= 2 && args[0] == "rmframes")
{
    // rmframes <anibnd>: animations whose file has no hkaDefaultAnimatedReferenceFrame (no place for root motion)
    var chr = CharacterAssets.Load(args[1]);
    var missing = chr.Animations.Where(a => !RetargetProject.HasRootMotionFrame(chr, a)).Select(a => a.Name).ToList();
    Console.WriteLine($"{missing.Count}/{chr.Animations.Count} without a reference frame: {string.Join(", ", missing.Take(40))}");
}

if (args.Length >= 6 && args[0] == "export")
{
    // export <srcAnibnd> <dstAnibnd> <anim> <base> <out.hkx> [--follow]
    var p = new RetargetProject();
    p.LoadSource(args[1]); p.LoadTarget(args[2]);
    p.Sequence.Add(new SequenceItem { Animation = args[3] });
    p.BaseAnimation = args[4];
    p.Export.FollowRotation = args.Contains("--follow");
    var r = p.ExportTo(args[5]);
    var fin = p.BuildFinal();
    Console.WriteLine($"{args[5]}: {r.Frames} frames, {r.Tracks} tracks, follow={p.Export.FollowRotation}, end yaw {fin.RootMotion.Samples[^1].W * 180 / MathF.PI:0.0}°");
    // Read the file back (with the template's compendium) and compare with what was written.
    var tmpl = p.Target.FindAnimation(p.BaseAnimation);
    var back = AnimationClip.Load(args[5], p.Target.Skeleton, p.Target.CompendiumPathFor(tmpl));
    double worst = 0, worstPos = 0;
    for (int f = 0; f < Math.Min(back.FrameCount, fin.FrameCount); f++)
        for (int b = 0; b < fin.Skeleton.BoneCount; b++)
        {
            var q1 = fin.Frames[f][b].Rotation; var q2 = back.Frames[f][b].Rotation;
            worst = Math.Max(worst, 2 * Math.Acos(Math.Min(1, Math.Abs(System.Numerics.Quaternion.Dot(q1, q2)))) * 180 / Math.PI);
            worstPos = Math.Max(worstPos, (fin.Frames[f][b].Translation - back.Frames[f][b].Translation).Length());
        }
    Console.WriteLine($"read back: {back.FrameCount} frames @ {back.FramesPerSecond:0.#} fps, worst rotation {worst:0.000}°, worst translation {worstPos:0.0000} m");
    foreach (var w in r.Warnings) Console.WriteLine($"warning: {w}");
    double worstRm = 0;
    for (int f = 0; f < fin.FrameCount; f++)
        worstRm = Math.Max(worstRm, (fin.SampleRootMotion(f) - back.SampleRootMotion(f)).Length());
    Console.WriteLine($"root motion: written end {fin.SampleRootMotion(fin.FrameCount - 1)}, read back end {back.SampleRootMotion(back.FrameCount - 1)}, worst diff {worstRm:0.0000}");
}
// bones <anibnd|folder> <regex> [anim] [frame]: matching bones with parent chain, model-space position (ref pose or an animation frame) and scale.
if (args.Length >= 3 && args[0] == "bones")
{
    OodleLocator.EnsureLoaded(Path.GetDirectoryName(Path.GetFullPath(args[1])));
    var chr = CharacterAssets.Load(args[1]);
    var s = chr.Skeleton;
    var rx = new System.Text.RegularExpressions.Regex(args[2], System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    BoneTransform[] pose = s.ReferencePose;
    if (args.Length >= 4)
    {
        var anim = chr.FindAnimation(args[3]) ?? throw new ArgumentException($"{args[3]} is not in this character's animations.");
        var clip = chr.LoadAnimation(anim);
        pose = clip.SamplePose(args.Length >= 5 ? float.Parse(args[4]) : 0);
        Console.WriteLine($"{args[3]} frame {(args.Length >= 5 ? args[4] : "0")} of {clip.FrameCount}");
    }
    var (_, mp) = s.ToModelSpaceRT(pose);
    for (int i = 0; i < s.BoneCount; i++)
    {
        if (!rx.IsMatch(s.BoneNames[i])) continue;
        var chain = new List<string>();
        for (int p = s.ParentIndices[i]; p >= 0 && chain.Count < 6; p = s.ParentIndices[p]) chain.Add(s.BoneNames[p]);
        var sc = pose[i].Scale;
        Console.WriteLine($"{i,3} {s.BoneNames[i],-22} pos=({mp[i].X:0.000},{mp[i].Y:0.000},{mp[i].Z:0.000}) local=({pose[i].Translation.X:0.000},{pose[i].Translation.Y:0.000},{pose[i].Translation.Z:0.000}) scale={sc.X:0.###} ← {string.Join(" ← ", chain)}");
    }
}
// grip <source> <target> <anim> [size mode]: retarget, then compare where the left hand sits on the weapon with the source.
if (args.Length >= 4 && args[0] == "grip")
{
    OodleLocator.EnsureLoaded(Path.GetDirectoryName(Path.GetFullPath(args[1])));
    var p = new RetargetProject();
    p.LoadSource(args[1]);
    p.LoadTarget(args[2]);
    p.BaseAnimation = "a000_003000";
    if (args.Length > 4) p.Retarget.WeaponSize = Enum.Parse<WeaponSizeMode>(args[4]);
    p.Sequence.Add(new SequenceItem { Animation = args[3] });
    var (sl, tl) = p.WeaponLengths(0);
    Console.WriteLine($"weapon lengths source {sl:0.000} target {tl:0.000} → scale {p.WeaponScale(0):0.000}");
    var src = p.BuildSourceClip();
    foreach (bool grip in new[] { false, true })
    {
        p.Retarget.LeftHandGrip = grip;
        var clip = p.BuildRetargetedRaw();
        var (ss, ts) = (src.Skeleton, clip.Skeleton);
        int sL = ss.IndexOf("L_Hand"), sK = ss.IndexOf("R_Katana"), tL = ts.IndexOf("L_Hand"), tK = ts.IndexOf("R_Katana");
        var sb = new System.Text.StringBuilder(grip ? "IK on : " : "IK off: ");
        for (int f = 0; f < clip.FrameCount; f += 6)
        {
            var (sr, sp) = ss.ToModelSpaceRT(src.Frames[f]);
            var (tr, tp) = ts.ToModelSpaceRT(clip.Frames[f]);
            var a = System.Numerics.Vector3.Transform(sp[sL] - sp[sK], System.Numerics.Quaternion.Inverse(sr[sK]));
            var b = System.Numerics.Vector3.Transform(tp[tL] - tp[tK], System.Numerics.Quaternion.Inverse(tr[tK]));
            float radial = MathF.Sqrt(a.Y * a.Y + a.Z * a.Z);
            sb.Append($"{f}:{(radial < 0.2f ? "*" : "")}{(a - b).Length():0.00} ");
        }
        Console.WriteLine(sb);
        Console.WriteLine($"  katana scale frame 0: {clip.Frames[0][tK].Scale.X:0.000}");
    }
}
// blade <anibnd> [bone]: length of the mesh skinned to the weapon bone.
if (args.Length >= 2 && args[0] == "blade")
{
    OodleLocator.EnsureLoaded(Path.GetDirectoryName(Path.GetFullPath(args[1])));
    var chr = CharacterAssets.Load(args[1]);
    string bone = args.Length > 2 ? args[2] : WeaponFit.DefaultWeaponBone;
    Console.WriteLine($"{chr.Name} {bone}: {WeaponFit.MeshLength(chr, bone)?.ToString("0.000") ?? "no mesh"} (model {chr.ModelPath ?? chr.ModelError})");
}
// hands <anibnd> <anim>: left hand ↔ right hand / katana distance per frame (two-hand grip detection).
if (args.Length >= 3 && args[0] == "hands")
{
    OodleLocator.EnsureLoaded(Path.GetDirectoryName(Path.GetFullPath(args[1])));
    var chr = CharacterAssets.Load(args[1]);
    var clip = chr.LoadAnimation(chr.FindAnimation(args[2]) ?? throw new ArgumentException(args[2] + " not found"));
    var sk = chr.Skeleton;
    int l = sk.IndexOf("L_Hand"), r = sk.IndexOf("R_Hand"), k = sk.IndexOf("R_Katana");
    var sb = new System.Text.StringBuilder();
    for (int f = 0; f < clip.FrameCount; f += 2)
    {
        var (rot, pos) = sk.ToModelSpaceRT(clip.Frames[f]);
        var inK = System.Numerics.Vector3.Transform(pos[l] - pos[k], System.Numerics.Quaternion.Inverse(rot[k]));
        sb.Append($"{f}:{(pos[l] - pos[r]).Length():0.00}/{inK.X:0.00},{inK.Y:0.00},{inK.Z:0.00}  ");
    }
    Console.WriteLine(sb);
}
// grips <anibnd> [max]: animations where the left hand holds the katana handle (left wrist close to the handle axis).
if (args.Length >= 2 && args[0] == "grips")
{
    OodleLocator.EnsureLoaded(Path.GetDirectoryName(Path.GetFullPath(args[1])));
    var chr = CharacterAssets.Load(args[1]);
    var sk = chr.Skeleton;
    int l = sk.IndexOf("L_Hand"), k = sk.IndexOf("R_Katana");
    int max = args.Length > 2 ? int.Parse(args[2]) : 400, shown = 0;
    foreach (var a in chr.Animations.Take(max))
    {
        AnimationClip clip;
        try { clip = chr.LoadAnimation(a); } catch { continue; }
        int n = 0; float best = 9;
        for (int f = 0; f < clip.FrameCount; f++)
        {
            var (rot, pos) = sk.ToModelSpaceRT(clip.Frames[f]);
            var p = System.Numerics.Vector3.Transform(pos[l] - pos[k], System.Numerics.Quaternion.Inverse(rot[k]));
            float radial = MathF.Sqrt(p.Y * p.Y + p.Z * p.Z);
            if (p.X > -0.6f && p.X < 0.2f) { best = Math.Min(best, radial); if (radial < 0.15f) n++; }
        }
        if (n > 0 && shown++ < 25) Console.WriteLine($"{a.Name}: {n}/{clip.FrameCount} frames, closest {best:0.000}");
    }
}
// scaletrack <anibnd> <regex> [anim…]: frames where the scale of matching bones changes (weapon draw / sheathe = show / hide).
if (args.Length >= 3 && args[0] == "scaletrack")
{
    OodleLocator.EnsureLoaded(Path.GetDirectoryName(Path.GetFullPath(args[1])));
    var chr = CharacterAssets.Load(args[1]);
    var rx = new System.Text.RegularExpressions.Regex(args[2]);
    var bones = Enumerable.Range(0, chr.Skeleton.BoneCount).Where(b => rx.IsMatch(chr.Skeleton.BoneNames[b])).ToList();
    var anims = args.Length > 3 ? args.Skip(3).Select(a => chr.FindAnimation(a)).Where(a => a != null) : chr.Animations;
    foreach (var a in anims)
    {
        AnimationClip clip;
        try { clip = chr.LoadAnimation(a); } catch { continue; }
        var sb = new System.Text.StringBuilder();
        foreach (int b in bones)
        {
            float prev = float.NaN;
            var parts = new List<string>();
            for (int f = 0; f < clip.FrameCount; f++)
            {
                float s = clip.Frames[f][b].Scale.X;
                if (float.IsNaN(prev) || MathF.Abs(s - prev) > 1e-4f * MathF.Max(1, MathF.Abs(prev))) parts.Add($"{f}:{s:0.####}");
                prev = s;
            }
            if (parts.Count > 1 || args.Length > 3) sb.Append($"  {chr.Skeleton.BoneNames[b]} {string.Join(" ", parts)}\n");
        }
        if (sb.Length > 0) Console.Write($"{a.Name} ({clip.FrameCount})\n{sb}");
    }
}
// drawn <source> <target> <anim>: weapon / sheathed-weapon visibility of the retargeted clip against the source.
if (args.Length >= 4 && args[0] == "drawn")
{
    OodleLocator.EnsureLoaded(Path.GetDirectoryName(Path.GetFullPath(args[1])));
    var p = new RetargetProject();
    p.LoadSource(args[1]);
    p.LoadTarget(args[2]);
    p.BaseAnimation = "a000_003000";
    p.Sequence.Add(new SequenceItem { Animation = args[3] });
    var src = p.BuildSourceClip();
    var clip = p.BuildRetargetedRaw();
    string Track(AnimationClip c, int b)
    {
        if (b < 0) return "-";
        float prev = float.NaN; var parts = new List<string>();
        for (int f = 0; f < c.FrameCount; f++) { float s = c.Frames[f][b].Scale.X; if (float.IsNaN(prev) || MathF.Abs(s - prev) > 1e-4f) parts.Add($"{f}:{s:0.###}"); prev = s; }
        return string.Join(" ", parts);
    }
    var w = p.Retarget.WeaponBone;
    Console.WriteLine($"source {w}: {Track(src, src.Skeleton.IndexOf(w))}");
    foreach (int b in WeaponFit.StorageBones(src.Skeleton, w)) Console.WriteLine($"source {src.Skeleton.BoneNames[b]}: {Track(src, b)}");
    Console.WriteLine($"target {w}: {Track(clip, clip.Skeleton.IndexOf(w))}");
    foreach (int b in WeaponFit.StorageBones(clip.Skeleton, w)) Console.WriteLine($"target {clip.Skeleton.BoneNames[b]}: {Track(clip, b)}");
}
// tae <anibnd>: TAE files (categories) in an anibnd: id, animation count and the first animation ids / names / imports.
if (args.Length >= 2 && args[0] == "tae")
{
    OodleLocator.EnsureLoaded(Path.GetDirectoryName(Path.GetFullPath(args[1])));
    var bnd = SoulsFormats.BND4.Read(args[1]);
    foreach (var f in bnd.Files.Where(f => f.Name.EndsWith(".tae", StringComparison.OrdinalIgnoreCase)))
    {
        try
        {
            var tae = SoulsFormats.TAE.Read(f.Bytes);
            var first = tae.Animations.Take(4).Select(a =>
            {
                string imp = a.MiniHeader switch
                {
                    SoulsFormats.TAE.Animation.AnimMiniHeader.ImportOtherAnim io => $" imp→{io.ImportFromAnimID}",
                    SoulsFormats.TAE.Animation.AnimMiniHeader.Standard st when st.ImportsHKX => $" hkx→{st.ImportHKXSourceAnimID}",
                    _ => "",
                };
                return $"{a.ID}'{a.AnimFileName}'{imp}";
            });
            Console.WriteLine($"{Path.GetFileName(f.Name),-10} id={tae.ID} fmt={tae.Format} anims={tae.Animations.Count}  {string.Join("  ", first)}");
        }
        catch (Exception ex) { Console.WriteLine($"{Path.GetFileName(f.Name)}: {ex.GetType().Name} {ex.Message}"); }
    }
}
// cats <anibnd> [perCategory]: TAE categories with counts, decoding the first animation(s) of each.
if (args.Length >= 2 && args[0] == "cats")
{
    var chr = CharacterAssets.Load(args[1]);
    int per = args.Length > 2 ? int.Parse(args[2]) : 1, bad = 0;
    foreach (var (cat, count) in chr.Categories)
    {
        var sample = chr.Animations.Where(a => a.Category == cat).Take(per).ToList();
        var msgs = sample.Select(a =>
        {
            try
            {
                var c = chr.LoadAnimation(a);
                bool finite = c.Frames.All(f => f.All(t => float.IsFinite(t.Translation.X) && float.IsFinite(t.Rotation.W)));
                if (!finite) bad++;
                return $"{a.Name} {c.FrameCount}f{(finite ? "" : " NaN!")}";
            }
            catch (Exception ex) { bad++; return $"{a.Name} FAIL {ex.GetType().Name}: {ex.Message}"; }
        });
        Console.WriteLine($"{cat,-6} {count,5}  [{sample.FirstOrDefault()?.Package ?? "main"}] {string.Join("; ", msgs)}");
    }
    Console.WriteLine($"{chr.Animations.Count} animations, {chr.Categories.Count} categories, {bad} failed");
}
// tracks <anibnd> <anim>: which bones the animation animates (the rest stay at the reference pose).
if (args.Length >= 3 && args[0] == "tracks")
{
    var chr = CharacterAssets.Load(args[1]);
    var clip = chr.LoadAnimation(chr.FindAnimation(args[2]) ?? throw new ArgumentException(args[2] + " not found"));
    var sk = chr.Skeleton;
    var on = Enumerable.Range(0, sk.BoneCount).Where(b => clip.AnimatedBones[b]).ToList();
    Console.WriteLine($"{args[2]}: {clip.FrameCount} frames, {on.Count}/{sk.BoneCount} bones animated");
    Console.WriteLine("animated: " + string.Join(" ", on.Select(b => sk.BoneNames[b])));
    // Bones that never move from the reference pose although animated.
    var still = on.Where(b => clip.Frames.All(f => MathF.Abs(System.Numerics.Quaternion.Dot(f[b].Rotation, sk.ReferencePose[b].Rotation)) > 0.99999f)).Select(b => sk.BoneNames[b]);
    Console.WriteLine("animated but at reference rotation: " + string.Join(" ", still));
}
// hkdump <anibnd> <anim>: the Havok object tree of an animation inside a character (with its compendium).
if (args.Length >= 3 && args[0] == "hkdump")
{
    var chr = CharacterAssets.Load(args[1]);
    var a = chr.FindAnimation(args[2]) ?? throw new ArgumentException(args[2] + " not found");
    AutoRetargetter.Core.Havok.HkDump.Write(AutoRetargetter.Core.Havok.HkFile.Load(a.ReadBytes(), a.Compendium ?? chr.CompendiumBytes), Console.Out, 4);
}
// dirdiff <source> <target> <anim> <base> [frame]: for mapped bone → mapped child pairs, the angle between the source's
// and the retargeted target's bone direction in model space (0 = same pose), plus the reference-pose angle.
if (args.Length >= 5 && args[0] == "dirdiff")
{
    var p = new RetargetProject();
    p.LoadSource(args[1]); p.LoadTarget(args[2]);
    p.BaseAnimation = args[4];
    p.Sequence.Add(new SequenceItem { Animation = args[3] });
    var src = p.BuildSourceClip();
    var dst = p.BuildRetargetedRaw();
    var ss = src.Skeleton; var ts = dst.Skeleton;
    var srcIdx = p.BoneMap.Resolve(ss, ts);
    var (_, sRef) = ss.ToModelSpaceRT(ss.ReferencePose);
    var (_, tRef) = ts.ToModelSpaceRT(ts.ReferencePose);
    var pairs = new List<(int t, int c)>();
    for (int c = 0; c < ts.BoneCount; c++)
    {
        int t = ts.ParentIndices[c];
        if (t >= 0 && srcIdx[t] >= 0 && srcIdx[c] >= 0 && (tRef[c] - tRef[t]).Length() > 0.03f) pairs.Add((t, c));
    }
    float Ang(System.Numerics.Vector3 a, System.Numerics.Vector3 b) =>
        a.Length() < 1e-5f || b.Length() < 1e-5f ? 0 : MathF.Acos(Math.Clamp(System.Numerics.Vector3.Dot(System.Numerics.Vector3.Normalize(a), System.Numerics.Vector3.Normalize(b)), -1, 1)) * 180 / MathF.PI;
    var frames = args.Length > 5 ? new[] { int.Parse(args[5]) } : Enumerable.Range(0, dst.FrameCount).ToArray();
    var rows = pairs.Select(pc =>
    {
        int st = srcIdx[pc.t], sc = srcIdx[pc.c];
        float refA = Ang(sRef[sc] - sRef[st], tRef[pc.c] - tRef[pc.t]);
        float sum = 0, max = 0;
        foreach (int f in frames)
        {
            var (_, sp) = ss.ToModelSpaceRT(src.Frames[f]);
            var (_, tp) = ts.ToModelSpaceRT(dst.Frames[f]);
            float a = Ang(sp[sc] - sp[st], tp[pc.c] - tp[pc.t]);
            sum += a; max = Math.Max(max, a);
        }
        var e = p.BoneMap[ts.BoneNames[pc.t]];
        return (name: $"{ts.BoneNames[pc.t]}→{ts.BoneNames[pc.c]}", mode: $"{e?.Rotation}/{(src.AnimatedBones[st] ? "anim" : "REF")}", avg: sum / frames.Length, max, refA);
    }).OrderByDescending(r => r.avg).ToList();
    foreach (var r in rows.Take(args.Length > 6 ? int.Parse(args[6]) : 30))
        Console.WriteLine($"{r.name,-34} {r.mode,-14} avg {r.avg,6:0.0}°  max {r.max,6:0.0}°  ref {r.refA,6:0.0}°");
}
// heights <source> <target> <anim> <base>: pelvis height (÷ reference hip height) and lowest toe per frame, source vs target.
if (args.Length >= 5 && args[0] == "heights")
{
    var p = new RetargetProject();
    p.LoadSource(args[1]); p.LoadTarget(args[2]);
    p.BaseAnimation = args[4];
    p.Sequence.Add(new SequenceItem { Animation = args[3] });
    var src = p.BuildSourceClip();
    var dst = p.BuildRetargetedRaw();
    string Row(AnimationClip c, int f)
    {
        var sk = c.Skeleton;
        var (_, pos) = sk.ToModelSpaceRT(c.Frames[f]);
        var (_, rp) = sk.ToModelSpaceRT(sk.ReferencePose);
        int pel = sk.IndexOf("Pelvis");
        float toe = new[] { "L_Toe0", "R_Toe0", "L_Foot", "R_Foot" }.Select(sk.IndexOf).Where(i => i >= 0).Min(i => pos[i].Y);
        int sp = sk.IndexOf("Spine"), nk = sk.IndexOf("Neck");
        return $"pelvis {pos[pel].Y:0.00} ({pos[pel].Y / rp[pel].Y:0.00}×) lowest foot {toe:0.00} spine-pelvis {(pos[sp] - pos[pel]).Length() * 100:0}cm neck {pos[nk].X:0.00},{pos[nk].Y:0.00},{pos[nk].Z:0.00}";
    }
    Console.WriteLine($"height scale {p.GetHeightScale(0) ?? Retargeter.AutoHeightScale(src.Skeleton, dst.Skeleton):0.000}");
    for (int f = 0; f < dst.FrameCount; f += Math.Max(1, dst.FrameCount / 9))
        Console.WriteLine($"{f,4}: source {Row(src, f)}   target {Row(dst, f)}");
}
// mapmodes <source> <target> [mode]: mapping rows (optionally only one rotation mode) with the rest-pose angle between the two bones.
if (args.Length >= 3 && args[0] == "mapmodes")
{
    var ss = CharacterAssets.Load(args[1]).Skeleton; var ts = CharacterAssets.Load(args[2]).Skeleton;
    var map = BoneMapper.AutoMap(ss, ts);
    var (sr, _) = ss.ToModelSpaceRT(ss.ReferencePose); var (tr, _) = ts.ToModelSpaceRT(ts.ReferencePose);
    foreach (var e in map.Entries.Where(e => e.IsMapped && (args.Length < 4 || e.Rotation.ToString() == args[3])))
    {
        var q1 = sr[ss.IndexOf(e.SourceBone)]; var q2 = tr[ts.IndexOf(e.TargetBone)];
        float ang = 2 * MathF.Acos(Math.Min(1, MathF.Abs(System.Numerics.Quaternion.Dot(q1, q2)))) * 180 / MathF.PI;
        Console.WriteLine($"{e.TargetBone,-22} ← {e.SourceBone,-22} {e.Rotation,-10} {e.Translation,-12} {e.Match,-10} rest {ang:0.0}°");
    }
}
