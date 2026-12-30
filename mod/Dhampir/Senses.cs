using System;
using System.Collections.Generic;
using System.Linq;
using ProjectM;
using ProjectM.CastleBuilding;
using ProjectM.Hybrid;
using ProjectM.Network;
using ProjectM.Terrain;
using Stunlock.Core;
using Unity.Entities;
using Unity.Transforms;
using UnityEngine;

namespace Dhampir;

/// What can be seen of the one at this screen, and of the world around the hunter: a table of facts, and the
/// moments worth noticing. Only what the game itself knows is noticed, and nothing here knows a word of dialogue.
internal static class Senses
{
    private const int Simon = 336560131, Dracula = -327335305;
    private static readonly Dictionary<int, string> Signs = new() // the game's own mark on a player -> what it means
    {
        [-53860211] = "human", [-868350144] = "human", [-434940480] = "human", [-351718282] = "wolf", [-1158884666] = "wolf", [-1687924191] = "wolf", [-46579774] = "wolf",
        [-1569370346] = "bear", [-858273386] = "bear", [902394170] = "rat", [-1038422434] = "toad", [332075952] = "toad", [124832551] = "spider", [1205505492] = "bat",
        [854656674] = "mounted", [-978792376] = "mounted", [-1936451181] = "mounted", [-1627838818] = "mounted", [-2000859158] = "mounted", [2112789321] = "mounted",
        [-1441363163] = "bow", [-1398118066] = "dance", [-2064936255] = "dance", [-508293388] = "taunt", [24204068] = "laugh", [1276841926] = "salute", [1983064823] = "surrender", [-198823786] = "sit",
        [-1353936983] = "fishing", [-2147040513] = "leading", [-1315531444] = "burning",
    };
    private static readonly string[] Forms = { "human", "wolf", "bear", "rat", "toad", "spider" }, Gestures = { "dance", "taunt", "laugh", "salute", "surrender" };
    private static readonly HashSet<int> Kings = new(), Named = new(), Blades = new(); // armour of Dracula; weapons with a name of their own; swords

    private static readonly Dictionary<string, double> Facts = new();
    private static HashSet<string> _was = new(), _is = new();
    private static readonly Dictionary<string, float> Since = new();
    private static float _next, _far, _health, _hurtAt = -99f, _beside, _still, _asked;
    private static Vector3 _last;
    private static Entity _me, _plot;
    private static World _world;
    private static Vector3 _him;
    private static int _strokes, _struck;
    private static float _stroke, _chopped = -999f;
    private static int _group;
    private static bool _clear;
    private static string _what = ""; // for the log

    /// What is looked for only when a remark is about to speak of it. A remark may name nothing that is not there.
    private static readonly Dictionary<string, Func<EntityManager, double>> Looks = new()
    {
        ["floors"] = em => Floors(em).Count, ["doors"] = em => Mine<Door>(em).Count(e => !em.GetComponentData<Door>(e).OpenState && Away(em, e, _last) < 25f), ["indoors"] = Indoors,
        ["prisoners"] = em => Mine<PrisonCell>(em).Count(e => em.GetComponentData<PrisonCell>(e).ImprisonedEntity._Entity != Entity.Null),
        ["tree"] = em => Tree(em) < 6f ? 1 : 0, ["chopped"] = _ => Time.time - _chopped < 120f ? 1 : 0, ["vampires"] = Vampires, ["whip"] = Whip,
    };

    internal static double Fact(string name)
    {
        if (!Looks.TryGetValue(name, out var look)) return Facts.TryGetValue(name, out var v) ? v : LeftHand.Memory.Counts.GetValueOrDefault(name);
        if (_world == null || !_world.IsCreated) return 0;
        return Facts[name] = look(_world.EntityManager);
    }
    internal static void Know(string name, double value) => Facts[name] = value;
    internal static bool Sees(string sign) => _is.Contains(sign);
    internal static string Describe() => string.Join(" ", Facts.Where(f => f.Value != 0).OrderBy(f => f.Key).Select(f => $"{f.Key}={f.Value:0.##}")) + (Fact("danger") != 0 ? _what : "");

