using System;
using System.Collections.Generic;
using System.Linq;
using ProjectM.Hybrid;
using Unity.Entities;
using UnityEngine;

namespace Dhampir;

/// Development: numbers behind judgements about motion and size.
internal static class Measure
{
    private static readonly Dictionary<string, (long ticks, int n)> Spent = new();

    /// Time spent in a named part of the frame; read with the client command "cost".
    [System.Diagnostics.Conditional("BENCH")] internal static void Spend(string part, long since)
    {
        var (t, n) = Spent.GetValueOrDefault(part);
        Spent[part] = (t + System.Diagnostics.Stopwatch.GetTimestamp() - since, n + 1);
    }

    /// A player feels it when the mod holds a frame up; it is written down, so that it can be put where nobody waits for it.
    internal static long Hitch(string part, long since)
    {
        var ms = (Now - since) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
        if (ms > 60) Plugin.Logger.LogInfo($"DHAMPIR held up a {part} for {ms:F0} ms");
        return Now;
    }

    internal static long Now => System.Diagnostics.Stopwatch.GetTimestamp();

    internal static string Cost()
    {
        var text = string.Join(", ", Spent.OrderByDescending(x => x.Value.ticks).Select(x => $"{x.Key} {x.Value.ticks * 1000.0 / System.Diagnostics.Stopwatch.Frequency / x.Value.n:F2} ms x{x.Value.n}"));
        Spent.Clear();
        return $"frame {Time.smoothDeltaTime * 1000f:F1} ms: {text}";
    }

    private static readonly string[] Limbs = { "bone_03", "bone_05", "bone_07", "bone_10", "bone_17", "bone_20", "bone_54", "bone_56", "bone_60", "bone_62" };

    /// slip MOTION SPEED: walks an unseen copy at SPEED m/s. "slip" is how fast the planted foot slides over
    /// the ground; "jolt" is how abruptly the limbs change speed from one frame to the next.
    internal static string Slip(string motion, float speed)
    {
        const float dt = 1f / 60f;
        var p = ModelLibrary.Create(0);
        try
        {
            p.Root.transform.localScale = Vector3.one * ClientView.ModelScale;
            p.Root.transform.position = new Vector3(0f, -300f, 0f);
            if (motion.Contains("_Walk")) p.Bearing = MotionMap.Walking;
            else if (motion.Contains("_Run")) p.Bearing = MotionMap.Running;
            if (!p.Play(motion, true)) return "unknown motion";
            p.Step(dt);
            var pace = motion.StartsWith("motion_") || speed == 0f ? 0f : p.Pace(motion, p.Bearing);
            if (pace > 0.1f) p.Rate = Mathf.Clamp(speed / pace, 0.5f, 2.2f);
            var bones = p.Root.GetComponentsInChildren<Transform>(true).GroupBy(t => t.name).ToDictionary(g => g.Key, g => g.First());
            var soles = new[] { ("bone_57", 0.03f), ("bone_63", 0.03f) }.Select(f =>
            {
                var bind = ModelLibrary.Skin.Bones.First(b => b.Name == f.Item1).BindPose;
                var rest = (Vector3)bind.inverse.GetColumn(3);
                return (bones[f.Item1], bind.MultiplyPoint3x4(new Vector3(rest.x, 0f, rest.z + f.Item2)));
            }).ToArray();
            var was = new Vector3[2];
            var turn = Limbs.Select(b => bones[b].rotation).ToArray();
            var spin = new Vector3[Limbs.Length];
            var slips = new List<float>();
            var jolts = new List<float>();
            for (var i = 0; i < 240; i++)
            {
                p.Root.transform.position += Vector3.forward * (speed * dt);
                p.Step(dt);
                var now = soles.Select(s => s.Item1.TransformPoint(s.Item2)).ToArray();
                var low = now[0].y < now[1].y ? 0 : 1;
                var ground = p.Root.transform.position.y + 0.027f; // soles higher than this are in the air
                if (i > 0 && now[low].y < ground && was[low].y < ground) { var d = now[low] - was[low]; d.y = 0f; slips.Add(d.magnitude / dt); }
                was = now;
                for (var k = 0; k < Limbs.Length; k++)
                {
                    var q = bones[Limbs[k]].rotation;
                    (q * Quaternion.Inverse(turn[k])).ToAngleAxis(out var angle, out var axis);
                    if (angle > 180f) angle -= 360f;
                    var w = axis * (angle / dt);
                    if (i > 1) jolts.Add((w - spin[k]).magnitude);
                    spin[k] = w;
                    turn[k] = q;
                }
            }
            if (slips.Count == 0) slips.Add(-1f);
            slips.Sort();
            jolts.Sort();
            return $"{motion} at {speed} m/s: slip mean {slips.Average():F2} m/s, median {slips[slips.Count / 2]:F2}; jolt mean {jolts.Average():F0} deg/s, worst 1% {jolts[jolts.Count * 99 / 100]:F0}; rate {p.Rate:F2}, planted {slips.Count * 100 / 239}%";
        }
        finally { UnityEngine.Object.Destroy(p.Root); }
    }

