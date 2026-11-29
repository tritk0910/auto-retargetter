using System.Numerics;

namespace AutoRetargetter.Core;

/// <summary>A parent-local bone transform (translation, rotation, scale).</summary>
public struct BoneTransform
{
    public Vector3 Translation;
    public Quaternion Rotation;
    public Vector3 Scale;

    public static BoneTransform Identity => new() { Rotation = Quaternion.Identity, Scale = Vector3.One };

    public override readonly string ToString() => $"T={Translation} R={Rotation} S={Scale}";
}
