using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using ProjectM;
using ProjectM.Gameplay.Scripting;
using ProjectM.Network;
using Stunlock.Core;
using Unity.Collections;
using Unity.Entities;
using Unity.Transforms;
using UnityEngine;

namespace Dhampir;

/// The server's half of following his blood, by the game's own hunt and its own rule: whoever's gear is within eight levels of a boss
/// may smell him. His spirit on the road carries what the game looks for (Wanderer); what is missing is his name among the hunted.
/// That list is also what the game counts when it asks whether somebody has beaten every V Blood there is, and he is none: whoever
/// beat them all would lose that trophy for ever. So he is a guest: his name is in the list only while the two systems that must
/// know it are at work, and nobody else ever finds it there.
internal static class Scent
{
    internal static readonly PrefabGUID Hunts = new(792499151);  // BloodHuntsData, who can be hunted
    internal const int Room = 63;                                // places in the one answer that tells a player where everybody is; the game itself does not look whether there is another
    private static EntityQuery _asking, _choosing, _lairs, _trails;
    private static World _of;
    private static Entity _list;
    private static float _counted = -1000f;
    private static bool _room, _broken;

    internal static void Patch(Harmony h)
    {
        void On(Type system, string before) => h.Patch(AccessTools.Method(system, "OnUpdate"), prefix: new HarmonyMethod(typeof(Scent), before), postfix: new HarmonyMethod(typeof(Scent), nameof(After)));
        On(typeof(GetVBloodPositionsSystem), nameof(BeforeAnswer));
        On(typeof(BloodAltarSystem_StartTrackVBloodUnit_System_V2), nameof(BeforeChoice));
    }

    private static void BeforeAnswer(GetVBloodPositionsSystem __instance) => Enter(__instance.World, false);
    private static void BeforeChoice(BloodAltarSystem_StartTrackVBloodUnit_System_V2 __instance) => Enter(__instance.World, true);

    private static void Enter(World world, bool choosing)
    {
        if (_broken || Hunter.Prefab == Entity.Null) return;
        try
        {
            var em = world.EntityManager;
            if (_of != world) Meet(world);
            Leave(em); // if the game broke off the last time
            if ((choosing ? _choosing : _asking).IsEmptyIgnoreFilter) return;
            if (!choosing && !Fits(em)) return;
            em.GetBuffer<BloodHuntBuffer>(_list).Add(new BloodHuntBuffer { BloodHuntTarget = Hunter.Guid });
        }
        catch (Exception e) { _broken = true; Plugin.Logger.LogError($"DHAMPIR nobody can follow him any more: {e}"); }
    }

    private static void After()
    {
        if (_of is not { IsCreated: true } || _list == Entity.Null) return;
        try { Leave(_of.EntityManager); }
        catch (Exception e) { _broken = true; Plugin.Logger.LogError($"DHAMPIR his name could not be taken off the list: {e}"); }
    }

    private static void Leave(EntityManager em)
    {
        var b = em.GetBuffer<BloodHuntBuffer>(_list);
        for (var i = b.Length - 1; i >= 0; i--) if (b[i].BloodHuntTarget == Hunter.Guid) b.RemoveAt(i);
    }

    private static void Meet(World world)
    {
        var em = world.EntityManager;
        var from = ComponentType.ReadOnly<FromCharacter>();
        _asking = ServerTest.Query(em, from, ComponentType.ReadOnly<GetVBloodPositionsEvent>());
        _choosing = ServerTest.Query(em, from, ComponentType.ReadOnly<StartTrackVBloodUnitEventV2>());
        _lairs = ServerTest.Query(em, ComponentType.ReadOnly<VBloodUnitSpawnSource>(), ComponentType.ReadOnly<UnitCompositionGroupUnitEntry>());
        _trails = ServerTest.Query(em, ComponentType.ReadOnly<Script_BloodAltar_TrackVBloodUnit_Shared>(), ComponentType.ReadOnly<Buff>());
        _list = world.GetExistingSystemManaged<PrefabCollectionSystem>()._PrefabGuidToEntityMap[Hunts];
        _of = world;
    }

    /// Whether the answer has a place left for him. Without one he can still be followed; only his distance is missing on the page.
    private static bool Fits(EntityManager em)
    {
        if (Time.realtimeSinceStartup - _counted < 30f) return _room;
        _counted = Time.realtimeSinceStartup;
        var n = Placed(em);
        if (n < Room != _room) Plugin.Logger.LogInfo($"DHAMPIR {n} of {Room} places in the answer are taken by others: {(n < Room ? "he has one" : "none is left for him")}");
        return _room = n < Room;
    }

    /// How many of the hunted have a place in this world, as the game counts them.
    private static int Placed(EntityManager em)
    {
        var known = new HashSet<int>();
        var all = _lairs.ToEntityArray(Allocator.Temp);
        for (var i = 0; i < all.Length; i++)
        {
            known.Add(em.GetComponentData<VBloodUnitSpawnSource>(all[i]).CustomUnit._Value);
            var units = em.GetBuffer<UnitCompositionGroupUnitEntry>(all[i]);
            for (var k = 0; k < units.Length; k++) known.Add(units[k].Unit._Value);
        }
        all.Dispose();
        known.Remove(Hunter.Guid._Value);
        var hunted = em.GetBuffer<BloodHuntBuffer>(_list);
        var n = 0;
        for (var i = 0; i < hunted.Length; i++) if (known.Contains(hunted[i].BloodHuntTarget._Value)) n++;
        return n;
    }

