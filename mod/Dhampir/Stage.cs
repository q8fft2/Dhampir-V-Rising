using System;
using System.Collections.Generic;
using System.Linq;
using ProjectM.Hybrid;
using ProjectM.Network;
using Unity.Entities;
using UnityEngine;

namespace Dhampir;

/// Development: still copies of the model in the open world, seen from four sides, with no unit and no
/// fight, so shape and material can be judged calmly under the game's own light.
internal static class Stage
{
    private static readonly List<Puppet> Copies = new();
    private static readonly List<float> At = new();
    private static Vector3 _off = new(0f, 0f, 2.2f);

    /// stage on [motion] [0-1] [sheathed]        one pose from four sides
    /// stage poses YAW motion:0-1 motion:0-1 ... several poses side by side, 180 faces the camera; "stand" is his own way of standing
    /// stage bare YAW ...                         the same, the sword on his back
    /// stage off
    /// stage save NAME                           what stands there now, as it is seen from where the camera is, to files: points, paints and triangles, for tools/model/portrait.py
    internal static string Run(World world, string[] a)
    {
        if (a[1] == "at") { _off = new Vector3(DevConsole.F(a[2]), 0f, DevConsole.F(a[3])); return "set"; } // stage at X Z: how far from the player the next ones stand
        if (a[1] == "save") return Save(a[2]);
        Clear();
        if (a[1] == "off") return "cleared";
        _circle = a[1] == "circle";
        if (a[1] is "walk" or "circle") return Rehearse(world, a.Length > 2 ? a[2] : "both", a.Length > 3 ? DevConsole.F(a[3]) : 1.5f, a.Length > 4 && a[4] == "file");
        var bare = a.Length > 4 && a[4] == "sheathed";
        var shown = new List<(string motion, float at, float yaw)>();
        if (a[1] is "poses" or "bare")
        {
            bare = a[1] == "bare";
            foreach (var x in a.Skip(3)) { var k = x.Split(':'); shown.Add((k[0], k.Length > 1 ? DevConsole.F(k[1]) : 0f, DevConsole.F(a[2]))); }
        }
        else
            for (var i = 0; i < 4; i++) shown.Add((a.Length > 2 ? a[2] : "motion_00", a.Length > 3 ? DevConsole.F(a[3]) : 0f, 180f + i * 90f));
        var host = PlayerModel(world);
        if (host == null) return "the player has no model yet";
        var (like, body) = Cloth(host);
        var unknown = new List<string>();
        for (var i = 0; i < shown.Count; i++)
        {
            var (motion, at, yaw) = shown[i];
            var p = Copy(host, like, body);
            p.Root.transform.position = host.transform.position + new Vector3((i - (shown.Count - 1) / 2f) * 1.9f, 0f, 0f) + _off;
            p.Root.transform.rotation = Quaternion.Euler(0f, yaw, 0f);
            p.Drawn = bare ? 0f : 1f;
            p.Bearing = motion.Contains("_Walk") ? MotionMap.Walking : motion.Contains("_Run") ? MotionMap.Running : motion.EndsWith("Idle") ? MotionMap.Standing : new Bearing(0.25f);
            if (motion == "stand") at = -1f - yaw; // his own way of standing: Stride
            else if (!p.Play(motion, false)) unknown.Add(motion);
            else p.Seek(at);
            if (at >= 0f) p.Step(0f);
            Copies.Add(p);
            At.Add(at);
        }
        return $"{shown.Count} poses{(unknown.Count > 0 ? ", unknown: " + string.Join(" ", unknown) : "")}";
    }

