using System;
using ProjectM;
using ProjectM.Scripting;
using Stunlock.Core;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Transforms;
using UnityEngine;
using UnityEngine.Rendering.HighDefinition;

namespace Dhampir;

/// He sinks, and is gone upward. The moon comes down where he will: a pool of pale light with his shadow in it. It goes
/// after the one he means, stops, closes, and he falls into it with the sword first. Whoever has left the light by then
/// is not touched. The server moves him and deals the blow; every screen shows it from the three marks he carries.
internal static class Leap
{
    internal const float Crouch = 0.42f, Follow = 0.45f, Fixed = 0.68f; // he sinks; the light goes after his opponent; the light stands
    internal const float Kneel = 0.35f;    // after the blow, before he can do anything else
    private const float Speed = 3.6f;      // of the light over the ground: a little slower than a vampire runs, so whoever keeps running stays ahead of it
    private const float Radius = 2.6f;     // of the light once it stands
    private const float Reach = 2.2f;      // of the blow, from his middle to the edge of a body: whoever stands outside the light is not touched
    private const float Factor = 1.9f;     // of his power

    private static readonly PrefabGUID Sinking = new(227784838);  // Buff_General_Immaterial, with nothing of it left but the name
    private static readonly PrefabGUID Above = new(-99719403);    // AB_Blackfang_Morgana_TravelToPosition_ImmaterialBuff: cannot be touched, shows no name
    private static readonly PrefabGUID Landing = new(1800681949); // AB_Vampire_Sword_Whirlwind_Spin_LastHit: one blow all round, over in an instant

    // ---- server

    internal sealed class Flight
    {
        internal int Stage; // 0: on the ground, 1: sinking, 2: above
        internal float Since, Down;
        internal float3 Mark;
        internal Entity Target;
        internal bool Grand; // the last of the night: slower, wider, heavier
        internal bool On => Stage != 0;
    }

    internal static bool Mark(EntityManager em, ServerGameManager game, Entity e, PrefabGUID what, float seconds, out Entity buff, Entity by = default)
    {
        if (!game.TryInstantiateBuffEntityImmediate(by == default ? e : by, e, what, out buff)) return false;
        var life = new LifeTime { Duration = seconds, EndAction = LifeTimeEndAction.Destroy };
        if (em.HasComponent<LifeTime>(buff)) em.SetComponentData(buff, life); else em.AddComponentData(buff, life);
        return true;
    }

    internal static void Begin(EntityManager em, ServerGameManager game, Entity e, Entity target, Flight f, float crouch, float now, bool grand = false)
    {
        (f.Stage, f.Since, f.Down, f.Target, f.Grand) = (1, now, now + crouch, target, grand);
        f.Mark = em.GetComponentData<Translation>(e).Value;
        if (crouch > 0f && Mark(em, game, e, Sinking, crouch + 0.1f, out var sign) && em.HasComponent<BuffModificationFlagData>(sign))
            em.SetComponentData(sign, new BuffModificationFlagData()); // while he sinks he can be struck
    }

    /// Every frame of it. False once he stands on the ground again.
    internal static bool Carry(EntityManager em, ServerGameManager game, Entity e, Flight f, float now)
    {
        var (follow, stands) = f.Grand ? (Night.Follow, Night.Fixed) : (Follow, Fixed);
        var there = em.Exists(f.Target) && em.HasComponent<Health>(f.Target) && !em.GetComponentData<Health>(f.Target).IsDead;
        if (f.Stage == 1)
        {
            if (now < f.Down) return true;
            Mark(em, game, e, Above, follow + stands, out _);
            (f.Stage, f.Since, f.Down) = (2, now, now + follow + stands);
            if (there) Move(em, f, em.GetComponentData<Translation>(f.Target).Value);
        }
        else if (there && now < f.Since + follow)
        {
            var to = em.GetComponentData<Translation>(f.Target).Value;
            var way = to - f.Mark;
            var step = Speed * Time.deltaTime;
            Move(em, f, math.length(way) <= step ? to : f.Mark + math.normalize(way) * step);
        }
        DevConsole.Place(em, e, f.Mark);
        if (now < f.Down) return true;
        f.Stage = 0;
        if (!there) return false;
        Strike(em, game, e, f.Grand ? Night.Fall : Factor, null, default, f.Grand ? Reach + Wider : Reach);
        return false;
    }

    private const float Wider = 0.6f; // metres more, for the light and the blow of the last fall

