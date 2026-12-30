using System;
using System.Collections.Generic;
using System.Linq;
using ProjectM;
using ProjectM.Physics;
using ProjectM.Scripting;
using Stunlock.Core;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Transforms;
using UnityEngine;

namespace Dhampir;

/// The night holds its breath. Once in a fight, when a worthy opponent has brought him to a fifth of his health, he does
/// what he never does: he answers with all of it. Simon fills a place with light; he empties it. His left hand drinks
/// the wind, the lamps, whatever is thrown at it, and at last the sound. Then a white hair lies on the ground, and he has
/// passed along it before anybody hears him; up to three times, and once from above. It costs him: afterwards he kneels.
///
/// Whoever stands by the hand and cuts at him takes a thread from it, and the hand drinks from them meanwhile.
/// Everything that can wound lies on the ground beforehand, unmoving, for the time a hand that is not quick needs.
internal static class Night
{
    // the acts, in seconds
    internal const float Wound = 1.5f, Draws = 6f, Hush = 1.6f;
    internal const float Trace = 0.35f, After = 0.6f; // the hair goes after its opponent; he stands at the end of it with his back to them
    internal static float Kneels = 4.5f;                             // he pays. Only a film changes it
    internal static readonly float[] Stands = { 0.9f, 0.8f, 0.7f };  // the hair lies still
    internal const float Half = 11f, Wide = 0.5f;                    // of a hair: metres from its middle to an end; to either side of it a body is struck
    internal const float Follow = 0.9f, Fixed = 0.8f;                // the last fall is slower than the others, and wider
    internal const float Snap = 0.015f;                              // of his health: what it takes to cut a thread out of his hand
    internal const float Cut = 1.6f, Fall = 2.6f;                    // of his power
    private const float Reach = 14f, Near = 3.4f, Sip = 0.03f;       // the wind is felt; the hand drinks; the share of a life it takes in a second

    internal static readonly PrefabGUID Breath = new(-960097294);    // Buff_ComboBuffA: does nothing by itself, and reaches every screen
    internal static readonly PrefabGUID Hair = new(-1362537318);     // AB_Vampire_Cultist_Whittling_Buff, with other flags: he cannot be touched
    internal static readonly PrefabGUID Price = new(-1018709766);    // Buff_ComboBuffC
    private static readonly PrefabGUID Wind = new(2072256768);       // Buff_General_Slow

    /// How many threads are left in his hand, on both sides from the same number: his health now, and when he raised it.
    internal static int Left(float began, float now) => Math.Max(1, 3 - (int)((began - now) / Snap));

    // ---- server

    internal sealed class Hour
    {
        internal int Act;          // 0 none, 1 the breath, 2 a hair, 3 he stands behind them, 4 the fall, 5 the price
        internal bool Had;         // once in a fight
        internal bool Later;       // for a film: turned first, on his knees a moment after
        internal float Since, Health, Gust, Theirs;
        internal int Threads, Done;
        internal Entity Target;
        internal float3 Middle, Way, Aside, Spot;
        internal readonly HashSet<Entity> Swallowed = new();
        internal bool On => Act != 0;
    }

    /// He does not do it for a trifle, nor for a lucky stranger: they must have worn him down themselves, for a while, and stand before him.
    internal static bool Earned(EntityManager em, Entity e, Entity target) =>
        Phases.Left(em, e) <= 0.2f && Quarrels.Worthy(em, target) && Quarrels.Owed(target) is var (harm, since) && harm >= 0.4f && since >= 45f && Quarrels.Sees(em, e, target);

    internal static void Begin(EntityManager em, ServerGameManager game, Entity e, Entity target, Hour h, float now)
    {
        (h.Act, h.Had, h.Since, h.Target, h.Done, h.Health) = (1, true, now, target, 0, Phases.Left(em, e));
        h.Swallowed.Clear();
        Rooted(em, game, e, Breath, Wound + Draws + Hush + 0.3f);
        Plugin.Logger.LogInfo($"DHAMPIR night: the breath, at {h.Health:P0} against {Quarrels.Name(em, target)}");
    }