    private static string Save(string name)
    {
        var said = "";
        for (var i = 0; i < Copies.Count; i++)
        {
            var root = Copies[i].Root.transform;
            var file = System.IO.Path.Combine(BepInEx.Paths.BepInExRootPath, "dhampir", $"{name}_{i}.bin");
            using var w = new System.IO.BinaryWriter(System.IO.File.Create(file));
            var eye = root.InverseTransformPoint(Camera.main.transform.position);
            foreach (var v in new[] { eye.x, eye.y, eye.z }) w.Write(v);
            var n = 0;
            foreach (var r in root.GetComponentsInChildren<SkinnedMeshRenderer>())
            {
                if (!r.enabled || r.sharedMesh == null) continue;
                var m = new Mesh();
                r.BakeMesh(m, true);
                var (points, paints, tris) = (m.vertices, m.uv, m.triangles);
                UnityEngine.Object.Destroy(m);
                if (paints.Length != points.Length) continue;
                w.Write(r.name); w.Write(points.Length); w.Write(tris.Length);
                var to = root.worldToLocalMatrix * r.transform.localToWorldMatrix;
                foreach (var q in points) { var at = to.MultiplyPoint3x4(q); w.Write(at.x); w.Write(at.y); w.Write(at.z); }
                foreach (var q in paints) { w.Write(q.x); w.Write(q.y); }
                foreach (var q in tris) w.Write(q);
                n++;
            }
            said += $"{file}: {n} pieces, the eye at {eye}; ";
        }
        return said.Length == 0 ? "nobody stands there" : said;
    }

    /// The player's own body supplies the character shader and light layers.
    private static (Material, SkinnedMeshRenderer) Cloth(GameObject host)
    {
        var body = host.GetComponentsInChildren<SkinnedMeshRenderer>(true).FirstOrDefault(r => r.sharedMaterial != null && r.sharedMaterial.shader.name.EndsWith("MasterLit"));
        return (body != null ? body.sharedMaterial : Resources.FindObjectsOfTypeAll<Material>().First(m => m.shader.name.EndsWith("MasterLit") && m.HasProperty("_MaskMap")), body);
    }

    private static Puppet Copy(GameObject host, Material like, SkinnedMeshRenderer body)
    {
        var p = ModelLibrary.Create(host.layer, like);
        p.Root.transform.localScale = Vector3.one * ClientView.ModelScale;
        foreach (var part in p.Parts.Values)
        {
            var r = part.GetComponent<Renderer>();
            r.renderingLayerMask = body != null ? body.renderingLayerMask : 8193u;
            foreach (var n in new[] { "_DitherAlpha", "_HideableVisibility" }) r.sharedMaterial.SetFloat(n, 1f);
        }
        return p;
    }

    // ---- walking copies: the same way, at the same time, once as he used to walk and once as he does ----
    private static float _began, _speed, _facing;
    private static Vector3 _start, _way, _apart;
    private static bool _old, _new, _circle, _running;

    // seconds, speed (share of the asked one), and where the unit is turned at the end of the part
    private static readonly (float t, float v, float yaw)[] Course = { (2.5f, 0f, 0f), (6f, 1f, 0f), (1.4f, 1f, 90f), (2.5f, 1f, 90f), (3.5f, 0f, 90f), (0.35f, 0f, 215f), (3.5f, 0f, 215f), (0.25f, 0f, 180f), (4f, 1f, 180f), (3f, 0f, 180f), (0.3f, 0f, 270f), (4.5f, 1f, 270f), (4f, 0f, 270f) };

    /// stage circle [both|old|new] [m/s] [file]: goes round an enemy, sword drawn, one way and the other, steps back, closes in at a run.
    /// stage walk [both|old|new] [m/s] [file]: stands, walks, takes a bend, stops, turns on the spot and goes again.
    private static string Rehearse(World world, string which, float speed, bool file)
    {
        var host = PlayerModel(world);
        if (host == null) return "the player has no model yet";
        var (like, body) = Cloth(host);
        _apart = file ? Vector3.back * 2.6f : Vector3.right * 2.4f; // one behind the other, to be seen from the side
        (_old, _new, _speed) = (which != "new", which != "old", speed);
        _start = host.transform.position + new Vector3(2.2f, 0f, 1f);
        for (var i = 0; i < (which == "both" ? 2 : 1); i++) { var p = Copy(host, like, body); p.Drawn = _circle ? 1f : 0f; Copies.Add(p); }
        (_began, _way, _facing) = (Time.time, Vector3.zero, 0f);
        return $"walking for {Course.Sum(c => c.t):F0} s";
    }

