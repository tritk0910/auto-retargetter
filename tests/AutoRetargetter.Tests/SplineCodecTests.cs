using System.Numerics;
using AutoRetargetter.Core;
using AutoRetargetter.Core.Havok;

namespace AutoRetargetter.Tests;

public class SplineCodecTests
{
    private const float MaxRotErrDeg = 0.05f;
    private const float MaxRelTransErr = 1e-4f;

    private static SplineLayout Layout(int tracks, int frames) => new()
    {
        NumTransformTracks = tracks,
        NumFloatTracks = 0,
        NumFrames = frames,
        NumBlocks = Math.Max(1, (int)Math.Ceiling((frames - 1) / 255.0)),
        MaxFramesPerBlock = 256,
    };

    private static BoneTransform[][] RoundTrip(BoneTransform[][] tracks, int frames)
    {
        var layout = Layout(tracks.Length, frames);
        var (data, blocks, floats) = SplineCodec.Encode(tracks, layout, Array.Empty<byte>());
        Assert.Equal(layout.NumBlocks, blocks.Length);
        Assert.All(blocks, b => Assert.Equal(0u, b % 16));
        layout.BlockOffsets = blocks;
        layout.FloatBlockOffsets = floats;
        return SplineCodec.Decode(data, layout);
    }

    /// <summary>Builds a set of tracks of every kind: random, constant, identity, smooth, scaled, partially constant.</summary>
    private static BoneTransform[][] MakeTracks(int frames, int seed)
    {
        var rng = new Random(seed);
        var list = new List<BoneTransform[]>();

        // 0: fully random rotation + translation every frame (worst case, incl. hemisphere flips).
        list.Add(Enumerable.Range(0, frames).Select(_ => new BoneTransform
        {
            Rotation = MathUtil.RandomRotation(rng), Translation = MathUtil.RandomVector(rng, 2.5f), Scale = Vector3.One,
        }).ToArray());

        // 1: constant non-identity.
        var cr = MathUtil.RandomRotation(rng);
        var ct = new Vector3(0.1f, -1.25f, 3f);
        list.Add(Enumerable.Range(0, frames).Select(_ => new BoneTransform { Rotation = cr, Translation = ct, Scale = Vector3.One }).ToArray());

        // 2: identity track.
        list.Add(Enumerable.Range(0, frames).Select(_ => BoneTransform.Identity).ToArray());

        // 3: smooth motion with sign flips of the stored quaternion (q and -q are the same rotation).
        list.Add(Enumerable.Range(0, frames).Select(f => new BoneTransform
        {
            Rotation = Quaternion.Multiply(Quaternion.CreateFromYawPitchRoll(0.02f * f, MathF.Sin(f * 0.1f), 0.5f), f % 3 == 0 ? -1f : 1f),
            Translation = new Vector3(MathF.Sin(f * 0.05f), 0.001f * f, 7f),
            Scale = Vector3.One,
        }).ToArray());

        // 4: animated scale, tiny translation range.
        list.Add(Enumerable.Range(0, frames).Select(f => new BoneTransform
        {
            Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 3.1f),
            Translation = new Vector3(1e-3f * MathF.Cos(f), 0, 0),
            Scale = new Vector3(1 + 0.5f * MathF.Sin(f * 0.2f), 1, 0.25f),
        }).ToArray());

        // 5: rotation close to 180° (w ≈ 0) and near-identity jitter.
        list.Add(Enumerable.Range(0, frames).Select(f => new BoneTransform
        {
            Rotation = Quaternion.Normalize(f % 2 == 0
                ? new Quaternion(1, 0, 0, 1e-4f * f)
                : new Quaternion(1e-4f, -2e-4f, 0, 1)),
            Translation = Vector3.Zero,
            Scale = Vector3.One,
        }).ToArray());

