using AutoRetargetter.Core;
using AutoRetargetter.Core.Havok;

namespace AutoRetargetter.Tests;

/// <summary>Dark Souls III characters (Havok 2014 packfiles) as retarget sources.</summary>
public class DarkSouls3Tests
{
    public const string Ds3Chr = @"C:\Program Files (x86)\Steam\steamapps\common\DARK SOULS III\Game\chr";
    public static string C5280 => Path.Combine(Ds3Chr, "c5280.anibnd.dcx");
    private static string C5400 => Path.Combine(Data.GameChr, "c5400.anibnd.dcx");

    [Ds3Fact]
    public void SkeletonAndAnimationsAreReadFromPackfiles()
    {
        var chr = CharacterAssets.Load(C5280);
        Assert.Equal(105, chr.Skeleton.BoneCount);
        Assert.Equal("Master", chr.Skeleton.BoneNames[0]);
        Assert.Equal(-1, chr.Skeleton.ParentIndices[0]);
        Assert.True(chr.IsPackfile);
        var clip = chr.LoadAnimation(chr.FindAnimation("a000_003021"));
        Assert.Equal(103, clip.FrameCount);
        Assert.Equal(30, clip.FramesPerSecond, 1);
        Assert.Equal(103, clip.RootMotion.Samples.Length);
        Assert.InRange(clip.RootMotion.Samples[^1].Z, -5.6f, -5.2f);
        // Smooth: no bone jumps more than 90° between frames (a bad decode would).
        for (int f = 1; f < clip.FrameCount; f++)
            for (int b = 0; b < clip.Skeleton.BoneCount; b++)
                Assert.True(MathUtil.AngleDeg(clip.Frames[f][b].Rotation, clip.Frames[f - 1][b].Rotation) < 90, $"{clip.Skeleton.BoneNames[b]} @{f}");
    }

    [Fact]
    public void TagfilesAreNotPackfiles()
    {
        Assert.False(Packfile.IsPackfile(new byte[] { 0, 0, 0, 0, (byte)'T', (byte)'A', (byte)'G', (byte)'0' }));
        Assert.True(Packfile.IsPackfile(new byte[] { 0x57, 0xE0, 0xE0, 0x57, 0x10, 0xC0, 0xC0, 0x10 }));
    }

    [Ds3Fact]
    public void RetargetsOntoSekiroAndExports()
    {
        if (!File.Exists(C5400)) return;
        var p = new RetargetProject();
        p.LoadSource(C5280);
        p.LoadTarget(C5400);
        p.BaseAnimation = "a000_003000";
        p.Sequence.Add(new SequenceItem { Animation = "a000_003021" });
        Assert.True(p.BoneMap.Entries.Count(e => e.IsMapped) > 75);
        var path = Path.Combine(Path.GetTempPath(), $"ar_ds3_{Guid.NewGuid():N}.hkx");
        try
        {
            var r = p.ExportTo(path);
            Assert.Equal(103, r.Frames);
            var back = AnimationClip.Load(path, p.Target.Skeleton, p.Target.CompendiumPath);
            Assert.Equal(103, back.FrameCount);
            Assert.InRange(back.RootMotion.Samples[^1].Z, -5.6f, -5.2f);
        }
        finally { File.Delete(path); }
    }

    [Ds3Fact]
    public void ExportingToADs3CharacterIsRefused()
    {
        if (!File.Exists(C5400)) return;
        var p = new RetargetProject();
        p.LoadSource(C5400);
        p.LoadTarget(C5280);
        p.BaseAnimation = "a000_003021";
        p.Sequence.Add(new SequenceItem { Animation = "a000_003000" });
        var ex = Assert.Throws<NotSupportedException>(() => p.ExportTo(Path.Combine(Path.GetTempPath(), "never.hkx")));
        Assert.Contains("packfile", ex.Message);
    }
}

/// <summary>A fact that is skipped when Dark Souls III (unpacked with UXM) is not installed.</summary>
public sealed class Ds3FactAttribute : FactAttribute
{
    public Ds3FactAttribute()
    {
        if (!File.Exists(DarkSouls3Tests.C5280)) Skip = $"Dark Souls III c5280 not found in {DarkSouls3Tests.Ds3Chr}";
    }
}
