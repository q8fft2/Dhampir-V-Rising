using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace Dhampir;

/// Dark copies of the pose he has just left, for a third of a second. They exist only while he moves
/// faster than a man can, so the rest of the time he is simply still.
internal static class Afterimage
{
    private const float Life = 0.32f, Every = 0.045f;
    private static readonly List<(GameObject go, Mesh mesh, Material material, float born)> Ghosts = new();
    private static readonly int Alpha = Shader.PropertyToID("_DitherAlpha");
    private static float _next;

    internal static void Leave(Puppet p, bool blood)
    {
        if (Time.time < _next || Ghosts.Count > 60) return;
        _next = Time.time + Every;
        Copy(p, blood, Vector3.zero, 0f);
    }

    /// He was there and is now here: figures along the line between, the first to fade being the first he left.
    internal static void Trail(Puppet p, bool blood, Vector3 way)
    {
        var n = Mathf.Clamp(Mathf.CeilToInt(way.magnitude / 0.9f), 2, 6);
        for (var i = 0; i < n; i++) Copy(p, blood, way * i / n, 0.05f * i);
    }

    private static void Copy(Puppet p, bool blood, Vector3 offset, float later)
    {
        if (p.Figure != null)
        {
            var (mesh, at) = p.Figure.Outline();
            Leave(mesh, at, p.Parts.Values.First().GetComponent<Renderer>(), blood, offset, later, true);
            return;
        }
        foreach (var part in p.Parts.Values)
        {
            if (!part.activeInHierarchy) continue;
            var r = part.GetComponent<SkinnedMeshRenderer>();
            var mesh = new Mesh();
            r.BakeMesh(mesh); // the baked points already include the model's scale
            Leave(mesh, part.transform, r, blood, offset, later, false);
        }
    }

    private static void Leave(Mesh mesh, Transform at, Renderer like, bool blood, Vector3 offset, float later, bool plain)
    {
        var go = new GameObject("DhampirAfterimage") { layer = at.gameObject.layer };
        go.transform.SetPositionAndRotation(at.position + offset, at.rotation);
        go.AddComponent<MeshFilter>().sharedMesh = mesh;
        var material = new Material(like.sharedMaterial);
        if (plain) foreach (var n in new[] { "_BaseColorMap", "_NormalMap", "_MaskMap" }) material.SetTexture(n, null); // an outline has no cloth
        // Of the drawn man there is left what a wet brush leaves: his outline in ink, blue at night, red when the blood shows.
        material.SetColor("_BaseColor", plain ? blood ? new Color(0.16f, 0.004f, 0.012f) : new Color(0.012f, 0.018f, 0.04f) : blood ? new Color(0.75f, 0.10f, 0.14f) : new Color(0.35f, 0.40f, 0.55f));
        if (plain) foreach (var (n, x) in new[] { ("_Metallic", 0f), ("_Smoothness", 0f), ("_SmoothnessRemapMax", 0f), ("_SmoothnessRemapMin", 0f), ("_MetallicRemapMax", 0f) }) if (material.HasProperty(n)) material.SetFloat(n, x);
        material.SetColor("_EmissiveColor", Color.black);
        material.SetFloat(Alpha, 0.55f);
        var m = go.AddComponent<MeshRenderer>();
        m.sharedMaterial = material;
        m.renderingLayerMask = like.renderingLayerMask;
        m.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        Ghosts.Add((go, mesh, material, Time.time + later));
    }

    internal static void Tick()
    {
        for (var i = Ghosts.Count - 1; i >= 0; i--)
        {
            var g = Ghosts[i];
            var k = (Time.time - g.born) / Life;
            if (k < 1f && g.go != null) { g.material.SetFloat(Alpha, 0.55f * (1f - Mathf.Max(k, 0f))); continue; }
            Drop(g);
            Ghosts.RemoveAt(i);
        }
    }

    internal static void Clear()
    {
        foreach (var g in Ghosts) Drop(g);
        Ghosts.Clear();
    }

    private static void Drop((GameObject go, Mesh mesh, Material material, float born) g)
    {
        if (g.go != null) Object.Destroy(g.go);
        Object.Destroy(g.mesh);
        Object.Destroy(g.material);
    }
}
