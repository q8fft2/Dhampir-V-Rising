using System;

using System.Linq;
using Unity.Entities;
using UnityEngine;

namespace Dhampir;

/// For a film: one thing the player wears, by itself. The shape and the stuff it is made of are the game's own, taken from the body on the
/// screen; only its fall is told here. Nothing of this is reached unless a film asks for it.
internal static class Relic
{
    private const float Gravity = 9.8f;
    private static GameObject _go;
    private static float _t, _y, _v, _ground, _wait, _tilt, _turn, _faces, _rocks, _falls;
    private static int _hits;
    private static Vector3 _at;

    /// relic: what the player wears | relic <name> x y z [ground] [wait] [degrees it faces]: it falls from there, stands a moment, and lies down | relic off
    internal static string Run(World world, string[] a)
    {
        if (a.Length > 1 && a[1] == "hands") { _bare = a.Length > 2 && a[2] == "bare" ? world : null; return _bare == null ? "as the game shows them" : "bare"; } // relic hands bare|off: no weapon in the player's hands on the screen
        if (a.Length > 1 && a[1] == "off") { Clear(); return "gone"; }
        var body = Stage.PlayerModel(world);
        if (body == null) return "no body in view";
        var worn = body.GetComponentsInChildren<Renderer>(true).Where(r => r.enabled && r.gameObject.activeInHierarchy).ToArray();
        if (a.Length < 5)
            return string.Join(" | ", worn.Select(r => $"{r.transform.parent?.name}/{r.name} {r.GetIl2CppType().Name} {r.sharedMaterial?.name} {r.sharedMaterial?.shader.name} {r.bounds.size.x:F2}x{r.bounds.size.y:F2}x{r.bounds.size.z:F2}"));
        var piece = worn.FirstOrDefault(r => r.name.Contains(a[1], StringComparison.OrdinalIgnoreCase));
        if (piece == null) return "he does not wear that";
        var mesh = new Mesh();
        if (piece.TryCast<SkinnedMeshRenderer>() is { } skin) skin.BakeMesh(mesh, true);
        else mesh = piece.GetComponent<MeshFilter>().sharedMesh;
        Clear();
        _go = new GameObject("DhampirRelic");
        var inner = new GameObject("piece");
        inner.transform.SetParent(_go.transform, false);
        inner.layer = piece.gameObject.layer;
        inner.AddComponent<MeshFilter>().sharedMesh = mesh;
        var shown = inner.AddComponent<MeshRenderer>();
        shown.sharedMaterials = piece.sharedMaterials;
        shown.renderingLayerMask = piece.renderingLayerMask;
        var said = new MaterialPropertyBlock();
        piece.GetPropertyBlock(said);
        shown.SetPropertyBlock(said);
        // upright, looking forward, with the middle of its lower rim where the thing is
        Vector3 Near(Vector3 way) => new[] { Vector3.right, Vector3.left, Vector3.up, Vector3.down, Vector3.forward, Vector3.back }.OrderByDescending(v => Vector3.Dot(piece.transform.TransformDirection(v), way)).First();
        inner.transform.localRotation = Quaternion.Inverse(Quaternion.LookRotation(Near(body.transform.forward), Near(Vector3.up)));
        inner.transform.localScale = piece.transform.lossyScale;
        var b = shown.bounds;
        inner.transform.position -= new Vector3(b.center.x, b.min.y, b.center.z);
        _at = new Vector3(DevConsole.F(a[2]), 0f, DevConsole.F(a[4]));
        _y = DevConsole.F(a[3]);
        _ground = a.Length > 5 ? DevConsole.F(a[5]) : _y;
        _wait = a.Length > 6 ? DevConsole.F(a[6]) : 0f;
        _faces = a.Length > 7 ? DevConsole.F(a[7]) : 0f;
        (_t, _v, _hits, _tilt, _turn, _rocks, _falls) = (0f, 0f, 0, -14f, 55f, 0f, 0f);
        _go.SetActive(_wait <= 0f);
        Place();
        return $"{piece.name} {b.size.x:F2}x{b.size.y:F2}x{b.size.z:F2} {mesh.vertexCount} points";
    }

    private static void Clear()
    {
        for (var left = GameObject.Find("DhampirRelic"); left != null; left = GameObject.Find("DhampirRelic")) UnityEngine.Object.DestroyImmediate(left); // also what a build before this one left lying
        if (_go != null) UnityEngine.Object.Destroy(_go);
        _go = null;
    }

    private static World _bare;

    [System.Diagnostics.Conditional("BENCH")] internal static void Tick()
    {
        if (_bare != null && Stage.PlayerModel(_bare) is { } body)
            foreach (var t in body.GetComponentsInChildren<Transform>(true).Where(t => t.name.StartsWith("Weapon0")))
                foreach (var r in t.GetComponentsInChildren<Renderer>(true)) r.enabled = false;
        if (_go == null) return;
        var dt = Mathf.Min(Time.deltaTime, 0.05f);
        _t += dt;
        if (_t < _wait) return;
        if (!_go.activeSelf) _go.SetActive(true);
        if (_hits < 4)
        {
            _v -= Gravity * dt;
            _y += _v * dt;
            if (_y <= _ground)
            {
                _y = _ground;
                _hits++;
                _v = _hits < 4 ? -_v * 0.34f : 0f;
                if (_v < 0.25f) { _v = 0f; _hits = 4; }
            }
        }
        _turn = Mathf.MoveTowards(_turn, 0f, dt * (_hits == 0 ? 60f : 26f));
        if (_hits > 0)
        {
            _rocks += dt; // it rocks, stands, thinks about it, and lies down on its back
            if (_rocks < 0.95f) _tilt = 15f * Mathf.Exp(-_rocks * 3.2f) * Mathf.Sin(_rocks * 15f) - 2.2f * Mathf.Clamp01(_rocks);
            else if (_tilt > -Lies || _falls > 0f)
            {
                _falls += dt * Mathf.Max(9f, -_tilt * 14f);
                _tilt -= _falls * dt;
                if (_tilt <= -Lies) { _tilt = -Lies; _falls = _falls > 60f ? -_falls * 0.22f : 0f; }
            }
        }
        Place();
    }

    private const float Lies = 74f; // its thorns keep it off the ground

    private static void Place()
    {
        _go.transform.rotation = Quaternion.Euler(0f, _faces + _turn, 0f) * Quaternion.Euler(_tilt, 0f, 0f);
        _go.transform.position = _at + Vector3.up * _y;
    }
}
