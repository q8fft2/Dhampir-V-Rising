using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using ProjectM;
using Stunlock.Core;
using Unity.Collections;
using Unity.Entities;

namespace Dhampir;

/// Keeps him, and every effect that hangs on him, out of the world's save at the very moment it is written.
/// He himself is never saved, so an effect that is would come back belonging to nobody, and the server falls
/// over such a world a few seconds after opening it. Marking once a second (Wanderer) leaves a second's gap.
internal static class Saves
{
    private static EntityQuery _asked, _kept, _buffs;
    private static World _of;

    internal static void Guard()
    {
        Harmony.UnpatchID(Plugin.Id); // an earlier build's, after a reload
        var h = new Harmony(Plugin.Id);
        h.Patch(AccessTools.Method(typeof(SerializePersistenceSystemV2), nameof(SerializePersistenceSystemV2.OnUpdate)), prefix: new HarmonyMethod(typeof(Saves), nameof(Before)));
        Scent.Patch(h);
        Plugin.Logger.LogInfo("DHAMPIR saves are guarded");
    }

    private static void Before(SerializePersistenceSystemV2 __instance)
    {
        try
        {
            var em = __instance.EntityManager;
            if (_of != __instance.World)
            {
                _of = __instance.World;
                _asked = ServerTest.Query(em, ComponentType.ReadOnly<SavePersistentDataEvent>());
                _kept = ServerTest.Query(em, ComponentType.ReadOnly<PersistenceV2.DontSaveEntity>(), ComponentType.ReadOnly<BuffBuffer>()); // he is one of these few, among some hundred thousand
                _buffs = ServerTest.Query(em, ComponentType.ReadOnly<Buff>());
            }
            if (_asked.IsEmptyIgnoreFilter) return;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var n = Mark(em);
            Plugin.Logger.LogInfo($"DHAMPIR a save begins: {n} things of his marked just in time among {_buffs.CalculateEntityCount()} effects, {clock.Elapsed.TotalMilliseconds:F1} ms");
        }
        catch (Exception e) { Plugin.Logger.LogError($"DHAMPIR a save begins and his effects may be in it: {e}"); }
    }

    private static int Mark(EntityManager em)
    {
        var his = new HashSet<Entity>();
        var kept = _kept.ToEntityArray(Allocator.Temp);
        for (var i = 0; i < kept.Length; i++) if (em.GetComponentData<PrefabGUID>(kept[i]) == Hunter.Guid) his.Add(kept[i]);
        kept.Dispose();
        var trails = 0;
        foreach (var (trail, _) in Scent.Followers(em.World)) // a player who smells him: his name is in it, and a world without the mod does not know it
            if (!em.HasComponent<PersistenceV2.DontSaveEntity>(trail)) { Hunter.Unsaved(em, trail); trails++; }
        if (his.Count == 0) return trails;
        // Read whole: an effect born in this very frame is not in his own lists yet.
        var all = _buffs.ToEntityArray(Allocator.Temp);
        var on = _buffs.ToComponentDataArray<Buff>(Allocator.Temp);
        var buffs = new (Entity e, Entity on)[all.Length];
        for (var i = 0; i < buffs.Length; i++) buffs[i] = (all[i], on[i].Target);
        all.Dispose();
        on.Dispose();
        for (var grew = true; grew;) // effects upon effects
        {
            grew = false;
            foreach (var (e, target) in buffs) if (his.Contains(target) && his.Add(e)) grew = true;
            foreach (var e in his.ToArray())
            {
                if (!em.HasBuffer<AttachedBuffer>(e)) continue;
                var b = em.GetBuffer<AttachedBuffer>(e);
                for (var i = 0; i < b.Length; i++) if (em.Exists(b[i].Entity) && his.Add(b[i].Entity)) grew = true;
            }
        }
        var n = 0;
        foreach (var e in his) if (!em.HasComponent<PersistenceV2.DontSaveEntity>(e)) { Hunter.Unsaved(em, e); n++; }
        return n + trails;
    }
}
