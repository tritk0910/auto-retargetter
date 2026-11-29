using System.Numerics;
using SoulsFormats;

namespace AutoRetargetter.Core;

/// <summary>
/// CPU-side skinned mesh for the preview viewport, built from a FLVER2. Vertex bone indices are
/// already resolved to <em>skeleton</em> bone indices (by name), and <see cref="InverseBind"/> holds
/// the inverse model-space bind matrix of each skeleton bone as the FLVER defines it.
/// Skinning: skin[b] = InverseBind[b] * animatedModelSpace[b] (row-vector convention).
/// </summary>
public sealed class FlverModel
{
    public sealed class SubMesh
    {
        public string Material;
        /// <summary>Index into <see cref="FlverModel.Materials"/> (-1 = none).</summary>
        public int MaterialIndex = -1;
        public Vector3[] Positions;
        public Vector3[] Normals;
        public Vector2[] UVs;
        /// <summary>Four skeleton bone indices per vertex (-1 = none).</summary>
        public int[] BoneIndices;
        /// <summary>Four weights per vertex (sum 1).</summary>
        public float[] BoneWeights;
        public int[] Indices;
    }

    public List<SubMesh> Meshes { get; } = new();
    public Matrix4x4[] InverseBind { get; private set; }
    public Vector3 BoundsMin { get; private set; }
    public Vector3 BoundsMax { get; private set; }
    public List<string> Warnings { get; } = new();
    /// <summary>Preview materials (albedo + alpha test), parallel to the FLVER materials. Empty without textures.</summary>
    public List<PreviewMaterial> Materials { get; private set; } = new();
    /// <summary>Albedo textures by name.</summary>
    public Dictionary<string, TextureData> Textures { get; private set; } = new();

    /// <param name="modelPath">File the FLVER came from (chrbnd); with <paramref name="loadTextures"/>, textures are looked up from there.</param>
    public static FlverModel Load(byte[] flverBytes, Skeleton skeleton, string modelPath = null, string chrId = null, bool loadTextures = false)
    {
        var flver = FLVER2.Read(flverBytes);
        var model = new FlverModel();
        if (loadTextures && modelPath != null)
        {
            var (mats, texs) = TextureLibrary.Load(flver, modelPath, chrId, model.Warnings);
            model.Materials = mats;
            model.Textures = texs;
        }

        // FLVER node bind pose (model space).
        var nodes = flver.Nodes;
        var nodeWorld = new Matrix4x4[nodes.Count];
        for (int i = 0; i < nodes.Count; i++)
        {
            var local = nodes[i].ComputeLocalTransform();
            int p = nodes[i].ParentIndex;
            nodeWorld[i] = p >= 0 && p < i ? local * nodeWorld[p] : local;
        }
        // Parents can come after children in some files; resolve recursively if so.
        for (int i = 0; i < nodes.Count; i++)
            if (nodes[i].ParentIndex >= i) nodeWorld[i] = NodeWorld(nodes, i);

        // Node → skeleton bone by name.
        var direct = nodes.Select(n => skeleton.IndexOf(n.Name)).ToArray();
        int missing = direct.Count(b => b < 0);
        if (missing > 0) model.Warnings.Add($"{missing} model bones not in skeleton (they follow their nearest animated ancestor)");
        // Nodes missing from the skeleton (cloth, physics, dummies) follow their nearest ancestor that is in it.
        var nodeToBone = new int[nodes.Count];
        for (int i = 0; i < nodes.Count; i++)
        {
            int n = i, depth = 0;
            while (n >= 0 && direct[n] < 0 && depth++ < 512) n = nodes[n].ParentIndex;
            nodeToBone[i] = n >= 0 ? direct[n] : -1;
        }

        // Inverse bind per skeleton bone: from the FLVER node when present, else from the skeleton reference pose.
        var refModel = skeleton.ReferenceModelSpace;
        var invBind = new Matrix4x4[skeleton.BoneCount];
        for (int b = 0; b < skeleton.BoneCount; b++)
            Matrix4x4.Invert(refModel[b], out invBind[b]);
        for (int n = 0; n < nodes.Count; n++)
            if (direct[n] >= 0 && Matrix4x4.Invert(nodeWorld[n], out var inv))
                invBind[nodeToBone[n]] = inv;
        model.InverseBind = invBind;

        var min = new Vector3(float.MaxValue);
        var max = new Vector3(float.MinValue);
        foreach (var mesh in flver.Meshes)
        {
            var verts = mesh.Vertices;
            if (verts == null || verts.Count == 0) continue;
            var faceSet = mesh.FaceSets.FirstOrDefault(fs => fs.Flags == FLVER2.FaceSet.FSFlags.None) ?? mesh.FaceSets.FirstOrDefault();
            if (faceSet == null) continue;

            var sm = new SubMesh
            {
                MaterialIndex = mesh.MaterialIndex,
                Material = mesh.MaterialIndex >= 0 && mesh.MaterialIndex < flver.Materials.Count ? flver.Materials[mesh.MaterialIndex].Name : "",
                Positions = new Vector3[verts.Count],
                Normals = new Vector3[verts.Count],
                UVs = new Vector2[verts.Count],
                BoneIndices = new int[verts.Count * 4],
                BoneWeights = new float[verts.Count * 4],
                Indices = faceSet.Triangulate(allowPrimitiveRestarts: flver.Header.Version < 0x20013).ToArray(),
            };

            int ResolveNode(int idx)
            {
                if (mesh.BoneIndices != null && mesh.BoneIndices.Count > 0)
                    return idx >= 0 && idx < mesh.BoneIndices.Count ? mesh.BoneIndices[idx] : -1;
                return idx;
            }
            int ToBone(int node) => node >= 0 && node < nodeToBone.Length ? nodeToBone[node] : -1;

            for (int v = 0; v < verts.Count; v++)
            {
                var vert = verts[v];
                sm.Positions[v] = vert.Position;
                sm.Normals[v] = vert.Normal;
                sm.UVs[v] = vert.UVs != null && vert.UVs.Count > 0 ? new Vector2(vert.UVs[0].X, vert.UVs[0].Y) : Vector2.Zero;
                min = Vector3.Min(min, vert.Position);
                max = Vector3.Max(max, vert.Position);

                float sum = 0;
                for (int k = 0; k < 4; k++)
                {
                    float w = mesh.UseBoneWeights ? vert.BoneWeights[k] : (k == 0 ? 1 : 0);
                    int bone = w > 0 ? ToBone(ResolveNode(vert.BoneIndices[k])) : -1;
                    if (!mesh.UseBoneWeights && k == 0 && bone < 0) bone = ToBone(mesh.NodeIndex);
                    if (bone < 0) w = 0;
                    sm.BoneIndices[v * 4 + k] = bone;
                    sm.BoneWeights[v * 4 + k] = w;
                    sum += w;
                }
                if (sum > 0)
                    for (int k = 0; k < 4; k++) sm.BoneWeights[v * 4 + k] /= sum;
            }
            model.Meshes.Add(sm);
        }
        model.BoundsMin = min;
        model.BoundsMax = max;
        return model;
    }

