using System;
using System.Collections.Generic;
using System.Linq;
using Unity.Entities;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;

namespace Dhampir;

/// A bare copy of the game's vampire skeleton, never drawn, that plays the game's own clips when and how
/// this mod asks. The game keeps the originals; nothing of them is stored in the mod.
internal sealed class Dancer
{
    internal static Dancer Shared { get; private set; }

    private readonly GameObject _rig;
    private PlayableGraph _graph;
    private PlayableOutputHandle _output; // handles only: the usual wrappers are stripped from this game
    private readonly Dictionary<string, (AnimationClip clip, PlayableHandle play)> _clips = new();
    private readonly Dictionary<string, float> _missing = new(); // clip -> when to look for it again
    internal readonly Dictionary<string, Transform> Bones = new();
    internal readonly Dictionary<string, (Vector3 p, Quaternion r)> Bind;

    private static readonly string[] Needed = new[] { "Shoulder", "Elbow", "Wrist", "Middle01", "Hip", "Knee", "Ankle" }.SelectMany(b => new[] { $"Left_{b}_JNT", $"Right_{b}_JNT" }).Concat(new[] { "Pelvis_JNT", "Chest_JNT", "Head_JNT" }).ToArray();

    internal static string Describe() => Shared == null ? "none" : $"bones={Shared.Bones.Count} bind={Shared.Bind.Count} clips used={string.Join(",", Shared._clips.Keys)} missing={string.Join(",", Shared._missing.Keys)}";

    /// The player's own model supplies the skeleton. Without it the hunter keeps the motions of his disc.
    internal static void Prepare(World world)
    {
        if (Shared != null && Shared._rig != null) return;
        Shared = null;
        var host = Stage.PlayerModel(world);
        if (host == null) return;
        var from = host.GetComponentsInChildren<Animator>(true).OrderByDescending(a => a.runtimeAnimatorController == null ? 0 : a.runtimeAnimatorController.animationClips.Length).FirstOrDefault();
        if (from == null || from.avatar == null) return;
        // The player's body is put together piece by piece after a login, and each piece knows only its own bones.
        var rest = new Dictionary<string, (Vector3 p, Quaternion r)>();
        foreach (var piece in host.GetComponentsInChildren<SkinnedMeshRenderer>(true).Where(r => r.sharedMesh != null).OrderByDescending(r => r.bones.Length))
        {
            var binds = piece.sharedMesh.bindposes;
            var bones = piece.bones;
            for (var i = 0; i < bones.Length && i < binds.Length; i++)
            {
                if (bones[i] == null) continue;
                var m = binds[i].inverse;
                rest.TryAdd(bones[i].name, (m.GetColumn(3), Quaternion.LookRotation(m.GetColumn(2), m.GetColumn(1))));
            }
        }
        if (Needed.Any(b => !rest.ContainsKey(b))) return; // not all there yet; asked again shortly
        Shared = new Dancer(from, rest);
        Plugin.Logger.LogInfo($"DHAMPIR dancer ready: {Describe()} from {from.name}");
    }

    internal static void Drop()
    {
        if (Shared == null) return;
        if (Shared._graph.IsValid()) Shared._graph.Destroy();
        if (Shared._rig != null) UnityEngine.Object.Destroy(Shared._rig);
        Shared = null;
    }

    private Dancer(Animator from, Dictionary<string, (Vector3 p, Quaternion r)> rest)
    {
        Bind = rest;
        _rig = new GameObject("DhampirDancer") { hideFlags = HideFlags.HideAndDontSave };
        for (var i = 0; i < from.transform.childCount; i++)
            if (from.transform.GetChild(i).name.EndsWith("_JNT")) Copy(from.transform.GetChild(i), _rig.transform);
        // Bones the clips do not touch have to rest where the modeller left them. Parents come first.
        foreach (var (name, t) in Bones)
            if (Bind.TryGetValue(name, out var b)) t.SetPositionAndRotation(b.p, b.r);
        var animator = _rig.AddComponent<Animator>();
        from.avatar.hideFlags |= HideFlags.DontUnloadUnusedAsset;
        animator.avatar = from.avatar;
        animator.applyRootMotion = false;
        animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
        _graph = PlayableGraph.Create("DhampirDancer");
        _graph.SetTimeUpdateMode(DirectorUpdateMode.Manual);
        if (!AnimationPlayableGraphExtensions.InternalCreateAnimationOutput(ref _graph, "pose", out _output)) throw new InvalidOperationException("no animation output");
        AnimationPlayableOutput.InternalSetTarget(ref _output, animator);
        _graph.Play();
    }

    private void Copy(Transform from, Transform parent)
    {
        var t = new GameObject(from.name) { hideFlags = HideFlags.HideAndDontSave }.transform;
        t.SetParent(parent, false);
        t.localPosition = from.localPosition;
        t.localRotation = from.localRotation;
        t.localScale = from.localScale;
        Bones.TryAdd(from.name, t);
        for (var i = 0; i < from.childCount; i++)
            if (from.GetChild(i).name.EndsWith("_JNT")) Copy(from.GetChild(i), t);
    }

    internal bool Has(string name) => Find(name);

    internal float Length(string name) => Find(name) ? _clips[name].clip.length : 0f;

    /// Short names belong to the vampire's own set; any other clip the game has loaded works by its full name.
    private bool Find(string name)
    {
        if (_clips.TryGetValue(name, out var known) && known.clip != null) return true;
        if (_missing.TryGetValue(name, out var again) && Time.realtimeSinceStartup < again) return false;
        if (!Known(name, out var clip) && Time.realtimeSinceStartup > _listed + 3f) { List(); Known(name, out clip); }
        if (clip == null) { if (_missing.TryAdd(name, 0f)) Plugin.Logger.LogWarning($"DHAMPIR clip '{name}' is not loaded"); _missing[name] = Time.realtimeSinceStartup + 3f; return false; }
        _missing.Remove(name);
        clip.hideFlags |= HideFlags.DontUnloadUnusedAsset;
        _clips[name] = (clip, AnimationClipPlayable.CreateHandle(_graph, clip));
        return true;
    }

    // Asking the engine for one clip means walking through all it has loaded, more than a second long. They are listed once.
    private static readonly Dictionary<string, AnimationClip> Listed = new();
    private static float _listed = -99f;

    private static bool Known(string name, out AnimationClip clip) => (Listed.TryGetValue(name, out clip) || Listed.TryGetValue("VampireMale_" + name, out clip)) && clip != null;

    private static void List()
    {
        var began = Measure.Now;
        Listed.Clear();
        foreach (var c in Resources.FindObjectsOfTypeAll<AnimationClip>()) Listed.TryAdd(c.name, c);
        _listed = Time.realtimeSinceStartup;
        Plugin.Logger.LogInfo($"DHAMPIR {Listed.Count} motions listed in {(Measure.Now - began) * 1000.0 / System.Diagnostics.Stopwatch.Frequency:F0} ms");
    }

    /// Puts the skeleton into a clip's pose at a time in seconds.
    internal void Pose(string name, float time)
    {
        if (!Find(name)) return;
        var h = _clips[name].play;
        _output.SetSourcePlayable(h, 0);
        h.SetTime(time);
        h.SetTime(time); // twice: the first call alone would leave the old time as the frame's start
        _graph.Evaluate(0f);
    }
}
