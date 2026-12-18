using System.Numerics;
using AutoRetargetter.Core;
using AutoRetargetter.Core.Havok;

namespace AutoRetargetter.Tests;

public class RetargetProjectTests
{
    private static RetargetProject Sample()
    {
        var map = Shared.NewMap();
        map["Katana_Storage"].SourceBone = "Sheath_Katana";
        map["Katana_Storage"].Rotation = RotationMode.WorldDelta;
        map["Katana_Storage"].Match = MatchKind.Manual;
        return new RetargetProject
        {
            SourcePath = null,
            TargetPath = null,
            Sequence =
            {
                new SequenceItem { Animation = "a000_003000", StartFrame = 0, EndFrame = 40, BlendFrames = 0 },
                new SequenceItem { Animation = "a000_003001", StartFrame = 2.5f, EndFrame = null, BlendFrames = 8, Weight = 0.75f, IsLoop = true, FromTarget = true },
            },
            BaseAnimation = "a000_000000",
            BoneMap = map,
            Retarget = new RetargetSettings { HeightScale = 1.1f, BaseMode = BasePoseMode.Loop, CopyScale = false, PassThroughSameSkeleton = false, BlendCurve = BlendCurve.Linear },
            Export = new ExportOptions
            {
                StartFrame = 3, EndFrame = 99, Fps = 30, MoveToOrigin = true, OriginBone = "Root", OriginX = false, OriginY = true, OriginZ = false,
                Offset = new Vector3(1.5f, -2, 0.25f), YawOffsetDegrees = 45, RootMotion = RootMotionMode.ExtractFromBone, RootMotionBone = "Master",
                RootMotionX = false, RootMotionY = true, RootMotionZ = false, RootMotionYaw = false, RootMotionScale = new Vector3(2, 3, 4), RebaseRootMotion = false,
            },
            LastExportPath = @"C:\out\a.hkx",
        };
    }

    [DataFact]
    public void JsonRoundTrip()
    {
        var p = Sample();
        var path = Data.TempFile(".arproj");
        p.Save(path);
        var errors = new List<string>();
        var q = RetargetProject.Load(path, errors);
        Assert.Empty(errors);
        Assert.Null(q.Source);
        Assert.Null(q.Target);

        Assert.Equal(p.FormatVersion, q.FormatVersion);
        Assert.Equal(p.BaseAnimation, q.BaseAnimation);
        Assert.Equal(p.LastExportPath, q.LastExportPath);

        Assert.Equal(2, q.Sequence.Count);
        for (int i = 0; i < 2; i++)
        {
            var a = p.Sequence[i];
            var b = q.Sequence[i];
            Assert.Equal((a.Animation, a.StartFrame, a.EndFrame, a.BlendFrames, a.Weight, a.IsLoop, a.FromTarget), (b.Animation, b.StartFrame, b.EndFrame, b.BlendFrames, b.Weight, b.IsLoop, b.FromTarget));
        }

        Assert.Equal(p.Retarget.HeightScale, q.Retarget.HeightScale);
        Assert.Equal(p.Retarget.BaseMode, q.Retarget.BaseMode);
        Assert.Equal(p.Retarget.CopyScale, q.Retarget.CopyScale);
        Assert.Equal(p.Retarget.PassThroughSameSkeleton, q.Retarget.PassThroughSameSkeleton);
        Assert.Equal(p.Retarget.BlendCurve, q.Retarget.BlendCurve);

        Assert.Equal(RetargetProject.SerializeExportOptions(p.Export), RetargetProject.SerializeExportOptions(q.Export));
        Assert.Equal(new Vector3(1.5f, -2, 0.25f), q.Export.Offset);
        Assert.Equal(new Vector3(2, 3, 4), q.Export.RootMotionScale);
        Assert.Equal(30f, q.Export.Fps);
        Assert.Equal(RootMotionMode.ExtractFromBone, q.Export.RootMotion);

        Assert.Equal(p.BoneMap.Entries.Count, q.BoneMap.Entries.Count);
        var k = q.BoneMap["Katana_Storage"];
        Assert.Equal(("Sheath_Katana", RotationMode.WorldDelta, MatchKind.Manual), (k.SourceBone, k.Rotation, k.Match));
        Assert.Equal(p.BoneMap["Master"].Translation, q.BoneMap["Master"].Translation);

        var json = File.ReadAllText(path);
        Assert.Contains("\"ExtractFromBone\"", json); // enums as strings
        Assert.DoesNotContain("\"Source\":", json);   // runtime objects are not serialized
    }

    [DataFact]
    public void LoadReportsMissingCharacters()
    {
        var p = Sample();
        p.SourcePath = Path.Combine(Data.Root, "does_not_exist");
        p.TargetPath = Path.Combine(Data.Root, "nope.anibnd.dcx");
        var path = Data.TempFile(".arproj");
        p.Save(path);
        var errors = new List<string>();
        var q = RetargetProject.Load(path, errors);
        Assert.Equal(2, errors.Count);
        Assert.Null(q.Source);
        Assert.Null(q.Target);
        Assert.NotNull(q.BoneMap);
    }

