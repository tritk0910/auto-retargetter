using System.Buffers.Binary;
using System.Numerics;
using System.Text;

namespace AutoRetargetter.Core.Havok;

/// <summary>
/// Read-only Havok binary packfile (Dark Souls III, Bloodborne: hk_2014.1.0-r1, 64-bit little-endian; Dark Souls
/// Remastered: hk_2012, 64-bit). Objects are read at the fixed member offsets of those SDKs: only what the
/// retargeter needs (hkaSkeleton, hkaAnimationBinding, hkaSplineCompressedAnimation,
/// hkaInterleavedUncompressedAnimation, hkaDefaultAnimatedReferenceFrame).
/// </summary>
public sealed class Packfile
{
    public const uint Magic0 = 0x57E0E057, Magic1 = 0x10C0C010;

    public string Version { get; private set; }
    public int PointerSize { get; private set; }

    private byte[] mData;                                       // the __data__ section
    private readonly Dictionary<int, int> mPointers = new();    // data offset → data offset it points to
    private readonly List<(int Offset, string Class)> mObjects = new();
    private int mRoot;

    public static bool IsPackfile(ReadOnlySpan<byte> bytes) =>
        bytes.Length >= 8 && BinaryPrimitives.ReadUInt32LittleEndian(bytes) == Magic0 && BinaryPrimitives.ReadUInt32LittleEndian(bytes[4..]) == Magic1;

    public static Packfile Read(byte[] file)
    {
        if (!IsPackfile(file)) throw new InvalidDataException("Not a Havok packfile.");
        var p = new Packfile();
        int fileVersion = I32(file, 0x0C);
        p.PointerSize = file[0x10];
        if (file[0x11] != 1) throw new NotSupportedException("Big-endian Havok packfiles are not supported.");
        if (p.PointerSize != 8) throw new NotSupportedException($"Only 64-bit Havok packfiles are supported (this one is {p.PointerSize * 8}-bit).");
        int numSections = I32(file, 0x14);
        int contentsSection = I32(file, 0x18), contentsOffset = I32(file, 0x1C);
        p.Version = CString(file, 0x28, 16);
        int headerEnd = 0x40;
        if (fileVersion >= 11) headerEnd += BinaryPrimitives.ReadInt16LittleEndian(file.AsSpan(0x3E));   // predicate array + padding
        int sectionHeaderSize = fileVersion >= 11 ? 0x40 : 0x30;

        var sections = new (string Tag, int Start, int Local, int Global, int Virtual, int Exports, int Imports, int End)[numSections];
        for (int i = 0; i < numSections; i++)
        {
            int h = headerEnd + i * sectionHeaderSize;
            sections[i] = (CString(file, h, 19), I32(file, h + 20), I32(file, h + 24), I32(file, h + 28),
                I32(file, h + 32), I32(file, h + 36), I32(file, h + 40), I32(file, h + 44));
        }
        int dataIndex = System.Array.FindIndex(sections, s => s.Tag == "__data__");
        int namesIndex = System.Array.FindIndex(sections, s => s.Tag == "__classnames__");
        if (dataIndex < 0 || namesIndex < 0) throw new InvalidDataException("Packfile has no __data__ / __classnames__ section.");
        var d = sections[dataIndex];
        p.mData = file.AsSpan(d.Start, d.Local).ToArray();

        for (int o = d.Start + d.Local; o + 8 <= d.Start + d.Global; o += 8)
        {
            int src = I32(file, o);
            if (src == -1) continue;
            p.mPointers[src] = I32(file, o + 4);
        }
        for (int o = d.Start + d.Global; o + 12 <= d.Start + d.Virtual; o += 12)
        {
            int src = I32(file, o);
            if (src == -1) continue;
            if (I32(file, o + 4) == dataIndex) p.mPointers[src] = I32(file, o + 8);
        }
        var names = sections[namesIndex];
        for (int o = d.Start + d.Virtual; o + 12 <= d.Start + d.Exports; o += 12)
        {
            int src = I32(file, o);
            if (src == -1) continue;
            int nameSection = I32(file, o + 4), nameOffset = I32(file, o + 8);
            string cls = nameSection == namesIndex ? CString(file, names.Start + nameOffset, 256) : "?";
            p.mObjects.Add((src, cls));
        }
        p.mRoot = contentsSection == dataIndex ? contentsOffset : 0;
        return p;
    }

    // ------------------------------------------------------------------ raw access

