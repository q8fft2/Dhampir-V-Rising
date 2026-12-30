using System;
using ProjectM;
using Stunlock.Core;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Transforms;
using UnityEngine;

namespace Dhampir;

/// Headless check, enabled by the DHAMPIR_TEST environment variable: spawns the hunter next to an
/// existing unit and reports what the simulation does with it.
internal static class ServerTest
{
#if BENCH
    private static readonly bool Enabled = Environment.GetEnvironmentVariable("DHAMPIR_TEST") == "spawn";
#else
    private const bool Enabled = false;
#endif
    private static float _next;
    private static int _step;
    private static float3 _at;

    [System.Diagnostics.Conditional("BENCH")] internal static void Tick(World world)
    {
        if (!Enabled || Hunter.Prefab == Entity.Null || Time.realtimeSinceStartup < _next) return;
        _next = Time.realtimeSinceStartup + 2f;
        var em = world.EntityManager;
        try
        {
            if (_step == 0)
            {
                if (!FindUnit(em, out _at)) { Plugin.Logger.LogInfo("DHAMPIR waiting for units"); return; }
                var e0 = em.Instantiate(Hunter.Prefab);
                em.SetComponentData(e0, new Translation { Value = _at });
                em.SetComponentData(e0, new LastTranslation { Value = _at });
                Plugin.Logger.LogInfo($"DHAMPIR spawn requested at {_at.x:F1},{_at.y:F1},{_at.z:F1} t={Time.realtimeSinceStartup:F0}s");
                _step = 1;
                return;
            }
            var q = Query(em, ComponentType.ReadOnly<PrefabGUID>(), ComponentType.ReadOnly<Health>(), ComponentType.ReadOnly<Translation>());
            var all = q.ToEntityArray(Allocator.Temp);
            var seen = 0;
            foreach (var e in all)
            {
                if (em.GetComponentData<PrefabGUID>(e) != Hunter.Guid) continue;
                seen++;
                var h = em.GetComponentData<Health>(e);
                var p = em.GetComponentData<Translation>(e).Value;
                Plugin.Logger.LogInfo($"DHAMPIR alive {e.Index}:{e.Version} pos={p.x:F1},{p.y:F1},{p.z:F1} health={h.Value:F0}/{h.MaxHealth._Value:F0} dead={h.IsDead} disabled={em.HasComponent<Disabled>(e)}");
            }
            all.Dispose();
            q.Dispose();
            if (seen == 0) Plugin.Logger.LogInfo("DHAMPIR not in the world yet");
            if (++_step > 6) { Plugin.Logger.LogInfo($"DHAMPIR test done, seen={seen}"); _next = float.MaxValue; }
        }
        catch (Exception ex)
        {
            Plugin.Logger.LogError($"DHAMPIR test failed: {ex}");
            _next = float.MaxValue;
        }
    }

    /// Units without a player nearby carry the Disabled tag, which plain queries skip.
    internal static EntityQuery Query(EntityManager em, params ComponentType[] all)
    {
        var desc = new EntityQueryDesc { All = all, Options = EntityQueryOptions.IncludeDisabled };
        return em.CreateEntityQuery(new[] { desc });
    }

    private static bool FindUnit(EntityManager em, out float3 at)
    {
        at = default;
        var q = Query(em, ComponentType.ReadOnly<UnitLevel>(), ComponentType.ReadOnly<AiMove_Server>(), ComponentType.ReadOnly<Translation>());
        var all = q.ToEntityArray(Allocator.Temp);
        var ok = all.Length > 0;
        if (ok) at = em.GetComponentData<Translation>(all[0]).Value;
        all.Dispose();
        q.Dispose();
        return ok;
    }
}
