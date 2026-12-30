using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using BepInEx;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;
using UnityEngine.Rendering;
using Q = System.Numerics.Quaternion;
using V = System.Numerics.Vector3;
using V4 = System.Numerics.Vector4;

namespace Dhampir;

/// He is drawn, not lit. No new shader is needed: a flat shader shows a palette whose rows are the paints and whose
/// columns are lit, shade and ink, and this class moves every vertex along its row. Each vertex carries a plane, form
/// (and under the hat a second one, cast): how far it is from the edge of its shadow, as a function of where the light
/// stands for the bone it hangs on. All the judgement (which shape a shadow has on his cheek) is made in
/// tools/model/draw.py and figure.py. Lines are a shell turned inside out, as wide on the screen as asked; the shape
/// "wide" opens it. Other shapes are the draughtsman's lies: what a feature looks like from the front, the side, above.
/// He hangs on the bones of the old body, and brings his own for shoulder plates, scabbard, cape and hair.
internal sealed class Figure
{
    private struct Point
    {
        internal V4 Form, Cast;
        internal int At, A, B, C, D;
        internal float Wa, Wb, Wc, Wd;
    }

    private sealed class Piece
    {
        internal string Name;
        internal int Count, Triangles, Offset;
        internal bool Toned, Shaded;
        internal string[] Shapes;
        internal Mesh Mesh;
        internal Point[] Points;
        internal Il2CppStructArray<Vector2> Uv;
        internal float[] Ends;           // when each point goes, once he is gone
        internal int[] Left;             // and how many triangles are left at each hundredth of it
    }

    private sealed class Shown
    {
        internal Piece Piece;
        internal SkinnedMeshRenderer Skin;
        internal float[] Weights;
        internal bool On;
    }

    private static readonly string Dir = Path.Combine(Plugin.Home, "drawn");
    private static readonly List<Piece> Pieces = new();
    private static readonly List<(string name, float side, float lo, float at, float hi)> Keys = new();
    private static readonly List<(string name, int parent, Vector3 at)> Bones = new();
    private static Vector3[] _closed, _thrown;
    private static int[] _locks;
    private static int _chains, _nodes;
    private static float _unit;         // from his eye to his chin
    private static Vector3 _eye;
    private static Texture2D _paints;
    private static Task<byte[]> _file;
    private static bool _absent;

    internal static bool Ready { get; private set; }
    internal static float Line = 1.6f;            // pixels of a 1080 line picture
    internal static Color Tint = Color.white;
    internal static Vector3? Sun;                 // development: a light direction of one's own (towards the light)
    internal static bool Hat = true;
    internal static float? HeldWay;               // development: how the cape is held
    internal static double Cost;
    /// Development: what the drawing is without one of its means: light tint line lies.
    internal static readonly HashSet<string> Without = new();
    internal static readonly List<Figure> All = new();

    // ---- what he is made of: read beside the game, handed to it a piece at a time

    /// Call it every frame until it says true: nobody should feel in his frames that he is being unpacked.
    internal static unsafe bool Prepare()
    {
        if (Ready || _absent) return true;
        if (_file == null)
        {
            var name = Path.Combine(Dir, "figure.bin");
            if (!File.Exists(name)) { _absent = true; Plugin.Logger.LogWarning("DHAMPIR no drawn figure: he keeps his old body"); return true; }
            _file = Task.Run(() => File.ReadAllBytes(name));
        }
        if (!_file.IsCompleted) return false;
        if (Pieces.Count == 0) { Head(_file.Result); return false; }
        var next = Pieces.FirstOrDefault(p => p.Mesh == null && !p.Name.StartsWith("bald"));
        if (next != null) { Build(next, _file.Result); return false; }
        Plugin.Logger.LogInfo($"DHAMPIR drawn figure: {Pieces.Count} pieces, {Pieces.Sum(p => p.Count)} points, {Bones.Count} bones of his own");
        return Ready = true;
    }

    private static void Head(byte[] data)
    {
        var size = BitConverter.ToInt32(data, 0);
        var head = JsonDocument.Parse(data.AsMemory(4, size)).RootElement;
        Vector3 At(JsonElement v) => new(v[0].GetSingle(), v[1].GetSingle(), v[2].GetSingle());
        foreach (var k in head.GetProperty("keys").EnumerateArray())
        {
            var y = k.GetProperty("yaw");
            Keys.Add((k.GetProperty("name").GetString(), k.GetProperty("side").GetSingle(), y[0].GetSingle(), y[1].GetSingle(), y[2].GetSingle()));
        }
        foreach (var b in head.GetProperty("bones").EnumerateArray()) Bones.Add((b.GetProperty("name").GetString(), b.GetProperty("parent").GetInt32(), At(b.GetProperty("at"))));
        (_unit, _eye) = (head.GetProperty("head").GetProperty("size").GetSingle(), At(head.GetProperty("head").GetProperty("at")));
        var cape = head.GetProperty("capes");
        (_chains, _nodes) = (cape.GetProperty("chains").GetInt32(), cape.GetProperty("nodes").GetInt32());
        (_closed, _thrown) = (cape.GetProperty("closed").EnumerateArray().Select(At).ToArray(), cape.GetProperty("thrown").EnumerateArray().Select(At).ToArray());
        _locks = head.GetProperty("hair").EnumerateArray().Select(x => x.GetInt32()).ToArray();
        var at = 4 + size;
        foreach (var p in head.GetProperty("parts").EnumerateArray())
        {
            var piece = new Piece
            {
                Name = p.GetProperty("name").GetString(), Count = p.GetProperty("verts").GetInt32(), Triangles = p.GetProperty("tris").GetInt32(), Offset = at,
                Left = p.GetProperty("left").EnumerateArray().Select(x => x.GetInt32()).ToArray(),
                Toned = p.GetProperty("toned").GetBoolean(), Shaded = p.GetProperty("cast").GetBoolean(), Shapes = p.GetProperty("shapes").EnumerateArray().Select(x => x.GetString()).ToArray(),
            };
            at += piece.Count * 4 * (3 + 3 + 2 + (piece.Toned ? 4 : 0) + (piece.Shaded ? 4 : 0) + 3 * piece.Shapes.Length + 8 + 1) + piece.Triangles * 12;
            Pieces.Add(piece);
        }
        _paints = new Texture2D(2, 2, TextureFormat.RGBA32, false, false) { filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp, anisoLevel = 4, hideFlags = HideFlags.HideAndDontSave };
        ImageConversion.LoadImage(_paints, File.ReadAllBytes(Path.Combine(Dir, "game.png")));
    }

