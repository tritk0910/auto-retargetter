using System.Numerics;
using AutoRetargetter.Core;
using OpenTK.Graphics.OpenGL4;
using DXGI = SoulsFormats.DDS.DXGI_FORMAT;

namespace AutoRetargetter.App.Viewport;

/// <summary>
/// OpenGL 3.3 core renderer for the preview: grid, CPU-skinned FLVER meshes (lambert + rim),
/// skeleton overlay. Independent of the host (GLWpfControl in the app, an offscreen FBO in the
/// self-test). Must be used on the thread that owns the GL context.
/// </summary>
public sealed unsafe class ViewportRenderer : IDisposable
{
    private int mMeshProgram, mLineProgram;
    private int mGridVao, mGridVbo, mGridCount;
    private int mLineVao, mLineVbo;
    private readonly Dictionary<FlverModel, GpuModel> mModels = new();
    private int mFrameCounter;
    public bool Initialized { get; private set; }
    public string GlInfo { get; private set; }

    private sealed class GpuSubMesh
    {
        public int Vao, PosVbo, NrmVbo, HiVbo, UvVbo, Ibo, IndexCount;
        public int Texture;          // 0 = none
        public float AlphaRef;
        public float[] Pos, Nrm, Hi;
    }

    private sealed class GpuModel
    {
        public List<GpuSubMesh> Subs = new();
        public List<int> Textures = new();
        public Matrix4x4[] LastPose;
        public int LastHighlight = int.MinValue;
        public int LastUsedFrame;
    }

    // ------------------------------------------------------------------ setup

    private const string MeshVs = """
        #version 330 core
        layout(location=0) in vec3 aPos;
        layout(location=1) in vec3 aNrm;
        layout(location=2) in float aHi;
        layout(location=3) in vec2 aUv;
        uniform mat4 uMvp;
        uniform mat4 uModel;
        out vec3 vN;
        out vec3 vW;
        out float vHi;
        out vec2 vUv;
        void main(){
            vec4 w = uModel * vec4(aPos, 1.0);
            vW = w.xyz;
            vN = mat3(uModel) * aNrm;
            vHi = aHi;
            vUv = aUv;
            gl_Position = uMvp * vec4(aPos, 1.0);
        }
        """;

    private const string MeshFs = """
        #version 330 core
        in vec3 vN;
        in vec3 vW;
        in float vHi;
        in vec2 vUv;
        uniform vec3 uEye;
        uniform vec3 uColor;
        uniform sampler2D uTex;
        uniform int uHasTex;
        uniform float uAlphaRef;
        out vec4 oColor;
        void main(){
            vec3 albedo = uColor;
            if (uHasTex == 1) {
                vec4 t = texture(uTex, vUv);
                if (t.a < uAlphaRef) discard;
                albedo = t.rgb * 1.15;
            }
            vec3 n = normalize(vN);
            vec3 v = normalize(uEye - vW);
            if (dot(n, v) < 0.0) n = -n;               // two-sided (mirroring flips winding)
            vec3 key = normalize(vec3(0.4, 0.8, 0.45));
            vec3 fill = normalize(vec3(-0.6, 0.3, -0.5));
            float diff = max(dot(n, key), 0.0) * 0.75 + max(dot(n, fill), 0.0) * 0.25;
            float rim = pow(1.0 - max(dot(n, v), 0.0), 3.0);
            vec3 base = mix(albedo, vec3(1.0, 0.55, 0.15), clamp(vHi, 0.0, 1.0));
            vec3 c = base * (0.22 + diff) + vec3(0.55, 0.7, 1.0) * rim * 0.45;
            oColor = vec4(pow(c, vec3(1.0/1.1)), 1.0);
        }
        """;

    private const string LineVs = """
        #version 330 core
        layout(location=0) in vec3 aPos;
        layout(location=1) in vec4 aColor;
        uniform mat4 uMvp;
        uniform float uPointSize;
        out vec4 vColor;
        void main(){
            vColor = aColor;
            gl_Position = uMvp * vec4(aPos, 1.0);
            gl_PointSize = uPointSize * aColor.a;
        }
        """;

