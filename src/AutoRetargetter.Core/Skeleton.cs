using System.Numerics;
using AutoRetargetter.Core.Havok;
using Havoc.Objects;

namespace AutoRetargetter.Core;

/// <summary>An hkaSkeleton: bone names, hierarchy and reference (bind) pose in parent-local space.</summary>
public sealed class Skeleton
{
    public string Name { get; init; }
    public string SourcePath { get; init; }
    public string[] BoneNames { get; init; }
    public short[] ParentIndices { get; init; }
    public BoneTransform[] ReferencePose { get; init; }

    public int BoneCount => BoneNames.Length;

    public static Skeleton Load(string path, string compendiumPath = null)
    {
        var bytes = File.ReadAllBytes(path);
        if (Packfile.IsPackfile(bytes)) return Packfile.Read(bytes).ReadSkeleton(path);
        var root = HkFile.LoadSkeleton(path, compendiumPath);
        return FromRoot(root, path);
    }

    public static Skeleton FromRoot(IHkObject root, string sourcePath = null)
    {
        var skel = HkAccess.FindAll(root, "hkaSkeleton").FirstOrDefault()
            ?? throw new InvalidDataException("No hkaSkeleton found in skeleton file.");

        var bones = HkAccess.Items(skel.Field("bones"))
            .Select(b => HkAccess.String(((HkClass)b).Field("name")) ?? "")
            .ToArray();
        var parents = HkAccess.Items(skel.Field("parentIndices"))
            .Select(p => ((HkInt16)p).Value)
            .ToArray();

        var pose = HkAccess.Items(skel.Field("referencePose")).Cast<HkClass>().ToArray();
        var refPose = new BoneTransform[pose.Length];
        for (int i = 0; i < pose.Length; i++)
        {
            var t = HkAccess.Floats(pose[i].Field("translation"));
            var r = HkAccess.Floats(pose[i].Field("rotation"));
            var s = HkAccess.Floats(pose[i].Field("scale"));
            refPose[i] = new BoneTransform
            {
                Translation = new Vector3(t[0], t[1], t[2]),
                Rotation = Quaternion.Normalize(new Quaternion(r[0], r[1], r[2], r[3])),
                Scale = s.Length >= 3 ? new Vector3(s[0], s[1], s[2]) : Vector3.One,
            };
        }

        return new Skeleton
        {
            Name = HkAccess.String(skel.Field("name")),
            SourcePath = sourcePath,
            BoneNames = bones,
            ParentIndices = parents,
            ReferencePose = refPose,
        };
    }

    public int IndexOf(string boneName) => Array.IndexOf(BoneNames, boneName);

    /// <summary>Children lists, computed once.</summary>
    public int[][] Children => mChildren ??= BuildChildren();
    private int[][] mChildren;

    private int[][] BuildChildren()
    {
        var lists = Enumerable.Range(0, BoneCount).Select(_ => new List<int>()).ToArray();
        for (int i = 0; i < BoneCount; i++)
            if (ParentIndices[i] >= 0) lists[ParentIndices[i]].Add(i);
        return lists.Select(l => l.ToArray()).ToArray();
    }

    /// <summary>Model-space transforms of the reference pose.</summary>
    public Matrix4x4[] ReferenceModelSpace => mRefModel ??= ToModelSpace(ReferencePose);
    private Matrix4x4[] mRefModel;

    /// <summary>Converts parent-local transforms (one per bone) to model-space matrices.</summary>
    public Matrix4x4[] ToModelSpace(BoneTransform[] local)
    {
        var result = new Matrix4x4[BoneCount];
        for (int i = 0; i < BoneCount; i++)
        {
            var m = local[i].ToMatrix();
            int p = ParentIndices[i];
            // Havok skeletons are ordered parent-before-child.
            result[i] = p >= 0 ? m * result[p] : m;
        }
        return result;
    }

    /// <summary>Model-space rotation and position for each bone (no scale), from parent-local transforms.</summary>
    public (Quaternion[] Rot, Vector3[] Pos) ToModelSpaceRT(BoneTransform[] local)
    {
        var rot = new Quaternion[BoneCount];
        var pos = new Vector3[BoneCount];
        for (int i = 0; i < BoneCount; i++)
        {
            int p = ParentIndices[i];
            if (p < 0)
            {
                rot[i] = local[i].Rotation;
                pos[i] = local[i].Translation;
            }
            else
            {
                rot[i] = Quaternion.Normalize(rot[p] * local[i].Rotation);
                pos[i] = pos[p] + Vector3.Transform(local[i].Translation, rot[p]);
            }
        }
        return (rot, pos);
    }
}

public static class BoneTransformExtensions
{
    public static Matrix4x4 ToMatrix(this BoneTransform t) =>
        Matrix4x4.CreateScale(t.Scale) * Matrix4x4.CreateFromQuaternion(t.Rotation) * Matrix4x4.CreateTranslation(t.Translation);
}