    /// Called for the hunter in view. Says what has just begun or ended.
    internal static void Tick(World world, EntityManager em, Entity hunter, Vector3 him, Entity me, Vector3 at)
    {
        if (Time.time < _next || me == Entity.Null || !em.Exists(me)) return;
        var dt = Mathf.Min(1f, Time.time - _next + 0.25f);
        _next = Time.time + 0.25f;
        Prepare(world);
        var near = Vector2.Distance(new Vector2(him.x, him.z), new Vector2(at.x, at.z)); // one who takes wing is still within earshot
        Know("distance", near);
        (_was, _is) = (_is, new HashSet<string>());
        if (em.HasBuffer<BuffBuffer>(me))
        {
            var b = em.GetBuffer<BuffBuffer>(me);
            for (var i = 0; i < b.Length; i++) if (Signs.TryGetValue(b[i].PrefabGuid._Value, out var s)) _is.Add(s);
        }
        foreach (var s in Signs.Values) Know(s, _is.Contains(s) ? 1 : 0);
        if (em.HasComponent<Health>(me))
        {
            var h = em.GetComponentData<Health>(me);
            if (me == _me && h.Value < _health - 1f) _hurtAt = Time.time;
            _health = h.Value;
            Know("health", h.MaxHealth._Value > 0 ? h.Value / h.MaxHealth._Value : 1);
        }
        (_me, _world, _him) = (me, world, him);
        Know("afoot", _is.Overlaps(Forms) || _is.Contains("bat") || _is.Contains("mounted") ? 0 : 1);
        _still = Vector3.Distance(at, _last) < 0.15f ? _still + dt : 0f;
        _last = at;
        Know("still", _still);
        if (Time.time > _far) { _far = Time.time + 1.5f; Around(world, em, hunter, him, me, at); }

        if (Began("bat")) LeftHand.Moment("wings");
        else if (Forms.Any(Began)) LeftHand.Moment("form");
        else if (Began("bow")) LeftHand.Bowed(near);
        else if (Gestures.Any(Began)) LeftHand.Moment("gesture");
        else if (Began("fishing")) LeftHand.Moment("fishing");
        else if (_was.Contains("mounted") && !_is.Contains("mounted") && Time.time - _hurtAt < 1.2f) LeftHand.Moment("unhorsed");
        if (em.HasComponent<AbilityBar_Shared>(me))
        {
            var g = em.GetComponentData<AbilityBar_Shared>(me).CastGroup._Entity;
            var group = g != Entity.Null && em.Exists(g) && em.HasComponent<PrefabGUID>(g) ? em.GetComponentData<PrefabGUID>(g)._Value : 0;
            if (group != _group && group is 1548379114 or -376210658) LeftHand.Moment("feed"); // AB_Feed_03_Complete, AB_Feed_01_Initiate
            _group = group;
            var casts = em.GetComponentData<AbilityBar_Shared>(me).CastStartedCounter;
            if (casts != _struck && Presence.Now != Presence.Scene.Fight && Tree(em) < 3.5f && !Company(em, 7f)) // blow after blow beside a tree, and nobody else there to be struck
            {
                _strokes = Time.time - _stroke < 12f ? _strokes + 1 : 1;
                _stroke = Time.time;
                if (_strokes >= 3) _chopped = Time.time;
            }
            _struck = casts;
        }
        // He walks on, and this one keeps walking beside him.
        _beside = Presence.Now is Presence.Scene.Passing or Presence.Scene.Away && near < 20f && _still < 1f ? _beside + dt : Mathf.Max(0f, _beside - dt * 2f);
        if (_beside > 45f) { _beside = 0f; LeftHand.Moment("follow"); }
        if (Fact("day") != 0 && Fact("sunlit") == 0 && _still > 5f && Presence.Now != Presence.Scene.Fight) LeftHand.Moment("shade");
        if (Time.time < _asked) return;
        _asked = Time.time + 5f;
        if (Fact("led") != 0) LeftHand.Moment("simon");
        if (Presence.Now is Presence.Scene.Fight or Presence.Scene.Elsewhere or Presence.Scene.Look) return;
        if (Fact("simon") != 0 && LeftHand.Moment("simon") || Fact("danger") != 0 && LeftHand.Moment("danger") || Fact("dracula_castle") != 0 && LeftHand.Moment("castle")) return;
        if (Presence.Now is not (Presence.Scene.Passing or Presence.Scene.Away)) return;
        _ = Fact("hour") is >= 8 and < 9 && LeftHand.Moment("dawn") || LeftHand.Moment("region") || LeftHand.Moment("road");
    }