    private const string LineFs = """
        #version 330 core
        in vec4 vColor;
        out vec4 oColor;
        void main(){ oColor = vec4(vColor.rgb, 1.0); }
        """;

    public void Initialize()
    {
        if (Initialized) return;
        GlInfo = $"{GL.GetString(StringName.Renderer)} / GL {GL.GetString(StringName.Version)}";
        mMeshProgram = Link(MeshVs, MeshFs);
        mLineProgram = Link(LineVs, LineFs);

        // Grid (XZ plane, 0.5 m cells, 10 m half-extent)
        var grid = new List<float>();
        const float ext = 10f, step = 0.5f;
        for (int i = -20; i <= 20; i++)
        {
            float x = i * step;
            bool axis = i == 0;
            bool major = i % 2 == 0;
            var cz = axis ? new Vector4(0.25f, 0.45f, 0.95f, 1) : major ? new Vector4(0.30f, 0.31f, 0.34f, 1) : new Vector4(0.22f, 0.23f, 0.25f, 1);
            var cx = axis ? new Vector4(0.9f, 0.3f, 0.3f, 1) : cz;
            AddLine(grid, new Vector3(x, 0, -ext), new Vector3(x, 0, ext), cz);
            AddLine(grid, new Vector3(-ext, 0, x), new Vector3(ext, 0, x), cx);
        }
        mGridCount = grid.Count / 7;
        (mGridVao, mGridVbo) = MakeLineVao();
        GL.BindBuffer(BufferTarget.ArrayBuffer, mGridVbo);
        GL.BufferData(BufferTarget.ArrayBuffer, grid.Count * 4, grid.ToArray(), BufferUsageHint.StaticDraw);

        (mLineVao, mLineVbo) = MakeLineVao();
        GL.BindVertexArray(0);
        Initialized = true;
    }

    private static (int Vao, int Vbo) MakeLineVao()
    {
        int vao = GL.GenVertexArray();
        int vbo = GL.GenBuffer();
        GL.BindVertexArray(vao);
        GL.BindBuffer(BufferTarget.ArrayBuffer, vbo);
        GL.EnableVertexAttribArray(0);
        GL.VertexAttribPointer(0, 3, VertexAttribPointerType.Float, false, 28, 0);
        GL.EnableVertexAttribArray(1);
        GL.VertexAttribPointer(1, 4, VertexAttribPointerType.Float, false, 28, 12);
        GL.BindVertexArray(0);
        return (vao, vbo);
    }

    private static void AddLine(List<float> l, Vector3 a, Vector3 b, Vector4 c)
    {
        l.AddRange(new[] { a.X, a.Y, a.Z, c.X, c.Y, c.Z, c.W });
        l.AddRange(new[] { b.X, b.Y, b.Z, c.X, c.Y, c.Z, c.W });
    }

    private static int Compile(ShaderType type, string src)
    {
        int s = GL.CreateShader(type);
        GL.ShaderSource(s, src);
        GL.CompileShader(s);
        GL.GetShader(s, ShaderParameter.CompileStatus, out int ok);
        if (ok == 0) throw new InvalidOperationException($"{type} compile error: {GL.GetShaderInfoLog(s)}");
        return s;
    }

    private static int Link(string vs, string fs)
    {
        int v = Compile(ShaderType.VertexShader, vs), f = Compile(ShaderType.FragmentShader, fs);
        int p = GL.CreateProgram();
        GL.AttachShader(p, v);
        GL.AttachShader(p, f);
        GL.LinkProgram(p);
        GL.GetProgram(p, GetProgramParameterName.LinkStatus, out int ok);
        if (ok == 0) throw new InvalidOperationException("Shader link error: " + GL.GetProgramInfoLog(p));
        GL.DeleteShader(v);
        GL.DeleteShader(f);
        return p;
    }

    // ------------------------------------------------------------------ frame