    /// Every frame of it. False once it is over.
    internal static bool Carry(EntityManager em, ServerGameManager game, Entity e, Hour h, Leap.Flight fall, float now)
    {
        var alive = em.Exists(h.Target) && em.HasComponent<Health>(h.Target) && !em.GetComponentData<Health>(h.Target).IsDead;
        var t = now - h.Since;
        var him = em.GetComponentData<Translation>(e).Value;
        switch (h.Act)
        {
            case 1:
                if (!alive && t > Wound) { Pay(em, game, e, h, now); return true; }
                if (t > Wound && t < Wound + Draws) Drink(em, game, e, h, him, now);
                if (t < Wound + Draws + Hush) return true;
                if (alive) h.Theirs = em.GetComponentData<Health>(h.Target).Value;
                h.Threads = Left(h.Health, Phases.Left(em, e));
                Plugin.Logger.LogInfo($"DHAMPIR night: {h.Threads} threads left at {Phases.Left(em, e):P1}, {h.Swallowed.Count} things swallowed");
                Next(em, game, e, h, now);
                return true;
            case 2:
                if (alive && t < Trace) h.Middle = em.GetComponentData<Translation>(h.Target).Value + h.Aside;
                Stand(em, e, h.Middle - h.Way * Half, h.Way);
                if (t < Trace + Stands[h.Done]) return true;
                Pass(em, game, e, h);
                (h.Act, h.Since) = (3, now);
                h.Done++;
                return true;
            case 3:
                Stand(em, e, h.Middle + h.Way * Half, h.Way);
                if (t < After) return true;
                Say(em, h, $"hair {h.Done}");
                if (alive && h.Done < h.Threads) { Next(em, game, e, h, now); return true; }
                if (!alive) { Pay(em, game, e, h, now); return true; }
                (h.Act, h.Since) = (4, now);
                Leap.Begin(em, game, e, h.Target, fall, 0f, now, true);
                return true;
            case 4:
                if (Leap.Carry(em, game, e, fall, now)) return true;
                Pay(em, game, e, h, now);
                return true;
            default:
                if (h.Later && t > 0.8f) { h.Later = false; Rooted(em, game, e, Price, Kneels); } // the screens kneel him as they see him turned at that moment
                Stand(em, e, h.Spot, h.Way); // the game would walk him round his opponent on his knees
                if (t > 0.3f && h.Done < 9) { h.Done = 9; Say(em, h, "the fall"); }
                if (t < Kneels) return true;
                h.Act = 0;
                Plugin.Logger.LogInfo("DHAMPIR night: over");
                return false;
        }
    }

    private static void Pay(EntityManager em, ServerGameManager game, Entity e, Hour h, float now)
    {
        (h.Act, h.Since) = (5, now);
        (h.Spot, h.Way) = (em.GetComponentData<Translation>(e).Value, math.mul(em.GetComponentData<Rotation>(e).Value, new float3(0f, 0f, 1f)));
        Rooted(em, game, e, Price, Kneels);
    }

    /// For a film: he pays here and now, turned that way, and stays so.
    internal static void Kneel(EntityManager em, ServerGameManager game, Entity e, Hour h, float3 way, float now)
    {
        (h.Act, h.Since, h.Done, h.Way, h.Spot, h.Later) = (5, now, 9, way, em.GetComponentData<Translation>(e).Value, true);
    }

    /// While this lasts he goes nowhere. To take his running from him was not enough: with all four speeds of a unit at nothing the
    /// game still walked him after his opponent, with his hand raised and even on his knees. This is the game's own word for it.
    internal static void Rooted(EntityManager em, ServerGameManager game, Entity e, PrefabGUID what, float seconds)
    {
        if (!Leap.Mark(em, game, e, what, seconds, out var mark)) return;
        var held = new BuffModificationFlagData { ModificationTypes = (long)BuffModificationTypes.MovementImpair };
        if (em.HasComponent<BuffModificationFlagData>(mark)) em.SetComponentData(mark, held); else em.AddComponentData(mark, held);
    }