    /// reach FIRST COUNT: which of the loaded human clips bring the sword hand to the hilt on his back.
    internal static string Reach(int first, int count)
    {
        var d = Dancer.Shared;
        var solver = new Retarget(ModelLibrary.Skin, d);
        var names = Resources.FindObjectsOfTypeAll<AnimationClip>().Where(c => c.isHumanMotion && c.length is > 0.3f and < 5f && !c.name.Contains("Mounted") && !c.name.Contains("Furniture")).Select(c => c.name).Distinct().OrderBy(n => n).ToArray();
        var r = new Quaternion[ModelLibrary.Skin.Bones.Count];
        var p = new Vector3[r.Length];
        var lines = new List<string>();
        foreach (var name in names.Skip(first).Take(count))
        {
            var best = new[] { 9f, 9f };
            var at = new float[2];
            for (var i = 0; i <= 9; i++)
            {
                d.Pose(name, i / 9f * d.Length(name));
                for (var m = 0; m < 2; m++)
                {
                    solver.Mirror = m == 1;
                    var x = solver.HandToHilt(r, p);
                    if (x < best[m]) { best[m] = x; at[m] = i / 9f; }
                }
            }
            for (var m = 0; m < 2; m++)
                if (best[m] < 0.30f) lines.Add($"{best[m]:F3} at {at[m]:F2} of {d.Length(name):F2}s {name}{(m == 1 ? "~" : "")}");
        }
        System.IO.File.AppendAllLines(System.IO.Path.Combine(BepInEx.Paths.BepInExRootPath, "dhampir", "reach.txt"), lines);
        return $"{names.Length} clips, {lines.Count} near in this part";
    }

    /// Height of every character drawn at the moment: the head joint, and the top of the drawn body.
    internal static string Heights(World world)
    {
        var lines = new List<string>();
        foreach (var kv in world.GetExistingSystemManaged<HybridModelSystem>()._EntityToGameObject)
        {
            if (kv.Value == null) continue;
            var root = kv.Value.transform;
            var head = kv.Value.GetComponentsInChildren<Transform>(true).FirstOrDefault(t => t.name == "Head_JNT");
            if (head == null) continue;
            var hips = kv.Value.GetComponentsInChildren<Transform>(true).FirstOrDefault(t => t.name == "Pelvis_JNT");
            lines.Add($"{root.name.Replace("(Clone)", "")} head={head.position.y - root.position.y:F2} hips={(hips == null ? 0f : hips.position.y - root.position.y):F2} scale={head.lossyScale.y:F2}");
        }
        return string.Join("\n  ", lines.OrderBy(x => x).Distinct());
    }
}

/// Development: watch <guid> <seconds>: writes down how one of the game's own characters moves, in the same lines as "stage walk",
/// so that tools/run/walk.py can read a boss of the game beside him.
internal static class Watched
{
    private static readonly string[] Joints = { "Right_Ankle_JNT", "Right_Ball_JNT", "Left_Ankle_JNT", "Left_Ball_JNT", "Pelvis_JNT", "Chest_JNT", "Head_JNT", "Right_Shoulder_JNT", "Right_Wrist_JNT", "Left_Shoulder_JNT", "Left_Wrist_JNT" };
    private static Transform[] _joints;
    private static Quaternion[] _first;
    private static Transform _root;
    private static System.IO.StreamWriter _file;
    private static float _until, _began, _gone;
    private static Vector3 _was;