    private static unsafe void Build(Piece p, byte[] data)
    {
        var at = p.Offset;
        Il2CppStructArray<T> Take<T>(int n) where T : unmanaged
        {
            var a = new Il2CppStructArray<T>(n);
            var size = n * sizeof(T);
            fixed (byte* from = &data[at]) Buffer.MemoryCopy(from, (void*)IntPtr.Add(a.Pointer, 4 * IntPtr.Size), size, size);
            at += size;
            return a;
        }
        var n = p.Count;
        var mesh = new Mesh { name = p.Name, indexFormat = IndexFormat.UInt32, hideFlags = HideFlags.HideAndDontSave };
        mesh.vertices = Take<Vector3>(n);
        mesh.normals = Take<Vector3>(n);
        mesh.uv = p.Uv = Take<Vector2>(n);
        var (form, cast) = (at, at + (p.Toned ? 16 * n : 0));
        at = cast + (p.Shaded ? 16 * n : 0);
        foreach (var s in p.Shapes) mesh.AddBlendShapeFrame(s, 100f, Take<Vector3>(n), null, null);
        var hung = at;
        var last = ModelLibrary.Skin.Bones.Count + Bones.Count;
        for (var i = 0; i < n * 32; i += 32) // a file of another make would bring the whole game down
            for (var k = 16; k < 32; k += 4)
                if (BitConverter.ToUInt32(data, hung + i + k) >= last) throw new InvalidDataException($"{p.Name}: a point hangs on no bone");
        mesh.boneWeights = Take<BoneWeight>(n);
        p.Ends = new float[n];
        Buffer.BlockCopy(data, at, p.Ends, 0, 4 * n);
        at += 4 * n;
        mesh.triangles = Take<int>(p.Triangles * 3);
        mesh.bindposes = Library();
        mesh.bounds = new Bounds(new Vector3(0f, 0.6f, 0f), Vector3.one * 3f);
        if (p.Toned)
        {
            mesh.MarkDynamic();
            var live = new List<Point>();
            fixed (byte* d = data)
                for (var i = 0; i < n; i++)
                {
                    var q = new Point { At = i, Form = ((V4*)(d + form))[i], Cast = p.Shaded ? ((V4*)(d + cast))[i] : new V4(9f, 0f, 0f, 0f) };
                    if (MathF.Abs(q.Form.Y) + MathF.Abs(q.Form.Z) + MathF.Abs(q.Form.W) == 0f && q.Cast.X >= 8f && MathF.Abs(q.Form.X) > 5f) { p.Uv[i] = new Vector2(q.Form.X > 0f ? 0.9f : 0.05f, p.Uv[i].y); continue; } // its tone never changes: it is printed once
                    var w = (float*)(d + hung + 32 * i);
                    var b = (int*)(w + 4);
                    var sum = w[0] + (w[1] > 0.03f ? w[1] : 0f) + (w[2] > 0.03f ? w[2] : 0f) + (w[3] > 0.03f ? w[3] : 0f);
                    (q.A, q.Wa) = (b[0], w[0] / sum);
                    if (w[1] > 0.03f) (q.B, q.Wb) = (b[1], w[1] / sum);
                    if (w[2] > 0.03f) (q.C, q.Wc) = (b[2], w[2] / sum);
                    if (w[3] > 0.03f) (q.D, q.Wd) = (b[3], w[3] / sum);
                    live.Add(q);
                }
            p.Points = live.ToArray();
            mesh.uv = p.Uv;
        }
        p.Mesh = mesh;
    }

    /// The bones of the old body as they were bound, then his own, which stand upright where they were drawn.
    private static Il2CppStructArray<Matrix4x4> Library()
    {
        var old = ModelLibrary.Skin.Bones;
        var all = new Il2CppStructArray<Matrix4x4>(old.Count + Bones.Count);
        for (var i = 0; i < old.Count; i++) all[i] = old[i].BindPose;
        for (var i = 0; i < Bones.Count; i++) all[old.Count + i] = Matrix4x4.Translate(-Bones[i].at);
        return all;
    }

    // ---- one of him

    private const int Pelvis = 1, Chest = 3, Head_ = 5, Hand = 22;
    private static readonly V PalmLight = V.Normalize(new V(0.55f, -0.30f, 0.78f)); // in the frame the hand was bound in, with his brows under the fingers: out of the palm, from above him, from the side of the thumb
    private readonly Transform _root;
    private readonly Transform[] _old, _own;    // the bones of the old body; his own
    private readonly Q[] _unbind;               // turns a bone's rotation into how far it has turned since it was bound
    private readonly V[] _bindAt;               // where each old bone was bound
    private readonly V[] _oldP;
    private readonly Q[] _oldR;                 // how far each has turned
    private readonly V[] _ownRest;
    private readonly Q[] _ownR;
    private readonly V4[] _light;
    private readonly List<Shown> _shown = new();
    private readonly SkinnedMeshRenderer _ghost;
    private readonly Material _paint;
    private readonly int _padL, _padR, _cape, _back, _hair;
    private readonly Strands _cloth, _locksOf;
    private readonly V[] _capeRest, _capeClosed, _capeThrown, _hairRest;
    private readonly Q[] _capeFrame;
    private readonly (int bone, V at, int bone2, V at2, float r, int kind)[] _solids;
    private readonly V[] _from, _to;
    private readonly float[] _solid, _solidHair;
    private float _size;
    private int _turn;

    internal bool Alive => _root != null;
    internal Transform Back => _own[_back];
    internal static Vector3 Hook => Bones[Bones.FindIndex(b => b.name == "scabbard")].at;

