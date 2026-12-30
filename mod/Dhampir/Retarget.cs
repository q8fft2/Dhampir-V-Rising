using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace Dhampir;

/// Carries a pose of the game's vampire skeleton over to the hunter's. Both are compared with their own
/// rest pose, so what travels is how far each limb has turned, not the proportions of the other body.
internal sealed class Retarget
{
    private readonly struct Link
    {
        internal readonly string Bone;
        internal readonly Quaternion Align; // from our limb's rest direction to theirs
        internal Link(string bone, Quaternion align) { Bone = bone; Align = align; }
    }

    private readonly Dancer _dancer;
    private readonly int _n;
    private readonly int[] _parent;
    private readonly Vector3[] _bindP, _localP;
    private readonly Quaternion[] _bindR;
    private readonly (Link a, Link b, float w)?[] _map;
    private readonly Dictionary<string, int> _at = new();
    private readonly float _ratio, _arm;
    private readonly Vector3[] _p;
    private readonly Quaternion[] _r;
    internal float Ratio => _ratio;
    internal bool Serves(Dancer d) => ReferenceEquals(d, _dancer);

    internal Retarget(Glb skin, Dancer dancer)
    {
        _dancer = dancer;
        _n = skin.Bones.Count;
        _parent = skin.Bones.Select(b => b.Parent).ToArray();
        _bindP = new Vector3[_n];
        _bindR = new Quaternion[_n];
        _localP = new Vector3[_n];
        _p = new Vector3[_n];
        _r = new Quaternion[_n];
        _map = new (Link, Link, float)?[_n];
        for (var i = 0; i < _n; i++)
        {
            var m = skin.Bones[i].BindPose.inverse;
            _bindP[i] = m.GetColumn(3);
            _bindR[i] = Quaternion.LookRotation(m.GetColumn(2), m.GetColumn(1));
            _at[skin.Bones[i].Name] = i;
            _localP[i] = _parent[i] < 0 ? _bindP[i] : Quaternion.Inverse(_bindR[_parent[i]]) * (_bindP[i] - _bindP[_parent[i]]);
        }
        Vector3 B(string s) => dancer.Bind[s].p;
        Vector3 T(int i) => _bindP[_at[$"bone_{i:00}"]];
        Link Same(string s) => new(s, Quaternion.identity);
        Link Limb(string s, string next, Vector3 ours) => new(s, Quaternion.FromToRotation(ours, B(next) - B(s)));
        void Put(int bone, Link a, Link? b = null, float w = 0f) => _map[_at[$"bone_{bone:00}"]] = (a, b ?? a, w);

        _ratio = (T(54) - T(57)).magnitude / (B("Right_Hip_JNT") - B("Right_Ankle_JNT")).magnitude;
        _arm = (T(8) - T(11)).magnitude / (B("Right_Shoulder_JNT") - B("Right_Wrist_JNT")).magnitude;
        var chest = Same(dancer.Bind.ContainsKey("Ribcage_JNT") ? "Ribcage_JNT" : "Chest_JNT");
        var head = Same("Head_JNT");
        Put(1, Same("Pelvis_JNT"));
        Put(2, Same("Pelvis_JNT"), chest, 0.5f);
        Put(3, chest);
        Put(4, chest, head, 0.5f);
        Put(5, head);
        Put(6, head);
        void Arm(string side, int shoulder, int elbow, int hand, int[] forearm)
        {
            var upper = Limb(side + "_Shoulder_JNT", side + "_Elbow_JNT", T(elbow) - T(shoulder + 1));
            var fore = Limb(side + "_Elbow_JNT", side + "_Wrist_JNT", T(hand) - T(elbow));
            Put(shoulder, upper);
            Put(shoulder + 1, upper);
            Put(shoulder + 2, upper, fore, 0.5f);
            foreach (var f in forearm) Put(f, fore);
            Put(hand, Limb(side + "_Wrist_JNT", side + "_Middle01_JNT", Vector3.down));
        }
        Arm("Right", 7, 10, 11, new[] { 10 });
        Arm("Left", 17, 20, 22, new[] { 20, 21 });
        void Leg(string side, int hip)
        {
            var thigh = Limb(side + "_Hip_JNT", side + "_Knee_JNT", T(hip + 3) - T(hip + 1));
            var calf = Limb(side + "_Knee_JNT", side + "_Ankle_JNT", T(hip + 4) - T(hip + 3));
            Put(hip, Same("Pelvis_JNT"));
            Put(hip + 1, thigh);
            Put(hip + 2, thigh, calf, 0.5f);
            Put(hip + 3, calf);
            Put(hip + 4, Same(side + "_Ankle_JNT"));
            Put(hip + 5, Same(side + "_Ankle_JNT"));
        }
        Leg("Right", 53);
        Leg("Left", 59);
        Plugin.Logger.LogInfo($"DHAMPIR retarget: leg ratio {_ratio:F3}, arm ratio {_arm:F3}");
    }

