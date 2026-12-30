using System;
using System.Collections.Generic;
using System.Linq;
using ProjectM;
using ProjectM.Network;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Transforms;
using UnityEngine;

namespace Dhampir;

/// Who has a quarrel with him, and what it is worth. The game writes down every blow he takes and whose it was; from
/// that record, and from nothing else, he knows who struck him. The same few questions are asked of a vampire, a
/// wolf and a king: did you strike me, do I see you, what are you worth. Whoever has done nothing is no part of it.
internal static class Quarrels
{
    internal sealed class Blame
    {
        internal float Harm, Last, Seen;  // what they did to him, as a share of his health, fading; when he last felt them, and last saw them
        internal float All, Since;        // the whole of it, unfading, and when it began
        internal int Blows;
        internal bool Asked;              // it was he who drew first
    }

    private const float Fades = 6f, Forgets = 12f; // seconds: half of a wound's weight is gone; a quarrel without a blow is over
    private static readonly Dictionary<Entity, Blame> Open = new();
    private static double _read;
    private static float _at;

    internal static bool Any => Open.Count > 0;
    internal static bool Has(Entity who) => Open.ContainsKey(who);
    internal static Entity[] All => Open.Keys.ToArray();
    /// The whole of what somebody has done to him in this quarrel, as a share of his health, and for how long it has gone on.
    internal static (float Harm, float For) Owed(Entity who) => Open.TryGetValue(who, out var c) ? (c.All, Time.time - c.Since) : (0f, 0f);
    internal static void Forget(Entity who) => Open.Remove(who);
    internal static void Clear() => Open.Clear();
    internal static void Ask(Entity who) { Cause(who).Asked = true; Cause(who).Last = Cause(who).Seen = Time.time; }
    private static Blame Cause(Entity who) => Open.TryGetValue(who, out var c) ? c : Open[who] = new Blame { Seen = Time.time, Since = Time.time };

    /// The blows he has taken since the last look, each with the one behind it.
    internal static List<(Entity Who, float Harm)> Listen(EntityManager em, Entity him)
    {
        var fresh = new List<(Entity, float)>();
        var faded = math.pow(0.5f, (Time.time - _at) / Fades);
        _at = Time.time;
        foreach (var c in Open.Values) c.Harm *= faded;
        if (!em.HasBuffer<AggroDamageHistoryBufferElement>(him)) return fresh;
        var b = em.GetBuffer<AggroDamageHistoryBufferElement>(him);
        var last = _read;
        for (var i = 0; i < b.Length; i++)
        {
            var x = b[i];
            if (x.Time <= _read || x.Fake) continue;
            last = Math.Max(last, x.Time);
            var who = Behind(em, x.Source);
            if (who == Entity.Null || who == him) continue;
            fresh.Add((who, x.Value));
        }
        _read = last;
        foreach (var (who, harm) in fresh)
        {
            var c = Cause(who);
            if (c.Blows++ == 0) Plugin.Logger.LogInfo($"DHAMPIR struck by {Name(em, who)} for {harm:P1} of his health");
            c.Harm += harm;
            c.All += harm;
            c.Last = Time.time;
        }
        return fresh;
    }

    /// The hand behind a weapon, a spell or a summoned thing.
    private static Entity Behind(EntityManager em, Entity source)
    {
        for (var i = 0; i < 4 && source != Entity.Null && em.Exists(source); i++)
        {
            var owner = em.HasComponent<EntityOwner>(source) ? em.GetComponentData<EntityOwner>(source).Owner : Entity.Null;
            if (owner == Entity.Null || owner == source || !em.Exists(owner)) break;
            if (em.HasComponent<AggroConsumer>(source) && !em.HasComponent<PlayerCharacter>(owner)) break; // a creature of its own, whoever called it
            source = owner;
        }
        return source != Entity.Null && em.Exists(source) && em.HasComponent<Health>(source) && em.HasComponent<Translation>(source) ? source : Entity.Null;
    }

    internal static bool Vampire(EntityManager em, Entity who) => em.HasComponent<PlayerCharacter>(who);

    internal static float Level(EntityManager em, Entity who) => em.HasComponent<Equipment>(who) && Vampire(em, who) ? em.GetComponentData<Equipment>(who).GetFullLevel()
        : em.HasComponent<UnitLevel>(who) ? em.GetComponentData<UnitLevel>(who).Level._Value : 1f;

    /// Worth his whole art. The rest get the edge of the blade, once, and he goes on.
    internal static bool Worthy(EntityManager em, Entity who) => em.Exists(who) && (Vampire(em, who) || em.HasComponent<VBloodUnit>(who) || Level(em, who) >= Hunter.Level - 12);

    /// Nothing stands between them that would stop a man.
    internal static bool Sees(EntityManager em, Entity him, Entity who)
    {
        var (a, b) = (em.GetComponentData<Translation>(him).Value, em.GetComponentData<Translation>(who).Value);
        return math.distance(a, b) < 45f && Phases.Clear(em, him, a, b, 0.1f);
    }

    private static bool Alive(EntityManager em, Entity who) => em.Exists(who) && em.HasComponent<Translation>(who) && !em.HasComponent<Disabled>(who) && em.GetComponentData<Health>(who) is var h && !h.IsDead && h.Value > 0f;

    /// One weight for all: what they did to him, how strong they are, how near, and whether it was he who asked.
    private static float Weight(EntityManager em, Entity who, Blame c, float far)
        => (1f + 100f * c.Harm + (c.Asked ? 2f : 0f)) * math.clamp(Level(em, who) / Hunter.Level, 0.4f, 1.4f) * math.clamp(1.3f - far / 20f, 0.3f, 1.3f);

    /// Whom he turns to, if anybody. now: the one he is fighting already, who is not left for a trifle.
    internal static Entity Judge(EntityManager em, Entity him, Entity now)
    {
        if (Open.Count == 0) return Entity.Null;
        var at = em.GetComponentData<Translation>(him).Value;
        var (best, most) = (Entity.Null, 0f);
        foreach (var (who, c) in Open.ToArray())
        {
            if (!Alive(em, who)) { Open.Remove(who); continue; }
            var far = math.distance(em.GetComponentData<Translation>(who).Value, at);
            var worthy = Worthy(em, who);
            if (Sees(em, him, who)) c.Seen = Time.time;
            if (who == now ? far > (worthy ? 45f : 14f) || Time.time - Math.Max(c.Seen, c.Last) > 8f : Time.time - c.Last > Forgets) { Open.Remove(who); continue; } // gone, or it was nothing
            if (who != now && c.Seen < Time.time) continue;                                             // he does not guess
            if (who != now && !worthy && (far > 9f || c.Blows < 2 && c.Harm < 0.015f)) continue; // not worth a step aside
            var w = Weight(em, who, c, far) * (who == now ? 1.35f : 1f);
            if (w > most) (best, most) = (who, w);
        }
        return best;
    }

    internal static string Name(EntityManager em, Entity who) => $"#{who.Index} {(em.HasComponent<Stunlock.Core.PrefabGUID>(who) ? Lens.Name(em.World, em.GetComponentData<Stunlock.Core.PrefabGUID>(who)._Value) : "?")}, level {Level(em, who):F0}";

    internal static string Describe(EntityManager em) => Open.Count == 0 ? "nobody" : string.Join(", ", Open.Where(x => em.Exists(x.Key)).Select(x => $"{Name(em, x.Key)} blows={x.Value.Blows} harm={x.Value.Harm:P1}{(x.Value.Asked ? " asked" : "")}"));
}
