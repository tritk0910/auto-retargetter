using System.Numerics;

namespace AutoRetargetter.Core;

/// <summary>Weapon helpers: blade length measured on the character model.</summary>
public static class WeaponFit
{
    /// <summary>Default weapon bone (the katana every Sekiro sword user holds in the right hand).</summary>
    public const string DefaultWeaponBone = "R_Katana";

    /// <summary>
    /// Length of the mesh skinned (mostly) to <paramref name="bone"/> (pommel to tip for a sword), measured in the
    /// bone's own space (bind pose) along its longest axis. Null when the model has no such vertices.
    /// Vertices of child bones (e.g. a scabbard under the katana) are not counted.
    /// </summary>
    public static float? MeshLength(FlverModel model, Skeleton skeleton, string bone)
    {
        int b = skeleton.IndexOf(bone);
        if (model == null || b < 0) return null;
        var inv = model.InverseBind[b];
        var pts = new List<Vector3>();
        foreach (var m in model.Meshes)
            for (int v = 0; v < m.Positions.Length; v++)
            {
                float w = 0;
                for (int k = 0; k < 4; k++) if (m.BoneIndices[v * 4 + k] == b) w += m.BoneWeights[v * 4 + k];
                if (w < 0.5f) continue;
                pts.Add(Vector3.Transform(m.Positions[v], inv));
            }
        if (pts.Count < 8) return null;
        // Extent along the bone-space axis where the mesh is longest (blade direction); 1st..99th percentile
        // so a stray vertex does not decide the length.
        float Extent(Func<Vector3, float> axis)
        {
            var a = pts.Select(axis).OrderBy(x => x).ToList();
            return a[(int)(a.Count * 0.99f)] - a[(int)(a.Count * 0.01f)];
        }
        return new[] { Extent(p => p.X), Extent(p => p.Y), Extent(p => p.Z) }.Max();
    }

    /// <summary>
    /// Bones holding the SHEATHED copy of the weapon, shown while the weapon bone is hidden (c7110 <c>Sheath_Katana</c>,
    /// c5400 <c>Katana_Storage</c>): names with the weapon's name (without its L_/R_ side) and "Storage" or "Sheath",
    /// not the scabbard ("Saya").
    /// </summary>
    public static int[] StorageBones(Skeleton skeleton, string weaponBone)
    {
        if (string.IsNullOrEmpty(weaponBone)) return Array.Empty<int>();
        string key = weaponBone.Length > 2 && weaponBone[1] == '_' && (weaponBone[0] is 'L' or 'R' or 'l' or 'r') ? weaponBone[2..] : weaponBone;
        return Enumerable.Range(0, skeleton.BoneCount).Where(b =>
        {
            string n = skeleton.BoneNames[b];
            return !n.Equals(weaponBone, StringComparison.OrdinalIgnoreCase)
                && n.Contains(key, StringComparison.OrdinalIgnoreCase)
                && (n.Contains("Storage", StringComparison.OrdinalIgnoreCase) || n.Contains("Sheath", StringComparison.OrdinalIgnoreCase))
                && !n.Contains("Saya", StringComparison.OrdinalIgnoreCase);
        }).ToArray();
    }

    /// <summary>Loads the character's model (no textures) and measures <see cref="MeshLength"/>.</summary>
    public static float? MeshLength(CharacterAssets chr, string bone)
    {
        if (chr?.FlverBytes == null) return null;
        try { return MeshLength(FlverModel.Load(chr.FlverBytes, chr.Skeleton), chr.Skeleton, bone); }
        catch { return null; }
    }

    // ------------------------------------------------------------------ left hand grip

    /// <summary>Left wrist within this distance (m) of the handle axis = holding the handle; zero weight beyond <see cref="GripFar"/>.</summary>
    public const float GripNear = 0.15f, GripFar = 0.25f;
    /// <summary>Frames over which the grip fades in and out (smoothing of the per-frame weight).</summary>
    public const int GripFadeFrames = 3;