    private static void Walk(float dt)
    {
        var t = Time.time - _began;
        var t0 = t;
        var (v, yaw, from) = (0f, 0f, 0f);
        foreach (var part in Course)
        {
            (v, yaw) = (part.v * _speed, Mathf.LerpAngle(from, part.yaw, t / part.t));
            if (t < part.t) break;
            t -= part.t;
            from = part.yaw;
            v = 0f;
        }
        var velocity = Quaternion.Euler(0f, yaw, 0f) * Vector3.forward * v;
        _way += velocity * dt;
        for (var i = 0; i < Copies.Count; i++)
        {
            var p = Copies[i];
            if (!p.Alive) continue;
            var root = p.Root.transform;
            root.position = _start + _way + _apart * i;
            if (_circle) root.position = Round(t0, out velocity, out yaw) + _apart * i;
            if (_old && i == 0) Before(p, velocity, yaw);
            else ClientView.Go(p, ref _running, velocity, root.position, yaw, _circle ? 1f : 0f, dt);
            if (_running && kindNew(i)) root.rotation = Quaternion.Euler(0f, yaw, 0f);
            p.Step(dt);
            Note(i, p, velocity, dt);
        }
    }

    // Each shown frame of the walking copies, for tools/run/walk.py: time, copy, frame time, root, both ankles and boots, hips, head, hands
    private static readonly (int bone, float z)[] Soles = { (57, -0.057f), (57, 0.079f), (63, -0.057f), (63, 0.079f) }; // heel and ball, right and left
    private static System.IO.StreamWriter _notes;
    private static void Note(int copy, Puppet p, Vector3 v, float dt)
    {
        _notes ??= new System.IO.StreamWriter(System.IO.Path.Combine(BepInEx.Paths.BepInExRootPath, "dhampir", "walk.txt"));
        string At(string bone) { var b = p.Bone(bone); var (a, e) = (b.position, b.eulerAngles); return FormattableString.Invariant($"{a.x:F4} {a.y:F4} {a.z:F4} {e.x:F2} {e.y:F2} {e.z:F2}"); }
        var root = p.Root.transform;
        var kind = _old && copy == 0 ? "old" : "new";
        _notes.WriteLine(FormattableString.Invariant($"{Time.time - _began:F4} {copy} {kind} {dt:F4} {v.x:F3} {v.z:F3} {root.position.x:F4} {root.position.y:F4} {root.position.z:F4} {root.eulerAngles.y:F2} | ") + string.Join(" | ", new[] { "bone_57", "bone_58", "bone_63", "bone_64", "bone_01", "bone_03", "bone_05", "bone_08", "bone_11", "bone_18", "bone_22" }.Select(At)) + " | " + string.Join(" ", Soles.Select(o => { var bind = ModelLibrary.Skin.Bones[o.bone].BindPose; var rest = (Vector3)bind.inverse.GetColumn(3); var q = p.Bone($"bone_{o.bone}").TransformPoint(bind.MultiplyPoint3x4(new Vector3(rest.x, 0f, rest.z + o.z))); return FormattableString.Invariant($"{q.x:F4} {q.y:F4} {q.z:F4}"); })) + " | " + (kind == "old" ? "" : p.Gait.Report()));
    }

    private static float _way0, _dist;
    private static bool kindNew(int i) => !(_old && i == 0);

