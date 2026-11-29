// Decoder for hkaSplineCompressedAnimation data. Based on the format as implemented by
// SoulsAssetPipeline's SplineCompressedAnimation.cs (Meowmaritus, Katalash), itself
// adapted from HavokLib's hkaSplineDecompressor (Lukas Cone). GPL-3.0.
//
// The encoder writes every frame as a degree-1 control point, so the stored curve passes
// exactly through each original frame (no curve fitting, only quantization).

using System.Buffers.Binary;
using System.Numerics;

namespace AutoRetargetter.Core.Havok;

using AutoRetargetter.Core;

public sealed class SplineLayout
{
    public int NumTransformTracks;
    public int NumFloatTracks;
    public int NumFrames;
    public int NumBlocks;
    public int MaxFramesPerBlock;
    public uint[] BlockOffsets;
    public uint[] FloatBlockOffsets;

    public int FirstFrameOfBlock(int block) => block * (MaxFramesPerBlock - 1);

    public int FramesInBlock(int block) => Math.Min(MaxFramesPerBlock, NumFrames - FirstFrameOfBlock(block));

    public int BlockOfFrame(int frame) => Math.Min(frame / (MaxFramesPerBlock - 1), NumBlocks - 1);
}

public static class SplineCodec
{
    private const byte StaticX = 0x01, StaticY = 0x02, StaticZ = 0x04, StaticW = 0x08;
    private const byte SplineX = 0x10, SplineY = 0x20, SplineZ = 0x40, SplineW = 0x80;

    private enum RotQuant { Polar32 = 0, ThreeComp40 = 1, ThreeComp48 = 2, ThreeComp24 = 3, Straight16 = 4, Uncompressed = 5 }

    // ---------------------------------------------------------------- decoding

    /// <summary>Decodes every frame of every transform track: result[track][frame].</summary>
    public static BoneTransform[][] Decode(byte[] data, SplineLayout layout)
    {
        var result = new BoneTransform[layout.NumTransformTracks][];
        for (int t = 0; t < result.Length; t++)
            result[t] = new BoneTransform[layout.NumFrames];

        for (int block = 0; block < layout.NumBlocks; block++)
        {
            var reader = new Reader(data, (int)layout.BlockOffsets[block]);
            var tracks = ReadBlock(reader, layout.NumTransformTracks);

            int first = layout.FirstFrameOfBlock(block);
            for (int frame = first; frame < layout.NumFrames; frame++)
            {
                if (layout.BlockOfFrame(frame) != block) continue;
                float local = frame - first;
                for (int t = 0; t < tracks.Length; t++)
                    result[t][frame] = tracks[t].Sample(local);
            }
        }
        return result;
    }

    private sealed class Reader
    {
        private readonly byte[] mData;
        public int Pos;
        public Reader(byte[] data, int pos) { mData = data; Pos = pos; }
        public byte U8() => mData[Pos++];
        public ushort U16() { var v = BinaryPrimitives.ReadUInt16LittleEndian(mData.AsSpan(Pos)); Pos += 2; return v; }
        public short S16() { var v = BinaryPrimitives.ReadInt16LittleEndian(mData.AsSpan(Pos)); Pos += 2; return v; }
        public uint U32() { var v = BinaryPrimitives.ReadUInt32LittleEndian(mData.AsSpan(Pos)); Pos += 4; return v; }
        public float F32() { var v = BinaryPrimitives.ReadSingleLittleEndian(mData.AsSpan(Pos)); Pos += 4; return v; }
        public void Align(int n) { if (n > 1) Pos = (Pos + n - 1) / n * n; }
    }

    private sealed class Curve<T>
    {
        public int Degree;
        public byte[] Knots;
        public T[] Points;
    }

    private sealed class VectorChannel
    {
        public float?[] Statics = new float?[3];   // static value per component (null = default)
        public Curve<float>[] Splines = new Curve<float>[3];
        public float Default;

