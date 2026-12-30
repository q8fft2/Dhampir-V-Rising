using System;
using System.IO;
using System.Linq;
using BepInEx;
using ProjectM;
using Stunlock.Core;
using Unity.Entities;

namespace Dhampir;

/// Runs once per process, on both sides, as soon as the game's prefab registry is complete.
internal static class PrefabRegistry
{
    private static bool _done;

    internal static void Tick(World world)
    {
        if (_done) return;
        var system = world.GetExistingSystemManaged<PrefabCollectionSystem>();
        if (system == null || !system.GameDataInitialized) return;
        _done = true;
        try
        {
            Dump(system);
            Hunter.Register(system);
            if (!Plugin.IsServer) Page.Shape(system.EntityManager, Hunter.Prefab);
        }
        catch (Exception e)
        {
            Plugin.Logger.LogError($"DHAMPIR registry failed: {e}");
        }
    }
    [System.Diagnostics.Conditional("BENCH")] private static void Dump(PrefabCollectionSystem system)
    {
        var em = system.EntityManager;
        var dir = Path.Combine(Paths.BepInExRootPath, "dhampir");
        Directory.CreateDirectory(dir);
        using (var w = new StreamWriter(Path.Combine(dir, "prefabs.txt")))
            foreach (var kv in system._SpawnableNameToPrefabGuidDictionary)
                w.WriteLine($"{kv.Key}\t{kv.Value._Value}");
        foreach (var name in new[] { "CHAR_VHunter_Leader_VBlood", "CHAR_Vampire_Dracula_VBlood" })
        {
            if (!system._SpawnableNameToPrefabGuidDictionary.TryGetValue(name, out var guid) ||
                !system._PrefabGuidToEntityMap.TryGetValue(guid, out var prefab))
            {
                Plugin.Logger.LogWarning($"DHAMPIR no prefab {name}");
                continue;
            }
            var types = em.GetComponentTypes(prefab);
            var lines = Enumerable.Range(0, types.Length).Select(i => types[i].GetManagedType()?.FullName ?? types[i].ToString()).OrderBy(x => x).ToArray();
            types.Dispose();
            File.WriteAllLines(Path.Combine(dir, $"{name}.txt"), lines);
            Plugin.Logger.LogInfo($"DHAMPIR {name} guid={guid._Value} entity={prefab.Index}:{prefab.Version} components={lines.Length}");
        }
        Plugin.Logger.LogInfo($"DHAMPIR dump done, prefabs={system._PrefabGuidToEntityMap.Count()}");
    }
}

