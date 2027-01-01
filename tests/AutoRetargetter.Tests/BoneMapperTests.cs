using System.Numerics;
using AutoRetargetter.Core;

namespace AutoRetargetter.Tests;

public class BoneMapperTests
{
    private static Skeleton Skel(params (string Name, short Parent)[] bones) => new()
    {
        Name = "s",
        BoneNames = bones.Select(b => b.Name).ToArray(),
        ParentIndices = bones.Select(b => b.Parent).ToArray(),
        ReferencePose = bones.Select(_ => BoneTransform.Identity).ToArray(),
    };

    [DataFact]
    public void GeniToIsshinAutoMap()
    {
        var map = BoneMapper.AutoMap(Data.GeniSkel, Data.IsshinSkel);
        Assert.Equal("c7110", map.SourceSkeleton);
        Assert.Equal("c5400", map.TargetSkeleton);
        Assert.Equal(Data.IsshinSkel.BoneCount, map.Entries.Count);
        Assert.Equal(Data.IsshinSkel.BoneNames, map.Entries.Select(e => e.TargetBone));
        Assert.Equal(128, map.Entries.Count(e => e.IsMapped));

        var face = map["Face_Root"];
        Assert.Equal("Face_root", face.SourceBone);
        Assert.Equal(MatchKind.IgnoreCase, face.Match);

        var pelvis = map["Pelvis"];
        Assert.Equal("Pelvis", pelvis.SourceBone);
        Assert.Equal(MatchKind.Exact, pelvis.Match);
        Assert.Equal(1f, pelvis.Confidence);
        Assert.Equal(RotationMode.Local, pelvis.Rotation);
        Assert.Equal(TranslationMode.Target, map["Spine1"].Translation);

        Assert.Equal("Jaw", map["Jaw"].SourceBone);
        // Parent differs (Jaw_Pivot vs Face_root chain) and the two jaws are turned 119° apart at rest: copy the change from rest.
        Assert.Equal(RotationMode.WorldDelta, map["Jaw"].Rotation);

        Assert.Equal(TranslationMode.SourceScaled, map["Master"].Translation);
        Assert.Equal(TranslationMode.SourceScaled, map["Root"].Translation);
        Assert.Equal(TranslationMode.SourceScaled, map["L_Foot_Target2"].Translation); // direct child of Master
        Assert.Equal(TranslationMode.Target, map["L_Foot_Target"].Translation);  // grandchild
        Assert.Equal(TranslationMode.Target, map["Pelvis"].Translation);

        foreach (var e in map.Entries.Where(e => e.TargetBone.StartsWith("Wire_") || e.TargetBone == "Katana_Storage"))
        {
            Assert.False(e.IsMapped, e.TargetBone);
            Assert.Equal(RotationMode.Base, e.Rotation);
            Assert.Equal(TranslationMode.Target, e.Translation);
            Assert.Equal(MatchKind.None, e.Match);
        }

        // Every source bone is used at most once and mapped bones keep their side.
        var used = map.Entries.Where(e => e.IsMapped).Select(e => e.SourceBone).ToList();
        Assert.Equal(used.Count, used.Distinct().Count());
        foreach (var e in map.Entries.Where(e => e.IsMapped))
            Assert.Equal(BoneMapper.Side(e.TargetBone), BoneMapper.Side(e.SourceBone));

        // Resolve agrees with names.
        var r = map.Resolve(Data.GeniSkel, Data.IsshinSkel);
        for (int t = 0; t < r.Length; t++)
        {
            var e = map.Entries[t];
            Assert.Equal(e.IsMapped ? Data.GeniSkel.IndexOf(e.SourceBone) : -1, r[t]);
        }
    }

    [DataFact]
    public void AutoMapSameSkeletonIsIdentity()
    {
        var map = BoneMapper.AutoMap(Data.GeniSkel, Data.GeniSkel);
        Assert.All(map.Entries, e => { Assert.Equal(e.TargetBone, e.SourceBone); Assert.Equal(MatchKind.Exact, e.Match); Assert.Equal(RotationMode.Local, e.Rotation); });
    }

