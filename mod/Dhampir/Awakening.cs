using System;
using System.Collections.Generic;
using System.Linq;
using ProjectM;
using ProjectM.Network;
using ProjectM.Shared;
using Stunlock.Core;
using Unity.Entities;

namespace Dhampir;

/// Development: what a player at the end of the game has besides their gear. A fight against him with the best armour and
/// two starting spells says nothing about those who will meet him. Everything is asked of the game's own debug system.
///   awaken spells | passives | shapes | abilities | bosses | hunt | slot | wear <passive> [slot] | jewels [tier] [power] | blood <type> [quality] | list
internal static class Awakening
{
    internal static string Run(World world, Entity user, Entity me, string[] a)
    {
        var em = world.EntityManager;
        var from = new FromCharacter { User = user, Character = me };
        var debug = world.GetExistingSystemManaged<DebugEventsSystem>();
        var index = em.GetComponentData<User>(user).Index;
        float N(int at, float otherwise) => a.Length > at ? DevConsole.F(a[at]) : otherwise;
        void Ask<T>(T what) where T : unmanaged
        {
            var e = em.CreateEntity();
            em.AddComponentData(e, from);
            em.AddComponentData(e, what);
        }
        switch (a.Length > 1 ? a[1] : "list")
        {
            case "bosses": debug.UnlockAllVBloods(from); return "asked"; // counts them as beaten: the left hand then speaks of Dracula's fall
            case "hunt": // the V Blood page, where a boss is chosen and its scent followed. The journal opens it, for "Getting Ready for the Hunt", and the test player left the journal long before that
            {
                const int Ready = 560247139; // Journal_GettingReadyForTheHunt
                var done = em.GetBuffer<AchievementClaimedElement>(em.GetComponentData<AchievementOwner>(user).Entity._Entity);
                for (var i = 0; i < done.Length; i++) if (done[i].AchievementPrefabGuid._Value == Ready) return "known";
                Ask(new ForceClaimAchievement_Debug { Achievement = new PrefabGUID(Ready) });
                return "asked";
            }
            case "shapes": Ask(new UnlockAllVBloodShapeshifts()); return "asked";
            case "abilities": Ask(new UnlockAllVBloodAbilities()); return "asked";
            case "spells":
            {
                var map = world.GetExistingSystemManaged<PrefabCollectionSystem>()._PrefabLookupMap;
                var all = Spells(world);
                var learnt = all.Where(s => SpellSchoolProgressionUtility_Server.TryUnlockAbility(em, map, user, new PrefabGUID(s.guid), true)).ToList();
                return $"{learnt.Count} of {all.Count}: " + string.Join(" ", learnt.Select(s => s.name));
            }
            case "passives": Ask(new UnlockAllSpellSchoolPassives()); return "asked";
            case "wear": Ask(new EquipSpellSchoolPassive { Passive = new PrefabGUID(int.Parse(a[2])), Slot = (int)N(3, 0f) }); return "asked";
            case "slot": Ask(new AddPassiveSlotAdminEvent()); return "asked";
            case "jewels":
            {
                var all = Spells(world).Where(s => s.jewel).ToList();
                if (a.Length > 4) all = all.Where(s => s.name.Contains(a[4], StringComparison.OrdinalIgnoreCase)).ToList();
                foreach (var s in all)
                {
                    var ask = new GenerateJewelDebugEvent { AbilityPrefabGuid = new PrefabGUID(s.guid), Tier = (int)N(2, 3f), Power = N(3, 1f), Equip = true };
                    debug.GenerateJewelEvent(index, ref ask);
                }
                return $"asked for {all.Count}";
            }
            case "blood": Ask(new ConsumeBloodAdminEvent { PrimaryType = new PrefabGUID(int.Parse(a[2])), PrimaryQuality = N(3, 100f), Amount = 100 }); return "asked";
            default: return string.Join(" ", Spells(world).Select(s => $"{s.name}({s.guid}{(s.jewel ? "" : ", no jewel")})"));
        }
    }

    private static List<(string name, int guid, bool jewel)> Spells(World world)
    {
        var em = world.EntityManager;
        var said = new List<(string, int, bool)>();
        var q = em.CreateEntityQuery(new EntityQueryDesc { All = new[] { ComponentType.ReadOnly<AbilitySpellSchool>(), ComponentType.ReadOnly<Prefab>() }, Options = EntityQueryOptions.IncludePrefab });
        var found = q.ToEntityArray(Unity.Collections.Allocator.Temp);
        for (var i = 0; i < found.Length; i++)
        {
            var guid = em.GetComponentData<PrefabGUID>(found[i])._Value;
            said.Add((Lens.Name(world, guid), guid, em.HasComponent<AbilityJewelTemplate>(found[i])));
        }
        found.Dispose();
        q.Dispose();
        return said;
    }
}