    private static int I32(byte[] b, int o) => BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(o));

    private static string CString(byte[] b, int o, int max)
    {
        int end = o;
        while (end < b.Length && end - o < max && b[end] != 0) end++;
        return Encoding.ASCII.GetString(b, o, end - o);
    }

    private int Int(int o) => BinaryPrimitives.ReadInt32LittleEndian(mData.AsSpan(o));
    private float Float(int o) => BinaryPrimitives.ReadSingleLittleEndian(mData.AsSpan(o));
    private Vector4 Vec4(int o) => new(Float(o), Float(o + 4), Float(o + 8), Float(o + 12));
    private int? Ptr(int o) => mPointers.TryGetValue(o, out var t) ? t : null;
    private string Str(int o) => Ptr(o) is int t ? CString(mData, t, 1024) : null;

    /// <summary>hkArray at <paramref name="o"/>: (data offset, count).</summary>
    private (int Data, int Count) Array(int o)
    {
        int count = Int(o + PointerSize);
        return count <= 0 || Ptr(o) is not int t ? (0, 0) : (t, count);
    }

    public IEnumerable<int> ObjectsOf(string cls) => mObjects.Where(x => x.Class == cls).Select(x => x.Offset);

    public string ClassOf(int offset) => mObjects.FirstOrDefault(x => x.Offset == offset).Class;

    public IEnumerable<string> Classes => mObjects.Select(x => x.Class);

    // ------------------------------------------------------------------ hk2014 x64 layouts
    // hkReferencedObject: vtable 8, memSizeAndRefCount 4 (+4 padding) = 16.

    /// <summary>The first hkaSkeleton of the file.</summary>
    public Skeleton ReadSkeleton(string sourcePath = null)
    {
        int s = ObjectsOf("hkaSkeleton").Cast<int?>().FirstOrDefault() ?? throw new InvalidDataException("No hkaSkeleton found in skeleton file.");
        // hkaSkeleton: name @16, parentIndices @24, bones @40 (hkaBone: name 8, lockTranslation 1 → 16), referencePose @56.
        var (pi, pn) = Array(s + 24);
        var parents = new short[pn];
        for (int i = 0; i < pn; i++) parents[i] = BinaryPrimitives.ReadInt16LittleEndian(mData.AsSpan(pi + i * 2));
        var (bi, bn) = Array(s + 40);
        var bones = new string[bn];
        for (int i = 0; i < bn; i++) bones[i] = Str(bi + i * 16) ?? "";
        var (ri, rn) = Array(s + 56);
        var pose = new BoneTransform[rn];
        for (int i = 0; i < rn; i++) pose[i] = QsTransform(ri + i * 48);
        if (pn != bn || rn != bn) throw new InvalidDataException($"hkaSkeleton: {bn} bones, {pn} parents, {rn} reference transforms.");
        return new Skeleton { Name = Str(s + 16), SourcePath = sourcePath, BoneNames = bones, ParentIndices = parents, ReferencePose = pose };
    }

    private BoneTransform QsTransform(int o)
    {
        var t = Vec4(o); var r = Vec4(o + 16); var sc = Vec4(o + 32);
        return new BoneTransform
        {
            Translation = new Vector3(t.X, t.Y, t.Z),
            Rotation = Quaternion.Normalize(new Quaternion(r.X, r.Y, r.Z, r.W)),
            Scale = new Vector3(sc.X, sc.Y, sc.Z),
        };
    }

    /// <summary>The first animation of the file, expanded onto <paramref name="skeleton"/> (like <see cref="AnimationClip.FromRoot"/>).</summary>
    public AnimationClip ReadAnimation(Skeleton skeleton)
    {
        int anim = -1;
        string cls = null;
        foreach (var (o, c) in mObjects)
            if (c is "hkaSplineCompressedAnimation" or "hkaInterleavedUncompressedAnimation") { anim = o; cls = c; break; }
        if (anim < 0)
        {
            var other = mObjects.Select(x => x.Class).FirstOrDefault(c => c.StartsWith("hka") && c.EndsWith("Animation"));
            throw new NotSupportedException(other != null ? $"Unsupported animation type {other}." : "No animation found.");
        }

        // hkaAnimation: type @16, duration @20, numberOfTransformTracks @24, numberOfFloatTracks @28,
        // extractedMotion @32, annotationTracks @40 → 56.
        float duration = Float(anim + 20);
        int numTracks = Int(anim + 24), numFloats = Int(anim + 28);
        BoneTransform[][] tracks;
        int numFrames;
        float frameDuration;
        if (cls == "hkaSplineCompressedAnimation")
        {
            // numFrames @56, numBlocks @60, maxFramesPerBlock @64, maskAndQuantizationSize @68, blockDuration @72,
            // blockInverseDuration @76, frameDuration @80, blockOffsets @88, floatBlockOffsets @104,
            // transformOffsets @120, floatOffsets @136, data @152, endian @168.
            if (Int(anim + 168) != 0) throw new NotSupportedException("Big-endian animation data is not supported.");
            if (Array(anim + 120).Count != 0 || Array(anim + 136).Count != 0)
                throw new NotSupportedException("Animations with transformOffsets/floatOffsets are not supported.");
            var layout = new SplineLayout
            {
                NumTransformTracks = numTracks,
                NumFloatTracks = numFloats,
                NumFrames = Int(anim + 56),
                NumBlocks = Int(anim + 60),
                MaxFramesPerBlock = Int(anim + 64),
                BlockOffsets = UInts(anim + 88),
                FloatBlockOffsets = UInts(anim + 104),
            };
            if (layout.MaxFramesPerBlock < 2 || layout.MaxFramesPerBlock > 256)
                throw new InvalidDataException($"Unexpected maxFramesPerBlock {layout.MaxFramesPerBlock}.");
            var (di, dn) = Array(anim + 152);
            tracks = SplineCodec.Decode(mData.AsSpan(di, dn).ToArray(), layout);
            numFrames = layout.NumFrames;
            frameDuration = Float(anim + 80);
        }
        else
        {
            // hkaInterleavedUncompressedAnimation: transforms @56 (frame-major), floats @72.
            var (ti, tn) = Array(anim + 56);
            numFrames = numTracks > 0 ? tn / numTracks : 0;
            tracks = new BoneTransform[numTracks][];
            for (int t = 0; t < numTracks; t++)
            {
                tracks[t] = new BoneTransform[numFrames];
                for (int f = 0; f < numFrames; f++) tracks[t][f] = QsTransform(ti + (f * numTracks + t) * 48);
            }
            frameDuration = 0;
        }
        if (frameDuration <= 0) frameDuration = numFrames > 1 ? duration / (numFrames - 1) : 1f / 30f;

        // hkaAnimationBinding: originalSkeletonName @16, animation @24, transformTrackToBoneIndices @32.
        int binding = ObjectsOf("hkaAnimationBinding").Where(b => Ptr(b + 24) == anim).Cast<int?>().FirstOrDefault()
            ?? ObjectsOf("hkaAnimationBinding").Cast<int?>().FirstOrDefault() ?? -1;
        short[] trackToBone;
        if (binding >= 0 && Array(binding + 32) is var (ii, n) && n > 0)
        {
            trackToBone = new short[n];
            for (int i = 0; i < n; i++) trackToBone[i] = BinaryPrimitives.ReadInt16LittleEndian(mData.AsSpan(ii + i * 2));
        }
        else trackToBone = Enumerable.Range(0, numTracks).Select(i => (short)i).ToArray();
        if (trackToBone.Length != numTracks)
            throw new InvalidDataException($"Binding has {trackToBone.Length} entries but the animation has {numTracks} tracks.");
        if (trackToBone.Length > 0 && trackToBone.Max() >= skeleton.BoneCount)
            throw new InvalidDataException($"Skeleton mismatch: binding uses bone {trackToBone.Max()} but the skeleton has {skeleton.BoneCount} bones (animation was made for '{(binding >= 0 ? Str(binding + 16) : "?")}').");

        var frames = new BoneTransform[numFrames][];
        var animated = new bool[skeleton.BoneCount];
        foreach (var b in trackToBone) if (b >= 0) animated[b] = true;
        for (int f = 0; f < numFrames; f++)
        {
            var pose = (BoneTransform[])skeleton.ReferencePose.Clone();
            for (int t = 0; t < tracks.Length; t++)
                if (trackToBone[t] >= 0) pose[trackToBone[t]] = tracks[t][f];
            frames[f] = pose;
        }
        return new AnimationClip
        {
            Skeleton = skeleton, FrameDuration = frameDuration, Frames = frames, AnimatedBones = animated,
            RootMotion = ReadRootMotion(Ptr(anim + 32)),
        };
    }

    private uint[] UInts(int o)
    {
        var (i, n) = Array(o);
        var r = new uint[n];
        for (int k = 0; k < n; k++) r[k] = BinaryPrimitives.ReadUInt32LittleEndian(mData.AsSpan(i + k * 4));
        return r;
    }

    private RootMotion ReadRootMotion(int? motion)
    {
        if (motion is not int m || ClassOf(m) != "hkaDefaultAnimatedReferenceFrame") return new RootMotion();
        // hkaAnimatedReferenceFrame: frameType @16; hkaDefaultAnimatedReferenceFrame: up @32, forward @48,
        // duration @64, referenceFrameSamples @72.
        var (si, sn) = Array(m + 72);
        var samples = new Vector4[sn];
        for (int i = 0; i < sn; i++) samples[i] = Vec4(si + i * 16);
        return new RootMotion { Up = Vec4(m + 32), Forward = Vec4(m + 48), Samples = samples };
    }
}
