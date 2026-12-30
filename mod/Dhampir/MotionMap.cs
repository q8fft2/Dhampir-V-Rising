using System;
using System.Collections.Generic;
using UnityEngine;

namespace Dhampir;

/// How far a borrowed motion is bent towards the hunter's own bearing. The clips belong to a feral vampire
/// who leans and swings; he stands straight, keeps his arms quiet and lets the blade trail behind him.
internal readonly struct Bearing
{
    internal readonly float Upright, Calm, Trail, Life, Reach; // of a loop's own movement: how much his body keeps, how far his legs go
    internal Bearing(float upright, float calm = 0f, float trail = 0f, float life = 1f, float reach = 1f) { Upright = upright; Calm = calm; Trail = trail; Life = life; Reach = reach; }
}

/// Which motion answers each situation, and the timing of a blow. A blow has a wind-up, a cut and a
/// recovery; each clip is stretched over the matching part of the cast, so the blade lands when the game
/// deals the damage.
internal static class MotionMap
{
    internal readonly struct Blow
    {
        internal readonly string Windup, Cut, Recovery;
        internal readonly Bearing Bearing;
        internal Blow(string windup, string cut, string recovery, float upright = 0.25f) { Windup = windup; Cut = cut; Recovery = recovery; Bearing = new Bearing(upright); }
        internal Blow(string family, float upright = 0.25f) : this(family + "_Antip", family + "_Exec", family + "_Post", upright) { }
    }

    // Ability group -> blows, taken in turn so that no two cuts in a row look the same.
    private static readonly Dictionary<int, Blow[]> Abilities = new()
    {
        [-2097352908] = new Blow[] { new("1H_Standing_Swing01"), new("1H_Standing_Swing02"), new("Rapier_Combo03") }, // plain sword cut
        [-847327302] = new Blow[] { new("2H_Standing_HeavySwing01"), new("1H_WideSwing"), new("2H_Standing_HeavySwing02") }, // crimson arc
        [364141768] = new Blow[] { new("1H_Secondary03"), new("2H_Standing_Swing01") },  // shockwave
        [-1473399128] = new Blow[] { new("1H_Secondary04") },                           // fast shockwave
        [-2126197617] = new Blow[] { new("2H_DashStrike") },                            // dash and cleave
        [-2029046970] = new Blow[] { new("2H_Cyclone02") },                             // whirlwind
        [851287157] = new Blow[] { new("ChaosBoltLeft_Standing", 0.5f) },               // the left hand
        [-618038480] = new Blow[] { new("Dash03_Antip", "VampireFemale_1H_JumpLeft_Reg", "Dash04_Post", 0.5f) },  // step to the left
        [1915068828] = new Blow[] { new("Dash03_Antip", "VampireFemale_1H_JumpRight_Reg", "Dash04_Post", 0.5f) }, // step to the right
        [401668748] = new Blow[] { new("Dash03_Antip", "Dash04_Exec", "Dash04_Post") }, // dash
    };

    // The unit this one was made from still names its own actions; the same blows answer those.
    private static readonly Dictionary<string, Blow> Base = new()
    {
        ["Chop"] = new("2H_Standing_HeavySwing01"),
        ["Swing01"] = new("1H_Standing_Swing01"),
        ["Swing02"] = new("1H_Standing_Swing02"),
        ["Swing03"] = new("1H_WideSwing"),
    };

    internal static readonly Bearing Standing = new(0.6f, 0.35f), Walking = new(0.75f, 0.55f), Running = new(0.5f, 0.35f, 1f, 0.7f, 0.74f); // the game runs at 6.6 m/s, he at 3.6: with their stride he would float

    private const float CutTime = 0.2f; // seconds from the first frame of the cut to its end

    /// count: how often he has used this ability, which picks the variant. elapsed: seconds since it began.
    /// cast and post: the game's own durations of its two halves.
    internal static bool TryFindAbility(int group, int count, float elapsed, float cast, float post, out string motion, out float at, out Bearing bearing)
    {
        motion = null;
        at = 0f;
        bearing = default;
        if (!Abilities.TryGetValue(group, out var blows)) return false;
        cast = Math.Max(cast, 0.05f);
        post = Math.Max(post, 0.55f);
        if (elapsed > cast + post) return false;
        var b = blows[Math.Abs(count) % blows.Length];
        bearing = b.Bearing;
        if (elapsed < cast) { motion = b.Windup; at = Gather(elapsed / cast, (Dancer.Shared?.Length(b.Windup) ?? 0.4f) / cast); return true; }
        var since = elapsed - cast;
        if (since < CutTime) { motion = b.Cut; at = since / CutTime; return true; }
        motion = b.Recovery;
        at = Settle((since - CutTime) / (post - CutTime));
        return true;
    }

