using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using UnityEngine;

namespace Dhampir;

/// Minimal glTF 2.0 binary reader: skinned meshes, bone hierarchy, TRS animations, embedded image.
/// Any rigged .glb with one skin can be dropped in; nothing here is specific to one character.
/// glTF is right handed, Unity left handed: X is mirrored.
internal sealed class Glb
{
    internal sealed class Part
    {
        internal string Name;
        internal Vector3[] Positions, Normals;
        internal Vector2[] Uv;
        internal BoneWeight[] Weights;
        internal int[] Triangles;
    }

    internal sealed class Bone
    {
        internal string Name;
        internal int Parent = -1;
        internal Vector3 Position;
        internal Quaternion Rotation = Quaternion.identity;
        internal Vector3 Scale = Vector3.one;
        internal Matrix4x4 BindPose;
    }

    internal sealed class Track
    {
        internal float[] Times;
        internal Vector3[] Positions;
        internal Quaternion[] Rotations;
    }

    internal sealed class Clip
    {
        internal string Name;
        internal float Length;
        internal readonly Dictionary<string, Track> Positions = new(), Rotations = new();
    }

    internal readonly List<Part> Parts = new();
    internal readonly List<Bone> Bones = new();
    internal readonly List<Clip> Clips = new();
    internal byte[] Image;

    private readonly JsonElement _root;
    private readonly byte[] _bin;

    internal Glb(string path)
    {
        var data = File.ReadAllBytes(path);
        if (BitConverter.ToUInt32(data, 0) != 0x46546C67) throw new InvalidDataException($"{path} is not a .glb file");
        var json = BitConverter.ToInt32(data, 12);
        _root = JsonDocument.Parse(data.AsMemory(20, json)).RootElement;
        _bin = data.AsSpan(28 + json, BitConverter.ToInt32(data, 20 + json)).ToArray();
        ReadBones();
        ReadParts();
        ReadClips();
        if (_root.TryGetProperty("images", out var images) && images.GetArrayLength() > 0 && images[0].TryGetProperty("bufferView", out var view))
            Image = View(view.GetInt32()).ToArray();
    }

    private Span<byte> View(int index)
    {
        var v = _root.GetProperty("bufferViews")[index];
        return _bin.AsSpan(Int(v, "byteOffset", 0), Int(v, "byteLength", 0));
    }

    private static int Int(JsonElement e, string name, int fallback) => e.TryGetProperty(name, out var p) ? p.GetInt32() : fallback;

    /// Reads an accessor as rows of floats, whatever its storage type.
    private float[][] Rows(int index)
    {
        var a = _root.GetProperty("accessors")[index];
        var width = a.GetProperty("type").GetString() switch { "SCALAR" => 1, "VEC2" => 2, "VEC3" => 3, "VEC4" => 4, "MAT4" => 16, var t => throw new InvalidDataException(t) };
        var type = a.GetProperty("componentType").GetInt32();
        var size = type switch { 5120 or 5121 => 1, 5122 or 5123 => 2, _ => 4 };
        var unit = a.TryGetProperty("normalized", out var n) && n.GetBoolean() ? type switch { 5121 => 255f, 5123 => 65535f, _ => 1f } : 1f;
        var view = _root.GetProperty("bufferViews")[a.GetProperty("bufferView").GetInt32()];
        var stride = Int(view, "byteStride", width * size);
        var start = Int(view, "byteOffset", 0) + Int(a, "byteOffset", 0);
        var rows = new float[a.GetProperty("count").GetInt32()][];
        for (var i = 0; i < rows.Length; i++)
        {
            var row = rows[i] = new float[width];
            for (var k = 0; k < width; k++)
            {
                var o = start + i * stride + k * size;
                row[k] = type switch
                {
                    5121 => _bin[o] / unit,
                    5123 => BitConverter.ToUInt16(_bin, o) / unit,
                    5125 => BitConverter.ToUInt32(_bin, o),
                    5126 => BitConverter.ToSingle(_bin, o),
                    _ => throw new InvalidDataException($"component type {type}")
                };
            }
        }
        return rows;
    }

    private static Vector3 Pos(float[] v) => new(-v[0], v[1], v[2]);
    private static Quaternion Rot(float[] q) => new(q[0], -q[1], -q[2], q[3]);