        public Vector3 Sample(float frame)
        {
            float C(int i) => Splines[i] != null ? Evaluate(Splines[i], frame) : Statics[i] ?? Default;
            return new Vector3(C(0), C(1), C(2));
        }
    }

    private sealed class DecodedTrack
    {
        public VectorChannel Translation, Scale;
        public Quaternion? StaticRotation;
        public Curve<Quaternion> SplineRotation;

        public BoneTransform Sample(float frame)
        {
            var q = SplineRotation != null ? EvaluateQuat(SplineRotation, frame) : StaticRotation ?? Quaternion.Identity;
            return new BoneTransform
            {
                Translation = Translation.Sample(frame),
                Rotation = Quaternion.Normalize(q),
                Scale = Scale.Sample(frame),
            };
        }
    }

    private static DecodedTrack[] ReadBlock(Reader r, int numTracks)
    {
        var masks = new (byte Quant, byte Pos, byte Rot, byte Scale)[numTracks];
        for (int i = 0; i < numTracks; i++)
            masks[i] = (r.U8(), r.U8(), r.U8(), r.U8());
        r.Align(4);

        var tracks = new DecodedTrack[numTracks];
        for (int i = 0; i < numTracks; i++)
        {
            var m = masks[i];
            int posQuant = m.Quant & 3;
            var rotQuant = (RotQuant)((m.Quant >> 2) & 0xF);
            int scaleQuant = (m.Quant >> 6) & 3;

            var track = new DecodedTrack();
            track.Translation = ReadVector(r, m.Pos, posQuant, 0f);
            r.Align(4);

            if ((m.Rot & 0xF0) != 0)
            {
                track.SplineRotation = ReadCurveHeader<Quaternion>(r);
                r.Align(RotationAlign(rotQuant));
                for (int k = 0; k < track.SplineRotation.Points.Length; k++)
                    track.SplineRotation.Points[k] = ReadQuat(r, rotQuant);
            }
            else if ((m.Rot & 0x0F) != 0)
            {
                r.Align(RotationAlign(rotQuant));
                track.StaticRotation = ReadQuat(r, rotQuant);
            }
            r.Align(4);

            track.Scale = ReadVector(r, m.Scale, scaleQuant, 1f);
            r.Align(4);
            tracks[i] = track;
        }
        return tracks;
    }

    private static VectorChannel ReadVector(Reader r, byte flags, int quant, float defaultValue)
    {
        var ch = new VectorChannel { Default = defaultValue };
        bool anySpline = (flags & (SplineX | SplineY | SplineZ)) != 0;
        if (!anySpline)
        {
            for (int c = 0; c < 3; c++)
                if ((flags & (StaticX << c)) != 0)
                    ch.Statics[c] = r.F32();
            return ch;
        }

        var header = ReadCurveHeader<float>(r);
        r.Align(4);
        var min = new float[3];
        var max = new float[3];
        for (int c = 0; c < 3; c++)
        {
            if ((flags & (SplineX << c)) != 0)
            {
                min[c] = r.F32();
                max[c] = r.F32();
                ch.Splines[c] = new Curve<float> { Degree = header.Degree, Knots = header.Knots, Points = new float[header.Points.Length] };
            }
            else if ((flags & (StaticX << c)) != 0)
            {
                ch.Statics[c] = r.F32();
            }
        }
        for (int k = 0; k < header.Points.Length; k++)
        {
            for (int c = 0; c < 3; c++)
            {
                if (ch.Splines[c] == null) continue;
                float ratio = quant == 0 ? r.U8() / 255f : r.U16() / 65535f;
                ch.Splines[c].Points[k] = min[c] + (max[c] - min[c]) * ratio;
            }
        }
        return ch;
    }

    private static Curve<T> ReadCurveHeader<T>(Reader r)
    {
        int numItems = r.S16();
        int degree = r.U8();
        var knots = new byte[numItems + degree + 2];
        for (int i = 0; i < knots.Length; i++)
            knots[i] = r.U8();
        return new Curve<T> { Degree = degree, Knots = knots, Points = new T[numItems + 1] };
    }