    /// <summary>Renders into the currently bound framebuffer.</summary>
    public void Render(int width, int height, ViewportScene scene)
    {
        if (!Initialized) Initialize();
        mFrameCounter++;
        width = Math.Max(1, width);
        height = Math.Max(1, height);
        GL.Viewport(0, 0, width, height);
        GL.ClearColor(scene.Background.X, scene.Background.Y, scene.Background.Z, 1f);
        GL.ClearDepth(1.0);
        GL.DepthMask(true);
        GL.Clear(ClearBufferMask.ColorBufferBit | ClearBufferMask.DepthBufferBit);
        GL.Enable(EnableCap.DepthTest);
        GL.DepthFunc(DepthFunction.Lequal);
        GL.Disable(EnableCap.CullFace);   // FLVERs are partly double-sided; Mirror X also flips winding
        GL.Disable(EnableCap.Blend);
        GL.Enable(EnableCap.ProgramPointSize);

        var cam = scene.Camera;
        var viewProj = cam.View * cam.Projection(width / (float)height);

        if (scene.ShowGrid)
        {
            GL.UseProgram(mLineProgram);
            SetMatrix(mLineProgram, "uMvp", viewProj);
            GL.Uniform1(GL.GetUniformLocation(mLineProgram, "uPointSize"), 1f);
            GL.BindVertexArray(mGridVao);
            GL.DrawArrays(PrimitiveType.Lines, 0, mGridCount);
        }

        if (scene.ShowMesh)
        {
            GL.UseProgram(mMeshProgram);
            var eye = cam.Eye;
            GL.Uniform3(GL.GetUniformLocation(mMeshProgram, "uEye"), eye.X, eye.Y, eye.Z);
            foreach (var ch in scene.Characters)
            {
                if (ch.Model == null || ch.ModelSpace == null) continue;
                var gm = GetModel(ch.Model);
                UpdateSkin(ch, gm);
                SetMatrix(mMeshProgram, "uMvp", ch.World * viewProj);
                SetMatrix(mMeshProgram, "uModel", ch.World);
                GL.Uniform3(GL.GetUniformLocation(mMeshProgram, "uColor"), ch.Tint.X, ch.Tint.Y, ch.Tint.Z);
                GL.Uniform1(GL.GetUniformLocation(mMeshProgram, "uTex"), 0);
                int hasTexLoc = GL.GetUniformLocation(mMeshProgram, "uHasTex");
                int alphaLoc = GL.GetUniformLocation(mMeshProgram, "uAlphaRef");
                GL.ActiveTexture(TextureUnit.Texture0);
                foreach (var s in gm.Subs)
                {
                    bool tex = scene.ShowTextures && s.Texture != 0;
                    GL.Uniform1(hasTexLoc, tex ? 1 : 0);
                    GL.Uniform1(alphaLoc, tex ? s.AlphaRef : 0f);
                    GL.BindTexture(TextureTarget.Texture2D, tex ? s.Texture : 0);
                    GL.BindVertexArray(s.Vao);
                    GL.DrawElements(PrimitiveType.Triangles, s.IndexCount, DrawElementsType.UnsignedInt, 0);
                }
            }
        }

        if (scene.ShowSkeleton)
        {
            // Overlay: always visible through the mesh.
            GL.Disable(EnableCap.DepthTest);
            GL.UseProgram(mLineProgram);
            foreach (var ch in scene.Characters)
            {
                if (ch.Skeleton == null || ch.ModelSpace == null) continue;
                DrawSkeleton(ch, viewProj);
            }
            GL.Enable(EnableCap.DepthTest);
        }

        if (scene.Gizmo is { Visible: true } gz)
        {
            GL.Disable(EnableCap.DepthTest);
            GL.UseProgram(mLineProgram);
            DrawGizmo(gz, cam, viewProj);
            GL.Enable(EnableCap.DepthTest);
        }

        GL.BindVertexArray(0);
        GL.UseProgram(0);

        // Free models that haven't been drawn for a while.
        if (mFrameCounter % 120 == 0)
            foreach (var kv in mModels.Where(kv => mFrameCounter - kv.Value.LastUsedFrame > 600).ToList())
            {
                Free(kv.Value);
                mModels.Remove(kv.Key);
            }
    }

