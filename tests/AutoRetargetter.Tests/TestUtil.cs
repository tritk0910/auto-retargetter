using System.Numerics;
using AutoRetargetter.Core;

namespace AutoRetargetter.Tests;

/// <summary>Paths and shared (read-only!) loaded test data. Tests must never mutate the shared clips.</summary>
public static class Data
{
    public static string Root => Path.Combine(AppContext.BaseDirectory, "TestData");
    public static string GeniDir => Path.Combine(Root, "geni");
    public static string IsshinDir => Path.Combine(Root, "isshin");

    public static string GeniSkeleton => Path.Combine(GeniDir, "skeleton.hkx");
    public static string GeniCompendium => Path.Combine(GeniDir, "c7110.compendium");
    public static string GeniAnim => Path.Combine(GeniDir, "a000_003026.hkx");

    public static string IsshinSkeleton => Path.Combine(IsshinDir, "skeleton.hkx");
    public static string IsshinCompendium => Path.Combine(IsshinDir, "c5400.compendium");
    public static string IsshinManual => Path.Combine(IsshinDir, "a000_003090.hkx");
    public static string IsshinBase => Path.Combine(IsshinDir, "base_a000_003000.hkx");

    /// <summary>tests/TestData holds game files, so it is not in the repository (see tests/README.md).</summary>
    public static bool TestDataAvailable =>
        new[] { GeniSkeleton, GeniCompendium, GeniAnim, IsshinSkeleton, IsshinCompendium, IsshinManual, IsshinBase }.All(File.Exists);
    public const string TestDataMissing = "tests/TestData not found (game files, not in the repository; see tests/README.md)";

    public const string GameDir = @"C:\Program Files (x86)\Steam\steamapps\common\Sekiro";
    public static string GameChr => Path.Combine(GameDir, "chr");
    public static string GeniAnibnd => Path.Combine(GameChr, "c7110.anibnd.dcx");
    public static string IsshinAnibnd => Path.Combine(GameChr, "c5400.anibnd.dcx");
    public static string GeniChrbnd => Path.Combine(GameChr, "c7110.chrbnd.dcx");
    public static string IsshinChrbnd => Path.Combine(GameChr, "c5400.chrbnd.dcx");
    public static bool GameAvailable => File.Exists(GeniAnibnd) && File.Exists(IsshinAnibnd);

    private static readonly Lazy<Skeleton> sGeniSkel = new(() => Skeleton.Load(GeniSkeleton, GeniCompendium));
    private static readonly Lazy<Skeleton> sIsshinSkel = new(() => Skeleton.Load(IsshinSkeleton, IsshinCompendium));
    private static readonly Lazy<AnimationClip> sGeniClip = new(() => AnimationClip.Load(GeniAnim, GeniSkel, GeniCompendium));
    private static readonly Lazy<AnimationClip> sManualClip = new(() => AnimationClip.Load(IsshinManual, IsshinSkel, IsshinCompendium));
    private static readonly Lazy<AnimationClip> sBaseClip = new(() => AnimationClip.Load(IsshinBase, IsshinSkel, IsshinCompendium));

    public static Skeleton GeniSkel => sGeniSkel.Value;
    public static Skeleton IsshinSkel => sIsshinSkel.Value;
    public static AnimationClip GeniClip => sGeniClip.Value;
    public static AnimationClip ManualClip => sManualClip.Value;
    public static AnimationClip BaseClip => sBaseClip.Value;

    public static string TempFile(string ext)
    {
        var dir = Path.Combine(Path.GetTempPath(), "AutoRetargetter.Tests");
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, Guid.NewGuid().ToString("N") + ext);
    }
}

/// <summary>A fact that is skipped when the Sekiro game files are not installed.</summary>
public sealed class GameFactAttribute : FactAttribute
{
    public GameFactAttribute()
    {
        if (!Data.GameAvailable) Skip = $"Sekiro game files not found in {Data.GameChr}";
    }