    /// What he does with himself, 0 to 1 unless said otherwise.
    internal bool Armed;                        // the sword is in his hand
    internal float Way;                         // the cape: -1 closed before him, 0 as it hangs, 1 thrown behind
    internal float Lift;                        // something other than the wind holds it up
    internal float Lids, Mouth, Grip, Fist, Palm;
    internal bool Hangs;                        // he comes with his brows at the wrist, for the hand hangs down; it is settled while the palm is bare
    internal float Wake, Speak, Drink, Squint, Leer, Brow; // who lives in his left palm: how far he has come out of it, and what he does with his face
    internal Color Flash = Color.black;         // light thrown on him by the game: a blow, a spell
    internal float Gone;                        // 0: he is there; 1: nothing of him is left. The ink eats the drawing from the hem upward
    internal float CapeSpeed => _cloth.Speed;
    internal double Spent;

    private static V N(Vector3 v) => new(v.x, v.y, v.z);
    private static Q N(Quaternion q) => new(q.x, q.y, q.z, q.w);
    private static Vector3 U(V v) => new() { x = v.X, y = v.Y, z = v.Z };
    private static Quaternion U(Q q) => new() { x = q.X, y = q.Y, z = q.Z, w = q.W };

    internal Figure(Transform root, Transform[] old, Glb skin, int layer)
    {
        (_root, _old) = (root, old);
        var bind = skin.Bones.Select(b => b.BindPose.inverse).ToArray();
        _bindAt = bind.Select(m => N((Vector3)m.GetColumn(3))).ToArray();
        _unbind = bind.Select(m => Q.Inverse(N(Quaternion.LookRotation(m.GetColumn(2), m.GetColumn(1))))).ToArray();
        (_oldP, _oldR) = (new V[old.Length], new Q[old.Length]);
        (_ownRest, _ownR) = (Bones.Select(b => N(b.at)).ToArray(), new Q[Bones.Count]);
        _own = Bones.Select(b => { var t = new GameObject(b.name) { layer = layer }.transform; t.SetParent(root, false); return t; }).ToArray(); // set in the world every frame: no need for a tree
        _light = new V4[old.Length + _own.Length];
        int Find(string n) => Bones.FindIndex(b => b.name == n);
        (_padL, _padR, _cape, _back, _hair) = (Find("pad_L"), Find("pad_R"), Find("cape_0_0"), Find("scabbard"), Find("hair_0_0"));

        var bones = _old.Concat(_own).ToArray();
        _paint = new Material(Shader.Find("HDRP/Unlit") ?? throw new InvalidOperationException("no flat shader in this build")) { name = "DhampirPaint", hideFlags = HideFlags.HideAndDontSave };
        _paint.SetFloat("_EmissiveExposureWeight", 0f); // a blow is as bright by day as by night
        foreach (var n in new[] { "_UnlitColorMap", "_BaseColorMap", "_MainTex" }) if (_paint.HasProperty(n)) _paint.SetTexture(n, _paints);
        foreach (var p in Pieces)
        {
            if (p.Mesh == null) continue;
            var go = new GameObject("Drawn " + p.Name) { layer = layer };
            go.transform.SetParent(root, false);
            var r = go.AddComponent<SkinnedMeshRenderer>();
            (r.sharedMesh, r.bones, r.rootBone, r.sharedMaterial) = (p.Mesh, bones, root, _paint);
            r.localBounds = new Bounds(new Vector3(0f, 0.6f, 0f), Vector3.one * 3f);
            r.shadowCastingMode = p.Toned ? ShadowCastingMode.On : ShadowCastingMode.Off;
            if (p.Name == "ghost") { _ghost = r; r.enabled = false; continue; }
            _shown.Add(new Shown { Piece = p, Skin = r, Weights = Enumerable.Repeat(-1f, p.Shapes.Length).ToArray(), On = true });
        }

        // His limbs, as the cloth feels them: 0 trunk, 1 legs, 2 arms
        _solids = new (int, V, int, V, float, int)[]
        {
            (Pelvis, new(-0.038f, 0.70f, -0.004f), Chest, new(-0.040f, 0.95f, -0.004f), 0.062f, 0), (Pelvis, new(0.038f, 0.70f, -0.004f), Chest, new(0.040f, 0.95f, -0.004f), 0.062f, 0),
            (54, _bindAt[54], 56, _bindAt[56], 0.056f, 1), (60, _bindAt[60], 62, _bindAt[62], 0.056f, 1), (56, _bindAt[56], 57, _bindAt[57], 0.042f, 1), (62, _bindAt[62], 63, _bindAt[63], 0.042f, 1),
            (57, new(0.088f, 0.03f, -0.07f), 57, new(0.098f, 0.02f, 0.10f), 0.034f, 1), (63, new(-0.088f, 0.03f, -0.07f), 63, new(-0.098f, 0.02f, 0.10f), 0.034f, 1),
            (8, _bindAt[8], 10, _bindAt[10], 0.044f, 2), (18, _bindAt[18], 20, _bindAt[20], 0.044f, 2), (10, _bindAt[10], 11, _bindAt[11], 0.038f, 2), (20, _bindAt[20], 22, _bindAt[22], 0.038f, 2),
            (11, _bindAt[11], 11, new(0.160f, 0.565f, 0.012f), 0.040f, 2), (22, _bindAt[22], 22, new(-0.160f, 0.565f, 0.012f), 0.040f, 2),
        };
        (_from, _to) = (_solids.Select(s => s.at).ToArray(), _solids.Select(s => s.at2).ToArray());
        (_solid, _solidHair) = (_solids.Select(_ => 1f).ToArray(), _solids.Select(s => s.kind == 1 ? 0f : 1f).ToArray());
        var thick = _solids.Select(s => s.r).ToArray();

        _capeRest = _ownRest.Skip(_cape).Take(_chains * _nodes).ToArray();
        (_capeClosed, _capeThrown) = (_closed.Select(N).ToArray(), _thrown.Select(N).ToArray());
        _cloth = new Strands(_capeRest, _nodes, Enumerable.Repeat(_nodes, _chains).ToArray(), _from, _to, thick) { Sheet = true, Lead = new[] { 1f, 0.11f, 0.045f, 0.022f, 0.012f, 0.007f, 0.005f } };
        _capeFrame = new Q[_chains * _nodes];
        for (var c = 0; c < _chains; c++) for (var r = 0; r < _nodes; r++) _capeFrame[c * _nodes + r] = Q.Inverse(Weave(_capeRest, c, r));

        var rows = _locks.Max();
        _hairRest = new V[_locks.Length * rows];
        for (int c = 0, i = _hair; c < _locks.Length; c++) for (var r = 0; r < _locks[c]; r++) _hairRest[c * rows + r] = _ownRest[i++];
        _locksOf = new Strands(_hairRest, rows, _locks, _from, _to, thick) { Lead = new[] { 1f, 0.16f, 0.060f, 0.030f, 0.018f, 0.012f }, Air = 0.965f, Stiff = 0.8f };
        foreach (var p in Pieces) if (p.Mesh != null && p.Name != "ghost" && p.Mesh.GetSubMesh(0).indexCount < p.Triangles * 3) Whole(p); // the one before him went in ink
        All.Add(this);
    }