    private static Matrix4x4 NodeWorld(List<FLVER.Node> nodes, int i, int depth = 0)
    {
        var local = nodes[i].ComputeLocalTransform();
        int p = nodes[i].ParentIndex;
        return p >= 0 && depth < 512 ? local * NodeWorld(nodes, p, depth + 1) : local;
    }

    /// <summary>Skin matrices for an animated pose (model-space bone matrices from <see cref="Skeleton.ToModelSpace"/>).</summary>
    public Matrix4x4[] SkinMatrices(Matrix4x4[] animatedModelSpace)
    {
        var r = new Matrix4x4[InverseBind.Length];
        for (int b = 0; b < r.Length; b++) r[b] = InverseBind[b] * animatedModelSpace[b];
        return r;
    }

    /// <summary>CPU skinning of one sub-mesh into the given buffers (positions and normals).</summary>
    public static void Skin(SubMesh m, Matrix4x4[] skin, Vector3[] outPos, Vector3[] outNrm)
    {
        for (int v = 0; v < m.Positions.Length; v++)
        {
            Vector3 p = Vector3.Zero, n = Vector3.Zero;
            float total = 0;
            for (int k = 0; k < 4; k++)
            {
                int b = m.BoneIndices[v * 4 + k];
                float w = m.BoneWeights[v * 4 + k];
                if (b < 0 || w <= 0) continue;
                p += Vector3.Transform(m.Positions[v], skin[b]) * w;
                n += Vector3.TransformNormal(m.Normals[v], skin[b]) * w;
                total += w;
            }
            outPos[v] = total > 0 ? p : m.Positions[v];
            outNrm[v] = total > 0 && n != Vector3.Zero ? Vector3.Normalize(n) : m.Normals[v];
        }
    }
}
