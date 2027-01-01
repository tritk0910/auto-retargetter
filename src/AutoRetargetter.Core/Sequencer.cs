using System.Numerics;

namespace AutoRetargetter.Core;

/// <summary>
/// One entry of a combo sequence, modelled on Souls AI Studio's combo entries
/// (NewCombo.Entry): the clip plays from <see cref="StartFrame"/> to <see cref="EndFrame"/>;
/// when it reaches its end frame the next entry starts at that entry's start frame and is
/// cross-faded in over its <see cref="BlendFrames"/> while the previous clip keeps playing.
/// </summary>
public sealed class SequenceEntry
{
    public AnimationClip Clip { get; set; }
    /// <summary>First frame played (in the clip's own frames, fractional allowed).</summary>
    public float StartFrame { get; set; }
    /// <summary>Frame at which the next entry takes over. Null = clip's last frame.</summary>
    public float? EndFrame { get; set; }
    /// <summary>Cross-fade length into this entry, in this clip's frames (ignored for the first entry).</summary>
    public float BlendFrames { get; set; } = 6;
    /// <summary>Final blend weight of this entry against the previous one (1 = fully replaces).</summary>
    public float Weight { get; set; } = 1;
    /// <summary>Loop the clip when playback passes its last frame.</summary>
    public bool IsLoop { get; set; }

    public float ResolvedEnd => EndFrame ?? Math.Max(0, Clip.FrameCount - 1);
    public float PlayedFrames => Math.Max(0, ResolvedEnd - StartFrame);
}

public enum BlendCurve { Linear, SmoothStep }

/// <summary>Where one sequence entry sits on the output timeline (output frames) and which clip frames it plays.</summary>
public sealed class SequenceSegment
{
    public int Index;
    /// <summary>Output frames: entry start, entry end (= next entry's start), end of its cross-fade window.</summary>
    public float Start, End, BlendEnd;
    /// <summary>Clip frames played: <see cref="ClipStart"/> plays at <see cref="Start"/>, <see cref="ClipEnd"/> at <see cref="End"/>.</summary>
    public float ClipStart, ClipEnd;
    public int ClipFrames;
    /// <summary>Output frames per clip frame (clip frame duration / output frame duration).</summary>
    public float Scale;

    /// <summary>Output frame at which clip frame <paramref name="clipFrame"/> plays (also outside the played part).</summary>
    public float OutputFrame(float clipFrame) => Start + (clipFrame - ClipStart) * Scale;
    /// <summary>Clip frame playing at output frame <paramref name="outputFrame"/>.</summary>
    public float ClipFrame(float outputFrame) => ClipStart + (outputFrame - Start) / Math.Max(1e-6f, Scale);
}

public static class Sequencer
{
    /// <summary>
    /// Bakes a combo into one clip. All entries must use the same skeleton. Output frame rate
    /// is <paramref name="fps"/> (default: the first clip's).
    /// </summary>
    public static AnimationClip Build(IReadOnlyList<SequenceEntry> entries, float? fps = null, BlendCurve curve = BlendCurve.SmoothStep)
    {
        if (entries == null || entries.Count == 0) throw new ArgumentException("Sequence is empty.");
        var skel = entries[0].Clip.Skeleton;
        if (entries.Any(e => e.Clip.Skeleton.BoneCount != skel.BoneCount))
            throw new InvalidOperationException("All sequence entries must use the same skeleton.");

        float dt = fps is > 0 ? 1f / fps.Value : entries[0].Clip.FrameDuration;

        // Start time of each entry on the output timeline (seconds).
        var starts = new float[entries.Count];
        float total = 0;
        for (int i = 0; i < entries.Count; i++)
        {
            starts[i] = total;
            total += entries[i].PlayedFrames * entries[i].Clip.FrameDuration;
        }
        int outFrames = Math.Max(1, (int)MathF.Round(total / dt) + 1);

        var frames = new BoneTransform[outFrames][];
        var rootMotion = new Vector4[outFrames];
        Vector3 accPos = Vector3.Zero;
        float accYaw = 0;
        // Clip frame each entry was sampled at on the previous output frame (null = not yet playing).
        var lastFrame = new float?[entries.Count];
        // Whether an entry's root motion up to its end frame has been accounted for (cross-fade or hard cut).
        var handedOver = new bool[entries.Count];

        for (int f = 0; f < outFrames; f++)
        {
            float time = Math.Min(f * dt, total);
            int cur = ActiveIndex(starts, time, entries.Count);
            var e = entries[cur];
            float local = time - starts[cur];
            float curFrame = ClipFrame(e, e.StartFrame + local / e.Clip.FrameDuration);
            var pose = e.Clip.SamplePose(curFrame);

            // Weight of the current entry against the previous one (cross-fade window).
            int prev = cur - 1;
            float w = 1;
            if (prev >= 0)
            {
                float blendTime = e.BlendFrames * e.Clip.FrameDuration;
                float a = blendTime > 0 ? Math.Clamp(local / blendTime, 0, 1) : 1;
                if (curve == BlendCurve.SmoothStep) a = a * a * (3 - 2 * a);
                w = a * e.Weight;
            }

            float prevFrame = 0;
            if (prev >= 0 && w < 1)
            {
                var pe = entries[prev];
                // The previous clip keeps playing past its end frame (clamped / looped).
                prevFrame = ClipFrame(pe, pe.ResolvedEnd + local / pe.Clip.FrameDuration);
                pose = Pose.Lerp(pe.Clip.SamplePose(prevFrame), pose, w);
            }
            frames[f] = pose;

            // Root motion: integrate weighted per-frame deltas in character-local space.
            if (f > 0)
            {
                // Hard cut: the previous entry played up to its end frame before this one started.
                // Add that remaining travel, otherwise the last frame of its root motion is lost.
                if (prev >= 0 && w >= 1 && !handedOver[prev] && lastFrame[prev] is float lp)
                {
                    var pe = entries[prev];
                    var (tPos, tYaw) = LocalDelta(pe, lp, ClipFrame(pe, pe.ResolvedEnd));
                    accPos += Vector3.Transform(tPos, Quaternion.CreateFromAxisAngle(Vector3.UnitY, accYaw));
                    accYaw += tYaw;
                }
                if (prev >= 0) handedOver[prev] = true;

                var (dPos, dYaw) = LocalDelta(e, lastFrame[cur] ?? e.StartFrame, curFrame);
                if (prev >= 0 && w < 1)
                {
                    var pe = entries[prev];
                    var (pPos, pYaw) = LocalDelta(pe, lastFrame[prev] ?? pe.ResolvedEnd, prevFrame);
                    dPos = Vector3.Lerp(pPos, dPos, w);
                    dYaw = pYaw + (dYaw - pYaw) * w;
                }
                accPos += Vector3.Transform(dPos, Quaternion.CreateFromAxisAngle(Vector3.UnitY, accYaw));
                accYaw += dYaw;
            }
            rootMotion[f] = new Vector4(accPos, accYaw);
            lastFrame[cur] = curFrame;
            if (prev >= 0 && w < 1) lastFrame[prev] = prevFrame;
        }

        var first = entries[0].Clip;
        return new AnimationClip
        {
            Name = string.Join("+", entries.Select(x => x.Clip.Name)),
            Skeleton = skel,
            FrameDuration = dt,
            Frames = frames,
            // A bone is animated when any entry animates it.
            AnimatedBones = Enumerable.Range(0, skel.BoneCount)
                .Select(b => entries.Any(e => Retargeter.IsAnimated(e.Clip, b))).ToArray(),
            RootMotion = new RootMotion { Samples = rootMotion, Up = first.RootMotion.Up, Forward = first.RootMotion.Forward },
        };
    }

