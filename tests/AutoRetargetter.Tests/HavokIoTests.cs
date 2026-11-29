using System.Numerics;
using AutoRetargetter.Core;
using AutoRetargetter.Core.Havok;
using Havoc.Objects;

namespace AutoRetargetter.Tests;

public class HavokIoTests
{
    [DataFact]
    public void LoadsGeniSkeletonWithCompendium()
    {
        var s = Skeleton.Load(Data.GeniSkeleton, Data.GeniCompendium);
        Assert.Equal(144, s.BoneCount);
        Assert.Equal(144, s.ParentIndices.Length);
        Assert.Equal(144, s.ReferencePose.Length);
        Assert.Equal("Master", s.BoneNames[0]);
        Assert.Equal(-1, s.ParentIndices[0]);
        Assert.Contains("Pelvis", s.BoneNames);
        Assert.Contains("Face_root", s.BoneNames);
        // Parent-before-child ordering (ToModelSpace relies on it).
        for (int i = 0; i < s.BoneCount; i++) Assert.True(s.ParentIndices[i] < i);
        foreach (var t in s.ReferencePose) Assert.InRange(t.Rotation.Length(), 0.999f, 1.001f);
    }

    [DataFact]
    public void LoadsIsshinSkeletonWithCompendium()
    {
        var s = Skeleton.Load(Data.IsshinSkeleton, Data.IsshinCompendium);
        Assert.Equal(199, s.BoneCount);
        Assert.Contains("Face_Root", s.BoneNames);
        Assert.Contains("Wire_01", s.BoneNames);
        for (int i = 0; i < s.BoneCount; i++) Assert.True(s.ParentIndices[i] < i);
    }