    // seconds, speed round the enemy, speed towards them
    private static readonly (float t, float round, float near)[] Fight = { (1.5f, 0f, 0f), (4f, 1f, 0f), (4f, -1f, 0f), (0.8f, 0f, 0f), (1.2f, 0f, -0.8f), (1f, 0f, 0f), (3f, 0.5f, 0f), (0.8f, 0f, 1.25f), (3f, 0f, 0f) };
    private static float _asked = -1f;

    private static Vector3 Round(float t, out Vector3 velocity, out float yaw)
    {
        const float radius = 4.5f;
        if (t < 0.05f) { _way0 = 0f; _dist = radius; _asked = t; }
        var dt = Mathf.Clamp(t - _asked, 0f, 0.34f);
        _asked = t;
        var (round, near) = (0f, 0f);
        foreach (var part in Fight) { (round, near) = (part.round * _speed, part.near * _speed); if (t < part.t) break; t -= part.t; round = near = 0f; }
        _dist -= near * dt;
        _way0 += round / _dist * dt;
        var from = Quaternion.Euler(0f, _way0 * Mathf.Rad2Deg, 0f) * Vector3.back;
        yaw = _way0 * Mathf.Rad2Deg;
        velocity = Quaternion.Euler(0f, yaw, 0f) * new Vector3(-round, 0f, near);
        return _start + new Vector3(0f, 0f, 8f) + from * _dist;
    }

    /// His walk until 2026-12-26, kept only to be compared with.
    private static void Before(Puppet p, Vector3 velocity, float yaw)
    {
        p.Lively = false;
        p.Root.transform.rotation = Quaternion.Euler(0f, yaw, 0f);
        if (velocity.magnitude < 0.35f) { p.Bearing = MotionMap.Standing; p.Rate = 0.6f; p.Play("Unarmed_Idle", true, 0.35f); return; }
        var run = velocity.magnitude > 4f;
        p.Bearing = run ? new Bearing(0.35f, 0.25f, 1f) : MotionMap.Walking;
        var clip = MotionMap.Gait(Quaternion.Euler(0f, -yaw, 0f) * velocity, run);
        p.Play(clip, true, 0.25f, inStep: true);
        p.Rate = Mathf.Clamp(velocity.magnitude / Mathf.Max(p.Pace(clip, p.Bearing), 0.1f), 0.5f, 2.2f);
    }

    /// Keeps the body still while the cape goes on moving.
    [System.Diagnostics.Conditional("BENCH")] internal static void Tick()
    {
        if (At.Count == 0) { if (Copies.Count > 0) Walk(Time.deltaTime); return; }
        for (var i = 0; i < Copies.Count; i++)
        {
            if (!Copies[i].Alive) continue;
            if (At[i] < 0f) Copies[i].Walk(Copies[i].Root.transform.position - Copies[i].Lag, -1f - At[i], Copies[i].Drawn, Time.deltaTime);
            else Copies[i].Seek(At[i]);
            Copies[i].Step(Time.deltaTime);
        }
    }

    internal static bool Even => At.Count > 0 && Copies.Count % 2 == 0;
    internal static bool Walking => At.Count == 0 && Copies.Count > 0;
    internal static Vector3 Beside => Copies.Count > 1 ? _apart / 2f : Vector3.zero;
    internal static Transform Middle => Copies.Count > 0 && Copies[0].Alive ? Copies[(Copies.Count - 1) / 2].Root.transform : null;

    internal static void Clear()
    {
        foreach (var p in Copies)
            if (p.Alive) UnityEngine.Object.Destroy(p.Root);
        Copies.Clear();
        _notes?.Dispose();
        _notes = null;
        At.Clear();
    }

    internal static GameObject PlayerModel(World world)
    {
        var em = world.EntityManager;
        foreach (var kv in world.GetExistingSystemManaged<HybridModelSystem>()._EntityToGameObject)
            if (kv.Value != null && em.Exists(kv.Key) && em.HasComponent<LocalCharacter>(kv.Key)) return kv.Value;
        return null;
    }
}