    /// <summary>Timeline layout of the entries, with the same timing as <see cref="Build"/>.</summary>
    public static List<SequenceSegment> Layout(IReadOnlyList<SequenceEntry> entries, float? fps = null)
    {
        var list = new List<SequenceSegment>();
        if (entries == null || entries.Count == 0) return list;
        float dt = fps is > 0 ? 1f / fps.Value : entries[0].Clip.FrameDuration;
        float t = 0;
        for (int i = 0; i < entries.Count; i++)
        {
            var e = entries[i];
            float cdt = e.Clip.FrameDuration;
            float played = e.PlayedFrames * cdt;
            float blend = i > 0 ? Math.Min(e.BlendFrames * cdt, played) : 0;
            list.Add(new SequenceSegment
            {
                Index = i,
                Start = t / dt, End = (t + played) / dt, BlendEnd = (t + blend) / dt,
                ClipStart = e.StartFrame, ClipEnd = e.ResolvedEnd, ClipFrames = e.Clip.FrameCount,
                Scale = cdt / dt,
            });
            t += played;
        }
        return list;
    }

    private static int ActiveIndex(float[] starts, float time, int count)
    {
        int idx = 0;
        for (int i = 1; i < count; i++)
            if (time >= starts[i] - 1e-6f) idx = i;
        return idx;
    }

    private static float ClipFrame(SequenceEntry e, float frame)
    {
        int last = Math.Max(0, e.Clip.FrameCount - 1);
        if (e.IsLoop && last > 0)
        {
            frame %= last;
            if (frame < 0) frame += last;
            return frame;
        }
        return Math.Clamp(frame, 0, last);
    }

    /// <summary>Root-motion change between two clip frames, expressed in the character's local frame at <paramref name="from"/>.</summary>
    private static (Vector3 Pos, float Yaw) LocalDelta(SequenceEntry e, float from, float to)
    {
        var clip = e.Clip;
        if (clip.RootMotion.IsEmpty) return (Vector3.Zero, 0);
        if (e.IsLoop && to < from)
        {
            // Wrapped around the loop point: from → last, then 0 → to.
            var (p1, y1) = LocalDelta(new SequenceEntry { Clip = clip }, from, clip.FrameCount - 1);
            var (p2, y2) = LocalDelta(new SequenceEntry { Clip = clip }, 0, to);
            return (p1 + Vector3.Transform(p2, Quaternion.CreateFromAxisAngle(Vector3.UnitY, y1)), y1 + y2);
        }
        var a = clip.SampleRootMotion(from);
        var b = clip.SampleRootMotion(to);
        var world = new Vector3(b.X - a.X, b.Y - a.Y, b.Z - a.Z);
        var local = Vector3.Transform(world, Quaternion.CreateFromAxisAngle(Vector3.UnitY, -a.W));
        return (local, b.W - a.W);
    }
}