    private static int RotationAlign(RotQuant q) => q switch
    {
        RotQuant.Polar32 => 4,
        RotQuant.ThreeComp40 => 1,
        RotQuant.ThreeComp48 => 2,
        RotQuant.ThreeComp24 => 1,
        RotQuant.Straight16 => 2,
        RotQuant.Uncompressed => 4,
        _ => throw new InvalidDataException($"Unknown rotation quantization {q}."),
    };

    private static Quaternion ReadQuat(Reader r, RotQuant q) => q switch
    {
        RotQuant.Polar32 => ReadPolar32(r),
        RotQuant.ThreeComp40 => ReadThreeComp40(r),
        RotQuant.ThreeComp48 => ReadThreeComp48(r),
        RotQuant.Uncompressed => new Quaternion(r.F32(), r.F32(), r.F32(), r.F32()),
        _ => throw new NotSupportedException($"Rotation quantization {q} is not supported."),
    };

    private static Quaternion ReadPolar32(Reader r)
    {
        const uint rMask = (1 << 10) - 1;
        const float rFrac = 1.0f / rMask;
        const float pi2 = MathF.PI / 2, pi4 = MathF.PI / 4, phiFrac = pi2 / 511.0f;

        uint v = r.U32();
        float rr = BitConverter.Int32BitsToSingle((int)((v >> 18) & rMask)) * rFrac;
        rr = 1.0f - rr * rr;
        float phiTheta = v & 0x3FFFF;
        float phi = MathF.Floor(MathF.Sqrt(phiTheta));
        float theta = 0;
        if (phi > 0)
        {
            theta = pi4 * (phiTheta - phi * phi) / phi;
            phi = phiFrac * phi;
        }
        float mag = MathF.Sqrt(1.0f - rr * rr);
        var q = new Quaternion(MathF.Sin(phi) * MathF.Cos(theta) * mag, MathF.Sin(phi) * MathF.Sin(theta) * mag, MathF.Cos(phi) * mag, rr);
        if ((v & 0x10000000) != 0) q.X = -q.X;
        if ((v & 0x20000000) != 0) q.Y = -q.Y;
        if ((v & 0x40000000) != 0) q.Z = -q.Z;
        if ((v & 0x80000000) != 0) q.W = -q.W;
        return q;
    }

    private static Quaternion ReadThreeComp40(Reader r)
    {
        const ulong mask = (1 << 12) - 1;
        const int half = (int)(mask >> 1);
        const float frac = 0.000345436f;
        ulong v = 0;
        for (int i = 0; i < 5; i++)
            v |= (ulong)r.U8() << (8 * i);
        var c = new[]
        {
            ((int)(v & mask) - half) * frac,
            ((int)((v >> 12) & mask) - half) * frac,
            ((int)((v >> 24) & mask) - half) * frac,
        };
        return Rebuild(c, (int)((v >> 36) & 3), ((v >> 38) & 1) != 0);
    }

    private static Quaternion ReadThreeComp48(Reader r)
    {
        const int mask = (1 << 15) - 1;
        const int half = mask >> 1;
        const float frac = 0.000043161f;
        short x = r.S16(), y = r.S16(), z = r.S16();
        int shift = ((y >> 14) & 2) | ((x >> 15) & 1);
        bool negative = (z >> 15) != 0;
        var c = new[]
        {
            ((x & mask) - half) * frac,
            ((y & mask) - half) * frac,
            ((z & mask) - half) * frac,
        };
        return Rebuild(c, shift, negative);
    }

    private static Quaternion Rebuild(float[] three, int droppedIndex, bool negative)
    {
        var q = new float[4];
        for (int i = 0, k = 0; i < 4; i++)
            if (i != droppedIndex) q[i] = three[k++];
        float sq = 1.0f - three[0] * three[0] - three[1] * three[1] - three[2] * three[2];
        q[droppedIndex] = sq <= 0 ? 0 : MathF.Sqrt(sq) * (negative ? -1 : 1);
        return new Quaternion(q[0], q[1], q[2], q[3]);
    }