    /// <summary>Also skip when tests/TestData is missing.</summary>
    public bool NeedsTestData
    {
        get => false;
        set { if (value && Skip == null && !Data.TestDataAvailable) Skip = Data.TestDataMissing; }
    }
}

/// <summary>A fact that is skipped when tests/TestData (game files, not in the repository) is missing.</summary>
public sealed class DataFactAttribute : FactAttribute
{
    public DataFactAttribute()
    {
        if (!Data.TestDataAvailable) Skip = Data.TestDataMissing;
    }
}

/// <summary>A theory that is skipped when tests/TestData is missing.</summary>
public sealed class DataTheoryAttribute : TheoryAttribute
{
    public DataTheoryAttribute()
    {
        if (!Data.TestDataAvailable) Skip = Data.TestDataMissing;
    }
}

public static class MathUtil
{
    /// <summary>Angle between two rotations in degrees (sign-agnostic).</summary>
    public static float AngleDeg(Quaternion a, Quaternion b)
    {
        // Double precision and atan2 of the relative rotation: acos(dot) in float has a resolution of
        // ~0.02-0.04° near 1, which is coarser than the quantization being tested.
        double ax = a.X, ay = a.Y, az = a.Z, aw = a.W, bx = b.X, by = b.Y, bz = b.Z, bw = b.W;
        double na = Math.Sqrt(ax * ax + ay * ay + az * az + aw * aw), nb = Math.Sqrt(bx * bx + by * by + bz * bz + bw * bw);
        ax /= na; ay /= na; az /= na; aw /= na; bx /= nb; by /= nb; bz /= nb; bw /= nb;
        // r = conj(a) * b
        double rw = aw * bw + ax * bx + ay * by + az * bz;
        double rx = aw * bx - ax * bw - ay * bz + az * by;
        double ry = aw * by + ax * bz - ay * bw - az * bx;
        double rz = aw * bz - ax * by + ay * bx - az * bw;
        double v = Math.Sqrt(rx * rx + ry * ry + rz * rz);
        return (float)(2 * Math.Atan2(v, Math.Abs(rw)) * 180 / Math.PI);
    }

    public static Quaternion RandomRotation(Random rng)
    {
        // Uniform random unit quaternion (Shoemake).
        double u1 = rng.NextDouble(), u2 = rng.NextDouble(), u3 = rng.NextDouble();
        double a = Math.Sqrt(1 - u1), b = Math.Sqrt(u1);
        return new Quaternion(
            (float)(a * Math.Sin(2 * Math.PI * u2)), (float)(a * Math.Cos(2 * Math.PI * u2)),
            (float)(b * Math.Sin(2 * Math.PI * u3)), (float)(b * Math.Cos(2 * Math.PI * u3)));
    }

    public static Vector3 RandomVector(Random rng, float range) =>
        new((float)(rng.NextDouble() * 2 - 1) * range, (float)(rng.NextDouble() * 2 - 1) * range, (float)(rng.NextDouble() * 2 - 1) * range);

    /// <summary>Max over bones of the model-space rotation difference (deg) and position difference.</summary>
    public static (float Rot, float Pos) PoseDiff(Skeleton skel, BoneTransform[] a, BoneTransform[] b)
    {
        var (ra, pa) = skel.ToModelSpaceRT(a);
        var (rb, pb) = skel.ToModelSpaceRT(b);
        float rot = 0, pos = 0;
        for (int i = 0; i < skel.BoneCount; i++)
        {
            rot = Math.Max(rot, AngleDeg(ra[i], rb[i]));
            pos = Math.Max(pos, Vector3.Distance(pa[i], pb[i]));
        }
        return (rot, pos);
    }

    /// <summary>Max over bones of the parent-local rotation (deg) and translation difference.</summary>
    public static (float Rot, float Pos) LocalDiff(BoneTransform[] a, BoneTransform[] b)
    {
        float rot = 0, pos = 0;
        for (int i = 0; i < a.Length; i++)
        {
            rot = Math.Max(rot, AngleDeg(a[i].Rotation, b[i].Rotation));
            pos = Math.Max(pos, Vector3.Distance(a[i].Translation, b[i].Translation));
        }
        return (rot, pos);
    }

