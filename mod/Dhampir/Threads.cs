using System;
using System.Collections.Generic;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;
using UnityEngine.Rendering;

namespace Dhampir;

/// White lines: a hair of light on the ground, the cut that follows it, the breath that is drawn into a hand. All of
/// them are drawn, flat and white with no light of their own on anything, as strips that turn to the eye.
internal static class Threads
{
    private static Material _white, _ink;
    private static readonly List<Strip> Alive = new();

    internal sealed class Strip
    {
        internal GameObject Go;
        internal Mesh Mesh;
        internal Il2CppStructArray<Vector3> Points;
        internal int Joints;
        internal Material Own;
        internal void Drop() { if (Go != null) UnityEngine.Object.Destroy(Go); if (Mesh != null) UnityEngine.Object.Destroy(Mesh); if (Own != null) UnityEngine.Object.Destroy(Own); Alive.Remove(this); }
    }

    private static Material Flat(Color c)
    {
        var m = new Material(Shader.Find("HDRP/Unlit")) { hideFlags = HideFlags.HideAndDontSave };
        m.SetColor("_UnlitColor", UnityEngine.Color.black);
        m.SetFloat("_EmissiveExposureWeight", 0f);
        m.SetColor("_EmissiveColor", c);
        return m;
    }

    /// n joints of a strip two points wide.
    internal static Strip Make(int joints, Color c)
    {
        var s = new Strip { Joints = joints, Mesh = new Mesh { hideFlags = HideFlags.HideAndDontSave }, Points = new Il2CppStructArray<Vector3>(joints * 2), Own = Flat(c) };
        s.Mesh.MarkDynamic();
        var faces = new Il2CppStructArray<int>((joints - 1) * 12);
        for (int i = 0, k = 0; i < joints - 1; i++)
        {
            int a = 2 * i, b = a + 1, d = a + 2, e = a + 3;
            foreach (var x in new[] { a, b, d, b, e, d, a, d, b, b, d, e }) faces[k++] = x; // seen from either side
        }
        s.Mesh.vertices = s.Points;
        s.Mesh.triangles = faces;
        s.Mesh.bounds = new Bounds(Vector3.zero, Vector3.one * 9000f);
        s.Go = new GameObject("DhampirThread") { hideFlags = HideFlags.HideAndDontSave };
        s.Go.AddComponent<MeshFilter>().sharedMesh = s.Mesh;
        var r = s.Go.AddComponent<MeshRenderer>();
        r.sharedMaterial = s.Own;
        r.shadowCastingMode = ShadowCastingMode.Off;
        r.receiveShadows = false;
        Alive.Add(s);
        return s;
    }

    internal static void Color(this Strip s, Color c) => s.Own.SetColor("_EmissiveColor", c * Dark.Gain);

    /// Lays it along a way: where a joint is, and how wide the strip is there. up: the strip lies across this and the way; by default it turns to the eye.
    internal static void Lay(this Strip s, Func<int, (Vector3 at, float wide)> way, Vector3? across = null)
    {
        var eye = Eye();
        for (var i = 0; i < s.Joints; i++)
        {
            var (p, w) = way(i);
            var (before, after) = (way(Math.Max(i - 1, 0)).at, way(Math.Min(i + 1, s.Joints - 1)).at);
            var side = across ?? Vector3.Cross(after - before, p - eye).normalized;
            s.Points[2 * i] = p + side * (w * 0.5f);
            s.Points[2 * i + 1] = p - side * (w * 0.5f);
        }
        s.Mesh.vertices = s.Points;
    }

    /// Many short strokes, each on its own way.
    internal sealed class Flock
    {
        private readonly int _n;
        private readonly GameObject _go;
        private readonly Mesh _mesh;
        private readonly Material _own;
        private readonly Color _color;
        private readonly Il2CppStructArray<Vector3> _points;
        private readonly Vector3[] _at, _go2;
        private readonly float[] _born, _life, _wide;
        private readonly bool[] _sent;
        private readonly System.Random _dice = new(3);
        private float R(float a, float b) => a + (b - a) * (float)_dice.NextDouble();

        internal Flock(int n, Color c)
        {
            (_n, _color, _own) = (n, c, Flat(c));
            (_at, _go2, _born, _life, _wide, _sent) = (new Vector3[n], new Vector3[n], new float[n], new float[n], new float[n], new bool[n]);
            _points = new Il2CppStructArray<Vector3>(n * 4);
            _mesh = new Mesh { hideFlags = HideFlags.HideAndDontSave };
            _mesh.MarkDynamic();
            var faces = new Il2CppStructArray<int>(n * 12); // a stroke is a long lozenge: tail, two sides, head
            for (int i = 0, k = 0; i < n; i++) foreach (var x in new[] { 0, 1, 2, 1, 3, 2, 0, 2, 1, 1, 2, 3 }) faces[k++] = 4 * i + x;
            _mesh.vertices = _points;
            _mesh.triangles = faces;
            _mesh.bounds = new Bounds(Vector3.zero, Vector3.one * 9000f);
            _go = new GameObject("DhampirThread") { hideFlags = HideFlags.HideAndDontSave };
            _go.AddComponent<MeshFilter>().sharedMesh = _mesh;
            var r = _go.AddComponent<MeshRenderer>();
            r.sharedMaterial = _own;
            r.shadowCastingMode = ShadowCastingMode.Off;
            r.receiveShadows = false;
            for (var i = 0; i < n; i++) _born[i] = -99f;
            Flocks.Add(this);
        }

