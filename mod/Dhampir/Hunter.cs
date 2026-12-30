using System;
using System.Collections.Generic;
using ProjectM;
using ProjectM.Behaviours;
using ProjectM.Hybrid;
using Stunlock.Core;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Transforms;
using UnityEngine;

namespace Dhampir;

/// The independent unit. It is a new prefab entity with its own PrefabGUID, copied from a unit of the
/// game for its movement and combat plumbing; the source prefab is never written to.
internal static class Hunter
{
    internal const string Name = "CHAR_Dhampir_Hunter";
    private const string BaseName = "CHAR_VHunter_Leader_VBlood";
    internal static readonly PrefabGUID Guid = new(StableHash(Name));
    internal static Entity Prefab;

    /// The network layer names a unit by its snapshot type, which a copy shares with its source, so the
    /// client sees the source's guid. This per-unit visual seed is synced and tells ours apart.
    internal const ushort Seed = 0xD4A1;

    internal static Entity Spawn(EntityManager em, float3 at)
    {
        var e = em.Instantiate(Prefab);
        DevConsole.Place(em, e, at);
        var g = em.GetComponentData<AggroConsumer>(e);
        g.Active._Value = true; // on the road Wanderer decides when; put down by hand he fights at once
        em.SetComponentData(e, g);
        return e;
    }

    private static int StableHash(string s)
    {
        var h = 2166136261u;
        foreach (var c in s) h = (h ^ c) * 16777619u;
        return unchecked((int)h);
    }

    internal static void Register(PrefabCollectionSystem system)
    {
        var em = system.EntityManager;
        var map = system._PrefabGuidToEntityMap;
        if (map.TryGetValue(Guid, out var mine))
        {
            // Only a build that was loaded earlier in this process may already own the guid.
            if (!system._SpawnableNameToPrefabGuidDictionary.TryGetValue(Name, out var owner) || owner != Guid) throw new InvalidOperationException($"guid {Guid._Value} is taken by the game");
            Prefab = mine;
            Shape(em, mine);
            Plugin.Logger.LogInfo($"DHAMPIR reusing {Name} from the previous build");
            return;
        }
        var baseGuid = system._SpawnableNameToPrefabGuidDictionary[BaseName];
        var source = map[baseGuid];
        var before = Count(em, source);
        var clone = em.Instantiate(source);
        em.AddComponent<Prefab>(clone);
        em.SetComponentData(clone, Guid);
        // Not a V Blood: killing it must not unlock or change any progress in a save.
        Remove<VBloodUnit>(em, clone);
        Remove<VBloodConsumeSource>(em, clone);
        Remove<VBloodUnlockTechBuffer>(em, clone);
        Shape(em, clone);
        map.Add(Guid, clone);
        system._SpawnableNameToPrefabGuidDictionary[Name] = Guid;
        Prefab = clone;
        var sameMap = system._PrefabLookupMap.TryGetValue(Guid, out var found) && found == clone;
        Plugin.Logger.LogInfo($"DHAMPIR registered {Name} guid={Guid._Value} entity={clone.Index}:{clone.Version} components {before}->{Count(em, clone)} lookup={sameMap} source intact={map[baseGuid] == source && em.GetComponentData<PrefabGUID>(source) == baseGuid && Count(em, source) == before}");
    }

    internal static string Describe(EntityManager em, Entity e)
    {
        var h = em.GetComponentData<Health>(e);
        var p = em.GetComponentData<Translation>(e).Value;
        var bar = em.GetComponentData<AbilityBar_Shared>(e);
        return $"{e.Index}:{e.Version} pos={p.x:F1},{p.y:F1},{p.z:F1} health={h.Value:F0}/{h.MaxHealth._Value:F0} state={em.GetComponentData<BehaviourTreeState>(e).Value} casts={bar.CastStartedCounter} group={bar.CastGroupPrefabGuid._Value} ability={bar.CastAbilityPrefabGuid._Value} disabled={em.HasComponent<Disabled>(e)}";
    }

    /// The highest level in the game. When he appears the game itself makes health and power of level and rank, and of the server's
    /// difficulty; a number written into the prefab is thrown away. At level 95 without difficulty: 4952 as Elite (Valencia, Solarus),
    /// 11004 as Boss, a siege. He is an Elite made harder: against the same player, whose blows lose 4% for every level he is above
    /// them, that is the same work as Dracula.
    internal static int Level = 95;
    internal static UnitBaseStatsType Rank = UnitBaseStatsType.Elite;
    private const float Harder = 1.3f, Untouched = 1e6f; // the second is the sign that Harden has not been here

    private static bool _fitted;
    private static int _higher;