    [DataFact]
    public void LooseFolderProjectEndToEnd()
    {
        var p = new RetargetProject();
        p.LoadSource(Data.GeniDir);
        p.LoadTarget(Data.IsshinDir);
        Assert.NotNull(p.BoneMap);
        Assert.Equal(128, p.BoneMap.Entries.Count(e => e.IsMapped));
        Assert.False(p.SameSkeleton);
        p.BaseAnimation = "base_a000_003000";
        p.Sequence.Add(new SequenceItem { Animation = "a000_003026" });
        p.Export.Fps = 30;

        var final = p.BuildFinal();
        Assert.Equal(153, final.FrameCount);
        var outPath = Data.TempFile(".hkx");
        var result = p.ExportTo(outPath, final);
        Assert.Equal(outPath, p.LastExportPath);
        Assert.NotNull(HkFile.ReadCompendiumReference(outPath));
        var re = AnimationClip.Load(outPath, p.Target.Skeleton, Data.IsshinCompendium);
        Assert.Equal(final.FrameCount, re.FrameCount);
        Assert.Equal(30f, re.FramesPerSecond, 0.01f);
        for (int f = 0; f < re.FrameCount; f += 10)
            Assert.True(MathUtil.LocalDiff(final.Frames[f], re.Frames[f]).Rot < 0.05f);

        // Save → load keeps the characters and the (manual) map.
        p.BoneMap["Katana_Storage"].SourceBone = "Sheath_Katana";
        p.BoneMap["Katana_Storage"].Match = MatchKind.Manual;
        var proj = Data.TempFile(".arproj");
        p.Save(proj);
        var errors = new List<string>();
        var q = RetargetProject.Load(proj, errors);
        Assert.Empty(errors);
        Assert.NotNull(q.Source);
        Assert.NotNull(q.Target);
        Assert.Equal("Sheath_Katana", q.BoneMap["Katana_Storage"].SourceBone);
        Assert.Equal(final.FrameCount, q.BuildFinal().FrameCount);
    }

    [DataFact]
    public void SameSkeletonPassThrough()
    {
        var p = new RetargetProject();
        p.LoadSource(Data.IsshinDir);
        p.LoadTarget(Data.IsshinDir);
        Assert.True(p.SameSkeleton);
        p.Sequence.Add(new SequenceItem { Animation = "base_a000_003000" });
        var r = p.BuildRetargeted();
        var src = p.GetSourceClip("base_a000_003000");
        Assert.Same(src.Frames, r.Frames);
    }

    [GameFact(NeedsTestData = true)]
    public void GameFilesSequenceExportReload()
    {
        var p = new RetargetProject();
        p.LoadSource(Data.GeniAnibnd);
        p.LoadTarget(Data.IsshinAnibnd);
        Assert.Equal(144, p.Source.Skeleton.BoneCount);
        Assert.Equal(199, p.Target.Skeleton.BoneCount);
        Assert.NotNull(p.BaseAnimation);
        Assert.NotNull(p.BoneMap);

        p.Sequence.Add(new SequenceItem { Animation = "a000_003000", StartFrame = 0, EndFrame = 40, BlendFrames = 8 });
        p.Sequence.Add(new SequenceItem { Animation = "a000_003001", BlendFrames = 8 });
        var a = p.GetSourceClip("a000_003000");
        var b = p.GetSourceClip("a000_003001");
        var src = p.BuildSourceClip();
        float expected = (40 * a.FrameDuration + (b.FrameCount - 1) * b.FrameDuration) / src.FrameDuration;
        Assert.Equal((int)MathF.Round(expected) + 1, src.FrameCount);

        var final = p.BuildFinal();
        var outPath = Data.TempFile(".hkx");
        var result = p.ExportTo(outPath);
        Assert.DoesNotContain(result.Warnings, w => w.Contains("compendium"));
        Assert.NotNull(HkFile.ReadCompendiumReference(outPath));

        var re = AnimationClip.Load(outPath, p.Target.Skeleton, p.Target.CompendiumPath);
        Assert.Equal(final.FrameCount, re.FrameCount);
        Assert.Equal(final.FramesPerSecond, re.FramesPerSecond, 0.01f);
        Assert.Equal(Vector4.Zero, re.RootMotion.Samples[0]);
        for (int f = 0; f < re.FrameCount; f += 10)
            Assert.True(MathUtil.LocalDiff(final.Frames[f], re.Frames[f]).Rot < 0.05f);
        for (int f = 0; f < re.FrameCount; f++)
            Assert.True(Vector4.Distance(final.RootMotion.Samples[f], re.RootMotion.Samples[f]) < 1e-5f);

        // Project round trip with game paths.
        var proj = Data.TempFile(".arproj");
        p.Save(proj);
        var errors = new List<string>();
        var q = RetargetProject.Load(proj, errors);
        Assert.Empty(errors);
        Assert.Equal(final.FrameCount, q.BuildFinal().FrameCount);
    }
}
