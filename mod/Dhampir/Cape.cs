using System;
using System.Collections.Generic;
using UnityEngine;
using V = System.Numerics.Vector3; // the engine's own vector type costs a native call per operation here

namespace Dhampir;

/// The cape as cloth. The disc rigs it as seven chains of four bones and animates them stiffly; here those
/// bones ride on a small particle sheet with inertia, wind, and contact with the body and the ground, so
/// it settles when he stands, trails when he moves and snaps open on a cut.
internal sealed class Cape
{
    private const int Chains = 7, Rows = 5; // four bones and the hem
    private const int FirstBone = 25;
    private const float Tick = 1f / 90f;

    // How strongly each row keeps to the disc's own animation, per tick. The shoulders lead, the hem is free.
    private static readonly float[] Lead = { 1f, 0.060f, 0.014f, 0.005f, 0.003f };

    internal static float Wind = 1f, Gravity = 7f; // tuned live from the console

    private readonly Transform _root;
    private readonly Transform[] _bones = new Transform[Chains * Rows];
    private readonly Quaternion[] _toBone = new Quaternion[Chains * Rows]; // from the cloth's frame to the bone
    private readonly Vector3[] _hem = new Vector3[Chains];                 // hem point in the last bone's space
    private readonly V[] _p = new V[Chains * Rows], _old = new V[Chains * Rows], _goal = new V[Chains * Rows], _goalOld = new V[Chains * Rows], _wind = new V[Chains * Rows];
    private readonly V[] _a, _b; // ends of the body's capsules
    private readonly float[] _down = new float[Chains * Rows], _across = new float[Chains * Rows];
    private readonly (Transform a, Transform b, float r)[] _body;
    internal float Lift;
    private float _left, _side;
    private bool _set;

    internal Cape(Transform root, Glb skin, Dictionary<string, Transform> bones)
    {
        _root = root;
        var rest = new Vector3[Chains * Rows];
        var turn = new Quaternion[Chains * Rows];
        var bind = new Dictionary<string, Matrix4x4>();
        foreach (var b in skin.Bones) bind[b.Name] = b.BindPose.inverse;
        for (var c = 0; c < Chains; c++)
        {
            for (var r = 0; r < Rows - 1; r++)
            {
                var name = $"bone_{FirstBone + c * 4 + r}";
                _bones[At(c, r)] = bones[name];
                rest[At(c, r)] = bind[name].GetColumn(3);
                turn[At(c, r)] = Quaternion.LookRotation(bind[name].GetColumn(2), bind[name].GetColumn(1));
            }
            // The last bone has no child: its cloth continues in the same direction, down to the hem.
            var last = rest[At(c, Rows - 2)];
            var hem = last + (last - rest[At(c, Rows - 3)]) * 0.75f;
            rest[At(c, Rows - 1)] = hem;
            _hem[c] = bind[$"bone_{FirstBone + c * 4 + Rows - 2}"].inverse.MultiplyPoint3x4(hem);
        }
        // Which way the cloth's own frame turns: decided once, so that its outer side faces backwards.
        _side = Vector3.Cross(rest[At(3, 1)] - rest[At(3, 0)], rest[At(4, 0)] - rest[At(2, 0)]).z > 0f ? -1f : 1f;
        for (var c = 0; c < Chains; c++)
            for (var r = 0; r < Rows; r++)
            {
                if (r < Rows - 1)
                {
                    _toBone[At(c, r)] = Quaternion.Inverse(Frame(rest, c, r)) * turn[At(c, r)];
                    _down[At(c, r)] = (rest[At(c, r + 1)] - rest[At(c, r)]).magnitude;
                }
                if (c < Chains - 1) _across[At(c, r)] = (rest[At(c + 1, r)] - rest[At(c, r)]).magnitude;
            }
        _body = new[]
        {
            (bones["bone_01"], bones["bone_05"], 0.115f),
            (bones["bone_54"], bones["bone_56"], 0.075f), (bones["bone_60"], bones["bone_62"], 0.075f),
            (bones["bone_56"], bones["bone_57"], 0.065f), (bones["bone_62"], bones["bone_63"], 0.065f),
        };
        _a = new V[_body.Length];
        _b = new V[_body.Length];
    }

    private static V N(Vector3 v) => new(v.x, v.y, v.z);
    private static Vector3 U(V v) => new() { x = v.X, y = v.Y, z = v.Z };
    private static V Lerp(V a, V b, float k) => a + (b - a) * k;

    private static int At(int c, int r) => c * Rows + r;

    /// Rotation of the cloth at a joint: forward runs down the chain, up points out of the cloth.
    private Quaternion Frame(Vector3[] p, int c, int r)
    {
        var down = p[At(c, r + 1)] - p[At(c, r)];
        var across = p[At(Math.Min(c + 1, Chains - 1), r + 1)] - p[At(Math.Max(c - 1, 0), r + 1)];
        var outward = Vector3.Cross(down, across) * _side;
        return outward.sqrMagnitude < 1e-10f ? Quaternion.LookRotation(down) : Quaternion.LookRotation(down, outward);
    }

    private Quaternion Frame(V[] p, int c, int r)
    {
        var down = p[At(c, r + 1)] - p[At(c, r)];
        var across = p[At(Math.Min(c + 1, Chains - 1), r + 1)] - p[At(Math.Max(c - 1, 0), r + 1)];
        var outward = V.Cross(down, across) * _side;
        return outward.LengthSquared() < 1e-10f ? Quaternion.LookRotation(U(down)) : Quaternion.LookRotation(U(down), U(outward));
    }