    /// Left and right trade places: a clip made for a left-handed fighter serves a right-handed one.
    internal bool Mirror;

    private Quaternion Turn(in Link l) => Turned(l.Bone) * l.Align;

    /// How far a bone has turned from its rest, in the space of the whole body.
    private Quaternion Turned(string bone)
    {
        var from = Mirror ? Other(bone) : bone;
        return Reflect(_dancer.Bones[from].rotation * Quaternion.Inverse(_dancer.Bind[from].r));
    }

    private Vector3 Place(string bone)
    {
        var p = _dancer.Bones[Mirror ? Other(bone) : bone].position;
        return Mirror ? new Vector3(-p.x, p.y, p.z) : p;
    }

    private Quaternion Reflect(Quaternion q) => Mirror ? new Quaternion(q.x, -q.y, -q.z, q.w) : q;

    private static string Other(string bone) =>
        bone.StartsWith("Left_") ? "Right_" + bone[5..] : bone.StartsWith("Right_") ? "Left_" + bone[6..]
        : bone == "Weapon01_JNT" ? "Weapon02_JNT" : bone == "Weapon02_JNT" ? "Weapon01_JNT" : bone;

    // Blade and edge direction in the space of the game's weapon joint.
    internal static Vector3 Blade = Vector3.forward, Edge = Vector3.up;

    // Bones of the trunk and of the arms, by number.
    private static bool IsTrunk(int i) => i is >= 1 and <= 6;
    private static bool IsArm(int i) => i is >= 7 and <= 11 or >= 17 and <= 22;
    private static readonly Quaternion Chin = Quaternion.Euler(7f, 0f, 0f); // the brim shades his eyes
    internal static readonly Quaternion Trailing = Quaternion.LookRotation(new Vector3(0.30f, -0.38f, -0.87f), new Vector3(0f, 0.9f, -0.4f));

    /// Takes lean and roll out of a turn and leaves the direction it faces.
    private static Quaternion Straighten(Quaternion q, float by)
    {
        var yaw = Mathf.Abs(q.y) + Mathf.Abs(q.w) < 1e-4f ? Quaternion.identity : new Quaternion(0f, q.y, 0f, q.w).normalized;
        return Quaternion.Slerp(q * Quaternion.Inverse(yaw), Quaternion.identity, by) * yaw;
    }

    private readonly Dictionary<string, Quaternion[]> _means = new();

    /// How each bone is held on average over a loop: the bearing of the clip, apart from its life.
    internal Quaternion[] Mean(string clip)
    {
        var key = Mirror ? clip + "~" : clip;
        if (_means.TryGetValue(key, out var mean)) return mean;
        const int n = 24;
        var sum = new Vector4[_n];
        for (var k = 0; k < n; k++)
        {
            _dancer.Pose(clip, _dancer.Length(clip) * k / n);
            for (var i = 0; i < _n; i++)
            {
                if (_map[i] is not { } m) continue;
                var q = m.w == 0f ? Turn(m.a) : Quaternion.Slerp(Turn(m.a), Turn(m.b), m.w);
                var v = new Vector4(q.x, q.y, q.z, q.w);
                sum[i] += Vector4.Dot(sum[i], v) < 0f ? -v : v;
            }
        }
        mean = sum.Select(v => v.sqrMagnitude < 1e-6f ? Quaternion.identity : new Quaternion(v.x, v.y, v.z, v.w).normalized).ToArray();
        return _means[key] = mean;
    }

