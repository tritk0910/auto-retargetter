using System.Numerics;
using AutoRetargetter.Core;

namespace AutoRetargetter.App.Viewport;

/// <summary>One character to draw: skeleton pose (model space) + optional skinned mesh.</summary>
public sealed class CharacterDraw
{
    public Skeleton Skeleton;
    public FlverModel Model;
    /// <summary>Model-space bone matrices of the current pose (same array instance = pose unchanged).</summary>
    public Matrix4x4[] ModelSpace;
    /// <summary>Character → world (root motion, mirror, side-by-side offset).</summary>
    public Matrix4x4 World = Matrix4x4.Identity;
    public int HighlightBone = -1;
    /// <summary>True for the source character shown side by side (picking selects through the mapping).</summary>
    public bool IsSource;
    public Vector3 Tint = new(0.72f, 0.72f, 0.74f);
    public Vector3 BoneColor = new(0.35f, 0.75f, 1f);
}

/// <summary>Everything the renderer needs for one frame.</summary>
public sealed class ViewportScene
{
    public OrbitCamera Camera = new();
    public bool ShowMesh = true;
    public bool ShowSkeleton = true;
    public bool ShowGrid = true;
    public bool ShowTextures = true;
    public List<CharacterDraw> Characters = new();
    /// <summary>Rotation gizmo of the selected bone (null / not visible = none).</summary>
    public RotateGizmo Gizmo;
    public Vector3 Background = new(0.118f, 0.122f, 0.133f);
}