    private void ReadBones()
    {
        var nodes = _root.GetProperty("nodes");
        var skin = _root.GetProperty("skins")[0];
        var joints = skin.GetProperty("joints").EnumerateArray().Select(j => j.GetInt32()).ToArray();
        var binds = Rows(skin.GetProperty("inverseBindMatrices").GetInt32());
        for (var i = 0; i < joints.Length; i++)
        {
            var n = nodes[joints[i]];
            var b = new Bone { Name = n.GetProperty("name").GetString() };
            if (n.TryGetProperty("translation", out var t)) b.Position = Pos(Floats(t));
            if (n.TryGetProperty("rotation", out var r)) b.Rotation = Rot(Floats(r));
            if (n.TryGetProperty("scale", out var s)) { var f = Floats(s); b.Scale = new Vector3(f[0], f[1], f[2]); }
            for (var c = 0; c < 4; c++)
                for (var w = 0; w < 4; w++)
                    b.BindPose[w, c] = binds[i][c * 4 + w] * ((w == 0) != (c == 0) ? -1f : 1f);
            Bones.Add(b);
        }
        for (var i = 0; i < joints.Length; i++)
            if (nodes[joints[i]].TryGetProperty("children", out var kids))
                foreach (var k in kids.EnumerateArray())
                {
                    var at = Array.IndexOf(joints, k.GetInt32());
                    if (at >= 0) Bones[at].Parent = i;
                }
    }

    private static float[] Floats(JsonElement e) => e.EnumerateArray().Select(x => x.GetSingle()).ToArray();

    private void ReadParts()
    {
        foreach (var mesh in _root.GetProperty("meshes").EnumerateArray())
            foreach (var prim in mesh.GetProperty("primitives").EnumerateArray())
            {
                var at = prim.GetProperty("attributes");
                if (!at.TryGetProperty("JOINTS_0", out var joints)) continue;
                var j = Rows(joints.GetInt32());
                var w = Rows(at.GetProperty("WEIGHTS_0").GetInt32());
                var tri = Rows(prim.GetProperty("indices").GetInt32()).Select(r => (int)r[0]).ToArray();
                for (var i = 0; i < tri.Length; i += 3) (tri[i + 1], tri[i + 2]) = (tri[i + 2], tri[i + 1]);
                Parts.Add(new Part
                {
                    Name = mesh.TryGetProperty("name", out var n) ? n.GetString().Split('.')[0] : $"part_{Parts.Count}",
                    Positions = Rows(at.GetProperty("POSITION").GetInt32()).Select(Pos).ToArray(),
                    Normals = Rows(at.GetProperty("NORMAL").GetInt32()).Select(Pos).ToArray(),
                    Uv = Rows(at.GetProperty("TEXCOORD_0").GetInt32()).Select(r => new Vector2(r[0], 1f - r[1])).ToArray(),
                    Weights = j.Select((r, i) => new BoneWeight
                    {
                        boneIndex0 = (int)r[0], boneIndex1 = (int)r[1], boneIndex2 = (int)r[2], boneIndex3 = (int)r[3],
                        weight0 = w[i][0], weight1 = w[i][1], weight2 = w[i][2], weight3 = w[i][3]
                    }).ToArray(),
                    Triangles = tri
                });
            }
    }

    private void ReadClips()
    {
        if (!_root.TryGetProperty("animations", out var animations)) return;
        var nodes = _root.GetProperty("nodes");
        foreach (var a in animations.EnumerateArray())
        {
            var clip = new Clip { Name = a.GetProperty("name").GetString() };
            var samplers = a.GetProperty("samplers");
            foreach (var c in a.GetProperty("channels").EnumerateArray())
            {
                var target = c.GetProperty("target");
                var bone = nodes[target.GetProperty("node").GetInt32()].GetProperty("name").GetString();
                var s = samplers[c.GetProperty("sampler").GetInt32()];
                var times = Rows(s.GetProperty("input").GetInt32()).Select(r => r[0]).ToArray();
                var rows = Rows(s.GetProperty("output").GetInt32());
                clip.Length = Math.Max(clip.Length, times[^1]);
                switch (target.GetProperty("path").GetString())
                {
                    case "translation": clip.Positions[bone] = new Track { Times = times, Positions = rows.Select(Pos).ToArray() }; break;
                    case "rotation": clip.Rotations[bone] = new Track { Times = times, Rotations = rows.Select(Rot).ToArray() }; break;
                }
            }
            Clips.Add(clip);
        }
    }
}