    [DataFact]
    public void SkeletonWithoutCompendiumThrowsClearError()
    {
        var ex = Assert.ThrowsAny<Exception>(() => Skeleton.Load(Data.GeniSkeleton));
        Assert.IsType<InvalidDataException>(ex);
        Assert.Contains("compendium", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [DataFact]
    public void AnimationWithoutCompendiumThrowsClearError()
    {
        var ex = Assert.Throws<InvalidDataException>(() => AnimationClip.Load(Data.GeniAnim, Data.GeniSkel));
        Assert.Contains("compendium", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [DataFact]
    public void LoadsGeniAnimation()
    {
        var c = Data.GeniClip;
        Assert.Equal(305, c.FrameCount);
        Assert.Equal(60f, c.FramesPerSecond, 0.01f);
        Assert.Equal(304f / 60f, c.Duration, 1e-3f);
        Assert.Same(Data.GeniSkel, c.Skeleton);
        Assert.All(c.Frames, f => Assert.Equal(144, f.Length));
        Assert.Equal("a000_003026", c.Name);
        Assert.False(c.RootMotion.IsEmpty);
        Assert.Contains(true, c.AnimatedBones);
        AssertFinite(c);
    }

    [DataFact]
    public void LoadsIsshinManualAndBaseAnimations()
    {
        var m = Data.ManualClip;
        Assert.Equal(152, m.FrameCount);
        Assert.Equal(30f, m.FramesPerSecond, 0.01f);
        Assert.All(m.Frames, f => Assert.Equal(199, f.Length));
        AssertFinite(m);

        var b = Data.BaseClip;
        Assert.Equal(91, b.FrameCount);
        Assert.Equal(30f, b.FramesPerSecond, 0.01f);
        AssertFinite(b);
    }

    [DataFact]
    public void AnimationOnWrongSkeletonThrows()
    {
        // The isshin animation binds bones up to 198; geni only has 144.
        var ex = Assert.Throws<InvalidDataException>(() => AnimationClip.Load(Data.IsshinBase, Data.GeniSkel, Data.IsshinCompendium));
        Assert.Contains("Skeleton mismatch", ex.Message);
    }

    [DataFact]
    public void VanillaFilesReferenceCompendiumAndAreSdk2016()
    {
        Assert.NotNull(HkFile.ReadCompendiumReference(Data.GeniAnim));
        Assert.NotNull(HkFile.ReadCompendiumReference(Data.IsshinBase));
        Assert.Equal("20160200", Sdk(Data.GeniAnim));
        Assert.Equal("20160200", Sdk(Data.IsshinBase));
        HkFile.ReadSdkVersion(Data.GeniAnim); // must not throw
    }

    internal static string Sdk(string path)
    {
        var bytes = File.ReadAllBytes(path);
        for (int i = 0; i + 12 <= 64; i++)
            if (bytes[i] == 'S' && bytes[i + 1] == 'D' && bytes[i + 2] == 'K' && bytes[i + 3] == 'V')
                return System.Text.Encoding.ASCII.GetString(bytes, i + 4, 8);
        return null;
    }

    [DataFact]
    public void NormalizeRemovesResourceDataAndMergesDuplicateAnimation()
    {
        var root = HkFile.Load(Data.IsshinManual, Data.IsshinCompendium);
        var rootClass = Assert.IsAssignableFrom<HkClass>(root);
        int variantsBefore = HkAccess.Items(rootClass.Field("namedVariants")).Count;
        int animsBefore = HkAccess.FindAll(root, "hkaAnimation").Count;
        Assert.True(variantsBefore >= 2, $"expected the converter layout with a Resource Data variant, got {variantsBefore} variants");
        Assert.True(animsBefore >= 2, $"expected a duplicated animation, got {animsBefore}");

        var changes = Normalize.ToVanillaLayout(root);
        Assert.Contains(changes, c => c.Contains("Resource Data"));
        Assert.Contains(changes, c => c.Contains("merged duplicated animation"));

        var variants = HkAccess.Items(rootClass.Field("namedVariants"));
        Assert.Single(variants);
        Assert.Equal("hkaAnimationContainer", HkAccess.String(((HkClass)variants[0]).Field("className")));
        Assert.Single(HkAccess.FindAll(root, "hkaAnimation"));

        var (anim, binding) = HkFile.FindAnimations(root).Single();
        Assert.Same(anim, HkAccess.Deref(binding.Field("animation")));

        // Idempotent.
        Assert.Empty(Normalize.ToVanillaLayout(root));
    }

    [DataFact]
    public void NormalizeLeavesVanillaFileUnchanged()
    {
        var root = HkFile.Load(Data.GeniAnim, Data.GeniCompendium);
        Assert.Empty(Normalize.ToVanillaLayout(root));
        Assert.Single(HkFile.FindAnimations(root));
    }

    [DataFact]
    public void ConcurrentLoadsDoNotInterfere()
    {
        // Havoc had process-wide mutable state (debug indent counter, a Dictionary cache) that made
        // parallel loads throw (e.g. the UI loading source and target at the same time).
        var errors = new System.Collections.Concurrent.ConcurrentBag<Exception>();
        Parallel.For(0, 16, new ParallelOptions { MaxDegreeOfParallelism = 8 }, i =>
        {
            try
            {
                if (i % 2 == 0) Assert.Equal(144, Skeleton.Load(Data.GeniSkeleton, Data.GeniCompendium).BoneCount);
                else Assert.Equal(91, AnimationClip.Load(Data.IsshinBase, Data.IsshinSkel, Data.IsshinCompendium).FrameCount);
            }
            catch (Exception ex) { errors.Add(ex); }
        });
        Assert.Empty(errors);
    }

    private static void AssertFinite(AnimationClip c)
    {
        foreach (var f in c.Frames)
            foreach (var b in f)
            {
                Assert.True(float.IsFinite(b.Translation.X + b.Translation.Y + b.Translation.Z));
                Assert.InRange(b.Rotation.Length(), 0.99f, 1.01f);
            }
        foreach (var s in c.RootMotion.Samples) Assert.True(float.IsFinite(s.X + s.Y + s.Z + s.W));
    }
}