    /// Everybody who smells him now.
    internal static List<(Entity trail, Entity who)> Followers(World world)
    {
        if (_of != world) Meet(world);
        var em = world.EntityManager;
        var list = new List<(Entity, Entity)>();
        if (_trails.IsEmptyIgnoreFilter) return list;
        var all = _trails.ToEntityArray(Allocator.Temp);
        for (var i = 0; i < all.Length; i++)
            if (em.GetComponentData<Script_BloodAltar_TrackVBloodUnit_Shared>(all[i]).TrackedUnit == Hunter.Guid) list.Add((all[i], em.GetComponentData<Buff>(all[i]).Target));
        all.Dispose();
        return list;
    }

    internal static void Tick(World world, Entity him, Entity spirit)
    {
        if (!_broken) Hand(world, him, spirit);
        if (Time.time < _watch) Watch(world);
    }

    /// The hunt ends with him. The game ends it for its V Bloods, by a mark he does not bear, so he asks for it the way a player does who has had enough.
    /// Asked for in the frame that sees him beaten: half a second later there is no body left to see it by.
    internal static void End(World world)
    {
        if (_broken) return;
        foreach (var (_, who) in Followers(world)) Stop(world.EntityManager, who);
    }

    internal static void Stop(EntityManager em, Entity who)
    {
        if (!em.HasComponent<PlayerCharacter>(who)) return;
        var e = em.CreateEntity();
        em.AddComponentData(e, new FromCharacter { User = em.GetComponentData<PlayerCharacter>(who).UserEntity, Character = who });
        em.AddComponent<StopTrackVBloodUnitEvent>(e);
        Plugin.Logger.LogInfo($"DHAMPIR the trail ends for #{who.Index}");
    }

    /// Where nobody is near, the game lays his body aside, far outside the world, and his spirit walks on. A trail chooses only every ten
    /// seconds what it leads to, and until then it would lead out there with the body. So it is given to the spirit at once.
    private static void Hand(World world, Entity him, Entity spirit)
    {
        if (_of != world) Meet(world);
        if (_trails.IsEmptyIgnoreFilter) return;
        var em = world.EntityManager;
        if (him == Entity.Null || spirit == Entity.Null || !em.Exists(him) || !em.Exists(spirit) || !em.HasComponent<Disabled>(him)) return;
        var all = _trails.ToEntityArray(Allocator.Temp);
        for (var i = 0; i < all.Length; i++)
        {
            var from = em.GetComponentData<Script_BloodAltar_TrackVBloodUnit_Server>(all[i]);
            if (from.TrackingUnit != him) continue;
            from.TrackingUnit = spirit;
            em.SetComponentData(all[i], from);
            var t = em.GetComponentData<Script_BloodAltar_TrackVBloodUnit_Shared>(all[i]);
            t.TrackPosition = em.GetComponentData<Translation>(spirit).Value;
            em.SetComponentData(all[i], t);
        }
        all.Dispose();
    }

    internal static float _watch;
    private static float _led;
    private static Vector2 _led2;

    /// Writes down every leap of a trail, frame by frame.
    [System.Diagnostics.Conditional("BENCH")] internal static void Watch(World world)
    {
        foreach (var e in DevConsole.All<Script_BloodAltar_TrackVBloodUnit_Shared>(world.EntityManager).Take(1))
        {
            var t = world.EntityManager.GetComponentData<Script_BloodAltar_TrackVBloodUnit_Shared>(e);
            var to = new Vector2(t.TrackPosition.x, t.TrackPosition.z);
            if ((to - _led2).magnitude > 40f) { Plugin.Logger.LogInfo(FormattableString.Invariant($"TRAIL {t.TrackedUnit._Value} leads to {to.x:F0},{to.y:F0}; for {Time.time - _led:F2} s it led to {_led2.x:F0},{_led2.y:F0}")); _led = Time.time; }
            _led2 = to;
        }
    }

    /// Development: hunt | hunt <guid> | hunt off | hunt watch <seconds>
    internal static string Run(World world, Entity me, string[] a)
    {
        var em = world.EntityManager;
        if (_of != world) Meet(world);
        if (a.Length > 1 && a[1] == "off") { Stop(em, me); return "asked"; }
        if (a.Length > 1 && a[1] == "watch") { _watch = Time.time + DevConsole.F(a[2]); return "watching"; }
        if (a.Length > 1)
        {
            var e = em.CreateEntity();
            em.AddComponentData(e, new FromCharacter { User = em.GetComponentData<PlayerCharacter>(me).UserEntity, Character = me });
            em.AddComponentData(e, new StartTrackVBloodUnitEventV2 { HuntTarget = new PrefabGUID(int.Parse(a[1])) });
            return "asked";
        }
        var hunted = em.GetBuffer<BloodHuntBuffer>(_list);
        var his = Enumerable.Range(0, hunted.Length).Count(i => hunted[i].BloodHuntTarget == Hunter.Guid);
        var trails = _trails.ToEntityArray(Allocator.Temp);
        var said = new List<string>();
        for (var i = 0; i < trails.Length; i++)
        {
            var t = em.GetComponentData<Script_BloodAltar_TrackVBloodUnit_Shared>(trails[i]);
            var who = em.GetComponentData<Buff>(trails[i]).Target;
            var at = em.HasComponent<Translation>(who) ? em.GetComponentData<Translation>(who).Value : default;
            said.Add(FormattableString.Invariant($"#{who.Index} at {at.x:F0},{at.z:F0} follows {t.TrackedUnit._Value}{(t.TrackedUnit == Hunter.Guid ? " (him)" : "")} to {t.TrackPosition.x:F0},{t.TrackPosition.z:F0}{(em.HasComponent<PersistenceV2.DontSaveEntity>(trails[i]) ? " unsaved" : "")}"));
        }
        trails.Dispose();
        return $"{hunted.Length} hunted, he {his} times among them, {Placed(em)} others have a place; {(said.Count == 0 ? "nobody follows anybody" : string.Join(" | ", said))}";
    }
}