    private static bool Began(string s) => _is.Contains(s) && !_was.Contains(s);

    /// What changes slowly.
    private static void Around(World world, EntityManager em, Entity hunter, Vector3 him, Entity me, Vector3 at)
    {
        if (em.HasComponent<Equipment>(me))
        {
            var e = em.GetComponentData<Equipment>(me);
            Know("level", e.GetFullLevel());
            Know("crown", new[] { e.ArmorChestSlot, e.ArmorLegsSlot, e.ArmorGlovesSlot, e.ArmorFootgearSlot }.Count(s => Kings.Contains(s.SlotId._Value)) >= 3 ? 1 : 0);
            Know("named", Named.Contains(e.WeaponSlot.SlotId._Value) ? 1 : 0);
            Know("blade", Blades.Contains(e.WeaponSlot.SlotId._Value) ? 1 : 0);
            Know("armed", e.WeaponSlot.SlotId._Value != 0 ? 1 : 0);
        }
        if (em.HasComponent<Blood>(me)) { var b = em.GetComponentData<Blood>(me); Know("quality", b.Quality); Know("thirst", b.MaxBlood._Value > 0 ? 1 - b.Value / b.MaxBlood._Value : 0); }
        if (em.HasComponent<TakeDamageInSun>(me)) Know("sunlit", em.GetComponentData<TakeDamageInSun>(me).IsInSun ? 1 : 0);
        var clock = DevConsole.All<DayNightCycle>(em);
        if (clock.Length > 0)
        {
            var c = em.GetComponentData<DayNightCycle>(clock[0]);
            var t = c.GameDateTimeNow;
            Know("hour", t.Hour + t.Minute / 60.0);
            Know("day", c.TimeOfDay == TimeOfDay.Day ? 1 : 0);
            Know("bloodmoon", c.IsBloodMoonDay() && c.TimeOfDay == TimeOfDay.Night ? 1 : 0);
        }
        foreach (var seen in Looks.Keys) Facts.Remove(seen); // looked for again when it matters
        // Who stands around him.
        var (players, simon, danger) = (0, 0, 0f);
        foreach (var p in DevConsole.All<PlayerCharacter>(em))
            if (em.HasComponent<Translation>(p) && Away(em, p, him) < 30f && !(em.HasComponent<Health>(p) && em.GetComponentData<Health>(p).IsDead)) players++;
        foreach (var v in DevConsole.All<VBloodUnit>(em))
        {
            if (v == hunter || em.HasComponent<HybridModelSeed>(v) && em.GetComponentData<HybridModelSeed>(v).Seed == Hunter.Seed || !em.HasComponent<Translation>(v) || !em.HasComponent<Health>(v) || em.GetComponentData<Health>(v).IsDead) continue;
            var d = Away(em, v, him);
            if (d > 55f || d < 0.5f) continue;
            if (em.GetComponentData<PrefabGUID>(v)._Value == Simon) simon = 1; else if (danger == 0f || d < danger) { danger = d; _what = $" danger is {em.GetComponentData<PrefabGUID>(v)._Value} #{v.Index}"; }
        }
        // Whoever fights him and draws the fight toward the other hunter had that in mind.
        if (Presence.Now != Presence.Scene.Fight) _clear = simon == 0;
        Know("led", Presence.Now == Presence.Scene.Fight && _clear && simon != 0 ? 1 : 0);
        Know("players", players); Know("simon", simon); Know("danger", danger);
        var user = DevConsole.All<LocalUser>(em).FirstOrDefault();
        if (user != Entity.Null)
        {
            if (em.HasComponent<CurrentWorldRegion>(user)) Know("region", (int)em.GetComponentData<CurrentWorldRegion>(user).CurrentRegion);
            if (em.HasComponent<ProgressionMapper>(user))
            {
                var p = em.GetComponentData<ProgressionMapper>(user).ProgressionEntity._Entity;
                if (p != Entity.Null && em.Exists(p) && em.HasBuffer<UnlockedProgressionElement>(p))
                {
                    // UnlockedVBlood stays on the server; here each of the beaten stands in the list of what is unlocked.
                    var b = em.GetBuffer<UnlockedProgressionElement>(p);
                    var (king, hunterDown) = (0, 0);
                    for (var i = 0; i < b.Length; i++) { var g = b[i].UnlockedPrefab._Value; if (g == Dracula) king = 1; if (g == Simon) hunterDown = 1; }
                    Know("beaten_dracula", king); Know("beaten_simon", hunterDown);
                }
            }
        }
        var plot = _plot = Castles.Claimed(world, new Unity.Mathematics.float3(at.x, at.y, at.z));
        Know("home", plot != Entity.Null ? 1 : 0);
        var heart = plot != Entity.Null ? em.GetComponentData<CastleTerritory>(plot).CastleHeart : Entity.Null;
        if (heart != Entity.Null && em.Exists(heart) && em.HasComponent<CastleHeart>(heart)) { var h = em.GetComponentData<CastleHeart>(heart); Know("servants", h.ServantCount); Know("cells", h.PrisonCellCount); }
        Know("dracula_castle", Vector2.Distance(new Vector2(him.x, him.z), Throne) < 240f ? 1 : 0);
    }