        return list.ToArray();
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(255)]
    [InlineData(256)]
    [InlineData(257)]
    [InlineData(258)]
    [InlineData(511)]
    [InlineData(600)]
    public void RoundTripWithinQuantization(int frames)
    {
        var tracks = MakeTracks(frames, seed: frames);
        var decoded = RoundTrip(tracks, frames);
        Assert.Equal(tracks.Length, decoded.Length);

        for (int t = 0; t < tracks.Length; t++)
        {
            Assert.Equal(frames, decoded[t].Length);
            var min = new Vector3(float.MaxValue);
            var max = new Vector3(float.MinValue);
            foreach (var b in tracks[t]) { min = Vector3.Min(min, b.Translation); max = Vector3.Max(max, b.Translation); }
            var range = max - min;
            var smin = new Vector3(float.MaxValue);
            var smax = new Vector3(float.MinValue);
            foreach (var b in tracks[t]) { smin = Vector3.Min(smin, b.Scale); smax = Vector3.Max(smax, b.Scale); }
            var srange = smax - smin;

            for (int f = 0; f < frames; f++)
            {
                var a = tracks[t][f];
                var d = decoded[t][f];
                float rotErr = MathUtil.AngleDeg(a.Rotation, d.Rotation);
                Assert.True(rotErr < MaxRotErrDeg, $"track {t} frame {f}: rotation error {rotErr}°");
                for (int c = 0; c < 3; c++)
                {
                    float err = MathF.Abs(a.Translation[c] - d.Translation[c]);
                    float allowed = Math.Max(range[c], 1e-6f) * MaxRelTransErr;
                    Assert.True(err <= allowed, $"track {t} frame {f} comp {c}: translation error {err} (range {range[c]})");
                    float serr = MathF.Abs(a.Scale[c] - d.Scale[c]);
                    Assert.True(serr <= Math.Max(srange[c], 1e-6f) * MaxRelTransErr, $"track {t} frame {f} comp {c}: scale error {serr}");
                }
            }
        }
    }

    [Fact]
    public void ConstantAndIdentityTracksAreExact()
    {
        var tracks = MakeTracks(300, 7);
        var decoded = RoundTrip(tracks, 300);
        for (int f = 0; f < 300; f++)
        {
            Assert.Equal(tracks[1][f].Translation, decoded[1][f].Translation); // static floats are stored verbatim
            Assert.Equal(Vector3.Zero, decoded[2][f].Translation);
            Assert.Equal(Vector3.One, decoded[2][f].Scale);
            Assert.True(MathUtil.AngleDeg(Quaternion.Identity, decoded[2][f].Rotation) < 1e-3f);
        }
    }

    [Fact]
    public void ConstantTracksTakeLessSpaceThanAnimatedOnes()
    {
        int frames = 100;
        var still = new[] { Enumerable.Range(0, frames).Select(_ => BoneTransform.Identity).ToArray() };
        var moving = new[] { MakeTracks(frames, 1)[0] };
        var (d1, _, _) = SplineCodec.Encode(still, Layout(1, frames), Array.Empty<byte>());
        var (d2, _, _) = SplineCodec.Encode(moving, Layout(1, frames), Array.Empty<byte>());
        Assert.True(d1.Length < 32, $"identity track used {d1.Length} bytes");
        Assert.True(d2.Length > frames * 6);
    }

    [DataFact]
    public void ReEncodingVanillaAnimationReproducesIt()
    {
        var root = HkFile.Load(Data.GeniAnim, Data.GeniCompendium);
        var (anim, _) = HkFile.FindAnimations(root).First();
        var spline = new SplineAnimation(anim);
        var original = spline.DecodeTracks();
        spline.ReplaceTracks(original);
        var again = new SplineAnimation(anim).DecodeTracks();
        for (int t = 0; t < original.Length; t++)
            for (int f = 0; f < original[t].Length; f++)
            {
                Assert.True(MathUtil.AngleDeg(original[t][f].Rotation, again[t][f].Rotation) < MaxRotErrDeg);
                Assert.True(Vector3.Distance(original[t][f].Translation, again[t][f].Translation) < 1e-3f);
            }
    }
}