    public static float Yaw(Quaternion q)
    {
        // Heading of the rotated forward (+Z) vector around +Y.
        var f = Vector3.Transform(Vector3.UnitZ, q);
        return MathF.Atan2(f.X, f.Z);
    }
}

/// <summary>Synthetic skeletons / clips for unit tests that don't need game data.</summary>
public static class Synth
{
    /// <summary>A small chain: Master(0) → Pelvis(1) → Spine(2) → Head(3), plus L_Arm(4) on Spine.</summary>
    public static Skeleton Chain()
    {
        var names = new[] { "Master", "Pelvis", "Spine", "Head", "L_Arm" };
        var parents = new short[] { -1, 0, 1, 2, 2 };
        var refPose = new[]
        {
            new BoneTransform { Translation = Vector3.Zero, Rotation = Quaternion.Identity, Scale = Vector3.One },
            new BoneTransform { Translation = new Vector3(0, 1, 0), Rotation = Quaternion.Identity, Scale = Vector3.One },
            new BoneTransform { Translation = new Vector3(0, 0.3f, 0), Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitX, 0.1f), Scale = Vector3.One },
            new BoneTransform { Translation = new Vector3(0, 0.4f, 0), Rotation = Quaternion.Identity, Scale = Vector3.One },
            new BoneTransform { Translation = new Vector3(0.2f, 0.3f, 0), Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, -1.2f), Scale = Vector3.One },
        };
        return new Skeleton { Name = "synth", BoneNames = names, ParentIndices = parents, ReferencePose = refPose };
    }

    /// <summary>
    /// Clip whose bone rotations vary smoothly with "phase" so different clips/frames are distinguishable.
    /// Root motion: constant forward (+Z) velocity <paramref name="speed"/> per frame and yaw rate per frame.
    /// </summary>
    public static AnimationClip Clip(Skeleton skel, int frames, float fps, float phase, float speed = 0.01f, float yawRate = 0, string name = "synth")
    {
        var f = new BoneTransform[frames][];
        var rm = new Vector4[frames];
        Vector3 pos = Vector3.Zero;
        float yaw = 0;
        for (int i = 0; i < frames; i++)
        {
            var pose = (BoneTransform[])skel.ReferencePose.Clone();
            float t = phase + i * 0.05f;
            for (int b = 1; b < pose.Length; b++)
                pose[b].Rotation = Quaternion.Normalize(skel.ReferencePose[b].Rotation *
                    Quaternion.CreateFromYawPitchRoll(0.4f * MathF.Sin(t + b), 0.3f * MathF.Cos(1.3f * t + b), 0.2f * MathF.Sin(0.7f * t)));
            pose[1].Translation = skel.ReferencePose[1].Translation + new Vector3(0.05f * MathF.Sin(t), 0.02f * MathF.Cos(t), 0);
            f[i] = pose;
            rm[i] = new Vector4(pos, yaw);
            pos += Vector3.Transform(new Vector3(0, 0, speed), Quaternion.CreateFromAxisAngle(Vector3.UnitY, yaw));
            yaw += yawRate;
        }
        return new AnimationClip
        {
            Name = name,
            Skeleton = skel,
            FrameDuration = 1f / fps,
            Frames = f,
            AnimatedBones = Enumerable.Repeat(true, skel.BoneCount).ToArray(),
            RootMotion = new RootMotion { Samples = rm },
        };
    }
}

/// <summary>A theory that is skipped when the Sekiro game files are not installed.</summary>
public sealed class GameTheoryAttribute : TheoryAttribute
{
    public GameTheoryAttribute()
    {
        if (!Data.GameAvailable) Skip = $"Sekiro game files not found in {Data.GameChr}";
    }
}