        private void Stroke(int i, Vector3 a, Vector3 b, float wide)
        {
            wide *= Mathf.Clamp01((Vector3.Distance(b, Eye()) - 4.5f) / 2.5f); // what passes close to the eye would come out dark, and in the way
            var side = Vector3.Cross(b - a, a - Eye()).normalized * (wide * 0.5f);
            (_points[4 * i], _points[4 * i + 1], _points[4 * i + 2], _points[4 * i + 3]) = (a, Vector3.Lerp(a, b, 0.72f) + side, Vector3.Lerp(a, b, 0.72f) - side, b);
        }

        private void Hide(int i) => _points[4 * i] = _points[4 * i + 1] = _points[4 * i + 2] = _points[4 * i + 3] = new Vector3(0f, -500f, 0f);

        /// One stroke from a place of its own: a lamp that goes out.
        internal void Send(Vector3 from, float seconds)
        {
            for (var k = 0; k < 4; k++) { var i = _dice.Next(_n); (_at[i], _born[i], _life[i], _wide[i], _sent[i]) = (from + new Vector3(R(-0.2f, 0.2f), R(-0.2f, 0.2f), R(-0.2f, 0.2f)), Time.time + 0.05f * k, seconds, 0.07f, true); }
        }

        /// Everything goes to one place, round it once, faster the nearer it is.
        internal void Drift(Vector3 to, float much, float reach, float haste, float ground)
        {
            var t = Time.time;
            for (var i = 0; i < _n; i++)
            {
                var u = (t - _born[i]) / _life[i];
                if (u is < 0f or >= 1f)
                {
                    if (u < 0f && _born[i] > 0f) { Hide(i); continue; }
                    if (_dice.NextDouble() > much * Time.deltaTime * 6f) { Hide(i); continue; }
                    var a = R(0f, 6.283f);
                    var far = R(0.35f, 1f) * reach;
                    (_at[i], _born[i], _life[i], _wide[i], _sent[i]) = (new Vector3(to.x + far * Mathf.Cos(a), ground + R(0.05f, 2.6f), to.z + far * Mathf.Sin(a)), t, R(1.3f, 2.3f) / haste, 0.012f + 0.045f * Mathf.Pow(R(0f, 1f), 3f), false);
                    u = 0f;
                }
                Vector3 Way(float x)
                {
                    var k = Mathf.Clamp01(x);
                    k = k * k * (0.35f + 0.65f * k);
                    var d = _at[i] - to;
                    var q = Quaternion.AngleAxis((_sent[i] ? 25f : 95f) * k, Vector3.up) * d;
                    return to + q * (1f - k) + Vector3.up * (0.5f * Mathf.Sin(Mathf.PI * k));
                }
                Stroke(i, Way(u - 0.10f), Way(u), _wide[i] * Mathf.Min(1f, u * 6f));
            }
            _mesh.vertices = _points;
            _own.SetColor("_EmissiveColor", _color * (0.9f * Dark.Gain));
        }

        private float _burst = -99f;
        internal void Burst(Vector3[] along, Vector3 way)
        {
            _burst = Time.time;
            for (var i = 0; i < _n; i++)
            {
                var side = Vector3.Cross(Vector3.up, way) * (_dice.Next(2) == 0 ? 1f : -1f);
                _at[i] = along[_dice.Next(along.Length)] + Vector3.up * 0.05f;
                _go2[i] = side * R(0.6f, 3.2f) + Vector3.up * R(1.5f, 6.5f) + way * R(-0.5f, 2.5f);
                (_life[i], _wide[i]) = (R(0.25f, 0.6f), R(0.015f, 0.035f));
            }
            _go.SetActive(true);
        }

        internal void Fly()
        {
            var t = Time.time - _burst;
            if (t > 0.65f) { if (_go.activeSelf) _go.SetActive(false); return; }
            for (var i = 0; i < _n; i++)
            {
                if (t > _life[i]) { Hide(i); continue; }
                Vector3 At(float x) => _at[i] + _go2[i] * x + Vector3.down * (7f * x * x);
                Stroke(i, At(Mathf.Max(t - 0.05f, 0f)), At(t), _wide[i] * (1f - t / _life[i]));
            }
            _mesh.vertices = _points;
            _own.SetColor("_EmissiveColor", _color * (1.6f * Dark.Gain));
        }

        internal void Drop() { if (_go != null) UnityEngine.Object.Destroy(_go); UnityEngine.Object.Destroy(_mesh); UnityEngine.Object.Destroy(_own); Flocks.Remove(this); }
    }
    private static readonly List<Flock> Flocks = new();

    internal static Vector3 Eye()
    {
        var c = Camera.main;
        return Director.Eye ?? (c == null ? Vector3.up * 50f : c.transform.position);
    }

    /// The ground under a place.
    internal static Vector3 Ground(Vector3 at)
    {
        foreach (var hit in Physics.RaycastAll(at + Vector3.up * 6f, Vector3.down, 14f))
            if (hit.collider != null && !hit.collider.isTrigger && hit.point.y > at.y - 4f && hit.point.y < at.y + 3f) return hit.point;
        return at;
    }

    internal static void Clear() { foreach (var s in Alive.ToArray()) s.Drop(); foreach (var f in Flocks.ToArray()) f.Drop(); }
}