    /// Writes the dancer's present pose as local rotations and positions of our bones.
    /// mean: of a loop, so that his bearing corrects how it is held and leaves its movement alone. To correct the pose itself,
    /// moment by moment, also takes the life out of it: that made his walk a robot's (ANIMATION_REVIEW.md).
    internal void Solve(Quaternion[] localR, Vector3[] localP, Bearing bearing, Quaternion[] mean = null)
    {
        var chest = _at["bone_03"];
        var chestName = _dancer.Bind.ContainsKey("Ribcage_JNT") ? "Ribcage_JNT" : "Chest_JNT";
        for (var i = 0; i < _n; i++)
        {
            var up = _parent[i];
            if (_map[i] is { } m)
            {
                var turn = m.w == 0f ? Turn(m.a) : Quaternion.Slerp(Turn(m.a), Turn(m.b), m.w);
                var held = mean == null ? turn : mean[i];
                var moves = mean == null ? Quaternion.identity : Quaternion.Slerp(Quaternion.identity, turn * Quaternion.Inverse(held), IsArm(i) ? bearing.Life * bearing.Life : bearing.Life);
                if (IsTrunk(i)) turn = moves * Straighten(held, bearing.Upright);
                else if (IsArm(i)) turn = moves * Quaternion.Slerp(held, Quaternion.identity, bearing.Calm);
                else if (mean != null && bearing.Reach < 1f && i >= 53) turn = Quaternion.Slerp(Quaternion.identity, turn * Quaternion.Inverse(held), bearing.Reach) * held;
                if (i is 5 or 6) turn *= Chin;
                _r[i] = turn * _bindR[i];
            }
            else _r[i] = up < 0 ? _bindR[i] : _r[up] * Quaternion.Inverse(_bindR[up]) * _bindR[i];
            _p[i] = up < 0 ? _bindP[i] : _p[up] + _r[up] * _localP[i];
            if (i == _at["bone_01"]) _p[i] = _bindP[i] + (Place("Pelvis_JNT") - _dancer.Bind["Pelvis_JNT"].p) * _ratio;
            else if (i == _at["bone_07"] || i == _at["bone_17"])
            {
                // The collar bones lift and reach; ours has none, so the shoulder itself moves.
                var s = i == _at["bone_07"] ? "Right_Shoulder_JNT" : "Left_Shoulder_JNT";
                var still = Place(chestName) + Turned(chestName) * (_dancer.Bind[s].p - _dancer.Bind[chestName].p);
                _p[i] += Vector3.ClampMagnitude((Place(s) - still) * _arm * 0.8f, 0.07f);
            }
            else if (i == _at["bone_12"] && _dancer.Bones.TryGetValue(Mirror ? "Weapon02_JNT" : "Weapon01_JNT", out var weapon))
            {
                // The sword turns about the middle of the fist, with the game's own weapon joint.
                var hand = _at["bone_11"];
                var grip = Grip;
                _r[i] = Quaternion.Slerp(Reflect(weapon.rotation) * Quaternion.LookRotation(Blade, Edge), Trailing, bearing.Trail) * _bindR[i];
                var fist = _p[hand] + _r[hand] * Quaternion.Inverse(_bindR[hand]) * (grip - _bindP[hand]);
                _p[i] = fist + _r[i] * Quaternion.Inverse(_bindR[i]) * (_bindP[i] - grip);
            }
        }
        Ground(mean == null ? 1f : bearing.Reach * bearing.Reach);
        for (var i = 0; i < _n; i++)
        {
            var up = _parent[i];
            localR[i] = up < 0 ? _r[i] : Quaternion.Inverse(_r[up]) * _r[i];
            localP[i] = up < 0 ? _p[i] : Quaternion.Inverse(_r[up]) * (_p[i] - _p[up]);
        }
    }