    private static readonly Vector2 Throne = new(-125f, -590f); // the ruin of Dracula's castle in Mortium

    private static float Away(EntityManager em, Entity e, Vector3 from)
    {
        var p = em.GetComponentData<Translation>(e).Value;
        return Vector3.Distance(new Vector3(p.x, p.y, p.z), from);
    }

    /// What stands on the ground this one is on, if it is claimed.
    private static IEnumerable<Entity> Mine<T>(EntityManager em) => _plot == Entity.Null ? Array.Empty<Entity>()
        : DevConsole.All<T>(em).Where(e => em.HasComponent<Translation>(e) && Castles.Claimed(_world, em.GetComponentData<Translation>(e).Value) == _plot);

    private static List<Entity> Floors(EntityManager em) => Mine<CastleFloor>(em).ToList();

    /// Walls on every side: no way out over the floors but through a wall or a door.
    private static double Indoors(EntityManager em)
    {
        var under = Floors(em).Where(e => em.GetComponentData<Translation>(e).Value is var p && Mathf.Abs(p.x - _last.x) <= 2.6f && Mathf.Abs(p.z - _last.z) <= 2.6f && Mathf.Abs(p.y - _last.y) < 2.5f).DefaultIfEmpty(Entity.Null).First();
        if (under == Entity.Null) return 0;
        var (seen, next) = (new HashSet<Entity> { under }, new Queue<Entity>());
        next.Enqueue(under);
        while (next.Count > 0)
        {
            if (seen.Count > 400) return 0; // too large a hall to call a hiding place
            var f = em.GetComponentData<CastleFloor>(next.Dequeue());
            foreach (var (wall, beyond) in new[] { (f.WallNorth, f.NeighbourFloorNorth.Entity), (f.WallEast, f.NeighbourFloorEast.Entity), (f.WallSouth, f.NeighbourFloorSouth.Entity), (f.WallWest, f.NeighbourFloorWest.Entity) })
            {
                if (wall != Entity.Null) continue;
                if (beyond == Entity.Null || !em.Exists(beyond) || !em.HasComponent<CastleFloor>(beyond)) return 0;
                if (seen.Add(beyond)) next.Enqueue(beyond);
            }
        }
        return 1;
    }

    private const int Resource = 1, Wood = 1, PlayerVampire = 6, NightVampire = 9; // MainEntityCategory, MaterialCategory, UnitCategory
    private static Entity[] _trees = Array.Empty<Entity>();
    private static float _treesAt = -99f;

    /// How far the nearest standing tree is.
    private static float Tree(EntityManager em)
    {
        if (Time.time - _treesAt > 5f)
        {
            _treesAt = Time.time;
            _trees = Woods(em, 20f);
        }
        return _trees.Where(em.Exists).Select(e => Away(em, e, _last)).DefaultIfEmpty(99f).Min();
    }

    private static Entity[] Woods(EntityManager em, float metres) => DevConsole.All<EntityCategory>(em).Where(e => em.GetComponentData<EntityCategory>(e) is var c && c.MainCategoryInt._Value == Resource && c.MaterialCategoryInt._Value == Wood && em.HasComponent<Translation>(e) && Away(em, e, _last) < metres
        && em.HasComponent<PrefabGUID>(e) && Lens.Name(_world, em.GetComponentData<PrefabGUID>(e)._Value) is var n && !n.Contains("Sapling") && !n.Contains("Stump")).OrderBy(e => Away(em, e, _last)).ToArray();