    private static void Stand(EntityManager em, Entity e, float3 at, float3 way)
    {
        DevConsole.Place(em, e, at);
        em.SetComponentData(e, new Rotation { Value = quaternion.LookRotationSafe(way, math.up()) });
    }

    /// The wind goes towards the hand, and whatever is thrown at it goes in. Whoever comes near enough to cut him is drunk from.
    private static void Drink(EntityManager em, ServerGameManager game, Entity e, Hour h, float3 him, float now)
    {
        foreach (var p in DevConsole.All<Projectile>(em))
        {
            if (!em.HasComponent<Translation>(p) || h.Swallowed.Contains(p) || math.distance(em.GetComponentData<Translation>(p).Value, him) > 4.5f) continue;
            var owner = em.HasComponent<EntityOwner>(p) ? em.GetComponentData<EntityOwner>(p).Owner : Entity.Null;
            if (owner == e || owner == Entity.Null) continue;
            h.Swallowed.Add(p);
            ProjectM.Shared.DestroyUtility.Destroy(em, p, DestroyDebugReason.Consume);
        }
        if (now < h.Gust) return;
        h.Gust = now + 0.5f;
        foreach (var who in Quarrels.All.Append(h.Target).Distinct())
        {
            if (!em.Exists(who) || !em.HasComponent<Translation>(who)) continue;
            var far = math.distance(em.GetComponentData<Translation>(who).Value, him);
            if (far > Reach) continue;
            if (Leap.Mark(em, game, who, Wind, 0.7f, out var wind, e))
            {
                Hunter.Unsaved(em, wind);
                if (em.HasComponent<ModifyMovementSpeedBuff>(wind)) { var m = em.GetComponentData<ModifyMovementSpeedBuff>(wind); m.MoveSpeed = math.lerp(0.55f, 0.85f, far / Reach); em.SetComponentData(wind, m); }
            }
            if (far < Near) Take(em, e, who, Sip * 0.5f);
        }
    }

    /// A share of somebody's life, taken without a wound.
    private static void Take(EntityManager em, Entity e, Entity who, float share)
    {
        var life = em.GetComponentData<Health>(who);
        if (life.IsDead || life.Value <= life.MaxHealth._Value * share * 1.5f) return; // the hand is not what kills them
        life.Value -= life.MaxHealth._Value * share;
        em.SetComponentData(who, life);
    }

    /// Where the next hair lies: through whoever he means, with room to pass and nobody in it who has done him nothing.
    private static void Next(EntityManager em, ServerGameManager game, Entity e, Hour h, float now)
    {
        (h.Act, h.Since) = (2, now);
        h.Middle = em.GetComponentData<Translation>(h.Target).Value;
        var from = em.GetComponentData<Translation>(e).Value;
        var ahead = h.Middle - from;
        var first = math.atan2(ahead.x, ahead.z) + h.Done switch { 0 => 0f, 1 => 1.25f, _ => -0.7f };
        var strangers = Strangers(em, e, h.Target, h.Middle);
        var (best, most) = (first, float.MinValue);
        for (var i = 0; i < 12; i++)
        {
            var turn = first + (i % 2 == 0 ? 1f : -1f) * ((i + 1) / 2) * math.PI / 12f;
            var way = new float3(math.sin(turn), 0f, math.cos(turn));
            var worth = -0.1f * i;
            for (var x = -2; x < 2; x++) if (Phases.Clear(em, e, h.Middle + way * (Half * x / 2f), h.Middle + way * (Half * (x + 1) / 2f), 0.3f)) worth += 1f;
            foreach (var s in strangers) worth -= 20f * math.saturate(1f - Off(s, h.Middle, way) / (Wide + 1.6f));
            if (worth > most) (best, most) = (turn, worth);
        }
        h.Way = new float3(math.sin(best), 0f, math.cos(best));
        h.Aside = default;
        foreach (var s in strangers) // somebody who has done him nothing stands right beside them: the hair lies on the other side, even if it then touches nobody
        {
            var off = Off(s, h.Middle, h.Way);
            if (off >= Body) continue;
            var across = new float3(h.Way.z, 0f, -h.Way.x);
            h.Aside = across * ((Body - off) * (math.dot(s - h.Middle, across) > 0f ? -1f : 1f));
            break;
        }
        h.Middle += h.Aside;
        if (Leap.Mark(em, game, e, Hair, Trace + Stands[h.Done], out var mark) && em.HasComponent<BuffModificationFlagData>(mark))
            em.SetComponentData(mark, new BuffModificationFlagData { ModificationTypes = (long)(BuffModificationTypes.Invulnerable | BuffModificationTypes.Immaterial) });
        Stand(em, e, h.Middle - h.Way * Half, h.Way);
        Plugin.Logger.LogInfo($"DHAMPIR night: hair {h.Done + 1} of {h.Threads}, worth {most:F1} among {strangers.Count} strangers");
    }