    internal void Drop()
    {
        All.Remove(this);
        if (_paint != null) UnityEngine.Object.Destroy(_paint);
    }

    /// Development: a newer build takes over and brings its own.
    internal static void Clear()
    {
        foreach (var p in Pieces) if (p.Mesh != null) UnityEngine.Object.Destroy(p.Mesh);
        if (_paints != null) UnityEngine.Object.Destroy(_paints);
        Pieces.Clear(); All.Clear();
        Ready = false;
    }

    /// The baked outline of him as he stands now, for the figures he leaves behind.
    internal (Mesh mesh, Transform at) Outline()
    {
        var mesh = new Mesh();
        _ghost.BakeMesh(mesh);
        return (mesh, _ghost.transform);
    }

    // ---- his bones

    /// A place of the drawing as the bone that carries it holds it now.
    private V Held(int bone, V at) => _oldP[bone] + V.Transform((at - _bindAt[bone]) * _size, _oldR[bone]);

    private static Q Basis(V x, V y, V z) => Q.CreateFromRotationMatrix(new System.Numerics.Matrix4x4(x.X, x.Y, x.Z, 0f, y.X, y.Y, y.Z, 0f, z.X, z.Y, z.Z, 0f, 0f, 0f, 0f, 1f));

    /// How the cloth lies at a joint: down the chain, across to the neighbours.
    private static Q Weave(V[] p, int c, int r)
    {
        var (i, below) = (c * _nodes + r, Math.Min(r + 1, _nodes - 1));
        var down = V.Normalize(p[c * _nodes + below] - p[c * _nodes + below - 1]);
        var across = p[Math.Min(c + 1, _chains - 1) * _nodes + r] - p[Math.Max(c - 1, 0) * _nodes + r];
        var outward = V.Cross(down, across);
        if (outward.LengthSquared() < 1e-9f) outward = V.Cross(down, V.UnitX) + new V(1e-4f, 0f, 1e-4f);
        outward = V.Normalize(outward);
        return Basis(V.Cross(outward, down), outward, down);
    }

    /// The least turn that brings one direction to another.
    private static Q Between(V a, V b)
    {
        var (c, d) = (V.Cross(a, b), V.Dot(a, b));
        return d < -0.999f ? Q.Identity : Q.Normalize(new Q(c, 1f + d));
    }

    private void Set(int own, V at, Q turned)
    {
        _ownR[own] = turned;
        _own[own].SetPositionAndRotation(U(at), U(turned));
    }

    private float _slope, _slopeSpeed;

    internal void Carry(Vector3 by) { _cloth.Carry(N(by)); _locksOf.Carry(N(by)); }

    /// After the old bones have been posed for this frame.
    internal void Step(float dt)
    {
        var began = Measure.Now;
        _size = _root.lossyScale.y;
        for (var i = 0; i < _old.Length; i++)
        {
            if (i is >= 23 and <= 52 or 6 or >= 13 and <= 16) continue; // the old cape, scabbard and the length of the old blade
            var t = _old[i];
            (_oldP[i], _oldR[i]) = (N(t.position), Q.Normalize(N(t.rotation) * _unbind[i]));
        }
        foreach (var (pad, upper) in new[] { (_padL, 18), (_padR, 8) })
        {
            var turned = Q.Slerp(_oldR[Chest], _oldR[upper], 0.35f);
            Set(pad, _oldP[upper] + V.Transform((_ownRest[pad] - _bindAt[upper]) * _size, turned), turned);
        }
        for (var i = 0; i < _solids.Length; i++) { var s = _solids[i]; (_from[i], _to[i]) = (Held(s.bone, s.at), Held(s.bone2, s.at2)); }
        var ground = _root.position.y;
        Blow();
        Cape(dt, ground + 0.03f);
        Scabbard(dt);
        Hair(dt, ground);
        Spent = Spent * 0.95 + 0.05 * (Measure.Now - began) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
    }

    internal static float Wind = 1f; // tuned live from the console
    internal float Pull;             // how strongly everything loose is drawn to a place (his hand, when it drinks), m/s2
    internal Vector3 PullTo;

    private V Drawn(V at, float share)
    {
        if (Pull <= 0.01f) return V.Zero;
        var way = N(PullTo) - at;
        var far = MathF.Max(way.Length(), 0.2f);
        return way / far * (Pull * share * (0.75f + 0.5f * Mathf.PerlinNoise(Time.time * 6f + at.X * 1.7f, at.Y * 1.3f)));
    }