    [Theory]
    [InlineData("L_Hand", "L")]
    [InlineData("R_Hand", "R")]
    [InlineData("Eyeball_L", "L")]
    [InlineData("Blink_Upper_R", "R")]
    [InlineData("LeftArm", "L")]
    [InlineData("RightArm", "R")]
    [InlineData("arm_left", "L")]
    [InlineData("Arm_L_Twist", "L")]
    [InlineData("Arm_R_Twist", "R")]
    [InlineData("Pelvis", "")]
    [InlineData("Collar", "")]
    [InlineData("Lips_Lower_C", "")]
    [InlineData("Root", "")]
    [InlineData("Neck", "")]
    public void Side(string name, string expected) => Assert.Equal(expected, BoneMapper.Side(name));

    [Fact]
    public void Similarity()
    {
        Assert.Equal(1f, BoneMapper.Similarity("pelvis", "pelvis"));
        Assert.Equal(0f, BoneMapper.Similarity("", "pelvis"));
        Assert.Equal(0f, BoneMapper.Similarity("abc", ""));
        Assert.Equal(0.75f, BoneMapper.Similarity("abcd", "abce"), 1e-6f);
        Assert.Equal(BoneMapper.Similarity("kitten", "sitting"), BoneMapper.Similarity("sitting", "kitten"));
        Assert.Equal(1f - 3f / 7f, BoneMapper.Similarity("kitten", "sitting"), 1e-6f);
        Assert.InRange(BoneMapper.Similarity("lforearmtwist", "lforearmtwist1"), 0.9f, 0.95f);
        Assert.Equal("rweaponex01", BoneMapper.Normalize("R_Wepon-EX.01"));
    }

    [DataFact]
    public void FuzzyNeverMapsAcrossSides()
    {
        // Only the opposite side exists in the source: must stay unmapped although names are 1 char apart.
        var src = Skel(("Master", -1), ("R_Hand", 0), ("R_ForeArmTwist", 0));
        var dst = Skel(("Master", -1), ("L_Hand", 0), ("L_ForeArmTwist", 0), ("L_ForeArmTwist1", 0));
        var map = BoneMapper.AutoMap(src, dst, fuzzyThreshold: 0.1f);
        Assert.False(map["L_Hand"].IsMapped);
        Assert.False(map["L_ForeArmTwist"].IsMapped);
        Assert.False(map["L_ForeArmTwist1"].IsMapped);

        // Normalization pass also must not cross sides on the real skeletons.
        var real = Shared.Map;
        foreach (var e in real.Entries.Where(e => e.IsMapped))
        {
            Assert.False(e.TargetBone.StartsWith("L_") && e.SourceBone.StartsWith("R_"));
            Assert.False(e.TargetBone.StartsWith("R_") && e.SourceBone.StartsWith("L_"));
        }
    }

    [Fact]
    public void FuzzyMapsSameSideAndRespectsParents()
    {
        var src = Skel(("Master", -1), ("L_UpperArm", 0), ("L_ForeArm", 1), ("Head", 0), ("L_ForeArmTwst", 0));
        var dst = Skel(("Master", -1), ("L_UpperArm", 0), ("L_Forearm1", 1), ("L_ForeArmTwist", 0));
        var map = BoneMapper.AutoMap(src, dst, 0.8f);
        Assert.Equal("L_ForeArm", map["L_Forearm1"].SourceBone);
        Assert.Equal(MatchKind.Fuzzy, map["L_Forearm1"].Match);
        Assert.InRange(map["L_Forearm1"].Confidence, 0.8f, 0.99f);
        Assert.Equal("L_ForeArmTwst", map["L_ForeArmTwist"].SourceBone);

        // A candidate whose parent is a different (mapped) bone is rejected.
        var src2 = Skel(("Master", -1), ("L_UpperArm", 0), ("Head", 0), ("L_ForeArm", 2));
        var dst2 = Skel(("Master", -1), ("L_UpperArm", 0), ("L_Forearm1", 1));
        Assert.False(BoneMapper.AutoMap(src2, dst2, 0.8f)["L_Forearm1"].IsMapped);
    }