    private const float Body = Wide + 0.8f; // a hair nearer than this to somebody's middle would touch them

    /// How far a place is from a hair.
    private static float Off(float3 at, float3 middle, float3 way)
    {
        var d = at - middle;
        d.y = 0f;
        var along = math.clamp(math.dot(d, way), -Half, Half);
        return math.length(d - way * along);
    }

    private static List<float3> Strangers(EntityManager em, Entity e, Entity target, float3 near)
    {
        var all = new List<float3>();
        foreach (var who in DevConsole.All<AggroConsumer>(em).Concat(DevConsole.All<PlayerCharacter>(em)))
        {
            if (who == e || who == target || Quarrels.Has(who) || !em.HasComponent<Translation>(who) || !em.HasComponent<Health>(who) || em.HasComponent<Disabled>(who) || em.GetComponentData<Health>(who).IsDead) continue;
            if (em.HasComponent<EntityOwner>(who) && em.GetComponentData<EntityOwner>(who).Owner is var of && of != who && (of == target || Quarrels.Has(of))) continue; // what an opponent has called up is part of them
            var at = em.GetComponentData<Translation>(who).Value;
            if (math.distance(at, near) < Half + 4f) all.Add(at);
        }
        return all;
    }

    /// He has passed. The blow lies along the hair and nowhere else.
    private static void Pass(EntityManager em, ServerGameManager game, Entity e, Hour h)
    {
        Stand(em, e, h.Middle + h.Way * Half, h.Way);
        if (!em.Exists(h.Target)) return;
        if (Strangers(em, e, h.Target, h.Middle).Any(s => Off(s, h.Middle, h.Way) < Body - 0.2f)) // they have stepped into it since
        {
            Plugin.Logger.LogInfo("DHAMPIR night: passed, and did not cut: somebody else stood in it");
            return;
        }
        Leap.Strike(em, game, e, Cut, new TriggerShape { Type = TriggerShapeType.Box, RadiusOrWidth = Wide * 2f, InnerRadiusOrHeight = 4f, Length = Half * 2f }, new float3(0f, 1f, -Half), 0f, quaternion.LookRotationSafe(h.Way, math.up()));
        Plugin.Logger.LogInfo($"DHAMPIR night: passed, {Off(em.GetComponentData<Translation>(h.Target).Value, h.Middle, h.Way):F2} m from the hair");
    }

    private static void Say(EntityManager em, Hour h, string what)
    {
        if (!em.Exists(h.Target)) return;
        var life = em.GetComponentData<Health>(h.Target);
        Plugin.Logger.LogInfo($"DHAMPIR night: {what} took {(h.Theirs - life.Value) / life.MaxHealth._Value:P0} of {life.MaxHealth._Value:F0}, {life.Value:F0} left");
        h.Theirs = life.Value;
    }
}