    // de Boor evaluation of a clamped B-spline with byte knots.
    private static int FindSpan(byte[] knots, int degree, int numPoints, float u)
    {
        if (u >= knots[numPoints]) return numPoints - 1;
        if (u <= knots[degree]) return degree;
        int low = degree, high = numPoints, mid = (low + high) / 2;
        while (u < knots[mid] || u >= knots[mid + 1])
        {
            if (u < knots[mid]) high = mid; else low = mid;
            mid = (low + high) / 2;
        }
        return mid;
    }

    private static float Evaluate(Curve<float> c, float u)
    {
        int p = c.Degree, k = FindSpan(c.Knots, p, c.Points.Length, u);
        var d = new float[p + 1];
        for (int j = 0; j <= p; j++) d[j] = c.Points[j + k - p];
        for (int r = 1; r <= p; r++)
            for (int j = p; j >= r; j--)
            {
                float den = c.Knots[j + 1 + k - r] - c.Knots[j + k - p];
                float a = den == 0 ? 0 : (u - c.Knots[j + k - p]) / den;
                d[j] = (1 - a) * d[j - 1] + a * d[j];
            }
        return d[p];
    }

    private static Quaternion EvaluateQuat(Curve<Quaternion> c, float u)
    {
        int p = c.Degree, k = FindSpan(c.Knots, p, c.Points.Length, u);
        var d = new Vector4[p + 1];
        for (int j = 0; j <= p; j++)
        {
            var q = c.Points[j + k - p];
            d[j] = new Vector4(q.X, q.Y, q.Z, q.W);
        }
        for (int r = 1; r <= p; r++)
            for (int j = p; j >= r; j--)
            {
                float den = c.Knots[j + 1 + k - r] - c.Knots[j + k - p];
                float a = den == 0 ? 0 : (u - c.Knots[j + k - p]) / den;
                d[j] = (1 - a) * d[j - 1] + a * d[j];
            }
        return new Quaternion(d[p].X, d[p].Y, d[p].Z, d[p].W);
    }

    // ---------------------------------------------------------------- encoding

    private const float ConstantEpsilon = 1e-6f;
    private const float QuatEpsilon = 1e-5f; // below the THREECOMP48 step (~4.3e-5)

    private static float MaxDiff(Quaternion a, Quaternion b)
    {
        if (Quaternion.Dot(a, b) < 0) b = -b;
        return MathF.Max(MathF.Max(MathF.Abs(a.X - b.X), MathF.Abs(a.Y - b.Y)), MathF.Max(MathF.Abs(a.Z - b.Z), MathF.Abs(a.W - b.W)));
    }

    /// <summary>
    /// Encodes frames[track][frame] using the block layout of <paramref name="layout"/>
    /// (same block count / frames per block as the source). Float-track sections are copied
    /// unchanged from <paramref name="originalData"/>. Returns the new data and offsets.
    /// </summary>
    public static (byte[] Data, uint[] BlockOffsets, uint[] FloatBlockOffsets) Encode(
        BoneTransform[][] frames, SplineLayout layout, byte[] originalData)
    {
        var w = new Writer();
        var blockOffsets = new uint[layout.NumBlocks];
        var floatOffsets = new uint[layout.NumBlocks];

        for (int block = 0; block < layout.NumBlocks; block++)
        {
            w.Align(16);
            int blockStart = w.Length;
            blockOffsets[block] = (uint)blockStart;

            int first = layout.FirstFrameOfBlock(block);
            int count = layout.FramesInBlock(block);
            var tracks = new EncodedTrack[frames.Length];
            for (int t = 0; t < frames.Length; t++)
                tracks[t] = EncodedTrack.Build(frames[t], first, count);

            foreach (var tr in tracks)
            {
                w.U8(tr.QuantByte);
                w.U8(tr.Pos.Flags);
                w.U8(tr.RotFlags);
                w.U8(tr.Scale.Flags);
            }
            w.Align(4);

            foreach (var tr in tracks)
            {
                WriteVector(w, tr.Pos, count);
                w.Align(4);
                WriteRotation(w, tr, count);
                w.Align(4);
                WriteVector(w, tr.Scale, count);
                w.Align(4);
            }

            w.Align(4);
            floatOffsets[block] = (uint)(w.Length - blockStart);
            w.Bytes(OriginalFloatSection(originalData, layout, block));
        }
        w.Align(16);
        return (w.ToArray(), blockOffsets, floatOffsets);
    }

