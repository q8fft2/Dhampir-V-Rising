using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BepInEx;
using ProjectM;
using ProjectM.CastleBuilding;
using ProjectM.Network;
using ProjectM.Scripting;
using Stunlock.Core;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Transforms;
using UnityEngine;

namespace Dhampir;

/// Development only (DHAMPIR_DEV=1): runs commands from BepInEx/dhampir/cmd.txt while the game is live,
/// so an experiment does not need a restart. Never active in normal play.
internal static class DevConsole
{
#if BENCH
    private static readonly bool Enabled = Environment.GetEnvironmentVariable("DHAMPIR_DEV") == "1";
    private static readonly string File_ = Path.Combine(Paths.BepInExRootPath, "dhampir", "cmd.txt");
#else
    private const bool Enabled = false;
    private const string File_ = "";
#endif
    private static float _next;

    [System.Diagnostics.Conditional("BENCH")] internal static void Tick(World world)
    {
        if (!Enabled || Time.realtimeSinceStartup < _next) return;
        _next = Time.realtimeSinceStartup + 0.2f;
        if (!File.Exists(File_)) return;
        string[] lines;
        try { lines = File.ReadAllLines(File_); File.Delete(File_); }
        catch (IOException) { return; } // still being written
        foreach (var line in lines.Select(l => l.Trim()).Where(l => l.Length > 0))
        {
            string result;
            try
            {
                var a = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                result = a[0] == "reload" ? Entry.Reload() : Plugin.IsServer ? Server(world, a) : ClientCommands.Run(world, a);
                if (a[0] == "reload") { Answer($"CMD {line} => {result}"); return; }
            }
            catch (Exception e) { result = $"FAILED {e}"; }
            Answer($"CMD {line} => {result}");
        }
    }

    /// The log reaches the disk only every two seconds, and a test that waits for it lets the fight go on without it.
    private static void Answer(string said)
    {
        Plugin.Logger.LogInfo(said);
        try { File.AppendAllText(Path.Combine(Paths.BepInExRootPath, "dhampir", "answers.txt"), "[] " + said + "\n"); } catch (IOException) { }
    }

    internal static float F(string s) => float.Parse(s, System.Globalization.CultureInfo.InvariantCulture);