    /// For a test: the nearest trees.
    internal static string Trees() => _world == null ? "nobody has looked" : string.Join(" | ", Woods(_world.EntityManager, 70f).Take(4).Select(e => $"{Lens.Name(_world, _world.EntityManager.GetComponentData<PrefabGUID>(e)._Value)} {_world.EntityManager.GetComponentData<Translation>(e).Value} {Away(_world.EntityManager, e, _last):F1} m"));

    private static bool Alive(EntityManager em, Entity e) => em.HasComponent<Translation>(e) && em.HasComponent<Health>(e) && em.GetComponentData<Health>(e) is var h && !h.IsDead && h.Value > 0f;

    /// Anybody but the one at this screen, so near.
    private static bool Company(EntityManager em, float metres) => DevConsole.All<AggroConsumer>(em).Any(e => e != _me && Alive(em, e) && Away(em, e, _last) < metres);

    /// How many of them he has before his eyes.
    private static double Vampires(EntityManager em) => DevConsole.All<EntityCategory>(em).Count(e => em.GetComponentData<EntityCategory>(e) is var c && c.MainCategoryInt._Value == 0 && c.UnitCategoryInt._Value is PlayerVampire or NightVampire && Alive(em, e) && Away(em, e, _him) < 30f);

    /// The other hunter is at work, not only somewhere near.
    private static double Whip(EntityManager em) => DevConsole.All<VBloodUnit>(em).Any(v => em.GetComponentData<PrefabGUID>(v)._Value == Simon && Alive(em, v) && Away(em, v, _him) < 55f && em.HasComponent<AggroConsumer>(v) && em.GetComponentData<AggroConsumer>(v).AggroTarget._Entity != Entity.Null) ? 1 : 0;

    internal static void Prepare(World world) { if (Kings.Count == 0) Read(world); }

    private static void Read(World world)
    {
        foreach (var (name, guid) in DevConsole.Names(world))
            if (name.Contains("_T09_Dracula")) Kings.Add(guid);
            else if (name.StartsWith("Item_Weapon_"))
            {
                if (name.Contains("_Legendary_") || name.Contains("_Unique_")) Named.Add(guid);
                if (name.StartsWith("Item_Weapon_Sword") || name.StartsWith("Item_Weapon_GreatSword") || name.StartsWith("Item_Weapon_Longsword") || name.StartsWith("Item_Weapon_Rapier")) Blades.Add(guid);
            }
        Plugin.Logger.LogInfo($"DHAMPIR senses: {Kings.Count} pieces of a king's armour, {Named.Count} weapons with a name");
    }

    /// For a test: what this screen's copy of the game holds about its own player's progress and company.
    internal static string Self(World world)
    {
        var em = world.EntityManager;
        var user = DevConsole.All<LocalUser>(em).FirstOrDefault();
        var p = user != Entity.Null && em.HasComponent<ProgressionMapper>(user) ? em.GetComponentData<ProgressionMapper>(user).ProgressionEntity._Entity : Entity.Null;
        var parts = "";
        if (p != Entity.Null && em.Exists(p)) { var t = em.GetComponentTypes(p); for (var i = 0; i < t.Length; i++) parts += " " + t[i].ToString(); t.Dispose(); }
        if (p != Entity.Null && em.HasBuffer<UnlockedProgressionElement>(p)) { var b = em.GetBuffer<UnlockedProgressionElement>(p); parts = $" {b.Length}:"; for (var i = 0; i < b.Length; i++) parts += " " + b[i].UnlockedPrefab._Value; }
        Plugin.Logger.LogInfo("DHAMPIR progress holds" + parts);
        parts = string.Join(" ", DevConsole.All<CastleHeart>(em).Take(6).Select(e => { var h = em.GetComponentData<CastleHeart>(e); return $"#{e.Index} floors={h.FloorCount} servants={h.ServantCount} cells={h.PrisonCellCount} level={h.Level} fuel={h.FuelQuantity}"; }));
        return $"user=#{user.Index} me=#{_me.Index} mapper={(user != Entity.Null && em.HasComponent<ProgressionMapper>(user))} progress=#{p.Index} exists={p != Entity.Null && em.Exists(p)} hearts: {parts}";
    }

    internal static void Clear() { _world = null; Facts.Clear(); _is.Clear(); _was.Clear(); _beside = 0f; }
}