    private static byte[] OriginalFloatSection(byte[] data, SplineLayout layout, int block)
    {
        if (layout.NumFloatTracks == 0) return Array.Empty<byte>();
        int start = (int)(layout.BlockOffsets[block] + layout.FloatBlockOffsets[block]);
        int end = block + 1 < layout.NumBlocks ? (int)layout.BlockOffsets[block + 1] : data.Length;
        return data.AsSpan(start, end - start).ToArray();
    }

    private sealed class VectorEncoding
    {
        public byte Flags;
        public float[] Static = new float[3];
        public float[] Min = new float[3], Max = new float[3];
        public float[][] Values = new float[3][];
        public bool AnySpline => (Flags & (SplineX | SplineY | SplineZ)) != 0;

        public static VectorEncoding Build(float[][] components, float defaultValue)
        {
            var e = new VectorEncoding();
            for (int c = 0; c < 3; c++)
            {
                var v = components[c];
                float min = v.Min(), max = v.Max();
                if (max - min <= ConstantEpsilon)
                {
                    if (MathF.Abs(v[0] - defaultValue) > ConstantEpsilon)
                    {
                        e.Flags |= (byte)(StaticX << c);
                        e.Static[c] = v[0];
                    }
                }
                else
                {
                    e.Flags |= (byte)(SplineX << c);
                    e.Min[c] = min;
                    e.Max[c] = max;
                    e.Values[c] = v;
                }
            }
            return e;
        }
    }

    private sealed class EncodedTrack
    {
        public VectorEncoding Pos, Scale;
        public byte RotFlags;
        public Quaternion[] Rotations;  // hemisphere-consistent
        public byte QuantByte => (byte)(1 /* pos BITS16 */ | ((int)RotQuant.ThreeComp48 << 2) | (1 /* scale BITS16 */ << 6));

        public static EncodedTrack Build(BoneTransform[] track, int first, int count)
        {
            var e = new EncodedTrack();
            float[][] Comp(Func<BoneTransform, Vector3> sel) => new[]
            {
                Enumerable.Range(first, count).Select(f => sel(track[f]).X).ToArray(),
                Enumerable.Range(first, count).Select(f => sel(track[f]).Y).ToArray(),
                Enumerable.Range(first, count).Select(f => sel(track[f]).Z).ToArray(),
            };
            e.Pos = VectorEncoding.Build(Comp(x => x.Translation), 0f);
            e.Scale = VectorEncoding.Build(Comp(x => x.Scale), 1f);

            var rot = new Quaternion[count];
            for (int i = 0; i < count; i++)
            {
                var q = Quaternion.Normalize(track[first + i].Rotation);
                if (i > 0 && Quaternion.Dot(q, rot[i - 1]) < 0) q = -q;
                rot[i] = q;
            }
            e.Rotations = rot;

            // Compare components (a dot-product threshold is far too loose for small angles).
            bool constant = rot.All(q => MaxDiff(q, rot[0]) <= QuatEpsilon);
            bool identity = constant && MaxDiff(rot[0], Quaternion.Identity) <= QuatEpsilon;
            e.RotFlags = identity ? (byte)0 : constant ? (byte)(StaticX | StaticY | StaticZ | StaticW) : (byte)(SplineX | SplineY | SplineZ | SplineW);
            return e;
        }
    }