    private static string Server(World world, string[] a)
    {
        if (world == null) return "no world yet";
        var em = world.EntityManager;
        switch (a[0])
        {
            case "users":
                return string.Join(" | ", All<User>(em).Select(e =>
                {
                    var u = em.GetComponentData<User>(e);
                    var c = u.LocalCharacter._Entity;
                    var at = em.Exists(c) && em.HasComponent<Translation>(c) ? em.GetComponentData<Translation>(c).Value : default;
                    return $"user {e.Index} connected={u.IsConnected} name='{u.CharacterName}' character={c.Index}:{c.Version} pos={at.x:F1},{at.y:F1},{at.z:F1}";
                }));
            case "create":
            {
                var user = All<User>(em).First(e => em.GetComponentData<User>(e).IsConnected);
                var ev = em.CreateEntity();
                em.AddComponentData(ev, new FromCharacter { User = user, Character = Entity.Null });
                em.AddComponentData(ev, new CreateCharacterEvent { Name = new FixedString64Bytes(a[1]) });
                return "requested";
            }
            case "tp": // tp x y z
            {
                // Players move only through the game's own teleport request.
                var ev = em.CreateEntity();
                em.AddComponentData(ev, new FromCharacter { User = All<User>(em).First(u => em.GetComponentData<User>(u).IsConnected), Character = Player(em) });
                em.AddComponentData(ev, new PlayerTeleportDebugEvent { Position = new float3(F(a[1]), F(a[2]), F(a[3])), Target = PlayerTeleportDebugEvent.TeleportTarget.Self });
                return "requested";
            }
            case "spawn": // spawn dx dz [prefab name or guid] [degrees]
            {
                var p = em.GetComponentData<Translation>(Player(em)).Value;
                var at = p + new float3(F(a[1]), 0f, F(a[2]));
                var e = a.Length > 3 ? em.Instantiate(Find(world, a[3])) : Hunter.Spawn(em, at);
                Place(em, e, at);
                if (a.Length > 4) // born looking there, and it stays so
                {
                    var turn = quaternion.RotateY(math.radians(F(a[4])));
                    em.SetComponentData(e, new Rotation { Value = turn });
                    if (em.HasComponent<TargetDirection>(e)) { var aim = em.GetComponentData<TargetDirection>(e); aim.DefaultRotationSpeed = 0f; aim.ForcedDirection._Value = aim.Direction = aim.AimDirection = math.mul(turn, new float3(0f, 0f, 1f)); em.SetComponentData(e, aim); }
                }
                return $"{e.Index}:{e.Version}";
            }
            case "clear":
            {
                var n = 0;
                foreach (var e in Hunters(em)) { ProjectM.Shared.DestroyUtility.Destroy(em, e); n++; }
                return $"{n} removed";
            }
            case "traces": // everything that names the hunter or his spirit as owner, parent or creator, and whether a save would keep it
            {
                var his = new System.Collections.Generic.HashSet<Entity>(Hunters(em));
                foreach (var e in All<UnitCompositionGroupUnitEntry>(em)) if (em.GetBuffer<UnitCompositionGroupUnitEntry>(e) is var b && b.Length > 0 && b[0].Unit == Hunter.Guid) his.Add(e);
                string Of(Entity e) => (em.HasComponent<PrefabGUID>(e) ? NameOf(world, em.GetComponentData<PrefabGUID>(e)) : "?") + (em.HasComponent<PersistenceV2.DontSaveEntity>(e) ? "" : " SAVED");
                var all = All<EntityOwner>(em).Where(e => his.Contains(em.GetComponentData<EntityOwner>(e).Owner)).Select(e => "owner " + Of(e))
                    .Concat(All<Attach>(em).Where(e => his.Contains(em.GetComponentData<Attach>(e).Parent)).Select(e => "attach " + Of(e)))
                    .Concat(All<EntityCreator>(em).Where(e => his.Contains(em.GetComponentData<EntityCreator>(e).Creator._Entity)).Select(e => "creator " + Of(e)))
                    .Concat(his.Select(e => "self " + Of(e)));
                return string.Join(" | ", all.GroupBy(x => x).Select(g => $"{g.Count()}x {g.Key}"));
            }
            case "kill": // his own death, by the player's hand
                foreach (var e in Hunters(em)) StatChangeUtility.KillEntity(em, e, Player(em), UnityEngine.Time.timeAsDouble, StatChangeReason.Default, true);
                return "asked";
            case "spoils": // what the player has and what lies about: before and after his death, see tools/run/fell.py
            {
                var me = Player(em);
                var at = em.GetComponentData<Translation>(me).Value;
                var bag = new SortedDictionary<int, int>();
                foreach (var inv in All<InventoryBuffer>(em))
                {
                    if (!em.HasComponent<InventoryConnection>(inv) || em.GetComponentData<InventoryConnection>(inv).InventoryOwner != me) continue;
                    var b = em.GetBuffer<InventoryBuffer>(inv);
                    for (var i = 0; i < b.Length; i++) if (b[i].Amount > 0) bag[b[i].ItemType._Value] = bag.GetValueOrDefault(b[i].ItemType._Value) + b[i].Amount;
                }
                var lies = string.Join(' ', All<ItemPickup>(em).Where(e => em.HasComponent<Translation>(e) && math.distance(em.GetComponentData<Translation>(e).Value, at) < 60f).Select(e => $"{e.Index}:{e.Version}={NameOf(world, em.GetComponentData<ItemPickup>(e).ItemId)}"));
                var blood = em.GetComponentData<Blood>(me);
                var user = em.GetComponentData<PlayerCharacter>(me).UserEntity;
                var p = em.GetComponentData<ProgressionMapper>(user).ProgressionEntity._Entity;
                var knows = $"{(em.HasBuffer<UnlockedProgressionElement>(p) ? em.GetBuffer<UnlockedProgressionElement>(p).Length : 0)}+{(em.HasBuffer<UnlockedVBlood>(p) ? em.GetBuffer<UnlockedVBlood>(p).Length : 0)}";
                return $"bag {string.Join(' ', bag.Select(x => $"{x.Key}x{x.Value}"))} | ground {lies} | blood {NameOf(world, blood.BloodType)} {blood.Quality:F0}% {blood.Value:F0} | progress {knows} | him {string.Join(",", Hunters(em).Select(e => $"{em.GetComponentData<Health>(e).Value:F0}{(em.GetComponentData<Health>(e).IsDead ? " dead" : "")}"))}";
            }
            case "save": // save <name>: the world as it is now, beside the automatic saves
            {
                var e = em.CreateEntity();
                em.AddComponentData(e, new SavePersistentDataEvent { Reason = SaveReason.ManualSave, SaveFileName = a[1], CompressSaveFiles = true });
                return "asked";
            }
            case "quiet": // quiet <seconds> [metres] [things]: for a film, no other unit and no dropped thing stays near the player; or dropped things alone
                Lens.Quiet(F(a[1]), a.Length > 2 ? F(a[2]) : 45f, a.Length > 3);
                return "set";
            case "state":
                return string.Join(" | ", Hunters(em).Select(e => Hunter.Describe(em, e)));
            case "wound": // wound <share of his health that is left, 0..1> [guid of another unit instead of him]
            {
                var me = em.GetComponentData<Translation>(Player(em)).Value;
                foreach (var e in a.Length < 3 ? Hunters(em) : All<UnitLevel>(em).Where(e => em.GetComponentData<PrefabGUID>(e)._Value == int.Parse(a[2]) && math.distance(em.GetComponentData<Translation>(e).Value, me) < 40f).ToArray()) { var h = em.GetComponentData<Health>(e); h.Value = h.MaxHealth._Value * F(a[1]); em.SetComponentData(e, h); }
                return Phases.Describe(em);
            }
            case "stage": return Wanderer.Bring(new float3(F(a[1]), F(a[2]), F(a[3]))); // stage x y z: onto a stage far from his road, until he has seen somebody
            case "shove": // shove x y z: carries him there at once, as a dash or a blow might
                foreach (var e in Hunters(em)) Place(em, e, new float3(F(a[1]), F(a[2]), F(a[3])));
                return "there";
            case "phase": return Phases.Describe(em);
            case "night": return Phases.Force(world); // the ultimate, now
            case "kneel": // kneel <seconds> [now [degrees]]: how long he pays, for a film; now: he goes down where he stands, turned that way
                Night.Kneels = F(a[1]);
                var knees = world.GetExistingSystemManaged<ServerScriptMapper>().GetServerGameManager();
                if (a.Length > 3) foreach (var e in Hunters(em)) Phases.Kneel(em, knees, e, math.mul(quaternion.RotateY(math.radians(F(a[3]))), new float3(0f, 0f, 1f)));
                else if (a.Length > 2) foreach (var e in Hunters(em)) Night.Rooted(em, knees, e, Night.Price, Night.Kneels);
                return "set";
            case "fell": // fell <metres>: one blow of his at everything within reach, for a film: whoever was worn down before (wound) falls, and lies as the game lets the dead lie
                foreach (var e in Hunters(em)) Leap.Strike(em, world.GetExistingSystemManaged<ServerScriptMapper>().GetServerGameManager(), e, Night.Cut, null, default, F(a[1]));
                return "struck";
            case "slay": // slay [soft] <guid>...: these fall where they stand, by his hand, within 45 m of the player; for a film, in the dark
            {
                var him = Hunters(em).FirstOrDefault();
                var at = em.GetComponentData<Translation>(Player(em)).Value;
                var n = 0;
                foreach (var e in All<UnitLevel>(em).Where(e => a.Skip(1).Contains(em.GetComponentData<PrefabGUID>(e)._Value.ToString()) && math.distance(em.GetComponentData<Translation>(e).Value, at) < 45f)) { StatChangeUtility.KillEntity(em, e, him, UnityEngine.Time.timeAsDouble, StatChangeReason.Default, a[1] != "soft"); n++; }
                return $"{n} fell";
            }
            case "walkable": // walkable <metres>: which of 16 directions from the player the hunter could walk
            {
                var at = em.GetComponentData<Translation>(Player(em)).Value;
                var e = Hunters(em)[0];
                return string.Concat(Enumerable.Range(0, 16).Select(i => Phases.CanWalk(em, e, at, at + math.mul(quaternion.RotateY(i * math.PI / 8f), new float3(0f, 0f, F(a[1])))) ? "o" : "x"));
            }
            case "strike": // strike <slot>   (the player uses the ability in that slot)
                world.GetExistingSystemManaged<ServerScriptMapper>().GetServerGameManager().ForceCastAbilityGroup(Player(em), int.Parse(a[1]));
                return "asked";
            case "give": // give <item guid>...: into the player's bag
            {
                var game = world.GetExistingSystemManaged<ServerScriptMapper>().GetServerGameManager();
                return string.Join(" ", a.Skip(1).Select(item => game.TryAddInventoryItem(Player(em), new PrefabGUID(int.Parse(item)), 1)));
            }
            case "empty": // empty <bag slot>...: what lies in these slots of the player's bag is gone
            {
                if (!InventoryUtilities.TryGetInventoryEntity(em, Player(em), out var bag)) return "no bag";
                foreach (var slot in a.Skip(1)) InventoryUtilitiesServer.ClearSlot(em, bag, int.Parse(slot));
                return "emptied";
            }
            case "wear": // wear <bag slot>...
                foreach (var slot in a.Skip(1))
                {
                    var ev = em.CreateEntity();
                    em.AddComponentData(ev, new FromCharacter { User = All<User>(em).First(u => em.GetComponentData<User>(u).IsConnected), Character = Player(em) });
                    em.AddComponentData(ev, new EquipItemEvent { SlotIndex = int.Parse(slot) });
                }
                return "requested";
            case "don": // don <item guid>...: given to the player and worn at once
            {
                if (!InventoryUtilities.TryGetInventoryEntity(em, Player(em), out var bag)) return "no bag";
                var game = world.GetExistingSystemManaged<ServerScriptMapper>().GetServerGameManager();
                var slots = new List<string> { "wear" };
                foreach (var item in a.Skip(1))
                {
                    var guid = new PrefabGUID(int.Parse(item));
                    game.TryAddInventoryItem(Player(em), guid, 1);
                    var b = em.GetBuffer<InventoryBuffer>(bag);
                    for (var i = 0; i < b.Length; i++) if (b[i].ItemType == guid) { slots.Add(i.ToString()); break; }
                }
                Server(world, slots.ToArray());
                return string.Join(" ", slots);
            }
            case "weaken": // weaken #<entity index> <health>: for a feeding
            {
                var e = em.GetEntityByEntityIndex(int.Parse(a[1][1..]));
                var h = em.GetComponentData<Health>(e); h.Value = F(a[2]); em.SetComponentData(e, h);
                return $"{h.Value:0} of {h.MaxHealth._Value:0}";
            }
            case "follow": // follow #<entity index>: this one follows the player, as a charmed servant does
            {
                var e = em.GetEntityByEntityIndex(int.Parse(a[1][1..]));
                var f = em.GetComponentData<Follower>(e); f.Followed._Value = Player(em); em.SetComponentData(e, f);
                return "follows";
            }
            case "taught": // taught [guid]: adds what a boss's blood teaches to the test player's list, or takes it off if it is there; alone it only lists
            {
                var user = All<User>(em).First(u => em.GetComponentData<User>(u).IsConnected);
                var b = em.GetBuffer<UnlockedProgressionElement>(em.GetComponentData<ProgressionMapper>(user).ProgressionEntity._Entity);
                var known = Enumerable.Range(0, b.Length).Select(i => b[i].UnlockedPrefab._Value).ToList();
                if (a.Length < 2) return string.Join(" ", known.Select(g => $"{Lens.Name(world, g)}({g})"));
                var at = known.IndexOf(int.Parse(a[1]));
                if (at < 0) b.Add(new UnlockedProgressionElement { UnlockedPrefab = new PrefabGUID(int.Parse(a[1])) }); else b.RemoveAt(at);
                return at < 0 ? "added" : "taken off";
            }
            case "defeat": // defeat <guid>: this boss counts as beaten by the test player, by the game's own way of saying so
            {
                var u = All<User>(em).First(u => em.GetComponentData<User>(u).IsConnected);
                var debug = world.GetExistingSystemManaged<DebugEventsSystem>();
                debug.UnlockVBloodEvent(debug, new UnlockVBlood { VBlood = new PrefabGUID(int.Parse(a[1])) }, new FromCharacter { User = u, Character = Player(em) });
                return "requested";
            }
            case "grasp": // grasp old|new: the game's own pull, or his; grasp on|off: measure how long the player can do nothing
                if (a[1] is "old" or "new") { Grasp.AsItWas = a[1] == "old"; return a[1]; }
                return Grasp.Meter(a[1]);
            case "hand": return Phases.Reach(); // his next series is the pull
            case "awaken": return Awakening.Run(world, All<User>(em).First(u => em.GetComponentData<User>(u).IsConnected), Player(em), a);
            case "door": // door on|off: the doors of the test castle stand open, or are shut
            {
                var n = 0;
                foreach (var e in All<Door>(em).Where(e => Castles.Claimed(world, em.GetComponentData<Translation>(e).Value) != Entity.Null)) { var d = em.GetComponentData<Door>(e); d.OpenState = a[1] == "on"; em.SetComponentData(e, d); n++; }
                return $"{n} set";
            }
            case "cover": // cover <nearest> <farthest>: puts the player near the hunter, where he cannot see them
            {
                var him = Hunters(em)[0];
                var at = em.GetComponentData<Translation>(him).Value;
                for (var d = F(a[1]); d <= F(a[2]); d += 1f)
                    for (var turn = 0; turn < 32; turn++)
                    {
                        var p = at + math.mul(quaternion.RotateY(turn * math.PI / 16f), new float3(0f, 0f, d));
                        if (Phases.Clear(em, him, at, p, 0.1f) || !Phases.CanWalk(em, him, p, p + new float3(0.6f, 0f, 0f)) || !Phases.CanWalk(em, him, p, p + new float3(0f, 0f, 0.6f))) continue;
                        return $"{Server(world, new[] { "tp", FormattableString.Invariant($"{p.x}"), FormattableString.Invariant($"{p.y}"), FormattableString.Invariant($"{p.z}") })}: {d:F0} m from him at {p}";
                    }
                return "no cover there";
            }
            case "jail": // jail #<cell> #<unit>|none: the cell counts this one as its prisoner
            {
                var e = em.GetEntityByEntityIndex(int.Parse(a[1][1..]));
                var cell = em.GetComponentData<PrisonCell>(e);
                cell.ImprisonedEntity = NetworkedEntity.ServerEntity(a[2] == "none" ? Entity.Null : em.GetEntityByEntityIndex(int.Parse(a[2][1..])));
                em.SetComponentData(e, cell);
                return "set";
            }
            case "hearts": // hearts [floors cells]: what each castle counts; with numbers, the test castle claims them
                if (a.Length > 2) foreach (var e in All<CastleHeart>(em)) { var h = em.GetComponentData<CastleHeart>(e); h.FloorCount = int.Parse(a[1]); h.PrisonCellCount = byte.Parse(a[2]); em.SetComponentData(e, h); }
                return string.Join(" ", All<CastleHeart>(em).Select(e => { var h = em.GetComponentData<CastleHeart>(e); return $"#{e.Index} floors={h.FloorCount} servants={h.ServantCount} cells={h.PrisonCellCount} level={h.Level} fuel={h.FuelQuantity}"; }));
            case "act": // act <ability group>: the player's own body does it, as the wheel would ask: gestures, shapes
                world.GetExistingSystemManaged<ServerScriptMapper>().GetServerGameManager().ForceCastAbilityGroup(Player(em), new PrefabGUID(int.Parse(a[1])));
                return "asked";
            case "blood": // blood <amount>
            {
                var b = em.GetComponentData<Blood>(Player(em));
                b.Value = F(a[1]); b.ChangeBloodCounter++; // or the client is not told
                em.SetComponentData(Player(em), b);
                return "set";
            }
            case "interact": // the player does what the prompt beside them offers
            {
                var i = em.GetComponentData<ProjectM.Shared.Interactor>(Player(em));
                world.GetExistingSystemManaged<ServerScriptMapper>().GetServerGameManager().ForceCastAbilityGroup(Player(em), i.InteractAbilityGuid);
                return Lens.Name(world, i.InteractAbilityGuid._Value);
            }
            case "health": // health value   (player)
            {
                var c = Player(em);
                var h = em.GetComponentData<Health>(c);
                h.MaxHealth._Value = F(a[1]); h.Value = h.MaxHealth._Value; h.MaxRecoveryHealth = h.Value;
                em.SetComponentData(c, h);
                return "set";
            }
            case "units": // units radius
            {
                var p = em.GetComponentData<Translation>(Player(em)).Value;
                var names = world.GetExistingSystemManaged<PrefabCollectionSystem>();
                return string.Join(" ", All<UnitLevel>(em).Select(e => (e, d: math.distance(em.GetComponentData<Translation>(e).Value, p)))
                    .Where(x => x.d < F(a[1])).OrderBy(x => x.d).Take(20).Select(x => $"{em.GetComponentData<PrefabGUID>(x.e)._Value}@{x.d:F0}m"));
            }
            case "where": // where <prefab name or guid>
            {
                var guid = int.TryParse(a[1], out var id) ? new PrefabGUID(id) : world.GetExistingSystemManaged<PrefabCollectionSystem>()._SpawnableNameToPrefabGuidDictionary[a[1]];
                var at = All<Translation>(em).Where(e => em.HasComponent<PrefabGUID>(e) && em.GetComponentData<PrefabGUID>(e) == guid && !em.HasComponent<Prefab>(e)).Select(e => em.GetComponentData<Translation>(e).Value).ToArray();
                return $"{at.Length}: " + string.Join(" ", at.Take(24).Select(v => $"({v.x:F0},{v.y:F0},{v.z:F0})"));
            }
            case "who": // who <guid>: the entity index of each one of these, the nearest to the player first
            {
                var p = em.GetComponentData<Translation>(Player(em)).Value;
                return string.Join(" ", All<Health>(em).Where(e => em.HasComponent<PrefabGUID>(e) && em.GetComponentData<PrefabGUID>(e)._Value == int.Parse(a[1]) && em.HasComponent<Translation>(e))
                    .Select(e => (e, far: math.distance(em.GetComponentData<Translation>(e).Value, p))).OrderBy(x => x.far).Take(5).Select(x => FormattableString.Invariant($"#{x.e.Index}@{x.far:F0}m({em.GetComponentData<Translation>(x.e).Value.x:F1},{em.GetComponentData<Translation>(x.e).Value.y:F1},{em.GetComponentData<Translation>(x.e).Value.z:F1})")));
            }
            case "find": // find <part of a prefab name>: how many stand in the world, and where the first ones are
            {
                var names = new System.Collections.Generic.Dictionary<int, string>();
                foreach (var kv in world.GetExistingSystemManaged<PrefabCollectionSystem>()._SpawnableNameToPrefabGuidDictionary)
                    if (kv.Key.Contains(a[1], StringComparison.OrdinalIgnoreCase)) names[kv.Value._Value] = kv.Key;
                var hits = All<PrefabGUID>(em).Where(e => names.ContainsKey(em.GetComponentData<PrefabGUID>(e)._Value) && em.HasComponent<Translation>(e))
                    .GroupBy(e => names[em.GetComponentData<PrefabGUID>(e)._Value]).OrderByDescending(g => g.Count()).Take(14);
                return string.Join(" | ", hits.Select(g => $"{g.Key} x{g.Count()} " + string.Join("", g.Take(4).Select(e => { var v = em.GetComponentData<Translation>(e).Value; return $"({v.x:F0},{v.y:F0},{v.z:F0})"; }))));
            }
            case "map": // map <part of a prefab name> <file>: where every one of these stands, a line each; to find a place for a picture
            {
                var names = new System.Collections.Generic.Dictionary<int, string>();
                foreach (var kv in world.GetExistingSystemManaged<PrefabCollectionSystem>()._SpawnableNameToPrefabGuidDictionary)
                    if (kv.Key.Contains(a[1], StringComparison.OrdinalIgnoreCase)) names[kv.Value._Value] = kv.Key;
                using var w = new StreamWriter(Path.Combine(Paths.BepInExRootPath, "dhampir", a[2]));
                var n = 0;
                foreach (var e in All<PrefabGUID>(em))
                {
                    if (!names.TryGetValue(em.GetComponentData<PrefabGUID>(e)._Value, out var name) || !em.HasComponent<Translation>(e)) continue;
                    var v = em.GetComponentData<Translation>(e).Value;
                    w.WriteLine(FormattableString.Invariant($"{name} {v.x:F2} {v.y:F2} {v.z:F2}"));
                    n++;
                }
                return $"{n} written";
            }
            case "ground": // ground <file>: every block of every plot, a line each: the plot, and the middle of the block
            {
                using var w = new StreamWriter(Path.Combine(Paths.BepInExRootPath, "dhampir", a[1]));
                var n = 0;
                foreach (var plot in All<ProjectM.CastleBuilding.CastleTerritory>(em))
                {
                    if (!em.HasBuffer<ProjectM.CastleBuilding.CastleTerritoryBlocks>(plot)) continue;
                    var blocks = em.GetBuffer<ProjectM.CastleBuilding.CastleTerritoryBlocks>(plot);
                    var id = em.GetComponentData<ProjectM.CastleBuilding.CastleTerritory>(plot).CastleTerritoryIndex;
                    for (var i = 0; i < blocks.Length; i++, n++) w.WriteLine(FormattableString.Invariant($"{id} {blocks[i].BlockCoordinate.x * 5f - 3197.5f} {blocks[i].BlockCoordinate.y * 5f - 3197.5f}"));
                }
                return $"{n} blocks";
            }
            case "put": // put <name or guid> x y z [quarter turns]: for a film on a copy of the test world, one of the game's own things stands there; no claim, no cost, no rule
            {
                var kind = Find(world, a[1]);
                if (kind == Entity.Null) return "no such thing";
                var at = new float3(F(a[2]), F(a[3]), F(a[4]));
                var turned = (ProjectM.Tiles.TileRotation)(a.Length > 5 ? int.Parse(a[5]) : 0);
                var e = em.Instantiate(kind);
                em.SetComponentData(e, new Translation { Value = at });
                if (em.HasComponent<Rotation>(e)) em.SetComponentData(e, new Rotation { Value = quaternion.RotateY(math.radians(90f * (int)turned)) });
                if (em.HasComponent<TilePosition>(e))
                {
                    var t = em.GetComponentData<TilePosition>(e);
                    t.Tile = new int2((int)math.floor(at.x * 2f) + 6400, (int)math.floor(at.z * 2f) + 6400);
                    t.TileRotation = turned;
                    em.SetComponentData(e, t);
                }
                if (em.HasComponent<StaticTransformCompatible>(e))
                {
                    var t = em.GetComponentData<StaticTransformCompatible>(e);
                    (t.UseStaticTransform, t.NonStaticTransform_Pos, t.NonStaticTransform_Height, t.NonStaticTransform_Rotation) = (false, at.xz, at.y, turned);
                    em.SetComponentData(e, t);
                }
                if (em.HasComponent<ProjectM.CastleBuilding.CastleHeartConnection>(e)) // a wall without a castle heart is drawn as one that falls to ruin, in red
                    foreach (var heart in All<ProjectM.CastleBuilding.CastleHeart>(em))
                    {
                        em.SetComponentData(e, new ProjectM.CastleBuilding.CastleHeartConnection { CastleHeartEntity = heart });
                        if (em.HasComponent<Team>(heart)) em.SetComponentData(e, em.GetComponentData<Team>(heart));
                        if (em.HasComponent<TeamReference>(heart) && em.HasComponent<TeamReference>(e)) em.SetComponentData(e, em.GetComponentData<TeamReference>(heart));
                        break;
                    }
                return $"#{e.Index}";
            }
            case "horse": // horse x y z [guid] [degrees]: a vampire's horse stands there, without what it would be given at birth (made by hand it has no places for its abilities, and the server falls)
            {
                var e = em.Instantiate(Find(world, a.Length > 4 ? a[4] : "-1502865710"));
                if (em.HasBuffer<SpawnBuffElement>(e)) em.GetBuffer<SpawnBuffElement>(e).Clear();
                if (em.HasBuffer<CreateGameplayEventsOnSpawn>(e)) em.GetBuffer<CreateGameplayEventsOnSpawn>(e).Clear();
                if (em.HasBuffer<CreateGameplayEventsOnTick>(e)) em.GetBuffer<CreateGameplayEventsOnTick>(e).Clear();
                if (em.HasBuffer<ApplyBuffOnGameplayEvent>(e)) em.GetBuffer<ApplyBuffOnGameplayEvent>(e).Clear();
                if (em.HasComponent<ApplyBuffOnSpawn>(e)) em.RemoveComponent<ApplyBuffOnSpawn>(e);
                Place(em, e, new float3(F(a[1]), F(a[2]), F(a[3])));
                if (a.Length > 5) em.SetComponentData(e, new Rotation { Value = quaternion.RotateY(math.radians(F(a[5]))) });
                var m = em.GetComponentData<Mountable>(e);
                (m.MaxSpeed, m.Acceleration, m.RotationSpeed) = (11f, 6f, 140f);
                em.SetComponentData(e, m);
                return $"#{e.Index}";
            }
            case "revive":
            {
                var c = Player(em);
                var b = em.GetBuffer<BuffBuffer>(c);
                for (var i = 0; i < b.Length; i++)
                    if (b[i].PrefabGuid._Value == -1992158531) { ProjectM.Shared.DestroyUtility.Destroy(em, b[i].Entity); break; } // the "wounded" effect
                var h = em.GetComponentData<Health>(c);
                h.Value = h.MaxHealth._Value; h.MaxRecoveryHealth = h.Value; h.IsDead = false;
                em.SetComponentData(c, h);
                if (em.HasComponent<Dead>(c)) em.RemoveComponent<Dead>(c); // otherwise every unit ignores the character
                return "up";
            }
            case "bring": // bring dx dz   (moves the hunter next to the player)
            {
                var p = em.GetComponentData<Translation>(Player(em)).Value;
                foreach (var e in Hunters(em)) Place(em, e, p + new float3(F(a[1]), 0f, F(a[2])));
                return "moved";
            }
            case "mend": // the player's gear as it left the forge: it wears out with every fight, and a broken piece takes its level with it
            {
                var worst = 1f; var broken = 0; var n = 0;
                foreach (var e in All<ProjectM.Shared.Durability>(em))
                {
                    var d = em.GetComponentData<ProjectM.Shared.Durability>(e);
                    if (d.MaxDurability <= 0f) continue;
                    n++; worst = Math.Min(worst, d.Value / d.MaxDurability); if (d.IsBroken) broken++;
                    if (d.IsBroken) continue; // to be put right by the game's own repair; a test must not start with it
                    d.Value = d.MaxDurability; em.SetComponentData(e, d);
                }
                return $"{n} pieces, the worst was at {worst:P0}, broken {broken}";
            }
            case "ready": // everything the game lets into a fight besides the two who fight: read before every measurement
            {
                var me = Player(em);
                var h = em.GetComponentData<Health>(me);
                var b = em.GetComponentData<Blood>(me);
                var gear = All<ProjectM.Shared.Durability>(em).Select(e => em.GetComponentData<ProjectM.Shared.Durability>(e)).Where(d => d.MaxDurability > 0f).ToArray();
                var c = em.GetComponentData<DayNightCycle>(All<DayNightCycle>(em)[0]);
                var set = world.GetExistingSystemManaged<ServerGameSettingsSystem>().Settings;
                return FormattableString.Invariant($"health {h.Value:F0} of {h.MaxHealth._Value:F0}; gear level {em.GetComponentData<Equipment>(me).GetFullLevel():F0}; worst piece {(gear.Length == 0 ? 1f : gear.Min(d => d.Value / d.MaxDurability)):P0}; broken {gear.Count(d => d.IsBroken)}; blood {b.Value:F0} of quality {b.Quality:F0}; blood moon {(c.IsBloodMoonDay() ? "yes" : "no")}; difficulty {set.GameDifficulty}; hour {c.GameDateTimeNow.Hour}");
            }
            case "life": // life [full]: the player's health, the limit untouched
            {
                var h = em.GetComponentData<Health>(Player(em));
                if (a.Length > 1) { h.Value = h.MaxRecoveryHealth = h.MaxHealth._Value; em.SetComponentData(Player(em), h); }
                return $"{h.Value:F0} of {h.MaxHealth._Value:F0}";
            }
            case "rank": // rank <level> <Elite|Boss>: how strong he will be from the next time he appears
                (Hunter.Level, Hunter.Rank) = (int.Parse(a[1]), Enum.Parse<UnitBaseStatsType>(a[2]));
                Hunter.Shape(em, Hunter.Prefab);
                return "set";
            case "setting": // setting <DebugSettingType name or number> on|off
            {
                var set = new SetDebugSettingEvent { SettingType = Enum.Parse<DebugSettingType>(a[1]), Value = a[2] == "on" };
                world.GetExistingSystemManaged<DebugEventsSystem>().SetDebugSetting(0, ref set);
                return "requested";
            }
            case "mind": // ai state of every unit within 15 m
            {
                var p = em.GetComponentData<Translation>(Player(em)).Value;
                return string.Join(" | ", All<AggroConsumer>(em).Where(e => em.HasComponent<Translation>(e) && math.distance(em.GetComponentData<Translation>(e).Value, p) < 15f).Select(e =>
                {
                    var g = em.GetComponentData<AggroConsumer>(e);
                    return $"{em.GetComponentData<PrefabGUID>(e)._Value} active={g.Active._Value} target={g.AggroTarget._Entity.Index} alert={g.AlertTarget._Entity.Index} proximity={g.ProximityRadius} candidates={(em.HasBuffer<AggroCandidateBufferElement>(e) ? em.GetBuffer<AggroCandidateBufferElement>(e).Length : -1)}";
                }));
            }
            case "parts": // parts [name filter]: component types on the player
            {
                var types = em.GetComponentTypes(Player(em), Allocator.Temp);
                var names = new System.Collections.Generic.List<string>();
                foreach (var t in types) { var n = t.ToString(); if (a.Length < 2 || n.Contains(a[1], StringComparison.OrdinalIgnoreCase)) names.Add(n); }
                return $"{names.Count}: " + string.Join(", ", names);
            }
            case "prefab": // prefab <name or guid> [filter]: its component types, and what it says about sleeping and interacting
            {
                var e = Find(world, a[1]);
                var types = em.GetComponentTypes(e, Allocator.Temp);
                var names = new System.Collections.Generic.List<string>();
                foreach (var t in types) { var n = t.ToString(); if (a.Length < 3 || n.Contains(a[2], StringComparison.OrdinalIgnoreCase)) names.Add(n.Replace("ProjectM.", "")); }
                return $"{NameOf(world, em.GetComponentData<PrefabGUID>(e))} {names.Count}: {string.Join(", ", names)} {Sleep(world, em, e)}";
            }
            case "plain": // plain <most components>: buffs that reach the players' screens and do next to nothing
            {
                var said = new System.Text.StringBuilder();
                var q = em.CreateEntityQuery(new EntityQueryDesc { All = new[] { ComponentType.ReadOnly<Buff>(), ComponentType.ReadOnly<ProjectM.Network.NetworkSnapshot>(), ComponentType.ReadOnly<Prefab>() }, Options = EntityQueryOptions.IncludePrefab | EntityQueryOptions.IncludeDisabledEntities });
                foreach (var e in q.ToEntityArray(Allocator.Temp))
                {
                    var types = em.GetComponentTypes(e, Allocator.Temp);
                    if (types.Length > int.Parse(a[1])) continue;
                    said.Append($"{em.GetComponentData<PrefabGUID>(e)._Value} {types.Length}:");
                    foreach (var t in types) { var n = t.ToString(); if (!n.Contains("Network") && !n.Contains("Entities") && !n.Contains("Destroy") && n is not ("ProjectM.Buff" or "ProjectM.Attach" or "ProjectM.EntityOwner" or "ProjectM.EntityCreator" or "ProjectM.Age" or "ProjectM.LifeTime" or "ProjectM.BuffCategory" or "Stunlock.Core.PrefabGUID")) said.Append(' ').Append(n.Replace("ProjectM.", "")); }
                    said.Append('\n');
                }
                File.WriteAllText(Path.Combine(Paths.BepInExRootPath, "dhampir", "plain.txt"), said.ToString());
                return "written";
            }
            case "dump": // dump <prefab name or guid | #entity index | player | his> [component words...]: field values
            {
                var e = a[1] == "player" ? Player(em) : a[1] == "his" ? Hunters(em)[0] : a[1][0] == '#' ? em.GetEntityByEntityIndex(int.Parse(a[1][1..])) : Find(world, a[1]);
                return Lens.Dump(world, e, a[2..]);
            }
            case "roads": return Lens.Roads(world, Path.Combine(Paths.BepInExRootPath, "dhampir", "roads.txt")) + ", " + Lens.RoadNodes(world, Path.Combine(Paths.BepInExRootPath, "dhampir", "network.txt"));
            case "patrol": // patrol <guid>: where the patrol of this one walks now, embodied or not
                return string.Join(" ", All<GlobalPatrolState>(em).Where(e => em.HasBuffer<UnitCompositionGroupUnitEntry>(e) && em.HasComponent<Translation>(e) && em.GetBuffer<UnitCompositionGroupUnitEntry>(e) is var b && b.Length > 0 && b[0].Unit._Value == int.Parse(a[1]))
                    .Select(e => { var p = em.GetComponentData<Translation>(e).Value; return FormattableString.Invariant($"#{e.Index} {p.x:F1},{p.y:F1},{p.z:F1}"); }));
            case "track": return Lens.Track(int.Parse(a[1]), F(a[2]), Path.Combine(Paths.BepInExRootPath, "dhampir", "track.txt")); // track <guid> <seconds>
            case "near": // near #<entity index> dx dz: puts the player beside something that moves
            {
                var to = em.GetComponentData<Translation>(em.GetEntityByEntityIndex(int.Parse(a[1][1..]))).Value;
                return Server(world, new[] { "tp", (to.x + F(a[2])).ToString(System.Globalization.CultureInfo.InvariantCulture), to.y.ToString(System.Globalization.CultureInfo.InvariantCulture), (to.z + F(a[3])).ToString(System.Globalization.CultureInfo.InvariantCulture) }) + $" beside {to}";
            }
            case "build": // build <name or guid> x z [quarter turns]: the player's own building request, checked by the game like any other
            {
                var ev = em.CreateEntity();
                em.AddComponentData(ev, new FromCharacter { User = All<User>(em).First(u => em.GetComponentData<User>(u).IsConnected), Character = Player(em) });
                em.AddComponentData(ev, new BuildTileModelEvent { PrefabGuid = em.GetComponentData<PrefabGUID>(Find(world, a[1])), SpawnTranslation = new Translation { Value = new float3(F(a[2]), em.GetComponentData<Translation>(Player(em)).Value.y, F(a[3])) }, SpawnTileRotation = (ProjectM.Tiles.TileRotation)(a.Length > 4 ? int.Parse(a[4]) : 0) });
                return "requested";
            }
            case "meet": // meet <metres> <aside>: puts the player beside his road, ahead of him
            {
                var to = Wanderer.Ahead(world, F(a[1]), F(a[2]));
                string N(float v) => v.ToString(System.Globalization.CultureInfo.InvariantCulture);
                return Server(world, new[] { "tp", N(to.x), N(to.y), N(to.z) }) + $" at {to}";
            }
            case "gone": return Wanderer.Reset(em, a.Length > 1 ? int.Parse(a[1]) : -1); // he leaves this place at once and the spirit takes its road again; gone N: from the Nth stop counted from the last
            case "profile": // profile dx dz: for each metre on a straight way from the player, whether the next one can be walked on their own level and on the ground
            {
                var at = em.GetComponentData<Translation>(Player(em)).Value;
                var way = new float3(F(a[1]), 0f, F(a[2]));
                var n = (int)math.length(way);
                string Row(float y) => string.Concat(Enumerable.Range(0, n).Select(i => Phases.CanWalk(em, Hunter.Prefab, new float3(at.x, y, at.z) + way * i / n, new float3(at.x, y, at.z) + way * (i + 1) / n) ? "o" : "x"));
                return $"own level {Row(at.y)}  ground {Row(0f)}";
            }
            case "face": // face <guid> x z: those of this kind within 40 m of the player turn to that place
            {
                var me = em.GetComponentData<Translation>(Player(em)).Value;
                var n = 0;
                foreach (var e in All<Health>(em).Where(e => em.HasComponent<PrefabGUID>(e) && em.HasComponent<Rotation>(e) && em.GetComponentData<PrefabGUID>(e)._Value == int.Parse(a[1]) && math.distance(em.GetComponentData<Translation>(e).Value, me) < 40f))
                {
                    var to = math.normalizesafe(new float3(F(a[2]), 0f, F(a[3])) - em.GetComponentData<Translation>(e).Value * new float3(1f, 0f, 1f));
                    em.SetComponentData(e, new Rotation { Value = quaternion.LookRotationSafe(to, new float3(0f, 1f, 0f)) });
                    if (em.HasComponent<TargetDirection>(e))
                    {
                        var aim = em.GetComponentData<TargetDirection>(e);
                        aim.DefaultRotationSpeed = 0f;
                        aim.ForcedDirection._Value = aim.Direction = aim.AimDirection = to;
                        em.SetComponentData(e, aim);
                    }
                    n++;
                }
                return $"{n} turned";
            }
            case "root": // root <guid> <seconds>: those of this kind within 40 m of the player stay where they stand
            {
                var me = em.GetComponentData<Translation>(Player(em)).Value;
                var game = world.GetExistingSystemManaged<ServerScriptMapper>().GetServerGameManager();
                var n = 0;
                foreach (var e in All<Health>(em).Where(e => em.HasComponent<PrefabGUID>(e) && em.GetComponentData<PrefabGUID>(e)._Value == int.Parse(a[1]) && math.distance(em.GetComponentData<Translation>(e).Value, me) < 40f)) { Night.Rooted(em, game, e, Night.Breath, F(a[2])); n++; }
                return $"{n} rooted";
            }
            case "carry": // carry <guid> x y z: whoever of this kind is about is put there, and goes on with what he was doing
            {
                var kind = new PrefabGUID(int.Parse(a[1]));
                var n = 0;
                foreach (var e in All<Health>(em)) if (em.HasComponent<PrefabGUID>(e) && em.GetComponentData<PrefabGUID>(e) == kind && em.HasComponent<Translation>(e) && em.GetComponentData<Translation>(e).Value.x < 9000f) { Place(em, e, new float3(F(a[2]), F(a[3]), F(a[4]))); n++; }
                foreach (var e in All<GlobalPatrolState>(em)) // the walk itself goes on without him, and he belongs to it
                    if (em.HasBuffer<UnitCompositionGroupUnitEntry>(e) && em.HasComponent<Translation>(e) && em.GetBuffer<UnitCompositionGroupUnitEntry>(e) is var b && b.Length > 0 && b[0].Unit._Value == kind._Value) { em.SetComponentData(e, new Translation { Value = new float3(F(a[2]), F(a[3]), F(a[4])) }); n++; }
                return $"{n} carried";
            }
            case "grid": // grid <metres to each side>: a map of where he can walk round the player, one sign a metre, north above
            {
                var at = em.GetComponentData<Translation>(Player(em)).Value;
                var n = (int)F(a[1]);
                bool Free(float3 p) => Phases.CanWalk(em, Hunter.Prefab, p, p + new float3(0.5f, 0f, 0f)) && Phases.CanWalk(em, Hunter.Prefab, p, p + new float3(0f, 0f, 0.5f)) && Phases.CanWalk(em, Hunter.Prefab, p, p - new float3(0.5f, 0f, 0f)) && Phases.CanWalk(em, Hunter.Prefab, p, p - new float3(0f, 0f, 0.5f));
                return string.Join("|", Enumerable.Range(0, 2 * n + 1).Select(r => string.Concat(Enumerable.Range(0, 2 * n + 1).Select(c => r == n && c == n ? "@" : Free(new float3(at.x + c - n, at.y, at.z + n - r)) ? "." : "#")) + $" {n - r}"));
            }
            case "odds": Wanderer.Odds = F(a[1]); return "set"; // of a visit to a sleeper, 0..1
            case "mood": return Wanderer.Describe(em);
            case "visit": return Wanderer.Visit(world, Player(em), a.Length > 1 ? F(a[1]) : 70f); // visit [metres]: as if the player had lain down
            case "claims": Castles.Open = a[1] == "off"; return "set"; // claims off|on: for a film, he may stand on a plot that somebody has claimed
            case "stroll": // stroll [height] x z x z...: he walks by these places, at the player's height if none is given, past the player
            {
                var given = a.Length % 2 == 0;
                var y = given ? F(a[1]) : em.GetComponentData<Translation>(Player(em)).Value.y;
                var from = given ? 2 : 1;
                return Wanderer.Stroll(em, Enumerable.Range(0, (a.Length - from) / 2).Select(i => new float3(F(a[from + 2 * i]), y, F(a[from + 1 + 2 * i]))).ToArray());
            }
            case "most": Lens.Most = int.Parse(a[1]); return "set";
            case "hunt": return Scent.Run(world, Player(em), a); // hunt [<guid>|off]: who follows whose blood; the player asks for a trail, or gives it up
            case "best": // best [how many]: the highest level each kind of gear in the game's data can give
            {
                var map = world.GetExistingSystemManaged<PrefabCollectionSystem>()._PrefabGuidToEntityMap;
                var all = map.GetKeyValueArrays(Allocator.Temp);
                var rows = new System.Collections.Generic.List<(string kind, float level, string name)>();
                for (var i = 0; i < all.Length; i++)
                {
                    var e = all.Values[i];
                    if (!em.HasComponent<EquippableData>(e)) continue;
                    var kind = em.GetComponentData<EquippableData>(e).EquipmentType.ToString();
                    var name = NameOf(world, all.Keys[i]);
                    if (em.HasComponent<ArmorLevelSource>(e)) rows.Add((kind + " armor", em.GetComponentData<ArmorLevelSource>(e).Level, name));
                    if (em.HasComponent<WeaponLevelSource>(e)) rows.Add((kind + " weapon", em.GetComponentData<WeaponLevelSource>(e).Level, name));
                    if (em.HasComponent<SpellLevelSource>(e)) rows.Add((kind + " spell", em.GetComponentData<SpellLevelSource>(e).Level, name));
                }
                all.Dispose();
                var take = a.Length > 1 ? int.Parse(a[1]) : 6;
                return string.Join("\n    ", rows.GroupBy(r => r.kind).OrderBy(g => g.Key).Select(g => $"{g.Key} ({g.Count()}): " + string.Join(", ", g.OrderByDescending(r => r.level).Take(take).Select(r => FormattableString.Invariant($"{r.level:0.##} {r.name}")))));
            }
            case "with": // with <component> [file]: every entity that carries it, with its guid and place; whole dumps to a file
            {
                var all = Lens.With(world, a[1]);
                if (a.Length > 2)
                {
                    using var w = new StreamWriter(Path.Combine(Paths.BepInExRootPath, "dhampir", a[2]));
                    foreach (var e in all) w.WriteLine($"#{e.Index}\n    {Lens.Dump(world, e, a[3..])}");
                }
                return $"{all.Length}: " + string.Join(" | ", all.Take(30).Select(e => $"#{e.Index} {(em.HasComponent<PrefabGUID>(e) ? Lens.Name(world, em.GetComponentData<PrefabGUID>(e)._Value) : "")} {(em.HasComponent<Translation>(e) ? em.GetComponentData<Translation>(e).Value.ToString() : "")}"));
            }
            case "aggroable":
            {
                var c = Player(em);
                if (!em.HasComponent<Aggroable>(c)) return "no component";
                var g = em.GetComponentData<Aggroable>(c);
                if (a.Length > 1) { g.Value._Value = a[1] == "on"; g.AggroFactor._Value = 1f; g.DistanceFactor._Value = 1f; em.SetComponentData(c, g); }
                return $"value={g.Value._Value} aggro={g.AggroFactor._Value} distance={g.DistanceFactor._Value} dead={em.GetComponentData<Health>(c).IsDead}";
            }
            case "dismiss": // dismiss <prefab guid>: removes the units of that type standing within 40 m of the player
            {
                var p = em.GetComponentData<Translation>(Player(em)).Value;
                var n = 0;
                foreach (var e in All<UnitLevel>(em).Where(e => em.GetComponentData<PrefabGUID>(e)._Value == int.Parse(a[1]) && math.distance(em.GetComponentData<Translation>(e).Value, p) < 40f)) { ProjectM.Shared.DestroyUtility.Destroy(em, e); n++; }
                return $"{n} removed";
            }
            case "raze": // raze <part of a prefab name>[|<another>...] <x> <z> <metres>: clears a building ground on a copy of the test world, as an axe would
            {
                var names = new System.Collections.Generic.HashSet<int>();
                foreach (var kv in world.GetExistingSystemManaged<PrefabCollectionSystem>()._SpawnableNameToPrefabGuidDictionary)
                    if (a[1].Split('|').Any(part => kv.Key.Contains(part, StringComparison.OrdinalIgnoreCase))) names.Add(kv.Value._Value);
                var gone = All<Translation>(em).Where(e => em.HasComponent<PrefabGUID>(e) && !em.HasComponent<Prefab>(e) && names.Contains(em.GetComponentData<PrefabGUID>(e)._Value)
                    && math.distance(em.GetComponentData<Translation>(e).Value.xz, new float2(F(a[2]), F(a[3]))) < F(a[4])).ToArray();
                foreach (var e in gone) if (em.Exists(e)) ProjectM.Shared.DestroyUtility.Destroy(em, e);
                return $"{gone.Length} removed";
            }
            case "clearing": // clearing <search radius> <free radius>: walkable spots with the fewest trees and rocks around
            {
                var p = em.GetComponentData<Translation>(Player(em)).Value;
                float far = F(a[1]), free = F(a[2]);
                var things = All<ProjectM.Tiles.TileModel>(em).Where(e => em.HasComponent<Translation>(e) && !em.HasComponent<UnitLevel>(e)).Select(e => em.GetComponentData<Translation>(e).Value).Where(v => math.distance(v, p) < far + free).ToArray();
                var spots = All<UnitLevel>(em).Where(e => em.HasComponent<Translation>(e)).Select(e => em.GetComponentData<Translation>(e).Value).Where(v => math.distance(v, p) < far).ToArray();
                return $"{things.Length} things, {spots.Length} spots: " + string.Join(" | ", spots.Select(v => (v, n: things.Count(t => math.distancesq(t.xz, v.xz) < free * free))).OrderBy(x => x.n).Take(12).Select(x => $"{x.v.x:F0} {x.v.y:F0} {x.v.z:F0} ({x.n})"));
            }
            case "sun": // sun off|on: the game's own debug switch for sun damage, on this test server only
            {
                var set = new SetDebugSettingEvent { SettingType = DebugSettingType.SunDamageDisabled, Value = a[1] == "off" };
                world.GetExistingSystemManaged<DebugEventsSystem>().SetDebugSetting(0, ref set);
                return "requested";
            }
            case "bloodmoon": world.GetExistingSystemManaged<DebugEventsSystem>().JumpToNextBloodMoon(); return "requested";
            case "time":
            {
                var e = All<DayNightCycle>(em)[0];
                var c = em.GetComponentData<DayNightCycle>(e);
                return $"day={c.GameDateTimeNow.Day} hour={c.GameDateTimeNow.Hour} span={c.DayTimeSpan} nextBloodMoon={c.NextBloodMoonDay} dayLength={c.DayDurationInSeconds}";
            }
            case "hour": // hour 0-23: the game's own request, so clients follow
            {
                var ev = em.CreateEntity();
                em.AddComponentData(ev, new FromCharacter { User = All<User>(em).First(u => em.GetComponentData<User>(u).IsConnected), Character = Player(em) });
                em.AddComponentData(ev, new SetTimeOfDayEvent { Day = a.Length > 2 ? int.Parse(a[2]) : 0, Hour = int.Parse(a[1]), Type = SetTimeOfDayEvent.SetTimeType.Set });
                return "requested";
            }
            case "names": // every prefab name to names.txt
            {
                var sys = world.GetExistingSystemManaged<PrefabCollectionSystem>();
                var keys = sys._PrefabGuidToEntityMap.GetKeyArray(Allocator.Temp);
                using var w = new StreamWriter(Path.Combine(Paths.BepInExRootPath, "dhampir", "names.txt"));
                var n = 0;
                foreach (var k in keys)
                    if (sys._PrefabDataLookup.TryGetValue(k, out var d)) { w.WriteLine($"{k._Value}\t{d.AssetName}"); n++; }
                return $"{n} names";
            }
            case "kit": // ability groups on the hunter, or on a named prefab
            {
                var e = a.Length > 1 ? Find(world, a[1]) : Hunters(em)[0];
                var b = em.GetBuffer<AbilityGroupSlotBuffer>(e);
                var list = new System.Collections.Generic.List<string>();
                for (var i = 0; i < b.Length; i++) list.Add($"{i}={b[i].BaseAbilityGroupOnSlot._Value}");
                return string.Join(" ", list);
            }
            case "cast": // cast <ability group guid> [#entity index]
            {
                var g = world.GetExistingSystemManaged<ServerScriptMapper>().GetServerGameManager();
                foreach (var e in a.Length > 2 ? new[] { em.GetEntityByEntityIndex(int.Parse(a[2][1..])) } : Hunters(em)) g.ForceCastAbilityGroup(e, new PrefabGUID(int.Parse(a[1])));
                return "asked";
            }
            case "buffs": // active buffs on the player, or on the hunter: buffs his
            {
                var c = a.Length > 1 ? Hunters(em)[0] : Player(em);
                var b = em.GetBuffer<BuffBuffer>(c);
                var list = new System.Collections.Generic.List<string>();
                for (var i = 0; i < b.Length; i++) list.Add($"{NameOf(world, b[i].PrefabGuid)}({b[i].PrefabGuid._Value})");
                return string.Join(" ", list);
            }
            case "buff": // buff <guid>   (on the player)
            {
                var c = Player(em);
                var ok = world.GetExistingSystemManaged<ServerScriptMapper>().GetServerGameManager().TryInstantiateBuffEntityImmediate(c, c, new PrefabGUID(int.Parse(a[1])));
                return ok ? "applied" : "refused";
            }
            case "unbuff":
            {
                var b = em.GetBuffer<BuffBuffer>(Player(em));
                for (var i = 0; i < b.Length; i++)
                    if (b[i].PrefabGuid._Value.ToString() == a[1]) { ProjectM.Shared.DestroyUtility.Destroy(em, b[i].Entity); return "removed"; }
                return "not active";
            }
            default: return "unknown command";
        }
    }

