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

    // ------------------------------------------------------------------ several source characters

    /// <summary>Genichiro as source 1, Isshin as source 2 (same skeleton as the target: passed through).</summary>
    private static RetargetProject TwoSources(params SequenceItem[] items)
    {
        var p = Project(items);
        p.AddSource();
        p.LoadSource(Data.IsshinDir);
        p.ActiveSource = 0;
        return p;
    }

    [DataFact]
    public void ItemsOfTwoSourceCharactersUseTheirOwnBoneMap()
    {
        var p = TwoSources(
            new SequenceItem { Animation = "a000_003026", StartFrame = 0, EndFrame = 60 },
            new SequenceItem { Animation = "a000_003090", SourceIndex = 1, StartFrame = 10, EndFrame = 70, BlendFrames = 0 });
        Assert.Equal(2, p.Sources.Count);
        Assert.NotNull(p.Sources[0].BoneMap);
        Assert.NotNull(p.Sources[1].BoneMap);
        Assert.NotSame(p.Sources[0].BoneMap, p.Sources[1].BoneMap);
        Assert.Equal("c7110", p.Sources[0].Assets.Name.Substring(0, 5), StringComparer.OrdinalIgnoreCase);
        Assert.True(p.IsMixed);

        var clip = p.BuildRetargetedRaw();
        var seg = p.SequenceLayout()[1];
        Assert.Equal((int)MathF.Round(seg.End) + 1, clip.FrameCount);
        // Source 2 has the target's skeleton: its frames come through unchanged.
        var own = p.GetClip(p.Sources[1].Assets, "a000_003090");
        for (int f = (int)seg.Start + 1; f < (int)seg.End; f++)
        {
            var (rot, pos) = MathUtil.LocalDiff(clip.Frames[f], own.SamplePose(seg.ClipFrame(f)));
            Assert.True(rot < 0.01f && pos < 1e-4f, $"frame {f}: {rot}° {pos}");
        }
        // Each source character gets an aligned preview clip on its own skeleton.
        foreach (int i in p.UsedSources)
        {
            var c = p.BuildSourceClip(i);
            Assert.Equal(clip.FrameCount, c.FrameCount);
            Assert.Same(p.Sources[i].Assets.Skeleton, c.Skeleton);
        }
    }

    [DataFact]
    public void ProjectWithTwoSourcesRoundTrips()
    {
        var p = TwoSources(
            new SequenceItem { Animation = "a000_003026" },
            new SequenceItem { Animation = "a000_003090", SourceIndex = 1 });
        p.SetHeightScale(1, 0.9f);
        p.Sources[1].BoneMap["Head"].Match = MatchKind.Manual;
        var path = Data.TempFile(".arproj");
        p.Save(path);
        var errors = new List<string>();
        var q = RetargetProject.Load(path, errors);
        Assert.Empty(errors);
        Assert.Equal(2, q.Sources.Count);
        Assert.Equal(p.Sources[1].Path, q.Sources[1].Path);
        Assert.NotNull(q.Sources[1].Assets);
        Assert.Equal(0.9f, q.GetHeightScale(1));
        Assert.Equal(MatchKind.Manual, q.Sources[1].BoneMap["Head"].Match);
        Assert.Equal(p.Sources[0].BoneMap.Entries.Count, q.Sources[0].BoneMap.Entries.Count);
        Assert.Equal(1, q.Sequence[1].SourceIndex);
        Assert.Equal(p.BuildRetargetedRaw().FrameCount, q.BuildRetargetedRaw().FrameCount);
    }

    [Fact]
    public void OlderProjectFileHasOneSource()
    {
        var path = Data.TempFile(".arproj");
        File.WriteAllText(path, """{ "FormatVersion": 1, "SourcePath": null, "Sequence": [ { "Animation": "a000_003000" } ], "BoneMap": null }""");
        var q = RetargetProject.Load(path);
        Assert.Single(q.Sources);
        Assert.Equal(0, q.Sequence[0].SourceIndex);
        Assert.Empty(q.ExtraSources);
    }

    [Fact]
    public void RemovingASourceDropsItsItemsAndShiftsTheOthers()
    {
        var p = new RetargetProject();
        p.AddSource();
        p.AddSource();
        p.Sequence.AddRange(new[]
        {
            new SequenceItem { Animation = "a", SourceIndex = 0 },
            new SequenceItem { Animation = "b", SourceIndex = 1 },
            new SequenceItem { Animation = "c", SourceIndex = 2 },
            new SequenceItem { Animation = "t", FromTarget = true },
        });
        p.RemoveSource(1);
        Assert.Equal(2, p.Sources.Count);
        Assert.Equal(new[] { "a", "c", "t" }, p.Sequence.Select(s => s.Animation));
        Assert.Equal(1, p.Sequence[1].SourceIndex);
        Assert.Equal(1, p.ActiveSource);
    }
}