    /// A slow breath of wind with gusts; it reaches every chain a little later than the one before.
    private void Blow()
    {
        var t = Time.time;
        var ahead = V.Transform(V.UnitZ, N(_root.rotation));
        var rise = (V.UnitY * 9f - ahead * 7f) * Lift;
        for (var c = 0; c < _chains; c++)
        {
            var gust = Mathf.PerlinNoise(t * 0.55f - c * 0.09f, 3.7f);
            for (var r = 1; r < _nodes; r++)
            {
                var flutter = Mathf.PerlinNoise(t * 1.9f - c * 0.26f - r * 0.25f, 9.1f) - 0.5f;
                _cloth.Wind[c * _nodes + r] = (new V(0.75f, 0.10f, 0.35f) * (gust * gust * 13f * Wind) + new V(-0.35f, 0.2f, 0.75f) * (flutter * 11f * Wind * (1f + 1.5f * Lift)) + rise) * (r / (_nodes - 1f)) + Drawn(_cloth.P[c * _nodes + r], r / (_nodes - 1f));
            }
        }
        for (var c = 0; c < _locksOf.Chains; c++)
        {
            var gust = Mathf.PerlinNoise(t * 0.7f - c * 0.21f, 5.3f);
            for (var r = 1; r < _locksOf.Rows; r++)
            {
                var flutter = Mathf.PerlinNoise(t * 2.3f - c * 0.6f - r * 0.4f, 2.9f) - 0.5f;
                _locksOf.Wind[c * _locksOf.Rows + r] = (new V(0.75f, 0.12f, 0.35f) * (gust * gust * 9f * Wind) + new V(-0.35f, 0.25f, 0.75f) * (flutter * 8f * Wind * (1f + Lift)) + rise * 0.6f) * (r / (_locksOf.Rows - 1f)) + Drawn(_locksOf.P[c * _locksOf.Rows + r], 0.8f * r / (_locksOf.Rows - 1f));
            }
        }
    }

    private static readonly float[] Loose = { 1f, 0.11f, 0.045f, 0.022f, 0.012f, 0.007f, 0.005f }, Firm = { 1f, 0.16f, 0.090f, 0.050f, 0.030f, 0.020f, 0.014f };
    private float _way, _haste;

    private readonly Q[] _hang = new Q[8];

    /// However he bends, what hangs from him hangs down: the same turn about the upright, without the lean.
    private static Q Plumb(Q turned)
    {
        var (ahead, up) = (V.Transform(V.UnitZ, turned), V.Transform(V.UnitY, turned));
        var way = ahead * MathF.Max(up.Y, 0f) - up * ahead.Y; // bent over double his back shows the way
        return Q.CreateFromAxisAngle(V.UnitY, MathF.Atan2(way.X, way.Z));
    }

    private void Cape(float dt, float ground)
    {
        var want = HeldWay ?? Way;
        _haste += (Math.Min(Math.Abs(want - _way) * 2f, 1f) - _haste) * (1f - MathF.Exp(-14f * dt));
        _way += (want - _way) * (1f - MathF.Exp(-(want > _way ? 9f : 2.6f) * dt)); // thrown off at once, gathered again without haste
        var other = _way < 0f ? _capeClosed : _capeThrown;
        var k = Math.Abs(_way);
        var plumb = Plumb(_oldR[Chest]);
        for (var r = 0; r < _nodes; r++) _hang[r] = Q.Slerp(_oldR[Chest], plumb, Math.Min(r * 0.24f, 1f));
        for (var c = 0; c < _chains; c++)
            for (var r = 0; r < _nodes; r++)
            {
                var i = c * _nodes + r;
                _cloth.Goal[i] = r == 0 ? Held(Chest, V.Lerp(_capeRest[i], other[i], k)) : _cloth.Goal[i - 1] + V.Transform((V.Lerp(_capeRest[i], other[i], k) - V.Lerp(_capeRest[i - 1], other[i - 1], k)) * _size, _hang[r]);
            }
        for (var r = 0; r < _nodes; r++) _cloth.Lead[r] = Loose[r] + (Firm[r] - Loose[r]) * Math.Max(Math.Max(_way, 0f), _haste);
        for (var i = 0; i < _solids.Length; i++) if (_solids[i].kind == 2) _solid[i] = _way < 0.1f ? 1f : _way > 0.92f ? 0.8f : 0f; // on its way back it passes his arms
        _cloth.Step(dt, _size, ground, _from, _to, _solid, _keep ??= Under);
        for (var c = 0; c < _chains; c++)
            for (var r = 0; r < _nodes; r++)
            {
                var i = c * _nodes + r;
                Set(_cape + i, _cloth.P[i], Q.Normalize(Weave(_cloth.P, c, r) * _capeFrame[i]));
            }
    }

    // ---- the scabbard hangs outside the cape: it lies on the cloth, and its weight holds the cloth down

    private static readonly V Down = V.Normalize(N(Retarget.Sheathed * Vector3.forward));
    private static readonly V Off = V.Normalize(new V(0f, 0f, -1f) - Down * V.Dot(new V(0f, 0f, -1f), Down)), Aside = V.Cross(Down, Off);
    private Func<int, V, V> _keep;
    private V _hook, _along, _out, _aside;

    private V Under(int i, V p)
    {
        var d = p - _hook;
        var t = V.Dot(d, _along);
        if (t < 0.10f * _size || t > 0.98f * _size || MathF.Abs(V.Dot(d, _aside)) > 0.055f * _size) return p;
        var over = V.Dot(d, _out) + 0.016f * _size;
        return over > 0f ? p - _out * (over * 0.5f) : p;
    }

    private void Scabbard(float dt)
    {
        var chest = _oldR[Chest];
        var (hook, along, outward) = (Held(Chest, _ownRest[_back]), V.Transform(Down, chest), V.Transform(Off, chest));
        var aside = V.Transform(Aside, chest);
        var push = 0f;
        for (var c = 0; c < _chains; c++)
            for (var r = 1; r < _nodes; r++)
            {
                var d = _cloth.P[c * _nodes + r] - hook;
                var t = V.Dot(d, along);
                if (t < 0.25f * _size || t > 0.98f * _size || MathF.Abs(V.Dot(d, aside)) > 0.08f * _size) continue;
                push = MathF.Max(push, (V.Dot(d, outward) + 0.020f * _size) / t);
            }
        push = Math.Clamp(push, -0.02f, 0.55f);
        const float stiff = 90f, damp = 13f;
        for (var left = Math.Min(dt, 0.1f); left > 0f; left -= 0.011f)
        {
            var h = Math.Min(left, 0.011f);
            _slopeSpeed += ((push - _slope) * stiff - _slopeSpeed * damp) * h;
            _slope += _slopeSpeed * h;
        }
        var lean = Q.CreateFromAxisAngle(V.Normalize(V.Cross(Down, Off)), MathF.Atan(_slope));
        var turned = Q.Normalize(chest * lean);
        (_hook, _along, _out, _aside) = (hook, V.Transform(Down, turned), V.Transform(Off, turned), aside);
        Set(_back, hook, turned);
    }