    private static string Sleep(World world, EntityManager em, Entity e)
    {
        var said = "";
        if (em.HasComponent<RespawnPoint>(e)) { var r = em.GetComponentData<RespawnPoint>(e); said += $"\n  respawn point type={r.RespawnPointType} exit={r.SpawnExitOffset} delay={r.SpawnDelayBuff._Value} sleeping={r.SpawnSleepingBuff._Value} owned={r.HasRespawnPointOwner}"; }
        if (em.HasComponent<InsideBuff>(e)) said += $"\n  inside, leaves with {em.GetComponentData<InsideBuff>(e).ExitBuff._Value}";
        if (em.HasComponent<LifeTime>(e)) { var l = em.GetComponentData<LifeTime>(e); said += $"\n  lives {l.Duration}s then {l.EndAction}"; }
        if (em.HasBuffer<InteractAbilityBuffer>(e)) { var b = em.GetBuffer<InteractAbilityBuffer>(e); for (var i = 0; i < b.Length; i++) said += $"\n  interact {NameOf(world, b[i].Ability)} {b[i].Ability._Value}"; }
        return said;
    }

    internal static Entity Player(EntityManager em)
    {
        var u = All<User>(em).Select(e => em.GetComponentData<User>(e)).First(x => x.IsConnected);
        var c = u.LocalCharacter._Entity;
        if (!em.Exists(c)) throw new InvalidOperationException("the connected user has no character yet");
        return c;
    }

