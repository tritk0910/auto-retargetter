using AutoRetargetter.Core;

namespace AutoRetargetter.Tests;

/// <summary>Sequences that mix retargeted source animations with the target character's own animations.</summary>
public class MixedSequenceTests
{
    private static RetargetProject Project(params SequenceItem[] items)
    {
        var p = new RetargetProject();
        p.LoadSource(Data.GeniDir);
        p.LoadTarget(Data.IsshinDir);
        p.BaseAnimation = "base_a000_003000";
        p.Sequence.AddRange(items);
        return p;
    }

    [DataFact]
    public void TargetItemPlaysTheTargetAnimationUnchanged()
    {
        var p = Project(
            new SequenceItem { Animation = "a000_003026", StartFrame = 0, EndFrame = 60 },
            new SequenceItem { Animation = "a000_003090", FromTarget = true, StartFrame = 10, EndFrame = 90, BlendFrames = 0 },
            new SequenceItem { Animation = "a000_003026", StartFrame = 100, EndFrame = 150, BlendFrames = 6 });
        var clip = p.BuildRetargetedRaw();
        var layout = p.SequenceLayout();
        Assert.Equal(3, layout.Count);
        Assert.Equal((int)MathF.Round(layout[^1].End) + 1, clip.FrameCount);
        Assert.Same(p.Target.Skeleton, clip.Skeleton);

        // Inside the target item (hard cut, no blend): exactly the target animation's frames.
        var target = p.GetTargetClip("a000_003090");
        var seg = layout[1];
        for (int f = (int)seg.Start + 1; f < (int)seg.End; f++)
        {
            float cf = seg.ClipStart + (f - seg.Start) / seg.Scale;
            var (rot, pos) = MathUtil.LocalDiff(clip.Frames[f], target.SamplePose(cf));
            Assert.True(rot < 0.01f && pos < 1e-4f, $"frame {f}: {rot}° {pos}");
        }

        // Source preview clip stays aligned with the output timeline.
        var src = p.BuildSourceClip();
        Assert.Equal(clip.FrameCount, src.FrameCount);
        Assert.Equal(p.Source.Skeleton.BoneCount, src.Skeleton.BoneCount);
    }

    [DataFact]
    public void SourceItemsOfAMixedSequenceMatchThePlainRetarget()
    {
        var mixed = Project(
            new SequenceItem { Animation = "a000_003026", StartFrame = 0, EndFrame = 80 },
            new SequenceItem { Animation = "a000_003090", FromTarget = true, BlendFrames = 0 });
        var plain = Project(new SequenceItem { Animation = "a000_003026" });
        var a = mixed.BuildRetargetedRaw();
        var b = plain.BuildRetargetedRaw();
        for (int f = 0; f < 80; f++)   // frame 80 is the first frame of the next item (hard cut)
        {
            var (rot, pos) = MathUtil.LocalDiff(a.Frames[f], b.Frames[f]);
            Assert.True(rot < 0.01f && pos < 1e-4f, $"frame {f}: {rot}° {pos}");
        }
    }

    [DataFact]
    public void TargetOnlySequenceNeedsNoSourceMotion()
    {
        var p = Project(new SequenceItem { Animation = "a000_003090", FromTarget = true, StartFrame = 5, EndFrame = 50 });
        var clip = p.BuildRetargetedRaw();
        Assert.Equal(46, clip.FrameCount);
        Assert.Throws<InvalidOperationException>(() => p.BuildSourceClip());
    }

    [DataFact]
    public void LayoutMatchesTheSequencerTiming()
    {
        var p = Project(
            new SequenceItem { Animation = "a000_003026", StartFrame = 20, EndFrame = 120 },
            new SequenceItem { Animation = "a000_003026", StartFrame = 0, EndFrame = 40, BlendFrames = 8 });
        var layout = p.SequenceLayout();
        Assert.Equal(0, layout[0].Start);
        Assert.Equal(100, layout[0].End, 3);
        Assert.Equal(100, layout[1].Start, 3);
        Assert.Equal(108, layout[1].BlendEnd, 3);
        Assert.Equal(140, layout[1].End, 3);
        Assert.Equal(p.BuildSourceClip().FrameCount, (int)MathF.Round(layout[^1].End) + 1);
        // Clip frame ↔ output frame.
        Assert.Equal(0, layout[0].OutputFrame(20), 3);
        Assert.Equal(-20, layout[0].OutputFrame(0), 3);
        Assert.Equal(layout[0].ClipFrames - 1 - 20, layout[0].OutputFrame(layout[0].ClipFrames - 1), 3);
    }
}