    private void Hair(float dt, float ground)
    {
        var rows = _locksOf.Rows;
        var head = _oldR[Head_];
        var plumb = Plumb(head);
        for (var r = 0; r < rows; r++) _hang[r] = Q.Slerp(head, plumb, Math.Min(r * 0.22f, 0.9f));
        for (var i = 0; i < _hairRest.Length; i++) _locksOf.Goal[i] = i % rows == 0 ? Held(Head_, _hairRest[i]) : _locksOf.Goal[i - 1] + V.Transform((_hairRest[i] - _hairRest[i - 1]) * _size, _hang[i % rows]);
        _locksOf.Step(dt, _size, ground, _from, _to, _solidHair);
        for (int c = 0, own = _hair; c < _locks.Length; c++)
            for (var r = 0; r < _locks[c]; r++, own++)
            {
                var i = c * rows + r;
                var a = r < _locks[c] - 1 ? i : i - 1;
                var turned = r == 0 ? head : Q.Normalize(Between(V.Normalize(V.Transform(_hairRest[a + 1] - _hairRest[a], head)), V.Normalize(_locksOf.P[a + 1] - _locksOf.P[a])) * head);
                Set(own, _locksOf.P[i], turned);
            }
    }

    /// One of his eyes in the world: where it is, which way is outward, and where it looks.
    internal (Vector3 at, Vector3 side, Vector3 ahead) Eye(bool left)
    {
        var turned = _oldR[Head_];
        var x = left ? -1f : 1f;
        return (U(Held(Head_, N(_eye) + new V(x * 0.30f * _unit, 0f, 0.05f * _unit))), U(V.Transform(new V(x, 0f, 0f), turned)), U(V.Transform(V.UnitZ, turned)));
    }

    /// The palm of his left hand in the world: its middle, the way out of it, and the way his fingers point.
    internal (Vector3 at, Vector3 outward, Vector3 up) Hollow => (U(Held(Hand, new V(-0.155f, 0.634f, 0f))), U(V.Transform(V.UnitX, _oldR[Hand])), U(V.Transform(-V.UnitY, _oldR[Hand])));

    /// His mouth, whichever way round he came: what the hand drinks goes in there.
    internal Vector3 Maw => U(Held(Hand, new V(-0.150f, Hangs ? 0.631f : 0.644f, 0f)));

    // ---- the drawing

    private static Light _sun;
    private static Vector3 Lamp()
    {
        if (_sun == null || !_sun.isActiveAndEnabled) _sun = UnityEngine.Object.FindObjectsOfType<Light>().Where(x => x.type == LightType.Directional && x.isActiveAndEnabled).OrderByDescending(x => x.intensity).FirstOrDefault();
        return _sun == null ? new Vector3(0.3f, 0.8f, -0.5f) : -_sun.transform.forward;
    }

    /// Once everybody has moved and the camera stands where it will be.
    internal static void Tick()
    {
        if (All.Count == 0) return;
        var cam = Director.Lens ?? Camera.main;
        if (cam == null) return;
        var began = Measure.Now;
        var light = N(Sun ?? Lamp());
        for (var i = All.Count - 1; i >= 0; i--)
            if (!All[i].Alive) All.RemoveAt(i);
            else if (All[i]._root.gameObject.activeInHierarchy) All[i].Draw(cam, light);
        Cost = Cost * 0.95 + 0.05 * (Measure.Now - began) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
    }