    /// How heavy the blade of a blow sounds: the arc wholly, a cut in passing less, a plain cut half; what is no blow of the sword not at all.
    internal static float Weight(int group) => group switch { -847327302 => 1f, 401668748 or -2126197617 => 0.8f, -2097352908 => 0.5f, _ => 0f };

    /// The instant in which one of his own abilities lands.
    internal static bool IsBurst(int group, float elapsed, float cast) => Abilities.ContainsKey(group) && elapsed > cast * 0.9f && elapsed < cast + 0.30f;

    // His timing, after the film: he is in position early and waits, the cut itself is over in an
    // instant, and he stays in its last line before he straightens up.
    // natural: the wind-up clip's own length as a share of the cast. A long clip fills the cast; a short one
    // is over early and he waits in it, still sinking a little, never frozen.
    private static float Gather(float k, float natural)
    {
        var there = Mathf.Clamp(natural * 1.25f, 0.35f, 0.85f);
        if (k >= there) return 0.90f + 0.10f * (k - there) / (1f - there);
        var x = 1f - k / there;
        return 0.90f * (1f - x * x);
    }
    internal static float Settle(float k) => k < 0.35f ? 0.06f * k / 0.35f : 0.06f + 0.94f * Smooth((k - 0.35f) / 0.65f);
    private static float Smooth(float k) => k * k * (3f - 2f * k);

    /// Both start with the hand on a hilt behind the right shoulder: one ends in a stance, the other, played
    /// backwards, begins from a quiet one. Found by measuring every loaded clip (client command "reach").
    internal const string Draw = "2H_EquipReady", Sheathe = "2H_EquipIdle";
    internal const float Slide = 0.35f; // share of either clip in which the blade comes free
    private const float Grasp = 0.35f, Drawing = 0.35f; // of the unit's own drawing action: the slow reach, then the quick draw

    private static readonly HashSet<string> Unknown = new();

    /// action: clip name of the hidden model, e.g. NPCMilitiaLeader_VampireHunterVampireHunter_Chop_Exec
    internal static bool TryFindBase(string action, float progress, out string motion, out float at, out Bearing bearing)
    {
        motion = null;
        at = 0f;
        bearing = default;
        var cut = action.IndexOf("HunterVampireHunter_", StringComparison.Ordinal);
        if (cut < 0) return false;
        var key = action[(cut + "HunterVampireHunter_".Length)..];
        if (key is "Idle" or "Ready" or "Walk" or "Run") return false;
        if (key == "UnSheathe_OnAggro") { motion = Draw; at = Mathf.Clamp01((progress - Grasp) / Drawing); bearing = new Bearing(0.45f); return true; }
        var phase = key.LastIndexOf('_');
        if (phase > 0 && Base.TryGetValue(key[..phase], out var b))
        {
            bearing = b.Bearing;
            switch (key[(phase + 1)..])
            {
                case "Antip": motion = b.Windup; at = Gather(progress, 1f); return true;
                case "Exec": motion = b.Cut; at = progress; return true;
                case "Post": motion = b.Recovery; at = Settle(progress); return true;
            }
        }
        if (Unknown.Add(key)) Plugin.Logger.LogWarning($"DHAMPIR no motion for '{key}'");
        return false;
    }

    private static readonly string[] Walks = { "Unarmed_Walk_Forward", "Unarmed_Walk_ForwardRight", "Unarmed_StrafeWalk_Right", "Unarmed_Walk_BackwardRight", "Unarmed_Walk_Backward", "Unarmed_Walk_BackwardLeft", "Unarmed_StrafeWalk_Left", "Unarmed_Walk_ForwardLeft" };
    internal static bool IsRun(string clip) => clip != null && Array.IndexOf(Runs, clip) >= 0;
    internal static readonly string[] Runs = { "Unarmed_Run_Forward", "Unarmed_Run_ForwardRight", "Unarmed_Strafe_Right", "Unarmed_Run_BackwardRight", "Unarmed_Run_Backward", "Unarmed_Run_BackwardLeft", "Unarmed_Strafe_Left", "Unarmed_Run_ForwardLeft" };

    /// move: ground velocity in his own space, x to his right and z ahead.
    internal static string Gait(Vector3 move, bool run = true)
    {
        var turn = Mathf.RoundToInt(Mathf.Atan2(move.x, move.z) * Mathf.Rad2Deg / 45f);
        return (run ? Runs : Walks)[(turn + 8) % 8];
    }
}