    /// The one thing the difficulty of a server gives to V Blood alone: levels. He is no V Blood, for he must not change anybody's
    /// progress, but he is as hard as they are.
    internal static void Fit(World world)
    {
        if (_fitted || Prefab == Entity.Null) return;
        var settings = world.GetExistingSystemManaged<ServerGameSettingsSystem>()?.Settings;
        if (settings == null) return;
        _fitted = true;
        var em = world.EntityManager;
        var had = em.GetComponentData<UnitLevel>(Prefab).Level._Value;
        _higher = (int)settings.UnitStatModifiers_VBlood.LevelIncrease;
        Shape(em, Prefab);
        Plugin.Logger.LogInfo($"DHAMPIR fitted to this server ({settings.GameDifficulty}): level {had} before, {Level + _higher} now, {Rank}");
    }

    /// The same on a player's side, where only the V Blood page reads his level.
    internal static void Raise(EntityManager em, int higher)
    {
        if (_higher == higher && _fitted) return;
        (_fitted, _higher) = (true, higher);
        Shape(em, Prefab);
        Plugin.Logger.LogInfo($"DHAMPIR is level {Level + _higher} on this server");
    }

    /// Once in his life, as soon as the game has given him his own health. True when that is done.
    internal static bool Harden(EntityManager em, Entity e)
    {
        var h = em.GetComponentData<Health>(e);
        if (h.MaxHealth._Value <= 0f) return false;
        if (h.MaxRecoveryHealth < Untouched) return true; // done before a reload
        h.MaxHealth._Value *= Harder;
        h.Value *= Harder;
        h.MaxRecoveryHealth = h.MaxHealth._Value;
        em.SetComponentData(e, h);
        return true;
    }

    /// Nothing of him is written into anybody's world. A save that named his guid could not be opened again once
    /// the mod is gone, so the game's own mark keeps him, and all that belongs to him, out of it.
    internal static void Unsaved(EntityManager em, Entity e)
    {
        if (!em.HasComponent<PersistenceV2.DontSaveEntity>(e)) em.AddComponent<PersistenceV2.DontSaveEntity>(e);
    }

    internal static void Shape(EntityManager em, Entity e)
    {
        Unsaved(em, e);
        if (em.HasComponent<Health>(e))
        {
            var h = em.GetComponentData<Health>(e);
            h.MaxRecoveryHealth = Untouched; // never nought: at the first blow the game cuts a health down to this
            em.SetComponentData(e, h);
        }
        if (em.HasComponent<UnitLevelServerData>(e))
        {
            var r = em.GetComponentData<UnitLevelServerData>(e);
            r.HealthUnitBaseStatsTypeInt._Value = r.UnitBaseStatsTypeInt._Value = (int)Rank;
            em.SetComponentData(e, r);
        }
        if (em.HasComponent<UnitLevel>(e))
        {
            var l = em.GetComponentData<UnitLevel>(e);
            l.Level._Value = Level + _higher;
            em.SetComponentData(e, l);
        }
        if (em.HasComponent<HybridModelSeed>(e)) em.SetComponentData(e, new HybridModelSeed { Seed = Seed, HasSetSeed = true });
        if (em.HasBuffer<SpawnBuffElement>(e)) em.GetBuffer<SpawnBuffElement>(e).Clear(); // the untouchable ghost a slain V Blood returns as, for eight minutes
        Mortal(em, e);
        if (em.HasComponent<AggroConsumer>(e))
        {
            var g = em.GetComponentData<AggroConsumer>(e);
            g.Active._Value = false;
            em.SetComponentData(e, g);
        }
        if (!em.HasBuffer<AbilityGroupSlotBuffer>(e)) return;
        var slots = em.GetBuffer<AbilityGroupSlotBuffer>(e);
        for (var i = 0; i < slots.Length; i++)
        {
            var s = slots[i];
            s.BaseAbilityGroupOnSlot = PrefabGUID.Empty; // the source's crossbow, fire and somersaults; Phases decides his blows
            slots[i] = s;
        }
    }

    /// He can be beaten to death, and nothing is to be had from it. The unit he is made from is a V Blood: at nought it does not die
    /// but kneels until somebody drinks from it, and he, who is none, fought on at nought for ever (found by the owner, 2026-12-27).
    /// The owner's decision for now, open to another: a challenge for its own sake. No spoils, no blood, no power, no gear.
    private static void Mortal(EntityManager em, Entity e)
    {
        Remove<Immortal>(em, e);
        Remove<ProjectM.Gameplay.Scripting.Script_ApplyBuffUnderHealthThreshold_DataServer>(em, e); // the kneeling
        Remove<BloodConsumeSource>(em, e);
        if (em.HasBuffer<InteractAbilityBuffer>(e)) em.GetBuffer<InteractAbilityBuffer>(e).Clear(); // the bite
        if (em.HasBuffer<ProjectM.Shared.DropTableBuffer>(e)) em.GetBuffer<ProjectM.Shared.DropTableBuffer>(e).Clear();
    }

    private static void Remove<T>(EntityManager em, Entity e)
    {
        if (em.HasComponent<T>(e)) em.RemoveComponent<T>(e);
    }

    private static int Count(EntityManager em, Entity e)
    {
        var t = em.GetComponentTypes(e);
        var n = t.Length;
        t.Dispose();
        return n;
    }
}