    private unsafe void Draw(Camera cam, V world)
    {
        if (_size == 0f) return;
        // His own light. The world only sways it: always from his left and above, as he is always drawn.
        var facing = N(_root.rotation);
        var l = V.Normalize(V.Transform(world, Q.Inverse(facing)));
        if (Sun == null && !Without.Contains("light"))
        {
            var (az, up) = ((30f - 16f * l.X / MathF.Max(MathF.Sqrt(l.X * l.X + l.Z * l.Z), 0.05f)) * Mathf.Deg2Rad, 33f * Mathf.Deg2Rad);
            l = new V(-MathF.Sin(az) * MathF.Cos(up), MathF.Sin(up), MathF.Cos(az) * MathF.Cos(up));
        }
        // Seen from above, light from above would leave him no shadow: it sinks as the eye climbs, and black stays black.
        var over = Math.Clamp((MathF.Asin(Math.Clamp(cam.transform.forward.y, -1f, 1f)) * -57.29578f - 12f) / 33f, 0f, 1f);
        if (Sun == null && over > 0f) l = V.Normalize(new V(l.X, l.Y * (1f - 1.15f * over), l.Z));
        var toLight = V.Transform(l, facing);
        for (var i = 0; i < _oldR.Length; i++) Lit(i, _oldR[i]);
        for (var i = 0; i < _ownR.Length; i++) Lit(_oldR.Length + i, _ownR[i]);
        void Lit(int bone, Q turned) { var v = V.Transform(toLight, Q.Conjugate(turned)); _light[bone] = new V4(1f, v.X, v.Y, v.Z); }
        // The shadows of a face are drawn for one light: it goes with his head most of the way.
        var own = V.Normalize(V.Lerp(l, new V(_light[Head_].Y, _light[Head_].Z, _light[Head_].W), 0.35f));
        _light[Head_] = new V4(1f, own.X, own.Y, own.Z);
        // Asleep there is nothing in his palm but skin. First it wrinkles, then the flesh rises, shivering; it never lies quite still while he is there.
        static float Ease(float k) { k = Math.Clamp(k, 0f, 1f); return k * k * (3f - 2f * k); }
        var (crease, rise) = (Ease(Wake / 0.55f), Ease((Wake - 0.18f) / 0.82f));
        if (Wake > 0f) rise = MathF.Max(0f, rise + (0.05f + 0.30f * rise * (1f - rise)) * (Mathf.PerlinNoise(Time.time * (rise < 0.98f ? 7f : 0.8f), 2.7f) - 0.5f) * Ease(rise * 4f));
        // And so are those of the face in his palm: from beside it and a little above, wherever he holds it.
        var lodger = V.Normalize(V.Lerp(new V(_light[Hand].Y, _light[Hand].Z, _light[Hand].W), Hangs ? PalmLight * new V(1f, -1f, -1f) : PalmLight, 0.65f * rise));
        _light[Hand] = new V4(1f, lodger.X, lodger.Y, lodger.Z);
        if (Gone != _gone) Fade();

        var eyes = Held(Head_, N(_eye));
        var to = N(cam.transform.position) - eyes;
        var eye = V.Normalize(V.Transform(to, Q.Conjugate(_oldR[Head_])));
        // How much a unit of him must open to cover the asked line at this distance.
        var tall = 2f * to.Length() * MathF.Tan(cam.fieldOfView * Mathf.Deg2Rad / 2f) / _size;
        var pixel = tall / cam.pixelHeight;
        var ink = Without.Contains("line") ? 0f : MathF.Max(Line * tall / 1080f, 2f * pixel);
        var fine = pixel * Math.Clamp((0.05f - pixel / _unit) / 0.03f, 0f, 1f); // from afar the finest strokes are left out, as a hand would
        var lies = !Without.Contains("lies");
        var height = MathF.Asin(Math.Clamp(eye.Y, -1f, 1f)) * 57.29578f; // of the camera over his gaze
        var peek = lies ? Math.Clamp((26f - height) / 14f, 0f, 1f) * Math.Clamp((height + 24f) / 12f, 0f, 1f) * Math.Clamp(eye.Z * 2f + 0.4f, 0f, 1f) : 0f;
        _turn ^= 1;
        for (var n = 0; n < _shown.Count; n++)
        {
            var s = _shown[n];
            var on = !s.Piece.Name.StartsWith(Hat ? "bald" : "hat") && !s.Piece.Name.StartsWith(Armed ? "sheathed" : "sword") && !s.Piece.Name.StartsWith(Hangs ? "palmup" : "palmdown");
            if (on != s.On) s.Skin.enabled = s.On = on;
            if (!on) continue;
            for (var i = 0; i < s.Weights.Length; i++)
            {
                var w = 100f * (s.Piece.Shapes[i] switch
                {
                    "wide" => ink, "bold" => 1.4f * fine, "pen" => 1.3f * fine * crease, "hat" => Hat ? 1f : 0f,
                    "peek" => peek, "blink" => Lids, "talk" => Mouth, "grip" => Grip, "fist" => Fist, "spread" => Palm, "slip" => Palm,
                    "wake" => rise, "crease" => crease, "speak" => Speak * rise, "drink" => Drink * rise, "shut" => Squint * crease, "leer" => Leer * rise, "brow" => Brow * rise, // no face, no expression
                    var side => lies ? Near(side, eye) : 0f,
                });
                if (MathF.Abs(w - s.Weights[i]) < 0.0005f) continue;
                s.Weights[i] = w;
                s.Skin.SetBlendShapeWeight(i, w);
            }
            if (_gone > 0f) { Eat(s.Piece); continue; }
            if (s.Piece.Points == null || (n & 1) != _turn) continue; // every other frame is enough for a shadow
            var uv = (System.Numerics.Vector2*)IntPtr.Add(s.Piece.Uv.Pointer, 4 * IntPtr.Size);
            var palm = s.Piece.Name.StartsWith("palm"); // there the second plane is the same skin with him in it
            var shaded = Hat && s.Piece.Shaded && !palm;
            var bias = palm ? -1.5f * over * (1f - rise) : s.Piece.Name.StartsWith("lining") ? -1.15f * (1f - Math.Max(_way, 0f)) : s.Piece.Name.Contains("body") || s.Piece.Name.StartsWith("cape") ? -1.5f * over : 0f; // under the closed cape it is dark; thrown open it burns
            fixed (Point* points = s.Piece.Points)
            fixed (V4* lights = _light)
                for (Point* p = points, end = points + s.Piece.Points.Length; p < end; p++)
                {
                    var L = lights[p->A];
                    if (p->Wb > 0f)
                    {
                        L = L * p->Wa + lights[p->B] * p->Wb;
                        if (p->Wc > 0f) L += lights[p->C] * p->Wc + lights[p->D] * p->Wd;
                    }
                    var t = V4.Dot(palm ? p->Form + (p->Cast - p->Form) * rise : p->Form, L) + bias;
                    if (palm) t = MathF.Max(t, -0.9f - 1.5f * rise); // bare skin has its light and its shade; the depths are his
                    if (shaded) t = MathF.Min(t, MathF.Max(V4.Dot(p->Cast, L), -0.9f));
                    uv[p->At].X = Math.Clamp(0.5f + 0.25f * t, 0.01f, 0.99f);
                }
            s.Piece.Mesh.uv = s.Piece.Uv;
        }
        _paint.SetColor("_UnlitColor", Tint * Air());
        _paint.SetColor("_EmissiveColor", Flash);
    }

    // His colours are paint, and no lamp falls on paint. What the light of a place does to everything else there is done to
    // them here: half of the colour of the moon or the sun as the game has it, and the warmth of a fire he passes.
    private static Light[] _near = Array.Empty<Light>();
    private static float _asked, _felt;
    private static Color _air = Color.white, _airTo = Color.white;

    private Color Air()
    {
        var t = Time.time;
        if (t > _asked || t < _asked - 9f)
        {
            _asked = t + 3f;
            _near = UnityEngine.Object.FindObjectsOfType<Light>().Where(x => x.isActiveAndEnabled && x.type != LightType.Directional && !x.name.StartsWith("Dhampir") && !x.name.StartsWith("Player") && (x.transform.position - _root.position).sqrMagnitude < 900f).ToArray();
        }
        if (t > _felt || t < _felt - 9f)
        {
            _felt = t + 0.2f;
            Lamp();
            static Color Hue(Color c) { var most = Mathf.Max(c.r, c.g, c.b, 0.01f); return new Color(c.r / most, c.g / most, c.b / most); }
            var to = Color.Lerp(Color.white, _sun == null ? Color.white : Hue(_sun.color), 0.55f);
            foreach (var l in _near)
            {
                if (l == null || !l.isActiveAndEnabled) continue;
                var near = Mathf.Clamp01(1.15f - Vector3.Distance(l.transform.position, _root.position + Vector3.up) / Mathf.Clamp(l.range, 3f, 9f));
                to = Color.Lerp(to, Hue(l.color) * 1.06f, 0.5f * near * near);
            }
            _airTo = to;
        }
        _air = Color.Lerp(_air, _airTo, 1f - Mathf.Exp(-2.5f * Time.deltaTime));
        return new Color(_air.r, _air.g, _air.b, 1f);
    }

