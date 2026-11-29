using System.Numerics;
using AutoRetargetter.Core.Havok;
using Havoc.Objects;
using Havoc.Reflection;
using Havoc.IO.Tagfile.Binary;

namespace AutoRetargetter.Core;

/// <summary>
/// Writes an <see cref="AnimationClip"/> as a Sekiro (Havok 2016) animation. A vanilla animation of
/// the target character is used as the template: its object graph, types and compendium reference
/// are kept, and only the animation data, binding and root motion are replaced. One track per
/// skeleton bone, spline-compressed (degree-1, one control point per frame).
/// </summary>
public static class HkxExporter
{
    public const int MaxFramesPerBlock = 256;

    public sealed class Result
    {
        public List<string> Warnings { get; } = new();
        public int Frames { get; set; }
        public int Tracks { get; set; }
        public long Bytes { get; set; }
    }

    /// <param name="templatePath">An animation .hkx of the target character (its "base" animation).</param>
    /// <param name="compendiumPath">The character's .compendium, or null if the template embeds its types.</param>
    public static Result Export(AnimationClip clip, string templatePath, string compendiumPath, string outputPath)
    {
        var bytes = File.ReadAllBytes(templatePath);
        var compendium = string.IsNullOrEmpty(compendiumPath) ? null : File.ReadAllBytes(compendiumPath);
        var root = HkFile.Load(bytes, compendium);
        var result = new Result();
        foreach (var change in Normalize.ToVanillaLayout(root))
            result.Warnings.Add("template: " + change);

        var (anim, binding) = HkFile.FindAnimations(root).First();
        if (!HkAccess.IsOfType(anim.Type, "hkaSplineCompressedAnimation"))
            throw new NotSupportedException($"Template animation must be hkaSplineCompressedAnimation (found {anim.Type.Name}).");
        if (binding == null)
            throw new InvalidDataException("Template has no hkaAnimationBinding.");

        WriteAnimation(anim, binding, clip, result);

        HkTypeReference typeRef = null;
        ulong? compendiumId = HkFile.ReadCompendiumReference(bytes);
        if (compendiumPath != null && compendiumId != null)
            typeRef = HkFile.LoadTypeReference(compendiumPath, compendiumId);
        var warning = HkFile.Save(root, outputPath, HkFile.ReadSdkVersion(bytes, Path.GetFileName(templatePath)), typeRef);
        if (warning != null) result.Warnings.Add(warning);
        result.Bytes = new FileInfo(outputPath).Length;
        return result;
    }

    private static void WriteAnimation(HkClass anim, HkClass binding, AnimationClip clip, Result result)
    {
        var skel = clip.Skeleton;
        int numTracks = skel.BoneCount;
        var frames = clip.Frames;
        if (frames.Length == 1) frames = new[] { frames[0], frames[0] }; // a curve needs two points
        int numFrames = frames.Length;
        int numBlocks = Math.Max(1, (int)Math.Ceiling((numFrames - 1) / (double)(MaxFramesPerBlock - 1)));
        float dt = clip.FrameDuration;
        float duration = (numFrames - 1) * dt;

        // tracks[t][f]
        var tracks = new BoneTransform[numTracks][];
        for (int t = 0; t < numTracks; t++)
        {
            tracks[t] = new BoneTransform[numFrames];
            for (int f = 0; f < numFrames; f++)
            {
                var b = frames[f][t];
                b.Rotation = Quaternion.Normalize(b.Rotation);
                tracks[t][f] = b;
            }
        }

        var layout = new SplineLayout
        {
            NumTransformTracks = numTracks,
            NumFloatTracks = 0,
            NumFrames = numFrames,
            NumBlocks = numBlocks,
            MaxFramesPerBlock = MaxFramesPerBlock,
        };
        var (data, blockOffsets, floatOffsets) = SplineCodec.Encode(tracks, layout, Array.Empty<byte>());

        if (HkAccess.Int(anim.Field("numberOfFloatTracks")) != 0)
            result.Warnings.Add("template float tracks were dropped");

        SetInt(anim, "numberOfTransformTracks", numTracks);
        SetInt(anim, "numberOfFloatTracks", 0);
        SetInt(anim, "numFrames", numFrames);
        SetInt(anim, "numBlocks", numBlocks);
        SetInt(anim, "maxFramesPerBlock", MaxFramesPerBlock);
        SetInt(anim, "maskAndQuantizationSize", numTracks * 4);
        SetFloat(anim, "duration", duration);
        SetFloat(anim, "frameDuration", dt);
        SetFloat(anim, "blockDuration", (MaxFramesPerBlock - 1) * dt);
        SetFloat(anim, "blockInverseDuration", 1f / ((MaxFramesPerBlock - 1) * dt));
        SetBytes(anim, "data", data);
        SetUInts(anim, "blockOffsets", blockOffsets);
        SetUInts(anim, "floatBlockOffsets", floatOffsets);
        SetUInts(anim, "transformOffsets", Array.Empty<uint>());
        SetUInts(anim, "floatOffsets", Array.Empty<uint>());
        SetAnnotationTracks(anim, skel.BoneNames);

        // Binding: one track per bone, in skeleton order.
        SetShorts(binding, "transformTrackToBoneIndices", Enumerable.Range(0, numTracks).Select(i => (short)i).ToArray());
        SetShorts(binding, "floatTrackToFloatSlotIndices", Array.Empty<short>());
        if (binding.Field("originalSkeletonName") is HkString s && !string.IsNullOrEmpty(skel.Name))
            binding.SetField("originalSkeletonName", new HkString(s.Type, skel.Name));

        // Root motion.
        if (HkAccess.Deref(anim.Field("extractedMotion")) is HkClass motion &&
            HkAccess.IsOfType(motion.Type, "hkaDefaultAnimatedReferenceFrame"))
        {
            var samples = clip.RootMotion.Samples;
            if (samples.Length != clip.FrameCount)
                samples = Enumerable.Range(0, clip.FrameCount).Select(f => clip.SampleRootMotion(f)).ToArray();
            if (samples.Length == 0) samples = new Vector4[numFrames];
            if (samples.Length == 1) samples = new[] { samples[0], samples[0] };
            SetFloat(motion, "duration", duration);
            SetVectors(motion, "referenceFrameSamples", samples);
        }
        else if (!clip.RootMotion.IsEmpty)
        {
            result.Warnings.Add("template has no hkaDefaultAnimatedReferenceFrame; root motion was not written");
        }

        result.Frames = numFrames;
        result.Tracks = numTracks;
    }