    /// One blow of his, of any shape, so far off from where he stands: a part of the game's own whirlwind, changed in this one copy.
    internal static void Strike(EntityManager em, ServerGameManager game, Entity e, float factor, ProjectM.Physics.TriggerShape? shape, float3 offset, float radius = 0f, quaternion? turn = null)
    {
        var blow = game.InstantiateEntityImmediate(e, Landing);
        if (blow == Entity.Null) return;
        var hits = em.GetBuffer<HitColliderCast>(blow);
        for (var i = 0; i < hits.Length; i++) { var h = hits[i]; if (shape is { } s) { h.Shape = s; h.Offset = offset; } else h.Shape.RadiusOrWidth = radius; hits[i] = h; }
        var harms = em.GetBuffer<DealDamageOnGameplayEvent>(blow);
        for (var i = 0; i < harms.Length; i++) { var h = harms[i]; h.Parameters.MainFactor = factor; harms[i] = h; }
        if (turn is not { } q) return;
        if (em.HasComponent<GetOwnerRotation>(blow)) em.RemoveComponent<GetOwnerRotation>(blow); // it would point where he aims, at his opponent; it has to lie along the hair
        em.SetComponentData(blow, new Rotation { Value = q });
    }

    private static void Move(EntityManager em, Flight f, float3 to)
    {
        if (Castles.Claimed(em.World, to) == Entity.Null) f.Mark = to; // never onto anybody's ground
    }

    // ---- every screen

    private const float Rise = 0.26f, Drop = 0.15f, Height = 15f;
    private static float _sank = -99f, _rose = -99f, _fell = -99f;
    private static Vector3 _from, _mark;
    private static bool _warned, _broken;
    private static HDAdditionalLightData _moon;

    private static bool _grand;           // the one that ends the night
    internal static float Trail => _grand ? Night.Follow : Follow;
    internal static float Up => _grand ? Night.Follow + Night.Fixed : Follow + Fixed;

    /// Out of sight, or on the way there or back.
    internal static bool Airborne => Time.time - _rose < Up + 0.1f;

    internal static Vector3 Place => _mark;
    internal static float Fell => _fell;

    /// Reads his marks. Called before anything else is made of his movement; true while the leap decides where he is seen.
    internal static bool Watch(EntityManager em, Entity him, Vector3 before, Vector3 now)
    {
        bool sinking = false, above = false;
        if (em.HasBuffer<BuffBuffer>(him))
        {
            var marks = em.GetBuffer<BuffBuffer>(him);
            for (var i = 0; i < marks.Length; i++)
            {
                var g = marks[i].PrefabGuid;
                sinking |= g == Sinking;
                above |= g == Above;
            }
        }
        var t = Time.time;
        if (sinking && !above && t - _sank > 1f && !Airborne) _sank = t;
        if (above && !Airborne)
        {
            (_rose, _from, _warned, _fell, _grand) = (t, before, false, -99f, Nightfall.Grand);
            if (!_grand) Sound.Gust();
            Silence.Hold(Up - 0.05f); // the night waits with whoever stands in the light
        }
        if (Airborne) _mark = now;
        Shine(t);
        if (Airborne && !_warned && t - _rose >= 0.15f) { // the light is there for anybody to see
            _warned = true; Sparring.Warn(now); }
        if (t - _rose >= Up && _fell < _rose) { _fell = _rose + Up; Sound.Gust(); if (_grand) Sound.Play("earth", now, 1f, 16f, 90f); else Sound.Play("step0", now, 1f, 9f, 60f, 0.5f); }
        return Airborne;
    }

    /// Where he is seen, and in which pose. casting: he has begun something else, which ends the pose.
    internal static bool Pose(Puppet p, Quaternion facing, bool casting, bool blood)
    {
        var t = Time.time;
        var root = p.Root.transform;
        var up = t - _rose;
        if (up < Up)
        {
            p.Drawn = 1f;
            var fall = up - (Up - Drop);
            if (up < Rise)
            {
                var k = up / Rise;
                root.SetPositionAndRotation(_from + Vector3.up * (Height * k * k) + (_mark - _from) * (0.25f * k), facing);
                p.Bearing = new Bearing(0f);
                p.Lift = 0.6f;
                if (p.Play("Leap01_Travel", false, 0.06f)) p.Seek(k);
                Afterimage.Leave(p, blood);
            }
            else if (fall < 0f) root.position = _mark + Vector3.up * 60f; // nowhere to be seen
            else
            {
                var k = Mathf.Clamp01(fall / Drop);
                root.SetPositionAndRotation(_mark + (1f - k) * (Vector3.up * Height - facing * Vector3.forward * 5f), facing);
                p.Bearing = new Bearing(0f);
                p.Lift = 1.6f;
                if (p.Play("2H_JumpAttack_Antip", false, 0.02f)) p.Seek(1f);
                Afterimage.Leave(p, blood);
            }
            return true;
        }
        var down = t - _fell;
        if (down < 1.3f && !casting && !_grand)
        {
            p.Bearing = new Bearing(0.15f);
            if (down < 0.12f) { if (p.Play("2H_JumpAttack_Exec", false, 0.02f)) p.Seek(down / 0.12f); }
            else if (p.Play("2H_JumpAttack_Post", false, 0.05f)) p.Seek(MotionMap.Settle((down - 0.12f) / 1.18f));
            return true;
        }
        if (t - _sank < Crouch + 0.1f && _rose < _sank)
        {
            p.Drawn = 1f;
            p.Bearing = new Bearing(0.2f);
            if (p.Play("2H_JumpAttack_Antip", false, 0.12f)) p.Seek(0.45f * Mathf.Clamp01((t - _sank) / Crouch));
            return true;
        }
        return false;
    }