    internal static string Begin(World world, int guid, float seconds)
    {
        End();
        var em = world.EntityManager;
        var own = Stage.PlayerModel(world);
        foreach (var kv in world.GetExistingSystemManaged<HybridModelSystem>()._EntityToGameObject)
        {
            if (kv.Value == null || !em.Exists(kv.Key) || !em.HasComponent<Stunlock.Core.PrefabGUID>(kv.Key) || em.GetComponentData<Stunlock.Core.PrefabGUID>(kv.Key).GuidHash != guid) continue;
            var all = kv.Value.GetComponentsInChildren<Transform>(true);
            _joints = Joints.Select(j => all.FirstOrDefault(t => t.name == j)).ToArray();
            if (_joints.Any(j => j == null)) return "lacks " + string.Join(" ", Joints.Where((_, i) => _joints[i] == null));
            _root = kv.Value.transform;
            _first = null;
            (_began, _until, _gone, _was) = (Time.time, Time.time + seconds, 0f, _root.position);
            _file = new System.IO.StreamWriter(System.IO.Path.Combine(BepInEx.Paths.BepInExRootPath, "dhampir", $"watch{guid}.txt"));
            return $"{_root.name}, {(_root.position - own.transform.position).magnitude:F0} m away, scale {_joints[6].lossyScale.y:F2}, head {_joints[6].position.y - _root.position.y:F2}";
        }
        return "not in view";
    }

    [System.Diagnostics.Conditional("BENCH")] internal static void Tick()
    {
        if (_file == null) return;
        if (_root == null || Time.time > _until) { End(); return; }
        var way = _root.position - _was;
        way.y = 0f;
        _was = _root.position;
        _gone += way.magnitude;
        var turn = Quaternion.Inverse(_root.rotation);
        _first ??= _joints.Select(j => Quaternion.Inverse(turn * j.rotation)).ToArray();
        var v = way.magnitude / Mathf.Max(Time.deltaTime, 0.0001f);
        var at = _joints.Select((j, i) =>
        {
            var p = turn * (j.position - _root.position);
            var e = (turn * j.rotation * _first[i]).eulerAngles;
            return FormattableString.Invariant($"{p.x:F4} {p.y:F4} {_gone + p.z:F4} {e.x:F2} {e.y:F2} {e.z:F2}");
        });
        _file.WriteLine(FormattableString.Invariant($"{4f + Time.time - _began:F4} 0 {_root.name.Replace("(Clone)", "").Replace(" ", "")} {Time.deltaTime:F4} 0 {v:F3} 0 0 {_gone:F4} {_root.eulerAngles.y:F2} | ") + string.Join(" | ", at) + " | ");
    }

    private static void End()
    {
        _file?.Dispose();
        _file = null;
    }
}

/// Development: how a body carries itself over one stride, in the terms gait is studied in. The same reading of the game's own
/// skeleton and of his shows what gets lost on the way from one to the other.
internal static class Carriage
{
    private readonly struct Pose
    {
        internal readonly Quaternion Pelvis, Chest, Head;
        internal readonly Vector3 Hips;
        internal readonly Vector3[] Joints; // right: hip knee ankle shoulder elbow wrist, then left
        internal Pose(Quaternion pelvis, Quaternion chest, Quaternion head, Vector3 hips, Vector3[] joints) { Pelvis = pelvis; Chest = chest; Head = head; Hips = hips; Joints = joints; }
    }

    private static readonly string[] Theirs = new[] { "Right", "Left" }.SelectMany(s => new[] { "Hip", "Knee", "Ankle", "Shoulder", "Elbow", "Wrist" }.Select(j => $"{s}_{j}_JNT")).ToArray();
    private static readonly string[] Ours = { "bone_54", "bone_56", "bone_57", "bone_08", "bone_10", "bone_11", "bone_60", "bone_62", "bone_63", "bone_18", "bone_20", "bone_22" };