    private void DrawSkeleton(CharacterDraw ch, Matrix4x4 viewProj)
    {
        var skel = ch.Skeleton;
        var ms = ch.ModelSpace;
        var lines = new List<float>(skel.BoneCount * 14);
        var points = new List<float>(skel.BoneCount * 7);
        var c = new Vector4(ch.BoneColor, 1);
        var hiColor = new Vector4(1f, 0.85f, 0.1f, 1.8f);
        for (int b = 0; b < skel.BoneCount && b < ms.Length; b++)
        {
            var p = ms[b].Translation;
            bool hi = b == ch.HighlightBone;
            int parent = skel.ParentIndices[b];
            if (parent >= 0 && parent < ms.Length)
                AddLine(lines, ms[parent].Translation, p, hi ? hiColor : c);
            var pc = hi ? hiColor : new Vector4(ch.BoneColor * 0.8f + new Vector3(0.2f), 1);
            points.AddRange(new[] { p.X, p.Y, p.Z, pc.X, pc.Y, pc.Z, pc.W });
        }
        SetMatrix(mLineProgram, "uMvp", ch.World * viewProj);
        GL.BindVertexArray(mLineVao);
        GL.BindBuffer(BufferTarget.ArrayBuffer, mLineVbo);
        if (lines.Count > 0)
        {
            GL.Uniform1(GL.GetUniformLocation(mLineProgram, "uPointSize"), 1f);
            GL.BufferData(BufferTarget.ArrayBuffer, lines.Count * 4, lines.ToArray(), BufferUsageHint.StreamDraw);
            GL.DrawArrays(PrimitiveType.Lines, 0, lines.Count / 7);
        }
        if (points.Count > 0)
        {
            GL.Uniform1(GL.GetUniformLocation(mLineProgram, "uPointSize"), 5f);
            GL.BufferData(BufferTarget.ArrayBuffer, points.Count * 4, points.ToArray(), BufferUsageHint.StreamDraw);
            GL.DrawArrays(PrimitiveType.Points, 0, points.Count / 7);
        }
    }

    // ------------------------------------------------------------------ gizmo

    private static readonly Vector3[] AxisColors = { new(0.95f, 0.32f, 0.32f), new(0.45f, 0.86f, 0.35f), new(0.35f, 0.58f, 1f) };
    private static readonly Vector3 HotColor = new(1f, 0.85f, 0.2f);

    /// <summary>Rings (front half bright, back half dim; hovered/active ring yellow) and the sphere outline, in world space.</summary>
    private void DrawGizmo(RotateGizmo g, OrbitCamera cam, Matrix4x4 viewProj)
    {
        var lines = new List<float>(3 * 3 * RotateGizmo.Segments * 14 + RotateGizmo.Segments * 14);
        var center = g.CenterWorld;
        var toEye = Vector3.Normalize(cam.Eye - center);
        int n = RotateGizmo.Segments;
        for (int axis = 0; axis < 3; axis++)
        {
            bool hot = axis == g.Active || (g.Active < 0 && axis == g.Hover);
            var col = hot ? HotColor : AxisColors[axis];
            // Three concentric copies ≈ a 2-3 px thick ring (core-profile GL lines are 1 px).
            foreach (float k in hot ? new[] { 0.99f, 1f, 1.01f, 1.02f } : new[] { 0.995f, 1f, 1.005f })
            {
                var prev = g.ToWorld(g.RingPoint(axis, 0, k));
                for (int i = 1; i <= n; i++)
                {
                    var cur = g.ToWorld(g.RingPoint(axis, i * 2 * MathF.PI / n, k));
                    bool front = Vector3.Dot((prev + cur) * 0.5f - center, toEye) >= -1e-4f;
                    var c = front || hot ? col : col * 0.35f + new Vector3(0.08f);
                    AddLine(lines, prev, cur, new Vector4(c, 1));
                    prev = cur;
                }
            }
        }
        // Sphere outline (view-aligned circle).
        var f = cam.Forward;
        var right = Vector3.Normalize(Vector3.Cross(f, Vector3.UnitY));
        var up = Vector3.Cross(right, f);
        float r = g.Radius * 1.0f;
        var o = new Vector4(0.62f, 0.64f, 0.68f, 1);
        var p0 = center + right * r;
        for (int i = 1; i <= n; i++)
        {
            float u = i * 2 * MathF.PI / n;
            var p1 = center + (right * MathF.Cos(u) + up * MathF.Sin(u)) * r;
            AddLine(lines, p0, p1, o);
            p0 = p1;
        }
        // Centre dot.
        SetMatrix(mLineProgram, "uMvp", viewProj);
        GL.BindVertexArray(mLineVao);
        GL.BindBuffer(BufferTarget.ArrayBuffer, mLineVbo);
        GL.Uniform1(GL.GetUniformLocation(mLineProgram, "uPointSize"), 1f);
        GL.BufferData(BufferTarget.ArrayBuffer, lines.Count * 4, lines.ToArray(), BufferUsageHint.StreamDraw);
        GL.DrawArrays(PrimitiveType.Lines, 0, lines.Count / 7);
        var dot = new[] { center.X, center.Y, center.Z, 1f, 1f, 1f, 1.2f };
        GL.Uniform1(GL.GetUniformLocation(mLineProgram, "uPointSize"), 5f);
        GL.BufferData(BufferTarget.ArrayBuffer, dot.Length * 4, dot, BufferUsageHint.StreamDraw);
        GL.DrawArrays(PrimitiveType.Points, 0, 1);
    }

