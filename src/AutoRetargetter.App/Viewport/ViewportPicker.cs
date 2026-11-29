using System.Numerics;

namespace AutoRetargetter.App.Viewport;

/// <summary>Screen-space bone picking.</summary>
public static class ViewportPicker
{
    /// <summary>Screen position (pixels, origin top-left) of a world point; null when behind the camera.</summary>
    public static Vector3? Project(Vector3 world, Matrix4x4 viewProj, float width, float height)
    {
        var c = Vector4.Transform(new Vector4(world, 1), viewProj);
        if (c.W <= 1e-4f) return null;
        return new Vector3((c.X / c.W + 1) * 0.5f * width, (1 - c.Y / c.W) * 0.5f * height, c.Z / c.W);
    }

    public static Vector3 BoneWorld(CharacterDraw ch, int bone) => Vector3.Transform(ch.ModelSpace[bone].Translation, ch.World);

    /// <summary>
    /// Bone joints within <paramref name="radius"/> pixels of <paramref name="pos"/>, closest first (ties: nearest
    /// to the camera first). Clicking the same spot again cycles through this list.
    /// </summary>
    /// <param name="mapped">Optional: is this bone part of the retarget (mapped)? Unmapped target bones (weapons,
    /// wires, storage) rank lower; unmapped source bones can't be selected (they have no mapping row).</param>
    public static List<(CharacterDraw Character, int Bone)> PickAll(ViewportScene scene, float width, float height, Vector2 pos, float radius = 18,
        Func<CharacterDraw, int, bool> mapped = null)
    {
        var hits = new List<(CharacterDraw, int, float D2, float Depth)>();
        if (width < 1 || height < 1) return new();
        var viewProj = scene.Camera.View * scene.Camera.Projection(width / height);
        foreach (var ch in scene.Characters)
        {
            if (ch.ModelSpace == null || ch.Skeleton == null) continue;
            for (int b = 0; b < ch.ModelSpace.Length && b < ch.Skeleton.BoneCount; b++)
            {
                if (Project(BoneWorld(ch, b), viewProj, width, height) is not Vector3 s) continue;
                float d2 = (s.X - pos.X) * (s.X - pos.X) + (s.Y - pos.Y) * (s.Y - pos.Y);
                if (d2 > radius * radius) continue;
                if (ch.IsSource && mapped != null && !mapped(ch, b)) continue;
                hits.Add((ch, b, d2, s.Z));
            }
        }
        // An isolated joint right under the cursor (≤ 4 px, nothing else within 8 px) wins. Otherwise the bone whose descendants fill the clicked area
        // comes first (clicking a face → Head, not one of its 30 face bones; a hand → Hand, not a finger); clicking
        // the same spot again then walks down the list.
        // Joints stacked on the same pixel (collapsed wire/weapon chains) count once.
        var screenPos = new Dictionary<(CharacterDraw, int), (int, int)>();
        foreach (var h in hits)
            if (Project(BoneWorld(h.Item1, h.Item2), viewProj, width, height) is Vector3 sp) screenPos[(h.Item1, h.Item2)] = ((int)(sp.X / 2), (int)(sp.Y / 2));
        int InHits(CharacterDraw ch, int bone)
        {
            var distinct = new HashSet<(int, int)>();
            var parents = ch.Skeleton.ParentIndices;
            foreach (var h in hits)
                if (h.Item1 == ch && !Hidden(h.Item1, h.Item2))
                    for (int p = parents[h.Item2], g = 0; p >= 0 && g < 1024; p = parents[p], g++)
                        if (p == bone) { distinct.Add(screenPos[(h.Item1, h.Item2)]); break; }
            return distinct.Count;
        }
        // "Right under the cursor" only counts for an isolated joint; in a dense cluster (face, fingers) the
        // parent-most bone goes first.
        bool isolated = hits.Count(h => h.D2 <= 64 && !Hidden(h.Item1, h.Item2)) == 1;
        // Score: own distance (px) minus a bonus for the descendants it covers in the clicked area, so an ancestor
        // beats its children but a bone far from the click (e.g. Neck when clicking the face) doesn't win.
        float Score((CharacterDraw, int, float D2, float) h) =>
            MathF.Sqrt(h.D2) - 6f * MathF.Log(1 + InHits(h.Item1, h.Item2)) + (mapped != null && !mapped(h.Item1, h.Item2) ? 10f : 0f);
        // Hidden bones (scale ≈ 0: stored weapons, collapsed wires) are invisible: they go last.
        return hits.OrderBy(h => Hidden(h.Item1, h.Item2) ? 2 : isolated && h.D2 <= 16 ? 0 : 1)
                   .ThenBy(Score)
                   .ThenBy(h => h.Depth)
                   .Select(h => (h.Item1, h.Item2)).ToList();
    }

    /// <summary>True when the bone is scaled to (almost) nothing in the current pose.</summary>
    public static bool Hidden(CharacterDraw ch, int bone)
    {
        var m = ch.ModelSpace[bone];
        return new Vector3(m.M11, m.M12, m.M13).LengthSquared() < 1e-4f;
    }

    public static (CharacterDraw Character, int Bone) Pick(ViewportScene scene, float width, float height, Vector2 pos, float radius = 18,
        Func<CharacterDraw, int, bool> mapped = null)
    {
        var all = PickAll(scene, width, height, pos, radius, mapped);
        return all.Count > 0 ? all[0] : (null, -1);
    }
}