    private float _gone;

    /// He is taken off the page: every point has its moment, early at the hem, late at the hat, and torn between.
    private void Fade()
    {
        _gone = Gone;
        if (_gone > 0f) return;
        foreach (var s in _shown) Whole(s.Piece);
    }

    private static unsafe void Whole(Piece p)
    {
        var uv = (System.Numerics.Vector2*)IntPtr.Add(p.Uv.Pointer, 4 * IntPtr.Size);
        for (var i = 0; i < p.Count; i++) uv[i].X = 0.9f;
        p.Mesh.uv = p.Uv;
        Cut(p, p.Triangles);
    }

    /// Its triangles lie in the order in which they go: fewer of them are drawn, nothing is built anew.
    private static void Cut(Piece p, int left) => p.Mesh.SetSubMesh(0, new SubMeshDescriptor(0, left * 3), MeshUpdateFlags.DontRecalculateBounds | MeshUpdateFlags.DontValidateIndices);

    private unsafe void Eat(Piece p)
    {
        var uv = (System.Numerics.Vector2*)IntPtr.Add(p.Uv.Pointer, 4 * IntPtr.Size);
        for (var i = 0; i < p.Count; i++)
        {
            var left = p.Ends[i] - _gone;
            if (left < 0.13f) uv[i].X = 0.05f;
        }
        p.Mesh.uv = p.Uv;
        Cut(p, p.Left[Math.Clamp((int)(_gone * (p.Left.Length - 1)), 0, p.Left.Length - 1)]);
    }

    /// How much of the drawing made for one side is seen from here.
    private static float Near(string key, V eye)
    {
        foreach (var (name, side, lo, at, hi) in Keys)
        {
            if (name != key) continue;
            var yaw = MathF.Atan2(-eye.X, eye.Z) * 57.29578f * side; // to his left is -x here
            var x = Math.Clamp(yaw < at ? (yaw - lo) / (at - lo) : (hi - yaw) / MathF.Max(hi - at, 0.001f), 0f, 1f);
            return x * x * (3f - 2f * x);
        }
        return 0f;
    }

    // ---- development

    /// drawn palm | line PX | tint r g b | flash r g b | sun x y z|off | hat on|off | cape WAY|off | wind W | without shadow light... | cost | shader NAME
    internal static string Run(string[] a)
    {
        float F(int i, float or) => a.Length > i ? DevConsole.F(a[i]) : or;
        switch (a[1])
        {
            case "line": Line = F(2, 1.6f); return "set";
            case "tint": Tint = new Color(F(2, 1f), F(3, 1f), F(4, 1f)); return "set";
            case "flash": foreach (var f in All) f.Flash = new Color(F(2, 0f), F(3, 0f), F(4, 0f)); return "set";
            case "gone": foreach (var f in All) f.Gone = F(2, 0f); return "set";
            case "speak": Puppet.Told = F(2, -1f); return "set";
            case "doze": (Puppet.Dozes, Puppet.Shown) = (F(2, -1f), F(3, 0.55f)); return "set"; // drawn doze <how loud, 0..1>|-1 [how far the hand is held out]: he sleeps in the palm. For a film
            case "clench": Puppet.Clenched = F(2, -1f); return "set"; // drawn clench <0..1>|-1: the left hand closes. For a film
            case "raise": (Puppet.Raised, Puppet.RaisedTo) = (F(2, 0f), F(3, 0.16f)); return "set"; // drawn raise <0..1>|2 [height, 0.16]: his hand is held up, open; 2: and drinks. For a film
            case "palm": return string.Join(" | ", All.Select(f => $"{(f.Hangs ? "hangs" : "stands")} wake {f.Wake:F2} speak {f.Speak:F2} drink {f.Drink:F2} squint {f.Squint:F2} leer {f.Leer:F2} brow {f.Brow:F2} open {f.Palm:F2}; shapes " + string.Join(" ", f._shown.Where(s => s.Piece.Name.StartsWith("palm")).SelectMany(s => s.Piece.Shapes.Select((n, i) => $"{n}={s.Weights[i]:F1}")).Distinct())));
            case "sun": Sun = a[2] == "off" ? null : new Vector3(F(2, 0f), F(3, 1f), F(4, 0f)); return "set";
            case "without": Without.Clear(); foreach (var w in a.Skip(2)) Without.Add(w); return "set";
            case "cape": HeldWay = a[2] == "off" ? null : F(2, 0f); return "set";
            case "wind": Wind = F(2, 1f); return "set";
            case "air": return string.Join(" | ", UnityEngine.Object.FindObjectsOfType<Light>().Where(x => x.isActiveAndEnabled && (x.type == LightType.Directional || Presence.At != default && Vector3.Distance(x.transform.position, Presence.At) < 9f)).Select(x => $"{x.name} {x.type} {x.color} {x.intensity:F1} K{(x.useColorTemperature ? x.colorTemperature : 0f):F0} dim {x.GetComponent<UnityEngine.Rendering.HighDefinition.HDAdditionalLightData>()?.lightDimmer:F2} at {x.transform.position} r{x.range:F1}")) + $" his {_air}";
            case "cost": return $"{All.Count} drawn, {Cost:F2} ms a frame for the drawing, {(All.Count == 0 ? 0 : All[0].Spent):F2} ms for cape and hair, light {Lamp()}";
            case "shader":
            {
                var name = string.Join(" ", a.Skip(2));
                var s = Shader.Find(name) ?? Resources.FindObjectsOfTypeAll<Shader>().FirstOrDefault(x => x.name == name);
                return s == null ? "none" : $"{s.name} queue={s.renderQueue} passes={s.passCount} words={string.Join(" ", s.keywordSpace.keywordNames)}: " + string.Join(" ", Enumerable.Range(0, s.GetPropertyCount()).Select(s.GetPropertyName));
            }
            default: return "unknown";
        }
    }
}
