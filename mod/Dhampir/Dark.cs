using System;
using System.Collections.Generic;
using System.Linq;
using Il2CppInterop.Runtime;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.HighDefinition;

namespace Dhampir;

/// The night taken away. The game's own picture is turned down, blue going last, by a post-processing volume of his;
/// the lamps around him go out one after another, the nearest first. Nothing of the game's settings is touched, and
/// everything comes back by itself if nobody asks for the dark any more.
internal static class Dark
{
    private static Volume _volume;
    private static ColorAdjustments _color;
    private static Vignette _edge;
    private static bool _broken;
    internal static float Level { get; private set; } // 0: the game's own picture, 1: nothing is left but the shape of things
    internal const float Stops = 1.75f;                // how many times the picture is halved at 1
    internal static float? Held;                      // development
    internal static float Frame;                      // for a moment the picture is a drawing in ink: 0 to 1

    /// How much brighter something of his has to be to look as it would without the dark.
    internal static float Gain => Mathf.Pow(2f, Stops * Level);

    internal static bool Prepare()
    {
        if (_volume != null || _broken) return !_broken;
        try
        {
            var go = new GameObject("DhampirDark") { hideFlags = HideFlags.HideAndDontSave };
            var mask = Camera.main?.GetComponent<HDAdditionalCameraData>()?.volumeLayerMask.value ?? 1;
            for (var i = 0; i < 32; i++) if ((mask & 1 << i) != 0) { go.layer = i; break; }
            _volume = go.AddComponent<Volume>();
            _volume.isGlobal = true;
            _volume.priority = 5000f;
            _volume.weight = 0f;
            var profile = ScriptableObject.CreateInstance<VolumeProfile>();
            _color = profile.Add(Il2CppType.Of<ColorAdjustments>(), false).Cast<ColorAdjustments>();
            _edge = profile.Add(Il2CppType.Of<Vignette>(), false).Cast<Vignette>();
            _volume.sharedProfile = profile;
            Plugin.Logger.LogInfo($"DHAMPIR dark: layer {go.layer} of {mask:x}");
        }
        catch (Exception x) { _broken = true; Plugin.Logger.LogError($"DHAMPIR no dark: {x}"); }
        return !_broken;
    }

    /// Asked for anew every frame.
    internal static void Set(float level) => _asked = level;
    private static float _asked;

    internal static void Tick()
    {
        var to = Held ?? _asked;
        _asked = 0f;
        Level = Mathf.MoveTowards(Level, to, Time.deltaTime * (to > Level ? 2.5f : 0.7f));
        if (Level <= 0f && Frame <= 0f) { if (_volume != null && _volume.weight > 0f) _volume.weight = 0f; return; }
        if (!Prepare()) return;
        _volume.weight = 1f;
        _color.postExposure.Override(-Stops * Level);
        _color.colorFilter.Override(Color.Lerp(Color.white, new Color(0.55f, 0.78f, 1.35f), Level));
        _color.saturation.Override(Mathf.Lerp(-45f * Level, -100f, Frame));
        _color.contrast.Override(Mathf.Lerp(12f * Level, 100f, Frame));
        _edge.intensity.Override(0.38f * Level);
        _edge.smoothness.Override(0.6f);
        Frame = Mathf.MoveTowards(Frame, 0f, Time.deltaTime / 0.09f);
    }

    // ---- the lamps

    private sealed class Lamp { internal HDAdditionalLightData Light; internal float Was, Far; internal bool Out; }
    private static readonly List<Lamp> Lamps = new();

    /// What burns around him, the nearest first.
    internal static int Gather(Vector3 him, float within)
    {
        Relight();
        foreach (var l in UnityEngine.Object.FindObjectsOfType<HDAdditionalLightData>())
        {
            if (!l.isActiveAndEnabled || l.name.StartsWith("Dhampir")) continue;
            var light = l.GetComponent<Light>();
            if (light == null || light.type == LightType.Directional) continue;
            var far = Vector3.Distance(l.transform.position, him);
            if (far < within) Lamps.Add(new Lamp { Light = l, Was = l.lightDimmer, Far = far });
        }
        Lamps.Sort((a, b) => a.Far.CompareTo(b.Far));
        return Lamps.Count;
    }

    /// share of them that have gone out; says where each goes as it goes.
    internal static void Drink(float share, Action<Vector3> gone)
    {
        for (var i = 0; i < Lamps.Count; i++)
        {
            var l = Lamps[i];
            if (l.Light == null) continue;
            var on = i >= share * Lamps.Count;
            if (!on && !l.Out) { l.Out = true; gone?.Invoke(l.Light.transform.position); }
            if (l.Out) l.Light.lightDimmer = on ? l.Was : 0f;
            if (on) l.Out = false;
        }
    }

    internal static void Relight()
    {
        foreach (var l in Lamps) if (l.Light != null) l.Light.lightDimmer = l.Was;
        Lamps.Clear();
    }

    internal static string Describe() => $"level {Level:F2} asked {Held}, lamps {Lamps.Count}: " + string.Join(", ", Lamps.Take(12).Select(l => l.Light == null ? "gone" : $"{l.Light.name} {l.Far:F0} m {l.Light.intensity:F0}{(l.Out ? " out" : "")}"));

    internal static void Clear()
    {
        Relight();
        if (_volume != null) UnityEngine.Object.Destroy(_volume.gameObject);
        _volume = null;
        Level = Frame = 0f;
    }
}
