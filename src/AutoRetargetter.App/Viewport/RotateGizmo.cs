using System.Numerics;

namespace AutoRetargetter.App.Viewport;

/// <summary>
/// Rotation gizmo (Blender / 3ds Max style): three rings around the selected bone, one per axis, plus the
/// sphere outline. Positions are in the character's model space; <see cref="World"/> maps them to the
/// viewport (root motion, mirror). Dragging along a ring rotates around its axis.
/// </summary>
public sealed class RotateGizmo
{
    public const int Segments = 96;
    /// <summary>On-screen radius in pixels.</summary>
    public const float ScreenRadius = 85f;

    public bool Visible;
    public Vector3 Center;
    /// <summary>Ring axes in model space (unit vectors): X, Y, Z of the adjust space.</summary>
    public Vector3[] Axes = { Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ };
    public Matrix4x4 World = Matrix4x4.Identity;
    /// <summary>Model-space radius (kept at <see cref="ScreenRadius"/> pixels by <see cref="UpdateRadius"/>).</summary>
    public float Radius = 0.2f;
    public int Hover = -1;
    public int Active = -1;

    public Vector3 CenterWorld => Vector3.Transform(Center, World);

    public void UpdateRadius(OrbitCamera cam, float heightPx)
    {
        float d = Vector3.Distance(cam.Eye, CenterWorld);
        Radius = ScreenRadius * 2 * d * MathF.Tan(cam.FovDegrees * MathF.PI / 360f) / Math.Max(1f, heightPx);
    }

    /// <summary>Orthonormal e1, e2 with e1 × e2 = axis, so p(u) = e1·cos u + e2·sin u turns positively around the axis.</summary>
    public (Vector3 E1, Vector3 E2) Basis(int axis)
    {
        var a = Vector3.Normalize(Axes[axis]);
        var t = MathF.Abs(a.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX;
        var e1 = Vector3.Normalize(Vector3.Cross(t, a));
        var e2 = Vector3.Cross(a, e1);
        return (e1, e2);
    }

    /// <summary>Model-space point of ring <paramref name="axis"/> at angle <paramref name="u"/>.</summary>
    public Vector3 RingPoint(int axis, float u, float radiusScale = 1f)
    {
        var (e1, e2) = Basis(axis);
        return Center + Radius * radiusScale * (e1 * MathF.Cos(u) + e2 * MathF.Sin(u));
    }

    public Vector3 ToWorld(Vector3 model) => Vector3.Transform(model, World);

    /// <summary>
    /// Ring under the mouse (within <paramref name="tolerancePx"/>), or -1. <paramref name="tangent"/> is the
    /// screen direction in which dragging increases the rotation angle at the grabbed point.
    /// </summary>
    public int HitTest(Matrix4x4 viewProj, float width, float height, Vector2 mouse, out Vector2 tangent, float tolerancePx = 8f)
    {
        tangent = Vector2.Zero;
        if (!Visible) return -1;
        float best = tolerancePx;
        int bestAxis = -1;
        float bestU = 0;
        for (int axis = 0; axis < 3; axis++)
        {
            Vector2? prev = null;
            for (int i = 0; i <= Segments; i++)
            {
                float u = i * 2 * MathF.PI / Segments;
                var s = ViewportPicker.Project(ToWorld(RingPoint(axis, u)), viewProj, width, height);
                if (s is not Vector3 sp) { prev = null; continue; }
                var cur = new Vector2(sp.X, sp.Y);
                if (prev is Vector2 pv)
                {
                    float d = DistanceToSegment(mouse, pv, cur, out float t);
                    if (d < best) { best = d; bestAxis = axis; bestU = u - (1 - t) * 2 * MathF.PI / Segments; }
                }
                prev = cur;
            }
        }
        if (bestAxis < 0) return -1;
        // Screen tangent: where a small positive rotation moves the grabbed point.
        var p0 = ViewportPicker.Project(ToWorld(RingPoint(bestAxis, bestU)), viewProj, width, height);
        var p1 = ViewportPicker.Project(ToWorld(RingPoint(bestAxis, bestU + 0.02f)), viewProj, width, height);
        if (p0 is Vector3 a && p1 is Vector3 b)
        {
            var d = new Vector2(b.X - a.X, b.Y - a.Y);
            if (d.LengthSquared() > 1e-8f) tangent = Vector2.Normalize(d);
        }
        if (tangent == Vector2.Zero)
        {
            // Ring seen exactly edge-on at that point: drag vertically.
            tangent = new Vector2(0, -1);
        }
        return bestAxis;
    }

    private static float DistanceToSegment(Vector2 p, Vector2 a, Vector2 b, out float t)
    {
        var ab = b - a;
        float len2 = ab.LengthSquared();
        t = len2 < 1e-6f ? 0 : Math.Clamp(Vector2.Dot(p - a, ab) / len2, 0, 1);
        return Vector2.Distance(p, a + ab * t);
    }
}