    /// gait CLIP [bearing: upright calm]: one stride of a clip, on the game's skeleton and on his.
    internal static string Read(string clip, float upright, float calm)
    {
        var d = Dancer.Shared;
        if (d == null || !d.Has(clip)) return "unknown clip";
        const int n = 60;
        var length = d.Length(clip);
        var chest = d.Bind.ContainsKey("Ribcage_JNT") ? "Ribcage_JNT" : "Chest_JNT";
        Quaternion Turned(string b) => d.Bones[b].rotation * Quaternion.Inverse(d.Bind[b].r);
        var source = new Pose[n];
        var his = new Pose[n];
        var solver = new Retarget(ModelLibrary.Skin, d);
        var bones = ModelLibrary.Skin.Bones;
        var r = new Quaternion[bones.Count];
        var p = new Vector3[bones.Count];
        var at = bones.Select((b, i) => (b.Name, i)).ToDictionary(x => x.Name, x => x.i);
        for (var i = 0; i < n; i++)
        {
            d.Pose(clip, length * i / n);
            source[i] = new Pose(Turned("Pelvis_JNT"), Turned(chest), Turned("Head_JNT"), d.Bones["Pelvis_JNT"].position, Theirs.Select(b => d.Bones[b].position).ToArray());
            solver.Solve(r, p, new Bearing(upright, calm));
            var world = new (Vector3 p, Quaternion r)[bones.Count];
            for (var b = 0; b < bones.Count; b++)
            {
                var up = bones[b].Parent;
                world[b] = up < 0 ? (p[b], r[b]) : (world[up].p + world[up].r * p[b], world[up].r * r[b]);
            }
            Quaternion Of(string name) { var m = bones[at[name]].BindPose.inverse; return world[at[name]].r * Quaternion.Inverse(Quaternion.LookRotation(m.GetColumn(2), m.GetColumn(1))); }
            his[i] = new Pose(Of("bone_01"), Of("bone_03"), Of("bone_05"), world[at["bone_01"]].p, Ours.Select(b => world[at[b]].p).ToArray());
        }
        return $"{clip} {length:F2}s\n   theirs {Tell(source)}\n   his    {Tell(his)}";
    }

    private static float Signed(float a) => a > 180f ? a - 360f : a;

    private static string Tell(Pose[] s)
    {
        // Lean to the front, list to the side and turn, each as a mean and as how much it moves from end to end.
        string Swing(IEnumerable<float> of) { var a = of.ToArray(); return $"{a.Average():F0}±{(a.Max() - a.Min()) / 2f:F1}"; }
        (float lean, float list, float turn) Split(Quaternion q)
        {
            var ahead = q * Vector3.forward;
            var side = q * Vector3.right;
            var up = q * Vector3.up;
            return (Mathf.Atan2(up.z, up.y) * Mathf.Rad2Deg, Mathf.Asin(Mathf.Clamp(side.y, -1f, 1f)) * Mathf.Rad2Deg, Signed(Mathf.Atan2(ahead.x, ahead.z) * Mathf.Rad2Deg));
        }
        string Trunk(string name, Func<Pose, Quaternion> of) { var t = s.Select(x => Split(of(x))).ToArray(); return $"{name} lean {Swing(t.Select(x => x.lean))} list {Swing(t.Select(x => x.list))} turn {Swing(t.Select(x => x.turn))}"; }
        float Ahead(Vector3 from, Vector3 to) { var v = to - from; return Mathf.Atan2(v.z, -v.y) * Mathf.Rad2Deg; }
        string Limb(string name, int root) => $"{name} {Swing(s.Select(x => Ahead(x.Joints[root], x.Joints[root + 1])))}/{Swing(s.Select(x => Ahead(x.Joints[root + 6], x.Joints[root + 7])))} bend {Swing(s.Select(x => Vector3.Angle(x.Joints[root + 1] - x.Joints[root], x.Joints[root + 2] - x.Joints[root + 1])))}";
        var leg = (s[0].Joints[0] - s[0].Joints[1]).magnitude + (s[0].Joints[1] - s[0].Joints[2]).magnitude;
        var twist = s.Select(x => Signed(Split(x.Chest).turn - Split(x.Pelvis).turn));
        var out_ = s.Select(x => (x.Joints[4] - x.Joints[3]).x / (x.Joints[4] - x.Joints[3]).magnitude * 57.3f); // how far the right upper arm stands off his side
        return $"{Trunk("pelvis", x => x.Pelvis)}; {Trunk("chest", x => x.Chest)}; {Trunk("head", x => x.Head)}; twist {Swing(twist)}; {Limb("arm", 3)} off {Swing(out_)}; {Limb("thigh", 0)}; " +
               $"hips up {(s.Max(x => x.Hips.y) - s.Min(x => x.Hips.y)) / leg * 100f:F1}% side {(s.Max(x => x.Hips.x) - s.Min(x => x.Hips.x)) / leg * 100f:F1}% of leg {leg:F2}";
    }

    /// clips WORD...: every loaded human clip whose name holds all the words.
    internal static string Clips(IEnumerable<string> words)
    {
        var names = Resources.FindObjectsOfTypeAll<AnimationClip>().Where(c => words.All(w => c.name.Contains(w, StringComparison.OrdinalIgnoreCase))).Select(c => $"{c.name} {c.length:F2}{(c.isHumanMotion ? "" : " (not human)")}").Distinct().OrderBy(x => x).ToArray();
        return $"{names.Length}: {string.Join(", ", names.Take(160))}";
    }
}