    // ------------------------------------------------------------------ meshes

    private GpuModel GetModel(FlverModel model)
    {
        if (mModels.TryGetValue(model, out var gm)) { gm.LastUsedFrame = mFrameCounter; return gm; }
        gm = new GpuModel { LastUsedFrame = mFrameCounter };
        var texIds = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, data) in model.Textures)
        {
            int id = UploadTexture(data);
            if (id != 0) { texIds[name] = id; gm.Textures.Add(id); }
        }
        foreach (var m in model.Meshes)
        {
            int n = m.Positions.Length;
            var s = new GpuSubMesh
            {
                Pos = new float[n * 3], Nrm = new float[n * 3], Hi = new float[n],
                IndexCount = m.Indices.Length,
            };
            s.Vao = GL.GenVertexArray();
            GL.BindVertexArray(s.Vao);
            s.PosVbo = Buffer(0, 3, s.Pos);
            s.NrmVbo = Buffer(1, 3, s.Nrm);
            s.HiVbo = Buffer(2, 1, s.Hi);
            var uv = new float[n * 2];
            for (int v = 0; v < n; v++) { uv[v * 2] = m.UVs[v].X; uv[v * 2 + 1] = m.UVs[v].Y; }
            s.UvVbo = Buffer(3, 2, uv);
            var pm = m.MaterialIndex >= 0 && m.MaterialIndex < model.Materials.Count ? model.Materials[m.MaterialIndex] : null;
            if (pm?.Albedo != null && texIds.TryGetValue(pm.Albedo, out int texId)) { s.Texture = texId; s.AlphaRef = pm.AlphaRef; }
            s.Ibo = GL.GenBuffer();
            GL.BindBuffer(BufferTarget.ElementArrayBuffer, s.Ibo);
            GL.BufferData(BufferTarget.ElementArrayBuffer, m.Indices.Length * 4, m.Indices, BufferUsageHint.StaticDraw);
            GL.BindVertexArray(0);
            gm.Subs.Add(s);
        }
        mModels[model] = gm;
        return gm;

        static int Buffer(int attrib, int size, float[] data)
        {
            int vbo = GL.GenBuffer();
            GL.BindBuffer(BufferTarget.ArrayBuffer, vbo);
            GL.BufferData(BufferTarget.ArrayBuffer, Math.Max(4, data.Length * 4), data, BufferUsageHint.DynamicDraw);
            GL.EnableVertexAttribArray(attrib);
            GL.VertexAttribPointer(attrib, size, VertexAttribPointerType.Float, false, size * 4, 0);
            return vbo;
        }
    }

    private static void UpdateSkin(CharacterDraw ch, GpuModel gm)
    {
        var model = ch.Model;
        if (!ReferenceEquals(gm.LastPose, ch.ModelSpace))
        {
            gm.LastPose = ch.ModelSpace;
            var skin = SkinMatricesSafe(model, ch.ModelSpace);
            for (int i = 0; i < gm.Subs.Count; i++)
            {
                var m = model.Meshes[i];
                var s = gm.Subs[i];
                if (s.Pos.Length == 0) continue;
                SkinParallel(m, skin, s.Pos, s.Nrm);
                GL.BindBuffer(BufferTarget.ArrayBuffer, s.PosVbo);
                GL.BufferSubData(BufferTarget.ArrayBuffer, IntPtr.Zero, s.Pos.Length * 4, s.Pos);
                GL.BindBuffer(BufferTarget.ArrayBuffer, s.NrmVbo);
                GL.BufferSubData(BufferTarget.ArrayBuffer, IntPtr.Zero, s.Nrm.Length * 4, s.Nrm);
            }
        }
        if (gm.LastHighlight != ch.HighlightBone)
        {
            gm.LastHighlight = ch.HighlightBone;
            for (int i = 0; i < gm.Subs.Count; i++)
            {
                var m = model.Meshes[i];
                var s = gm.Subs[i];
                if (s.Hi.Length == 0) continue;
                for (int v = 0; v < s.Hi.Length; v++)
                {
                    float w = 0;
                    if (ch.HighlightBone >= 0)
                        for (int k = 0; k < 4; k++)
                            if (m.BoneIndices[v * 4 + k] == ch.HighlightBone) w += m.BoneWeights[v * 4 + k];
                    s.Hi[v] = w;
                }
                GL.BindBuffer(BufferTarget.ArrayBuffer, s.HiVbo);
                GL.BufferSubData(BufferTarget.ArrayBuffer, IntPtr.Zero, s.Hi.Length * 4, s.Hi);
            }
        }
    }

    /// <summary>Skin matrices; tolerates a pose array shorter than the bind array.</summary>
    public static Matrix4x4[] SkinMatricesSafe(FlverModel model, Matrix4x4[] modelSpace)
    {
        if (modelSpace.Length == model.InverseBind.Length) return model.SkinMatrices(modelSpace);
        var r = new Matrix4x4[model.InverseBind.Length];
        for (int b = 0; b < r.Length; b++) r[b] = b < modelSpace.Length ? model.InverseBind[b] * modelSpace[b] : Matrix4x4.Identity;
        return r;
    }

    /// <summary>Same maths as <see cref="FlverModel.Skin"/>, parallel and writing flat float arrays.</summary>
    public static void SkinParallel(FlverModel.SubMesh m, Matrix4x4[] skin, float[] outPos, float[] outNrm)
    {
        int n = m.Positions.Length;
        const int chunk = 4096;
        Parallel.For(0, (n + chunk - 1) / chunk, c =>
        {
            int end = Math.Min(n, (c + 1) * chunk);
            for (int v = c * chunk; v < end; v++)
            {
                Vector3 p = Vector3.Zero, nr = Vector3.Zero;
                float total = 0;
                for (int k = 0; k < 4; k++)
                {
                    int b = m.BoneIndices[v * 4 + k];
                    float w = m.BoneWeights[v * 4 + k];
                    if (b < 0 || b >= skin.Length || w <= 0) continue;
                    p += Vector3.Transform(m.Positions[v], skin[b]) * w;
                    nr += Vector3.TransformNormal(m.Normals[v], skin[b]) * w;
                    total += w;
                }
                if (total <= 0) { p = m.Positions[v]; nr = m.Normals[v]; }
                outPos[v * 3] = p.X; outPos[v * 3 + 1] = p.Y; outPos[v * 3 + 2] = p.Z;
                outNrm[v * 3] = nr.X; outNrm[v * 3 + 1] = nr.Y; outNrm[v * 3 + 2] = nr.Z;
            }
        });
    }

    private static void SetMatrix(int program, string name, Matrix4x4 m)
    {
        int loc = GL.GetUniformLocation(program, name);
        if (loc >= 0) GL.UniformMatrix4(loc, 1, false, (float*)&m);
    }

    private static void Free(GpuModel gm)
    {
        foreach (var s in gm.Subs)
        {
            GL.DeleteBuffer(s.PosVbo);
            GL.DeleteBuffer(s.NrmVbo);
            GL.DeleteBuffer(s.HiVbo);
            GL.DeleteBuffer(s.UvVbo);
            GL.DeleteBuffer(s.Ibo);
            GL.DeleteVertexArray(s.Vao);
        }
        gm.Subs.Clear();
        foreach (var t in gm.Textures) GL.DeleteTexture(t);
        gm.Textures.Clear();
    }

    /// <summary>Uploads a DDS mip chain as-is (BC1/2/3/4/5/7 stay compressed on the GPU). Returns 0 on failure.</summary>
    private static int UploadTexture(TextureData d)
    {
        var f = d.Format;
        int block = TextureLibrary.BlockBytes(f);
        if (block == 0) return 0;
        // sRGB textures are sampled as plain UNORM on purpose: the shader works in display space.
        InternalFormat? compressed = f switch
        {
            DXGI.BC1_UNORM or DXGI.BC1_UNORM_SRGB or DXGI.BC1_TYPELESS => InternalFormat.CompressedRgbaS3tcDxt1Ext,
            DXGI.BC2_UNORM or DXGI.BC2_UNORM_SRGB or DXGI.BC2_TYPELESS => InternalFormat.CompressedRgbaS3tcDxt3Ext,
            DXGI.BC3_UNORM or DXGI.BC3_UNORM_SRGB or DXGI.BC3_TYPELESS => InternalFormat.CompressedRgbaS3tcDxt5Ext,
            DXGI.BC4_UNORM or DXGI.BC4_TYPELESS => InternalFormat.CompressedRedRgtc1,
            DXGI.BC4_SNORM => InternalFormat.CompressedSignedRedRgtc1,
            DXGI.BC5_UNORM or DXGI.BC5_TYPELESS => InternalFormat.CompressedRgRgtc2,
            DXGI.BC5_SNORM => InternalFormat.CompressedSignedRgRgtc2,
            DXGI.BC7_UNORM or DXGI.BC7_UNORM_SRGB or DXGI.BC7_TYPELESS => InternalFormat.CompressedRgbaBptcUnorm,
            _ => null,
        };
        while (GL.GetError() != ErrorCode.NoError) { }
        int id = GL.GenTexture();
        GL.BindTexture(TextureTarget.Texture2D, id);
        GL.PixelStore(PixelStoreParameter.UnpackAlignment, 1);
        int levels = 0;
        for (int m = 0; m < d.Mips.Count; m++)
        {
            int w = Math.Max(1, d.Width >> m), h = Math.Max(1, d.Height >> m);
            var bytes = d.Mips[m];
            fixed (byte* p = bytes)
            {
                if (compressed is InternalFormat cf)
                    GL.CompressedTexImage2D(TextureTarget.Texture2D, m, cf, w, h, 0, bytes.Length, (IntPtr)p);
                else
                {
                    bool bgra = f is DXGI.B8G8R8A8_UNORM or DXGI.B8G8R8A8_UNORM_SRGB;
                    GL.TexImage2D(TextureTarget.Texture2D, m, PixelInternalFormat.Rgba8, w, h, 0, bgra ? PixelFormat.Bgra : PixelFormat.Rgba, PixelType.UnsignedByte, (IntPtr)p);
                }
            }
            if (GL.GetError() != ErrorCode.NoError) break;
            levels++;
        }
        if (levels == 0) { GL.BindTexture(TextureTarget.Texture2D, 0); GL.DeleteTexture(id); return 0; }
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMaxLevel, levels - 1);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)(levels > 1 ? TextureMinFilter.LinearMipmapLinear : TextureMinFilter.Linear));
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Linear);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapS, (int)TextureWrapMode.Repeat);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapT, (int)TextureWrapMode.Repeat);
        GL.BindTexture(TextureTarget.Texture2D, 0);
        return id;
    }

    public void Dispose()
    {
        if (!Initialized) return;
        foreach (var gm in mModels.Values) Free(gm);
        mModels.Clear();
        GL.DeleteBuffer(mGridVbo);
        GL.DeleteVertexArray(mGridVao);
        GL.DeleteBuffer(mLineVbo);
        GL.DeleteVertexArray(mLineVao);
        GL.DeleteProgram(mMeshProgram);
        GL.DeleteProgram(mLineProgram);
        Initialized = false;
    }
}
