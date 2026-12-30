using System;
using V = System.Numerics.Vector3; // the engine's own vector type costs a native call per operation here

namespace Dhampir;

/// Cloth and hair as chains of small weights: they fall, are blown, keep their length, and rest on his body and on the ground.
/// Each keeps a little to the place where it was drawn, the first of a chain wholly, the last hardly at all.
internal sealed class Strands
{
    internal const float Tick = 1f / 90f;
    internal readonly int Chains, Rows;
    internal readonly V[] P, Goal, Wind;        // where each is, where the drawing has it, and the wind on it (m/s2); in the world
    private readonly V[] _old, _goalOld;
    private readonly int[] _length;             // joints of each chain
    private readonly float[] _down, _across, _room;
    private readonly int _solids;
    internal float[] Lead;                      // how strongly each row keeps to the drawing, per tick
    internal float Gravity = 7f, Air = 0.975f, Stiff = 0.65f;
    internal bool Sheet;                        // neighbouring chains are one cloth
    internal float Speed;                       // of the ends, m/s
    private float _left;
    private bool _set;

    /// rest: every joint as drawn; from, to, thick: the ends of his limbs as drawn. Nothing is pushed out of a place it was drawn in.
    internal Strands(V[] rest, int rows, int[] length, V[] from, V[] to, float[] thick)
    {
        (Rows, Chains, _length, _solids) = (rows, rest.Length / rows, length, from.Length);
        var n = rest.Length;
        (P, Goal, Wind, _old, _goalOld) = (new V[n], new V[n], new V[n], new V[n], new V[n]);
        (_down, _across, _room) = (new float[n], new float[n], new float[n * _solids]);
        for (var c = 0; c < Chains; c++)
            for (var r = 0; r < length[c]; r++)
            {
                var i = c * rows + r;
                if (r < length[c] - 1) _down[i] = (rest[i + 1] - rest[i]).Length();
                if (c < Chains - 1) _across[i] = (rest[i + rows] - rest[i]).Length();
                for (var k = 0; k < _solids; k++) _room[i * _solids + k] = MathF.Min(thick[k], 0.97f * (rest[i] - Near(rest[i], from[k], to[k])).Length());
            }
    }

    private static V Near(V p, V a, V b)
    {
        var ab = b - a;
        return a + ab * Math.Clamp(V.Dot(p - a, ab) / MathF.Max(ab.LengthSquared(), 1e-6f), 0f, 1f);
    }

    internal void Reset() => _set = false;

    internal void Carry(V by) { for (var i = 0; i < P.Length; i++) { P[i] += by; _old[i] += by; _goalOld[i] += by; } }

    /// solid: how much of each limb is felt just now (0: not at all). Keep: the last word on where a weight may be.
    internal void Step(float dt, float size, float ground, V[] from, V[] to, float[] solid, Func<int, V, V> keep = null)
    {
        if (!_set || (Goal[0] - _goalOld[0]).LengthSquared() > 9f) // first frame, or a teleport
        {
            Array.Copy(Goal, P, P.Length);
            Array.Copy(Goal, _old, P.Length);
            Array.Copy(Goal, _goalOld, P.Length);
            (_set, _left) = (true, 0f);
        }
        _left = MathF.Min(_left + dt, 6f * Tick);
        var steps = (int)(_left / Tick);
        _left -= steps * Tick;
        for (var s = 1; s <= steps; s++) Advance((float)s / steps, size, ground, from, to, solid, keep);
        if (steps == 0) return;
        var sum = 0f;
        for (var c = 0; c < Chains; c++) { var i = c * Rows + _length[c] - 1; sum += (P[i] - _old[i]).Length(); }
        Speed += (sum / Chains / Tick - Speed) * (1f - MathF.Exp(-12f * dt));
        Array.Copy(Goal, _goalOld, Goal.Length);
    }

    private void Advance(float part, float size, float ground, V[] from, V[] to, float[] solid, Func<int, V, V> keep)
    {
        const float t2 = Tick * Tick;
        for (var c = 0; c < Chains; c++)
        {
            var top = c * Rows;
            P[top] = V.Lerp(_goalOld[top], Goal[top], part);
            for (var r = 1; r < _length[c]; r++)
            {
                var i = top + r;
                var speed = P[i] - _old[i];
                _old[i] = P[i];
                P[i] += speed * Air + (Wind[i] - V.UnitY * Gravity) * t2;
                P[i] += (V.Lerp(_goalOld[i], Goal[i], part) - P[i]) * Lead[r];
            }
        }
        for (var pass = 0; pass < 4; pass++)
        {
            for (var c = 0; c < Chains; c++)
                for (var r = 0; r < _length[c] - 1; r++) Hold(c * Rows + r, c * Rows + r + 1, _down[c * Rows + r] * size, 1f, r == 0 ? 1f : Stiff);
            if (Sheet)
                for (var r = 1; r < Rows; r++)
                    for (var c = 0; c < Chains - 1; c++) Hold(c * Rows + r, (c + 1) * Rows + r, _across[c * Rows + r] * size, 0.40f, 0.5f);
            for (var c = 0; c < Chains; c++)
                for (var r = 1; r < _length[c]; r++)
                {
                    var i = c * Rows + r;
                    for (var k = 0; k < _solids; k++)
                    {
                        var room = _room[i * _solids + k] * size * solid[k];
                        if (room <= 0f) continue;
                        var d = P[i] - Near(P[i], from[k], to[k]);
                        var m = d.LengthSquared();
                        if (m < room * room && m > 1e-10f) P[i] += d * (room / MathF.Sqrt(m) - 1f);
                    }
                    if (keep != null) P[i] = keep(i, P[i]);
                    if (P[i].Y < ground) { P[i].Y = ground; _old[i] = V.Lerp(_old[i], P[i], 0.4f); }
                }
        }
    }

    /// It does not stretch, but it folds: shorter is allowed down to slack times the length.
    private void Hold(int i, int j, float length, float slack, float toSecond)
    {
        var d = P[j] - P[i];
        var now = d.Length();
        if (now < 1e-5f) return;
        var want = now > length * 1.03f ? length * 1.03f : now < length * slack ? length * slack : now;
        if (want == now) return;
        d *= (want - now) / now;
        P[j] += d * toSecond;
        P[i] -= d * (1f - toSecond);
    }
}