    internal static string NameOf(World world, PrefabGUID guid)
    {
        foreach (var kv in world.GetExistingSystemManaged<PrefabCollectionSystem>()._SpawnableNameToPrefabGuidDictionary)
            if (kv.Value == guid) return kv.Key;
        return "?";
    }

    /// Every prefab the game knows by name.
    internal static List<(string Name, int Guid)> Names(World world)
    {
        var all = new List<(string, int)>();
        foreach (var kv in world.GetExistingSystemManaged<PrefabCollectionSystem>()._SpawnableNameToPrefabGuidDictionary) all.Add((kv.Key, kv.Value._Value));
        return all;
    }

    private static Entity Find(World world, string name)
    {
        var s = world.GetExistingSystemManaged<PrefabCollectionSystem>();
        var guid = int.TryParse(name, out var id) ? new PrefabGUID(id) : s._SpawnableNameToPrefabGuidDictionary[name];
        return s._PrefabGuidToEntityMap[guid];
    }

    internal static void Place(EntityManager em, Entity e, float3 at)
    {
        em.SetComponentData(e, new Translation { Value = at });
        em.SetComponentData(e, new LastTranslation { Value = at });
    }

    internal static Entity[] Hunters(EntityManager em) => All<Health>(em).Where(e => em.HasComponent<PrefabGUID>(e) && em.GetComponentData<PrefabGUID>(e) == Hunter.Guid).ToArray();

    internal static Entity[] All<T>(EntityManager em)
    {
        var q = ServerTest.Query(em, ComponentType.ReadOnly<T>());
        var all = q.ToEntityArray(Allocator.Temp);
        var r = new Entity[all.Length];
        for (var i = 0; i < r.Length; i++) r[i] = all[i];
        all.Dispose();
        q.Dispose();
        return r;
    }
}