    // The sheathed sword at rest: where he grips it, which way the blade points, and the guard's direction.
    internal static readonly Vector3 Hilt = new(0.16f, 1.10f, -0.08f);
    internal static readonly Quaternion Sheathed = Quaternion.LookRotation(new Vector3(-0.367f, -0.895f, -0.097f), new Vector3(0.92f, -0.377f, 0f));

    /// Development: distance of the sword hand from the hilt, and how high the hand is, in the dancer's present pose.
    internal float HandToHilt(Quaternion[] r, Vector3[] p)
    {
        Solve(r, p, new Bearing(0.45f));
        int hand = _at["bone_11"], back = _at["bone_23"];
        return (_p[hand] + _r[hand] * Quaternion.Inverse(_bindR[hand]) * (Grip - _bindP[hand]) - _p[back] - _r[back] * Quaternion.Inverse(_bindR[back]) * (Hilt - _bindP[back])).magnitude;
    }

    private Vector3 Grip => new(_bindP[_at["bone_11"]].x, 0.60f, 0f); // middle of the fist

    /// Ground speed of a walking or running clip in our units: the way a boot goes back under him while it is down, by the time it takes.
    internal float Pace(string clip, Bearing bearing)
    {
        const int n = 60;
        var mean = bearing.Reach < 1f ? Mean(clip) : null;
        var step = _dancer.Length(clip) / n;
        var r = new Quaternion[_n];
        var p = new Vector3[_n];
        var feet = new[] { _at["bone_57"], _at["bone_63"] };
        var was = new (Vector3 ball, bool down)[2];
        var gone = 0f;
        var time = 0f;
        for (var i = 0; i <= n; i++)
        {
            _dancer.Pose(clip, i * step);
            Solve(r, p, bearing, mean);
            for (var f = 0; f < 2; f++)
            {
                var turn = _r[feet[f]] * Quaternion.Inverse(_bindR[feet[f]]);
                var ball = _p[feet[f]] + turn * new Vector3(0f, -_bindP[feet[f]].y, 0.079f);
                var heel = _p[feet[f]] + turn * new Vector3(0f, -_bindP[feet[f]].y, -0.057f);
                var down = Mathf.Min(ball.y, heel.y) < 0.017f;
                if (i > 0 && down && was[f].down)
                {
                    var way = ball - was[f].ball;
                    way.y = 0f;
                    gone += Vector3.Dot(way, Back(clip));
                    time += step;
                }
                was[f] = (ball, down);
            }
        }
        return time > 0f ? Mathf.Max(gone / time, 0f) : 0f;
    }

    /// The way a boot goes under him in this clip: against the way he runs.
    private static Vector3 Back(string clip)
    {
        var i = Array.IndexOf(MotionMap.Runs, clip);
        return i < 0 ? Vector3.back : Quaternion.Euler(0f, 45f * i, 0f) * Vector3.back;
    }

    /// Lifts or lowers the body so that his soles are as high above the ground as theirs.
    private void Ground(float flight)
    {
        float theirs = 9f, ours = 9f;
        foreach (var (side, foot) in new[] { ("Right", _at["bone_57"]), ("Left", _at["bone_63"]) })
        {
            var ankle = Place(side + "_Ankle_JNT");
            var rest = _dancer.Bind[side + "_Ankle_JNT"].p;
            var turn = Turned(side + "_Ankle_JNT");
            foreach (var z in new[] { -0.07f, 0.15f })
            {
                theirs = Mathf.Min(theirs, (ankle + turn * new Vector3(0f, -rest.y, z)).y);
                ours = Mathf.Min(ours, (_p[foot] + turn * new Vector3(0f, -_bindP[foot].y, z * 0.75f)).y);
            }
        }
        var lift = Vector3.up * (Mathf.Max(theirs, 0f) * _ratio * flight - ours);
        for (var i = 1; i < _n; i++) _p[i] += lift; // bone_00 is the ground itself
    }
}