    [DataFact]
    public void SaveLoadRoundTrip()
    {
        var map = Shared.NewMap();
        var path = Data.TempFile(".json");
        map.Save(path);
        var loaded = BoneMap.Load(path);
        Assert.Equal(map.SourceSkeleton, loaded.SourceSkeleton);
        Assert.Equal(map.TargetSkeleton, loaded.TargetSkeleton);
        Assert.Equal(map.Entries.Count, loaded.Entries.Count);
        for (int i = 0; i < map.Entries.Count; i++)
        {
            var a = map.Entries[i];
            var b = loaded.Entries[i];
            Assert.Equal((a.TargetBone, a.SourceBone, a.Rotation, a.Translation, a.Match, a.Confidence),
                         (b.TargetBone, b.SourceBone, b.Rotation, b.Translation, b.Match, b.Confidence));
        }
        // Enums are stored as strings.
        Assert.Contains("\"SourceScaled\"", File.ReadAllText(path));
        Assert.DoesNotContain("IsMapped", File.ReadAllText(path));
    }

    [DataFact]
    public void FromPresetKeepsManualEdits()
    {
        var map = Shared.NewMap();
        var katana = map["Katana_Storage"];
        katana.SourceBone = "Sheath_Katana";
        katana.Rotation = RotationMode.WorldDelta;
        katana.Translation = TranslationMode.SourceDelta;
        katana.Match = MatchKind.Manual;

        var neck = map["Neck"]; // manual: force World although parents match
        neck.Rotation = RotationMode.World;
        neck.Match = MatchKind.Manual;

        var head = map["Head"]; // manual unmapping
        head.SourceBone = null;
        head.Rotation = RotationMode.Base;
        head.Match = MatchKind.Manual;

        var face = map["Face_Root"]; // non-manual edit to a valid bone is also taken from the preset
        face.SourceBone = "Head";

        var bogus = map["Wire_01"]; // preset points at a bone that doesn't exist in the source → ignored
        bogus.SourceBone = "NoSuchBone";
        bogus.Match = MatchKind.Manual;

        var path = Data.TempFile(".json");
        map.Save(path);
        var applied = BoneMap.FromPreset(BoneMap.Load(path), Data.GeniSkel, Data.IsshinSkel);

        var k = applied["Katana_Storage"];
        Assert.Equal(("Sheath_Katana", RotationMode.WorldDelta, TranslationMode.SourceDelta, MatchKind.Manual),
                     (k.SourceBone, k.Rotation, k.Translation, k.Match));
        Assert.Equal(RotationMode.World, applied["Neck"].Rotation);
        Assert.Equal(MatchKind.Manual, applied["Neck"].Match);
        Assert.False(applied["Head"].IsMapped);
        Assert.Equal(MatchKind.Manual, applied["Head"].Match);
        Assert.Equal("Head", applied["Face_Root"].SourceBone);
        Assert.False(applied["Wire_01"].IsMapped);
        Assert.Equal(RotationMode.Base, applied["Wire_01"].Rotation);

        // Non-manual entries get default modes recomputed: Face_Root's parent (Head) is now unmapped → World.
        Assert.Equal(RotationMode.World, applied["Face_Root"].Rotation);
        // Untouched entries equal a fresh auto map.
        var fresh = Shared.Map;
        Assert.Equal(fresh["L_Hand"].SourceBone, applied["L_Hand"].SourceBone);
        Assert.Equal(fresh["L_Hand"].Rotation, applied["L_Hand"].Rotation);
    }

    [DataFact]
    public void AssignDefaultModesOnlyAutoSkipsManual()
    {
        var map = Shared.NewMap();
        map["Spine1"].Rotation = RotationMode.WorldDelta;
        map["Spine1"].Match = MatchKind.Manual;
        map["Spine2"].Rotation = RotationMode.WorldDelta; // not manual → reset
        BoneMapper.AssignDefaultModes(map, Data.GeniSkel, Data.IsshinSkel, onlyAuto: true);
        Assert.Equal(RotationMode.WorldDelta, map["Spine1"].Rotation);
        Assert.Equal(RotationMode.Local, map["Spine2"].Rotation);
        BoneMapper.AssignDefaultModes(map, Data.GeniSkel, Data.IsshinSkel, onlyAuto: false);
        Assert.Equal(RotationMode.Local, map["Spine1"].Rotation);
    }
}
