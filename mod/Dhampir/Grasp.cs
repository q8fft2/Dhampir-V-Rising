using System;
using System.Collections.Generic;
using System.Linq;
using ProjectM;
using ProjectM.Shared;
using Stunlock.Core;
using Unity.Entities;
using UnityEngine;

namespace Dhampir;

/// The left hand draws whoever fights him from afar to him. The blow is one of the game's own: everybody within twenty
/// metres is marked for two seconds, dragged for 0.6 and then stunned for a second, and he used to strike into that second.
/// The owner of the project fought him and found it (2026-12-27): there was nothing a player could do. So now
///   the stun is gone: whoever lands before him can move and strike at once;
///   whoever dashes through a veil while marked has broken the hold;
///   he chooses his next blow when he always did, but begins it only once they have landed, so that they have the whole of its sign;
///   whoever has done him nothing is not held at all.
/// Only what he himself has laid on somebody is changed, never the game's prefabs: another boss has the same blow.
internal static class Grasp
{
    private const int Mark = -746290494, Drag = 121142925, Stun = -1657967639;
    private const long Slipped = (long)BuffModificationTypes.Immaterial; // the dash itself, not what a veil leaves behind for two seconds
    private const long Bound = (long)(BuffModificationTypes.MovementImpair | BuffModificationTypes.AbilityCastImpair);

    internal static bool AsItWas; // development: the game's own blow, to compare with
    internal static string Tally => $"broken {_broken}, landed {_landed}";
    private static int _broken, _landed;

    /// Server, every frame for some seconds after the blow. True while whoever he fights is still held.
    internal static bool Carry(EntityManager em, Entity him, Entity foe)
    {
        var held = false;
        foreach (var who in DevConsole.All<PlayerCharacter>(em).Append(foe).Distinct())
        {
            if (!em.Exists(who) || !em.HasBuffer<BuffBuffer>(who)) continue;
            var on = em.GetBuffer<BuffBuffer>(who);
            for (var i = 0; i < on.Length; i++)
            {
                var (kind, buff) = (on[i].PrefabGuid._Value, on[i].Entity);
                if (kind is not (Mark or Drag or Stun) || !em.Exists(buff) || !em.HasComponent<EntityOwner>(buff) || em.GetComponentData<EntityOwner>(buff).Owner != him) continue;
                if (AsItWas) continue;
                if (kind == Mark && (who != foe && !Quarrels.Has(who) || (Flags(em, who) & Slipped) != 0))
                {
                    if (!Ends(em, buff)) continue;
                    _broken++;
                    DestroyUtility.Destroy(em, buff);
                    break; // the list is another one now
                }
                if (kind == Drag && Ends(em, buff)) _landed++;
                if (kind == Stun) { DestroyUtility.Destroy(em, buff); break; } // never seen since the drag ends without it
                held |= who == foe;
            }
        }
        return held;
    }

    /// Nothing follows this effect any more. False if that was so already. Its list keeps its length: what listens to it counts by place.
    private static bool Ends(EntityManager em, Entity buff)
    {
        if (!em.HasBuffer<ApplyBuffOnGameplayEvent>(buff)) return true;
        var then = em.GetBuffer<ApplyBuffOnGameplayEvent>(buff);
        var changed = false;
        for (var i = 0; i < then.Length; i++)
        {
            var x = then[i];
            if (x.Buff0 == PrefabGUID.Empty) continue;
            x.Buff0 = PrefabGUID.Empty;
            then[i] = x;
            changed = true;
        }
        return changed;
    }

    private static long Flags(EntityManager em, Entity who) => em.HasComponent<BuffableFlagState>(who) ? em.GetComponentData<BuffableFlagState>(who).Value._Value : 0L;

    // Development: how long the player at this server could do nothing at all, why, and what it cost.
    private static bool _on;
    private static float _since = -1f, _health, _start, _marked;
    private static long _flags;
    private static string _why = "";
    private static readonly List<(string Why, float At, float For, float Lost)> Spells = new();

    internal static string Meter(string what)
    {
        if (what == "on") { (_on, _since, _start, _marked, _broken, _landed) = (true, -1f, Time.time, 0f, 0, 0); Spells.Clear(); return "measuring"; }
        if (what == "off") _on = false;
        var by = Spells.GroupBy(s => s.Why).Select(g => FormattableString.Invariant($"{g.Key} x{g.Count()} {g.Sum(s => s.For):F2}s cost {g.Sum(s => s.Lost):F0}"));
        return FormattableString.Invariant($"{Time.time - _start:F0}s, helpless {Spells.Sum(s => s.For):F2}s in {Spells.Count}, lost meanwhile {Spells.Sum(s => s.Lost):F0}; marked {_marked:F1}s; {Tally}; {string.Join(" | ", by)}");
    }

    internal static void Measure(World world)
    {
        if (!_on) return;
        var em = world.EntityManager;
        var me = DevConsole.Player(em);
        if (me == Entity.Null || !em.Exists(me)) return;
        var on = em.GetBuffer<BuffBuffer>(me);
        for (var i = 0; i < on.Length; i++) if (on[i].PrefabGuid._Value == Mark) { _marked += Time.deltaTime; break; }
        var h = em.GetComponentData<Health>(me);
        var flags = Flags(em, me);
        if (flags != _flags) { _flags = flags; Plugin.Logger.LogInfo(FormattableString.Invariant($"DHAMPIR state +{Time.time - _start:F2} {(BuffModificationTypes)flags}; health {h.Value:F0}; {Why(world, em, me)}")); }
        var bound = !h.IsDead && (Flags(em, me) & Bound) == Bound;
        if (bound && _since < 0f) { (_since, _health) = (Time.time, h.Value); _why = Why(world, em, me); }
        else if (!bound && _since >= 0f) { Spells.Add((_why, _since - _start, Time.time - _since, Math.Max(0f, _health - h.Value))); _since = -1f; }
    }

    private static string Why(World world, EntityManager em, Entity me)
    {
        var on = em.GetBuffer<BuffBuffer>(me);
        var said = new List<string>();
        for (var i = 0; i < on.Length; i++)
            if (em.Exists(on[i].Entity) && em.HasComponent<BuffModificationFlagData>(on[i].Entity) && (em.GetComponentData<BuffModificationFlagData>(on[i].Entity).ModificationTypes & (long)BuffModificationTypes.AbilityCastImpair) != 0) said.Add(Lens.Name(world, on[i].PrefabGuid._Value));
        return said.Count == 0 ? "?" : string.Join("+", said);
    }
}