    /// The light: wide and pale while it follows, narrow and hard once it stands, gone as soon as he is there.
    /// The light with his shadow in it takes a quarter of a second to draw: made after the login, not when he first rises.
    internal static bool Prepare()
    {
        if (_moon != null || _broken) return !_broken;
        try { _moon = Make(); _moon.gameObject.SetActive(false); }
        catch (Exception x) { _broken = true; Plugin.Logger.LogError($"DHAMPIR no moonlight: {x}"); }
        return !_broken;
    }

    private static void Shine(float t)
    {
        var up = Held ? Trail + 0.3f : t - _rose;
        if (Held) _mark = Presence.At;
        var on = up > 0.1f && up < Up + 0.2f;
        if (!on) { if (_moon != null && _moon.gameObject.activeSelf) _moon.gameObject.SetActive(false); return; }
        if (!Prepare()) return;
        _moon.gameObject.SetActive(true);
        var stands = Mathf.Clamp01((up - Trail) / 0.16f);
        var gone = Mathf.Clamp01((up - Up) / 0.2f);
        _moon.transform.position = _mark + Vector3.up * Height;
        var wide = _grand ? Radius + Wider : Radius;
        var radius = Mathf.Lerp(wide * 1.45f, wide, stands);
        _moon.SetSpotAngle(2f * Mathf.Rad2Deg * Mathf.Atan(radius / Height / 0.94f), 100f);
        _moon.SetIntensity(Glare * Dark.Gain * Mathf.Lerp(0.35f, 1f, stands) * Mathf.Clamp01((up - 0.1f) / 0.15f) * (1f - gone), LightUnit.Candela);
    }

    internal static float Glare = 300000f; // development: client command "moon"

    internal static bool Held;            // development: the light stands on the player until told otherwise

    private static HDAdditionalLightData Make()
    {
        var go = new GameObject("DhampirMoon") { hideFlags = HideFlags.HideAndDontSave };
        go.transform.rotation = Quaternion.LookRotation(Vector3.down, Vector3.forward);
        var light = go.AddComponent<Light>();
        light.type = LightType.Spot;
        light.color = new Color(0.74f, 0.84f, 1f);
        light.shadows = LightShadows.None;
        var hd = go.AddComponent<HDAdditionalLightData>();
        hd.SetRange(Height * 2f);
        hd.SetCookie(Shadow());
        return hd;
    }

    /// Light with a hard rim, and in it a man with a broad hat and a cape spread like wings.
    private static Texture2D Shadow()
    {
        const int n = 256;
        var pixels = new Color32[n * n];
        for (var j = 0; j < n; j++)
            for (var i = 0; i < n; i++)
            {
                float lit = 0f;
                for (var s = 0; s < 4; s++) lit += Lit((i + 0.25f + 0.5f * (s & 1)) / n * 2f - 1f, (j + 0.25f + 0.5f * (s >> 1)) / n * 2f - 1f);
                var c = (byte)Mathf.Clamp(lit * 63.75f, 0f, 255f);
                pixels[j * n + i] = new Color32(c, c, c, 255);
            }
        var t = new Texture2D(n, n, TextureFormat.RGBA32, false, true) { hideFlags = HideFlags.HideAndDontSave, wrapMode = TextureWrapMode.Clamp };
        t.SetPixels32(pixels);
        t.Apply(false);
        return t;
    }

    private static float Lit(float x, float y)
    {
        var r = Mathf.Sqrt(x * x + y * y);
        if (r > 0.94f) return 0f;
        var a = Mathf.Abs(x);
        bool Oval(float cy, float rx, float ry) => x * x / (rx * rx) + (y - cy) * (y - cy) / (ry * ry) < 1f;
        var wing = a / 0.8f; // from his neck to the tip of a wing
        var top = 0.30f - 0.30f * Mathf.Pow(wing, 1.3f);
        var hem = -0.45f + 0.43f * Mathf.Pow(wing, 1.6f) + 0.13f * Mathf.Abs(Mathf.Sin(a * Mathf.PI / 0.2667f)); // it hangs in points
        var dark = a < 0.8f && y < top && y > hem || Oval(0.49f, 0.085f, 0.12f) || Oval(0.42f, 0.25f, 0.06f) || Oval(0.33f, 0.09f, 0.11f);
        return dark ? 0.05f : Mathf.Lerp(0.5f, 1f, Mathf.InverseLerp(0.80f, 0.92f, r));
    }

    internal static void Clear()
    {
        if (_moon != null) UnityEngine.Object.Destroy(_moon.gameObject);
        _moon = null;
    }
}