    /// How fast the hem moves, in metres a second: what makes cloth loud.
    internal float Speed;

    /// Runs after the skeleton has been posed for this frame.
    internal void Step(float dt)
    {
        var size = _root.lossyScale.y;
        for (var c = 0; c < Chains; c++)
        {
            for (var r = 0; r < Rows - 1; r++) _goal[At(c, r)] = N(_bones[At(c, r)].position);
            _goal[At(c, Rows - 1)] = N(_bones[At(c, Rows - 2)].TransformPoint(_hem[c]));
        }
        if (!_set || (_goal[At(3, 0)] - _goalOld[At(3, 0)]).LengthSquared() > 9f) // first frame, or a teleport
        {
            Array.Copy(_goal, _p, _p.Length);
            Array.Copy(_goal, _old, _p.Length);
            Array.Copy(_goal, _goalOld, _p.Length);
            _set = true;
            _left = 0f;
        }
        _left = Math.Min(_left + dt, 6f * Tick);
        var steps = (int)(_left / Tick);
        _left -= steps * Tick;

        for (var i = 0; i < _body.Length; i++) { _a[i] = N(_body[i].a.position); _b[i] = N(_body[i].b.position); }
        Blow();
        var ground = _root.position.y + 0.03f;
        for (var s = 1; s <= steps; s++) Advance((float)s / steps, size, ground);
        if (steps > 0)
        {
            var sum = 0f;
            for (var c = 0; c < Chains; c++) sum += (_p[At(c, Rows - 1)] - _old[At(c, Rows - 1)]).Length();
            Speed = Mathf.Lerp(Speed, sum / Chains / Tick, 1f - Mathf.Exp(-12f * dt));
        }
        if (steps > 0) Array.Copy(_goal, _goalOld, _goal.Length);

        for (var c = 0; c < Chains; c++)
            for (var r = 0; r < Rows - 1; r++)
                _bones[At(c, r)].SetPositionAndRotation(U(r == 0 ? _goal[At(c, 0)] : _p[At(c, r)]), Frame(_p, c, r) * _toBone[At(c, r)]);
    }

    /// A slow breath of wind with gusts; it reaches every chain a little later than the one before.
    private void Blow()
    {
        var t = Time.time;
        var rise = (V.UnitY * 9f - N(_root.forward) * 7f) * Lift;
        for (var c = 0; c < Chains; c++)
        {
            var gust = Mathf.PerlinNoise(t * 0.55f - c * 0.16f, 3.7f);
            for (var r = 1; r < Rows; r++)
            {
                var flutter = Mathf.PerlinNoise(t * 1.9f - c * 0.45f - r * 0.35f, 9.1f) - 0.5f;
                var wind = new V(0.75f, 0.10f, 0.35f) * (gust * gust * 13f * Wind) + new V(-0.35f, 0.2f, 0.75f) * (flutter * 11f * Wind * (1f + 1.5f * Lift)) + rise;
                _wind[At(c, r)] = (wind * (r / (Rows - 1f)) - V.UnitY * Gravity) * (Tick * Tick);
            }
        }
    }

    private void Advance(float part, float size, float ground)
    {
        for (var c = 0; c < Chains; c++)
        {
            _p[At(c, 0)] = Lerp(_goalOld[At(c, 0)], _goal[At(c, 0)], part);
            for (var r = 1; r < Rows; r++)
            {
                var i = At(c, r);
                var speed = _p[i] - _old[i];
                _old[i] = _p[i];
                _p[i] += speed * 0.975f + _wind[i];
                _p[i] += (Lerp(_goalOld[i], _goal[i], part) - _p[i]) * Lead[r];
            }
        }
        for (var pass = 0; pass < 5; pass++)
        {
            for (var c = 0; c < Chains; c++)
                for (var r = 0; r < Rows - 1; r++) Hold(At(c, r), At(c, r + 1), _down[At(c, r)] * size, 1f, r == 0 ? 1f : 0.65f);
            for (var r = 1; r < Rows; r++)
                for (var c = 0; c < Chains - 1; c++) Hold(At(c, r), At(c + 1, r), _across[At(c, r)] * size, 0.45f, 0.5f);
            for (var c = 0; c < Chains; c++)
                for (var r = 1; r < Rows; r++)
                {
                    var i = At(c, r);
                    for (var k = 0; k < _a.Length; k++) Push(ref _p[i], _a[k], _b[k], _body[k].r * size);
                    if (_p[i].Y < ground) { _p[i].Y = ground; _old[i] = Lerp(_old[i], _p[i], 0.4f); }
                }
        }
    }

    /// Cloth does not stretch, but it folds: shorter is allowed down to slack times the length.
    private void Hold(int i, int j, float length, float slack, float toSecond)
    {
        var d = _p[j] - _p[i];
        var now = d.Length();
        if (now < 1e-5f) return;
        var want = now > length * 1.04f ? length * 1.04f : now < length * slack ? length * slack : now;
        if (want == now) return;
        d *= (want - now) / now;
        _p[j] += d * toSecond;
        _p[i] -= d * (1f - toSecond);
    }

    private static void Push(ref V p, V a, V b, float r)
    {
        var ab = b - a;
        var k = Math.Clamp(V.Dot(p - a, ab) / Math.Max(ab.LengthSquared(), 1e-6f), 0f, 1f);
        var d = p - (a + ab * k);
        var m = d.Length();
        if (m < r && m > 1e-5f) p += d * ((r - m) / m);
    }
}
