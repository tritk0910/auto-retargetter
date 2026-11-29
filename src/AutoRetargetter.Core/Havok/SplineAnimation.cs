using Havoc.Objects;
using AutoRetargetter.Core;

namespace AutoRetargetter.Core.Havok;

/// <summary>Reads and writes the compressed data of an hkaSplineCompressedAnimation object in place.</summary>
public sealed class SplineAnimation
{
    public HkClass Object { get; }
    public SplineLayout Layout { get; }
    public byte[] Data { get; }

    public SplineAnimation(HkClass anim)
    {
        if (!HkAccess.IsOfType(anim.Type, "hkaSplineCompressedAnimation"))
            throw new NotSupportedException($"Only hkaSplineCompressedAnimation is supported (found {anim.Type?.Name}).");

        int endian = Int(anim.Field("endian"));
        if (endian != 0)
            throw new NotSupportedException("Big-endian animation data is not supported.");
        if (HkAccess.Items(anim.Field("transformOffsets")).Count != 0 || HkAccess.Items(anim.Field("floatOffsets")).Count != 0)
            throw new NotSupportedException("Animations with transformOffsets/floatOffsets are not supported.");

        Object = anim;
        Data = HkAccess.Items(anim.Field("data")).Select(b => ((HkByte)b).Value).ToArray();
        Layout = new SplineLayout
        {
            NumTransformTracks = Int(anim.Field("numberOfTransformTracks")),
            NumFloatTracks = Int(anim.Field("numberOfFloatTracks")),
            NumFrames = Int(anim.Field("numFrames")),
            NumBlocks = Int(anim.Field("numBlocks")),
            MaxFramesPerBlock = Int(anim.Field("maxFramesPerBlock")),
            BlockOffsets = UInts(anim.Field("blockOffsets")),
            FloatBlockOffsets = UInts(anim.Field("floatBlockOffsets")),
        };
        if (Layout.MaxFramesPerBlock < 2 || Layout.MaxFramesPerBlock > 256)
            throw new InvalidDataException($"Unexpected maxFramesPerBlock {Layout.MaxFramesPerBlock}.");
    }

    public BoneTransform[][] DecodeTracks() => SplineCodec.Decode(Data, Layout);

    public void ReplaceTracks(BoneTransform[][] frames)
    {
        var (data, blockOffsets, floatOffsets) = SplineCodec.Encode(frames, Layout, Data);
        SetArray("data", data.Select(b => (object)b));
        SetArray("blockOffsets", blockOffsets.Select(v => (object)v));
        SetArray("floatBlockOffsets", floatOffsets.Select(v => (object)v));
    }

    private void SetArray(string field, IEnumerable<object> values)
    {
        var old = (HkArray)Object.Field(field);
        var elementType = old.Type.SubType;
        var items = values.Select(v => v switch
        {
            byte b => (IHkObject)new HkByte(elementType, b),
            uint u => new HkUInt32(elementType, u),
            _ => throw new InvalidOperationException(),
        }).ToList();
        Object.SetField(field, new HkArray(old.Type, items));
    }

    private static int Int(IHkObject o) => o switch
    {
        HkInt32 i => i.Value,
        HkUInt32 u => (int)u.Value,
        HkInt16 s => s.Value,
        HkUInt16 us => us.Value,
        HkByte b => b.Value,
        HkSByte sb => sb.Value,
        _ => throw new InvalidDataException($"Expected an integer, got {o?.Type?.Name}."),
    };

    private static uint[] UInts(IHkObject o) => HkAccess.Items(o).Select(x => (uint)Int(x)).ToArray();
}