    // ------------------------------------------------------------ field helpers

    private static void SetInt(HkClass cls, string field, int value)
    {
        var old = cls.Field(field) ?? throw new InvalidDataException($"{cls.Type.Name} has no field {field}.");
        IHkObject v = old switch
        {
            HkInt32 i => new HkInt32(i.Type, value),
            HkUInt32 u => new HkUInt32(u.Type, (uint)value),
            HkInt16 s => new HkInt16(s.Type, (short)value),
            HkUInt16 us => new HkUInt16(us.Type, (ushort)value),
            HkByte b => new HkByte(b.Type, (byte)value),
            _ => throw new InvalidDataException($"{field}: unexpected type {old.Type?.Name}"),
        };
        cls.SetField(field, v);
    }

    private static void SetFloat(HkClass cls, string field, float value)
    {
        var old = cls.Field(field) ?? throw new InvalidDataException($"{cls.Type.Name} has no field {field}.");
        cls.SetField(field, old switch
        {
            HkSingle s => new HkSingle(s.Type, value),
            HkDouble d => new HkDouble(d.Type, value),
            _ => throw new InvalidDataException($"{field}: unexpected type {old.Type?.Name}"),
        });
    }

    private static void SetBytes(HkClass cls, string field, byte[] values)
    {
        var old = (HkArray)cls.Field(field);
        var et = old.Type.SubType;
        cls.SetField(field, new HkArray(old.Type, values.Select(b => (IHkObject)new HkByte(et, b)).ToList()));
    }

    private static void SetUInts(HkClass cls, string field, uint[] values)
    {
        var old = (HkArray)cls.Field(field);
        var et = old.Type.SubType;
        cls.SetField(field, new HkArray(old.Type, values.Select(v => (IHkObject)new HkUInt32(et, v)).ToList()));
    }

    private static void SetShorts(HkClass cls, string field, short[] values)
    {
        var old = (HkArray)cls.Field(field);
        var et = old.Type.SubType;
        cls.SetField(field, new HkArray(old.Type, values.Select(v => (IHkObject)new HkInt16(et, v)).ToList()));
    }

    private static void SetVectors(HkClass cls, string field, Vector4[] values)
    {
        var old = (HkArray)cls.Field(field);
        var vecType = old.Type.SubType; // hkVector4 (fixed array of 4 floats)
        HkType floatType = ResolveFloatType(old, vecType);
        var list = values.Select(v => (IHkObject)new HkArray(vecType, new List<IHkObject>
        {
            new HkSingle(floatType, v.X), new HkSingle(floatType, v.Y), new HkSingle(floatType, v.Z), new HkSingle(floatType, v.W),
        })).ToList();
        cls.SetField(field, new HkArray(old.Type, list));
    }

    private static HkType ResolveFloatType(HkArray samples, HkType vecType)
    {
        var first = HkAccess.Items(samples).FirstOrDefault() as HkArray;
        var f = HkAccess.Items(first).FirstOrDefault();
        if (f != null) return f.Type;
        for (var t = vecType; t != null; t = t.ParentType)
            if (t.SubType != null) return t.SubType;
        throw new InvalidDataException("Cannot determine the float type of hkVector4.");
    }

    private static void SetAnnotationTracks(HkClass anim, string[] boneNames)
    {
        var old = (HkArray)anim.Field("annotationTracks");
        var items = HkAccess.Items(old);
        if (items.Count == 0)
        {
            // Annotation tracks are optional in practice; without a sample we can't build the type.
            anim.SetField("annotationTracks", new HkArray(old.Type, new List<IHkObject>()));
            return;
        }
        var sample = (HkClass)items[0];
        var nameField = sample.Value.Keys.First(k => k.Name == "trackName");
        var annField = sample.Value.Keys.First(k => k.Name == "annotations");
        var stringType = sample.Value[nameField].Type;
        var annType = sample.Value[annField].Type;
        var list = new List<IHkObject>(boneNames.Length);
        foreach (var name in boneNames)
        {
            var dict = new Dictionary<HkField, IHkObject>();
            foreach (var (k, v) in sample.Value)
            {
                if (k == nameField) dict[k] = new HkString(stringType, name);
                else if (k == annField) dict[k] = new HkArray(annType, new List<IHkObject>());
                else dict[k] = v;
            }
            list.Add(new HkClass(sample.Type, dict));
        }
        anim.SetField("annotationTracks", new HkArray(old.Type, list));
    }
}