    /// <summary>
    /// Two-hand grip: on frames where the SOURCE left hand holds the weapon handle, puts the target's left hand on
    /// the target weapon at the same place relative to the weapon (along the blade scaled by <paramref name="handleScale"/>,
    /// across it, i.e. hand thickness, by <paramref name="bodyScale"/>) with
    /// the same hand orientation, by two-bone IK on the upper arm and forearm (the elbow stays on its side).
    /// Fades in and out over a few frames. Returns the number of frames changed.
    /// </summary>
    public static int ApplyLeftHandGrip(AnimationClip source, BoneTransform[][] frames, Skeleton target,
        string weaponBone, float handleScale, float bodyScale, float sourceWeaponLength = 0)
    {
        var ss = source.Skeleton;
        int sW = ss.IndexOf(weaponBone), sL = ss.IndexOf("L_Hand");
        int tW = target.IndexOf(weaponBone), tL = target.IndexOf("L_Hand");
        if (sW < 0 || sL < 0 || tW < 0 || tL < 0) return 0;
        int tF = target.ParentIndices[tL];
        int tU = tF >= 0 ? target.ParentIndices[tF] : -1;
        if (tU < 0) return 0;
        int tP = target.ParentIndices[tU];
        int n = Math.Min(frames.Length, source.FrameCount);

        // Handle region along the blade axis (X): from behind the pommel to just past the guard.
        float lenScale = sourceWeaponLength > 0 ? sourceWeaponLength / 1.3f : 1f;
        float lo = -0.6f * lenScale, hi = 0.2f * lenScale;
        var weight = new float[n];
        var offset = new Vector3[n];
        var handRot = new Quaternion[n];
        for (int f = 0; f < n; f++)
        {
            var src = source.Frames[f];
            if (Retargeter.IsHidden(src[sW].Scale) || Retargeter.IsHidden(frames[f][tW].Scale)) continue;
            var (rot, pos) = ss.ToModelSpaceRT(src);
            var inv = Quaternion.Inverse(rot[sW]);
            var p = Vector3.Transform(pos[sL] - pos[sW], inv);
            offset[f] = p;
            handRot[f] = Quaternion.Normalize(inv * rot[sL]);
            float radial = MathF.Sqrt(p.Y * p.Y + p.Z * p.Z);
            float outside = MathF.Max(0, MathF.Max(lo - p.X, p.X - hi));
            weight[f] = (1 - SmoothStep(GripNear, GripFar, radial)) * (1 - SmoothStep(0, 0.1f, outside));
        }
        weight = Smooth(weight, GripFadeFrames);

        int changed = 0;
        for (int f = 0; f < n; f++)
        {
            float w = weight[f];
            if (w < 1e-3f) continue;
            var pose = frames[f];
            var (rot, pos) = target.ToModelSpaceRT(pose);
            var goal = Vector3.Lerp(pos[tL], pos[tW] + Vector3.Transform(offset[f] * new Vector3(handleScale, bodyScale, bodyScale), rot[tW]), w);
            var goalRot = Quaternion.Slerp(rot[tL], Quaternion.Normalize(rot[tW] * handRot[f]), w);
            if (!TwoBoneIk(pos[tU], pos[tF], pos[tL], goal, out var qa, out var qb)) continue;
            var ra = Quaternion.Normalize(qa * rot[tU]);
            var rb = Quaternion.Normalize(qb * qa * rot[tF]);
            var rp = tP >= 0 ? rot[tP] : Quaternion.Identity;
            pose[tU].Rotation = Quaternion.Normalize(Quaternion.Inverse(rp) * ra);
            pose[tF].Rotation = Quaternion.Normalize(Quaternion.Inverse(ra) * rb);
            pose[tL].Rotation = Quaternion.Normalize(Quaternion.Inverse(rb) * goalRot);
            changed++;
        }
        return changed;
    }

    /// <summary>
    /// Two-bone IK (model space): world rotations <paramref name="qa"/> for the upper bone (about <paramref name="a"/>)
    /// and <paramref name="qb"/> applied after it to the lower bone, so the end <paramref name="c"/> reaches
    /// <paramref name="goal"/> (or as close as the bone lengths allow). The middle joint stays in the plane it bends in.
    /// </summary>
    public static bool TwoBoneIk(Vector3 a, Vector3 b, Vector3 c, Vector3 goal, out Quaternion qa, out Quaternion qb)
    {
        qa = qb = Quaternion.Identity;
        float la = (b - a).Length(), lb = (c - b).Length();
        var d = goal - a;
        float dl = d.Length();
        if (la < 1e-5f || lb < 1e-5f || dl < 1e-5f) return false;
        var dn = d / dl;
        dl = Math.Clamp(dl, MathF.Abs(la - lb) + 1e-4f, la + lb - 1e-4f);
        float x = (la * la - lb * lb + dl * dl) / (2 * dl);
        float h = MathF.Sqrt(MathF.Max(0, la * la - x * x));
        var pole = (b - a) - dn * Vector3.Dot(b - a, dn);
        if (pole.LengthSquared() < 1e-10f)
        {
            pole = (c - b) - dn * Vector3.Dot(c - b, dn);
            if (pole.LengthSquared() < 1e-10f) pole = Vector3.Cross(dn, MathF.Abs(dn.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX);
        }
        pole = Vector3.Normalize(pole);
        var b2 = a + dn * x + pole * h;
        var c2 = a + dn * dl;
        qa = FromTo(b - a, b2 - a);
        qb = FromTo(Vector3.Transform(c - b, qa), c2 - b2);
        return true;
    }

    /// <summary>Shortest rotation taking direction <paramref name="u"/> to direction <paramref name="v"/>.</summary>
    public static Quaternion FromTo(Vector3 u, Vector3 v)
    {
        u = Vector3.Normalize(u);
        v = Vector3.Normalize(v);
        float d = Vector3.Dot(u, v);
        if (d > 0.999999f) return Quaternion.Identity;
        if (d < -0.999999f)
        {
            var axis = Vector3.Cross(u, MathF.Abs(u.X) < 0.9f ? Vector3.UnitX : Vector3.UnitY);
            return Quaternion.CreateFromAxisAngle(Vector3.Normalize(axis), MathF.PI);
        }
        var c = Vector3.Cross(u, v);
        return Quaternion.Normalize(new Quaternion(c, 1 + d));
    }

    private static float SmoothStep(float e0, float e1, float x)
    {
        float t = Math.Clamp((x - e0) / (e1 - e0), 0, 1);
        return t * t * (3 - 2 * t);
    }

    /// <summary>Fills short gaps (closing) then blurs, so the grip fades in/out instead of popping.</summary>
    private static float[] Smooth(float[] w, int r)
    {
        int n = w.Length;
        float[] Filter(float[] x, Func<IEnumerable<float>, float> agg)
        {
            var y = new float[n];
            for (int i = 0; i < n; i++)
                y[i] = agg(Enumerable.Range(Math.Max(0, i - r), Math.Min(n, i + r + 1) - Math.Max(0, i - r)).Select(j => x[j]));
            return y;
        }
        var closed = Filter(Filter(w, e => e.Max()), e => e.Min());
        return Filter(closed, e => e.Average());
    }
}
