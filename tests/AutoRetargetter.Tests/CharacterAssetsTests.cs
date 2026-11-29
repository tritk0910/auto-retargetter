using System.Numerics;
using AutoRetargetter.Core;

namespace AutoRetargetter.Tests;

public class CharacterAssetsTests
{
    [DataFact]
    public void LoadsLooseFolder()
    {
        var c = CharacterAssets.Load(Data.GeniDir);
        Assert.Equal(144, c.Skeleton.BoneCount);
        Assert.NotNull(c.CompendiumBytes);
        Assert.Equal(Data.GeniCompendium, c.CompendiumPath);
        Assert.Equal(new[] { "a000_003026" }, c.Animations.Select(a => a.Name));
        var clip = c.LoadAnimation(c.FindAnimation("A000_003026"));
        Assert.Equal(305, clip.FrameCount);
        Assert.Equal("a000_003026", clip.Name);
        Assert.Equal(Data.GeniAnim, c.MaterializeAnimation(c.Animations[0]));
        Assert.Null(c.FlverBytes);

        var viaSkeleton = CharacterAssets.Load(Data.IsshinSkeleton, Data.IsshinCompendium);
        Assert.Equal(199, viaSkeleton.Skeleton.BoneCount);
        Assert.Contains(viaSkeleton.Animations, a => a.Name == "base_a000_003000");
        Assert.DoesNotContain(viaSkeleton.Animations, a => a.Name.Contains("skeleton"));

        Assert.Throws<NotSupportedException>(() => CharacterAssets.Load(Path.Combine(Data.Root, "x.txt")));
    }

    [GameFact(NeedsTestData = true)]
    public void LoadsAnibndWithModel()
    {
        var c = CharacterAssets.Load(Data.GeniAnibnd);
        Assert.Equal("c7110", c.Name);
        Assert.Equal(144, c.Skeleton.BoneCount);
        Assert.Equal(Data.GeniSkel.BoneNames, c.Skeleton.BoneNames);
        Assert.NotNull(c.CompendiumBytes);
        Assert.True(File.Exists(c.CompendiumPath));
        Assert.True(c.Animations.Count > 50, $"{c.Animations.Count} animations");
        Assert.All(c.Animations, a => Assert.Matches(@"^a\d{3}_\d{6}$", a.Name));
        Assert.NotNull(c.FlverBytes);
        Assert.NotNull(OodleLocator.LoadedFrom);

        var file = c.FindAnimation("a000_003026");
        Assert.NotNull(file);
        var clip = c.LoadAnimation(file);
        Assert.Equal(Data.GeniClip.FrameCount, clip.FrameCount);
        for (int f = 0; f < clip.FrameCount; f += 25)
            Assert.True(MathUtil.LocalDiff(Data.GeniClip.Frames[f], clip.Frames[f]).Rot < 1e-4f);

        var tmp = c.MaterializeAnimation(file);
        Assert.True(File.Exists(tmp));
        Assert.Equal(file.ReadBytes(), File.ReadAllBytes(tmp));

        // Loading through the chrbnd finds the anibnd next to it.
        var viaChr = CharacterAssets.Load(Data.GeniChrbnd);
        Assert.Equal(c.Animations.Count, viaChr.Animations.Count);
        Assert.NotNull(viaChr.FlverBytes);
    }

    [GameFact]
    public void FlverRefPoseSkinningReproducesBindPositions()
    {
        foreach (var path in new[] { Data.GeniAnibnd, Data.IsshinAnibnd })
        {
            var c = CharacterAssets.Load(path);
            Assert.NotNull(c.FlverBytes);
            var model = FlverModel.Load(c.FlverBytes, c.Skeleton);
            Assert.NotEmpty(model.Meshes);
            Assert.Equal(c.Skeleton.BoneCount, model.InverseBind.Length);
            Assert.True(model.BoundsMax.Y - model.BoundsMin.Y > 1f, "model should be human sized");

            var skin = model.SkinMatrices(c.Skeleton.ReferenceModelSpace);
            float worst = 0;
            int verts = 0;
            foreach (var m in model.Meshes)
            {
                Assert.Equal(m.Positions.Length * 4, m.BoneIndices.Length);
                for (int v = 0; v < m.Positions.Length; v++)
                {
                    float sum = 0;
                    for (int k = 0; k < 4; k++)
                    {
                        Assert.InRange(m.BoneIndices[v * 4 + k], -1, c.Skeleton.BoneCount - 1);
                        sum += m.BoneWeights[v * 4 + k];
                    }
                    Assert.True(sum == 0 || MathF.Abs(sum - 1) < 1e-4f);
                }
                Assert.All(m.Indices, i => Assert.InRange(i, 0, m.Positions.Length - 1));

                var pos = new Vector3[m.Positions.Length];
                var nrm = new Vector3[m.Positions.Length];
                FlverModel.Skin(m, skin, pos, nrm);
                for (int v = 0; v < pos.Length; v++)
                    worst = Math.Max(worst, Vector3.Distance(pos[v], m.Positions[v]));
                verts += pos.Length;
            }
            Assert.True(verts > 1000);
            Assert.True(worst < 1e-3f, $"{Path.GetFileName(path)}: ref-pose skinning moves vertices by up to {worst}");
        }
    }

    [GameFact]
    public void FlverSkinningFollowsAnimatedPose()
    {
        var c = CharacterAssets.Load(Data.IsshinAnibnd);
        var model = FlverModel.Load(c.FlverBytes, c.Skeleton);
        var clip = c.LoadAnimation(c.Animations.First());
        var animated = c.Skeleton.ToModelSpace(clip.Frames[clip.FrameCount / 2]);
        var skin = model.SkinMatrices(animated);
        var m = model.Meshes.OrderByDescending(x => x.Positions.Length).First();
        var pos = new Vector3[m.Positions.Length];
        var nrm = new Vector3[m.Positions.Length];
        FlverModel.Skin(m, skin, pos, nrm);
        Assert.All(pos, p => Assert.True(float.IsFinite(p.X + p.Y + p.Z)));
        Assert.All(nrm, n => Assert.True(n == Vector3.Zero || MathF.Abs(n.Length() - 1) < 1e-3f));
    }
}
