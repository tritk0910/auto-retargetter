using System.Numerics;

namespace AutoRetargetter.App.Viewport;

/// <summary>Y-up orbit camera (yaw/pitch around a target point).</summary>
public sealed class OrbitCamera
{
    public Vector3 Target = new(0, 1, 0);
    public float Yaw = MathF.PI * 0.8f;      // radians around +Y (FromSoftware characters face -Z: front 3/4 view)
    public float Pitch = 0.25f;              // radians, + = looking down
    public float Distance = 5f;
    public float FovDegrees = 45f;

    public Vector3 Forward
    {
        get
        {
            float cp = MathF.Cos(Pitch);
            // direction from the eye towards the target
            return -new Vector3(cp * MathF.Sin(Yaw), MathF.Sin(Pitch), cp * MathF.Cos(Yaw));
        }
    }

    public Vector3 Eye => Target - Forward * Distance;

    public Matrix4x4 View => Matrix4x4.CreateLookAt(Eye, Target, Vector3.UnitY);

    public Matrix4x4 Projection(float aspect) =>
        Matrix4x4.CreatePerspectiveFieldOfView(FovDegrees * MathF.PI / 180f, Math.Max(aspect, 0.01f),
            Math.Max(0.01f, Distance * 0.005f), Math.Max(100f, Distance * 50f));

    public void Orbit(float dx, float dy)
    {
        Yaw -= dx * 0.01f;
        Pitch = Math.Clamp(Pitch + dy * 0.01f, -1.55f, 1.55f);
    }

    public void Pan(float dx, float dy, float viewportHeight)
    {
        var f = Forward;
        var right = Vector3.Normalize(Vector3.Cross(f, Vector3.UnitY));
        var up = Vector3.Cross(right, f);
        float scale = 2f * Distance * MathF.Tan(FovDegrees * MathF.PI / 360f) / Math.Max(1f, viewportHeight);
        Target += (-right * dx + up * dy) * scale;
    }

    public void Zoom(float wheelDelta)
    {
        Distance = Math.Clamp(Distance * MathF.Pow(0.999f, wheelDelta), 0.05f, 500f);
    }

    /// <summary>Fits a bounding box into the view, keeping the orientation.</summary>
    public void Frame(Vector3 min, Vector3 max)
    {
        if (!(min.X <= max.X)) return;
        Target = (min + max) * 0.5f;
        float radius = Math.Max(0.1f, (max - min).Length() * 0.5f);
        Distance = radius / MathF.Sin(FovDegrees * MathF.PI / 360f) * 1.05f;
    }
}