    private static void WriteCurveHeader(Writer w, int count)
    {
        // Degree 1, one control point per frame, clamped knots: 0, 0, 1, ..., n-1, n-1.
        w.S16((short)(count - 1));
        w.U8(1);
        w.U8(0);
        for (int i = 0; i < count; i++) w.U8((byte)i);
        w.U8((byte)(count - 1));
    }

    private static void WriteVector(Writer w, VectorEncoding e, int count)
    {
        if (!e.AnySpline)
        {
            for (int c = 0; c < 3; c++)
                if ((e.Flags & (StaticX << c)) != 0) w.F32(e.Static[c]);
            return;
        }

        WriteCurveHeader(w, count);
        w.Align(4);
        for (int c = 0; c < 3; c++)
        {
            if ((e.Flags & (SplineX << c)) != 0) { w.F32(e.Min[c]); w.F32(e.Max[c]); }
            else if ((e.Flags & (StaticX << c)) != 0) w.F32(e.Static[c]);
        }
        for (int k = 0; k < count; k++)
        {
            for (int c = 0; c < 3; c++)
            {
                if ((e.Flags & (SplineX << c)) == 0) continue;
                float range = e.Max[c] - e.Min[c];
                int q = (int)MathF.Round((e.Values[c][k] - e.Min[c]) / range * 65535f);
                w.U16((ushort)Math.Clamp(q, 0, 65535));
            }
        }
    }

    private static void WriteRotation(Writer w, EncodedTrack t, int count)
    {
        if ((t.RotFlags & 0xF0) != 0)
        {
            WriteCurveHeader(w, count);
            w.Align(RotationAlign(RotQuant.ThreeComp48));
            foreach (var q in t.Rotations) WriteThreeComp48(w, q);
        }
        else if ((t.RotFlags & 0x0F) != 0)
        {
            w.Align(RotationAlign(RotQuant.ThreeComp48));
            WriteThreeComp48(w, t.Rotations[0]);
        }
    }

    private static void WriteThreeComp48(Writer w, Quaternion q)
    {
        const int half = ((1 << 15) - 1) >> 1;
        const float frac = 0.000043161f;
        var c = new[] { q.X, q.Y, q.Z, q.W };
        int dropped = 0;
        for (int i = 1; i < 4; i++)
            if (MathF.Abs(c[i]) > MathF.Abs(c[dropped])) dropped = i;

        var stored = new ushort[3];
        for (int i = 0, k = 0; i < 4; i++)
        {
            if (i == dropped) continue;
            int v = (int)MathF.Round(c[i] / frac) + half;
            stored[k++] = (ushort)Math.Clamp(v, 0, 0x7FFF);
        }
        stored[0] |= (ushort)((dropped & 1) << 15);
        stored[1] |= (ushort)(((dropped >> 1) & 1) << 15);
        stored[2] |= (ushort)((c[dropped] < 0 ? 1 : 0) << 15);
        foreach (var s in stored) w.U16(s);
    }

    private sealed class Writer
    {
        private readonly MemoryStream mStream = new();
        public int Length => (int)mStream.Length;
        public void U8(byte v) => mStream.WriteByte(v);
        public void U16(ushort v) { Span<byte> b = stackalloc byte[2]; BinaryPrimitives.WriteUInt16LittleEndian(b, v); mStream.Write(b); }
        public void S16(short v) { Span<byte> b = stackalloc byte[2]; BinaryPrimitives.WriteInt16LittleEndian(b, v); mStream.Write(b); }
        public void F32(float v) { Span<byte> b = stackalloc byte[4]; BinaryPrimitives.WriteSingleLittleEndian(b, v); mStream.Write(b); }
        public void Bytes(byte[] v) => mStream.Write(v);
        public void Align(int n) { while (mStream.Length % n != 0) mStream.WriteByte(0); }
        public byte[] ToArray() => mStream.ToArray();
    }
}
