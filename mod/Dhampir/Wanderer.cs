using System;
using System.Collections.Generic;
using System.Linq;
using ProjectM;
using ProjectM.Network;
using Stunlock.Core;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Transforms;
using UnityEngine;

namespace Dhampir;

/// His life outside a fight. He travels the world's roads the way the game's own bosses do: a spirit walks the
/// road all the time and he appears where it is once somebody is near enough to see him. Three things are his
/// own. He looks at a vampire before he draws, and lets go one who steps back. He never sets foot on ground a
/// vampire has claimed. And when one sleeps, he may come and stand outside.
internal static class Wanderer
{
    private const int Simon = 336560131;                         // CHAR_VHunter_CastleMan: his patrol is the pattern, never the look
    private static readonly int[] Colleagues = { Simon, -1449631170, -1968372384 };
    /// Three roads the other hunters leave alone and he does not: the ruin of Dracula's castle, the lightning and
    /// poison of Gloomrot, the Cursed Forest. One stop in each, so he is seldom there.
    private static readonly float2[] Farther = { new(-326f, -690f), new(-1516f, -228f), new(-861f, -60f) };
    private const int HuntersHours = 863827908;                  // DTS_VampireHunters_Active, 17:00 to 9:00
    private static readonly int[] Asleep = { 845443603, 569692162, 381160212 }; // logged in asleep; lying down in the stone coffin and in the wooden one
    private const int Bow = -1441363163, Surrender = 1983064823;                // the game's own gestures: a courtesy he answers, and a fight he does not want
    private static readonly HashSet<int> Gestures = new() { -925169006, -1685517289, -53273186, 604121141, -370061286, 889811193, -158502505, -1462274656, -1064533554, -1525577000, 1489736348, -26826346, -658066984, -578764388, 1177797340, -452406649, -133703992, 808904257 }; // AB_Emote_Vampire_*_AbilityGroup
    private const int Wounded = -1992158531, Burning = -1315531444;
    private const float Stride = 1.5f, Notice = 14f, Close = 6f, Challenge = 10.5f, LetGo = 18f, Sight = 90f, Mercy = 60f, Courtesy = 300f; // metres, and the seconds he passes by someone he has let go, or who greeted him

    internal enum Mood { Road, Look, Fight, Line, Vigil, Leave }

    private static Entity _spirit, _him, _prey;
    private static Mood _mood;
    private static float _since, _look, _ignoreUntil, _idle, _health, _bowed;
    private static int _casts;
    private static float3 _outside, _roadAt;                     // his last step on free ground; where his patrol was before an errand
    private static bool _errand, _broken;
    private static (Mood Mood, Entity Prey) _then;               // what a trifle has called him away from
    private static readonly List<float3> _way = new();
    private static readonly HashSet<Entity> _visited = new();    // sleepers already judged this night

    internal static string Describe(EntityManager em)
    {
        var where = "";
        if (_him != Entity.Null && em.Exists(_him))
        {
            var at = em.GetComponentData<Translation>(_him).Value;
            where = $" at={at.x:F1},{at.z:F1} health={em.GetComponentData<Health>(_him).Value:F0} claimed={Castles.Claimed(em.World, at) != Entity.Null}";
        }
        return $"spirit=#{_spirit.Index} him=#{_him.Index} mood={_mood} for {Time.time - _since:F1}s prey=#{_prey.Index} off={Off(em):F0} errand={_errand} way={_way.Count}{where} quarrels: {Quarrels.Describe(em)}";
    }

    /// Development: by how many degrees he looks past the one he has noticed.
    private static float Off(EntityManager em)
    {
        if (_him == Entity.Null || _prey == Entity.Null || !em.Exists(_him) || !em.Exists(_prey)) return -1f;
        var way = em.GetComponentData<Translation>(_prey).Value - em.GetComponentData<Translation>(_him).Value;
        var face = math.mul(em.GetComponentData<Rotation>(_him).Value, new float3(0f, 0f, 1f));
        return Vector3.Angle(new Vector3(way.x, 0f, way.z), new Vector3(face.x, 0f, face.z));
    }

    internal static void Tick(World world)
    {
        if (_broken || Hunter.Prefab == Entity.Null) return;
        try { Live(world); }
        catch (Exception ex) { _broken = true; Plugin.Logger.LogError($"DHAMPIR wanderer stopped: {ex}"); }
    }

    private static void Live(World world)
    {
        var em = world.EntityManager;
        if (Time.time > _look)
        {
            _look = Time.time + 1f;
            if (_spirit == Entity.Null || !em.Exists(_spirit)) _spirit = Spirit(world);
            if (_spirit == Entity.Null) return;
            if (!em.HasComponent<VBloodUnitSpawnSource>(_spirit)) em.AddComponent<VBloodUnitSpawnSource>(_spirit); // where the game looks for the trail of his blood: his body if he has one, the spirit if not
            var units = em.GetBuffer<UnitCompositionActiveUnit>(_spirit);
            var him = units.Length > 0 ? units[0].UnitEntity : Entity.Null;
            if (him != _him) { _him = him; if (him != Entity.Null && em.Exists(him)) Arrive(em); }
            if (_him != Entity.Null && em.Exists(_him)) foreach (var part in Attached(em, _him)) Hunter.Unsaved(em, part);
            Sleepers(world);
        }
        if (_spirit == Entity.Null || !em.Exists(_spirit)) return;
        Scent.Tick(world, _him, _spirit);
        if (_errand) Lead(em);
        if (_stage is { } stage && _him != Entity.Null && em.Exists(_him))
        {
            if (Time.time > _staged || _mood != Mood.Road) _stage = null;
            else { _ignoreUntil = 0f; if (math.distance(em.GetComponentData<Translation>(_him).Value, stage) > 6f) DevConsole.Place(em, _him, stage); }
        }
        if (_him == Entity.Null || !em.Exists(_him) || em.GetComponentData<Health>(_him).IsDead || em.HasComponent<Disabled>(_him))
        {
            if (!_errand) return;
            if (_mood == Mood.Leave && !_strolls || _him != Entity.Null && em.Exists(_him) && em.GetComponentData<Health>(_him).IsDead) Home(em); // nobody can see him any more, or he is beaten: the next time he comes by his road, not to that door
            else if (_him != Entity.Null && em.Exists(_him) && em.HasComponent<Disabled>(_him)) DevConsole.Place(em, _him, _lead); // out of everybody's sight he is wherever the spirit is
            return;
        }
        _strolls = false;
        Decide(world, em);
    }

    /// The patrol of the game's own wandering hunter, copied: his roads, those of the other two, chosen at random.
    private static Entity Spirit(World world)
    {
        var em = world.EntityManager;
        var all = DevConsole.All<UnitCompositionGroupUnitEntry>(em).Where(e => em.HasComponent<GlobalPatrolState>(e) && em.HasBuffer<PatrolBusStopNode>(e) && em.GetBuffer<UnitCompositionGroupUnitEntry>(e).Length > 0)
            .Select(e => (e, unit: em.GetBuffer<UnitCompositionGroupUnitEntry>(e)[0].Unit)).ToArray();
        var mine = all.FirstOrDefault(x => x.unit == Hunter.Guid).e;
        if (mine != Entity.Null) { Hunter.Unsaved(em, mine); Rest(em, mine); return mine; } // from before a reload
        var source = all.FirstOrDefault(x => x.unit._Value == Simon).e;
        if (source == Entity.Null) return Entity.Null; // the world is still loading
        var stops = new List<PatrolBusStopNode>();
        foreach (var who in Colleagues)
        {
            var road = all.FirstOrDefault(x => x.unit._Value == who).e;
            if (road == Entity.Null) continue;
            var b = em.GetBuffer<PatrolBusStopNode>(road);
            for (var i = 0; i < b.Length; i++) if (!stops.Any(s => s.BusStopId.Equals(b[i].BusStopId))) stops.Add(b[i]);
        }
        var graph = Lens.Graph(em);
        var known = all.SelectMany(x => { var b = em.GetBuffer<PatrolBusStopNode>(x.e); return Enumerable.Range(0, b.Length).Select(i => b[i]).ToArray(); }).Select(s => (s, at: graph.TryGetBusStopPosition(s.BusStopId, out var p) ? p : new float3(1e6f))).ToArray();
        foreach (var place in Farther)
        {
            var (stop, where) = known.OrderBy(k => math.distancesq(k.at.xz, place)).First();
            if (math.distance(where.xz, place) < 30f && !stops.Any(s => s.BusStopId.Equals(stop.BusStopId))) stops.Add(stop); // the game's own stops, walked by its own patrols
        }
        var e = em.Instantiate(source);
        var types = em.GetComponentTypes(e);
        foreach (var t in types) // it belongs to no scene of the game
            if (t.ToString() is var n && (n.Contains("SubScene") || n.Contains("SceneSection") || n.Contains("SceneTag"))) em.RemoveComponent(e, t);
        types.Dispose();
        Hunter.Unsaved(em, e);
        var unit = em.GetBuffer<UnitCompositionGroupUnitEntry>(e);
        var u = unit[0]; u.Unit = Hunter.Guid; u.IsVBloodUnit = false; unit[0] = u;
        var group = em.GetBuffer<UnitCompositionGroupEntry>(e);
        var g = group[0]; g.TimeRequirement = new PrefabGUID(HuntersHours); group[0] = g;
        em.GetBuffer<UnitCompositionActiveUnit>(e).Clear();
        var nodes = em.GetBuffer<PatrolBusStopNode>(e);
        nodes.Clear();
        foreach (var s in stops) nodes.Add(s);
        var spawner = em.GetComponentData<UnitCompositionSpawner>(e);
        spawner.PositionSource = e;
        spawner.Initialized = false;
        spawner.SpawnerState = default;
        em.SetComponentData(e, spawner);
        Rest(em, e);
        var first = UnityEngine.Random.Range(0, stops.Count);
        var at = Lens.Graph(em).TryGetBusStopPosition(stops[first].BusStopId, out var p) ? p : em.GetComponentData<Translation>(source).Value;
        Begins(em, e, first, at);
        Plugin.Logger.LogInfo($"DHAMPIR spirit #{e.Index} starts at {at} with {stops.Count} stops, from #{source.Index}");
        return e;
    }

    /// Whoever fells him has the rest of that night, and the day, without him: he is back at the same hour a day later.
    private static void Rest(EntityManager em, Entity spirit)
    {
        var spawner = em.GetComponentData<UnitCompositionSpawner>(spirit);
        spawner.MinRespawnTime = spawner.MaxRespawnTime = em.GetComponentData<DayNightCycle>(DevConsole.All<DayNightCycle>(em)[0]).DayDurationInSeconds; // in seconds
        em.SetComponentData(spirit, spawner);
    }

    private static void Begins(EntityManager em, Entity spirit, int stop, float3 at)
    {
        em.GetBuffer<WaypointTargetBufferEntry>(spirit).Clear();
        em.SetComponentData(spirit, new GlobalPatrolState { StartBusStopIndex = stop, CurrentBusStopIndex = stop, TargetBusStopIndex = stop, PatrolType = GlobalPatrolType.Roaming });
        em.SetComponentData(spirit, new Translation { Value = at });
        var move = em.GetComponentData<MovePatrolState>(spirit);
        move.FromPosition = move.ToPosition = move.TargetPosition = at;
        move.WaypointProgress = 0f;
        move.Speed = Stride;
        em.SetComponentData(spirit, move);
    }

    private static void Arrive(EntityManager em)
    {
        Hunter.Unsaved(em, _him);
        Hunter.Harden(em, _him);
        _health = em.GetComponentData<Health>(_him).Value;
        _outside = em.GetComponentData<Translation>(_him).Value;
        Quarrels.Clear();
        Calm(em);
        if (!_errand) Turn(em, Mood.Road, Entity.Null);
        Plugin.Logger.LogInfo($"DHAMPIR he walks as #{_him.Index} at {_outside}, health {_health:F0}");
    }

    /// His ability slots and whatever is laid upon him: without him in the save they would be left behind in it, belonging to nobody.
    private static Entity[] Attached(EntityManager em, Entity e)
    {
        var b = em.GetBuffer<AttachedBuffer>(e);
        var all = new List<Entity>();
        for (var i = 0; i < b.Length; i++) if (em.Exists(b[i].Entity) && !em.HasComponent<PersistenceV2.DontSaveEntity>(b[i].Entity)) all.Add(b[i].Entity);
        return all.ToArray();
    }

    private static void Turn(EntityManager em, Mood mood, Entity prey)
    {
        if (mood != _mood || prey != _prey) Plugin.Logger.LogInfo($"DHAMPIR mood {_mood} -> {mood} prey=#{prey.Index} at {(_him != Entity.Null ? em.GetComponentData<Translation>(_him).Value : default)}");
        (_mood, _prey, _since, _seen, _bowed) = (mood, prey, Time.time, Time.time, 0f);
        if (prey != Entity.Null && em.HasComponent<AbilityBar_Shared>(prey)) _casts = em.GetComponentData<AbilityBar_Shared>(prey).CastStartedCounter;
    }

    /// No quarrel with anyone: the game's own chase is switched off until he has decided.
    private static void Calm(EntityManager em)
    {
        var g = em.GetComponentData<AggroConsumer>(_him);
        if (!g.Active._Value && g.AggroTarget._Entity == Entity.Null) return;
        g.Active._Value = false;
        g.AggroTarget = NetworkedEntity.ServerEntity(Entity.Null);
        g.AlertTarget = NetworkedEntity.ServerEntity(Entity.Null);
        em.SetComponentData(_him, g);
        em.GetBuffer<AggroBuffer>(_him).Clear();
    }

    private static void Draw(EntityManager em, Entity foe)
    {
        if (_mood is Mood.Vigil or Mood.Line && !Quarrels.Vampire(em, foe)) _then = (_mood, _prey); // he comes back to it
        else if (_mood != Mood.Fight) _then = default;
        Stand(em, false, default);
        Against(em, foe);
        _idle = Time.time;
        Turn(em, Mood.Fight, foe);
        Plugin.Logger.LogInfo($"DHAMPIR draws on {Quarrels.Name(em, foe)}, {(Quarrels.Worthy(em, foe) ? "a fight" : "one cut")}; quarrels: {Quarrels.Describe(em)}");
    }

    /// The game's own chase, given one name. Left to itself it also goes for whoever merely stands near.
    private static void Against(EntityManager em, Entity foe)
    {
        var g = em.GetComponentData<AggroConsumer>(_him);
        if (!g.Active._Value || g.ProximityWeight != 0f) { g.Active._Value = true; g.ProximityWeight = 0f; em.SetComponentData(_him, g); }
        var b = em.GetBuffer<AggroBuffer>(_him);
        var there = false;
        for (var i = b.Length - 1; i >= 0; i--) if (b[i].Entity == foe && b[i].ExternalValue >= 1000f) there = true; else b.RemoveAt(i);
        if (!there) b.Add(new AggroBuffer { Entity = foe, ExternalValue = 1000f, Weight = 1f, IsPlayer = Quarrels.Vampire(em, foe), TaggedForRemovalTime = double.PositiveInfinity });
    }

    private const float Turning = 500f; // the game's own speed for every unit
    private static (Entity who, quaternion at)? _facing;

    private static void Stand(EntityManager em, bool still, float3 toward)
    {
        var misc = em.GetComponentData<MiscAiGameplayData>(_him);
        if (misc.StopPatrol._Value != still) { misc.StopPatrol._Value = still; em.SetComponentData(_him, misc); }
        var f = em.GetComponentData<Follower>(_him);
        if (f.Stationary._Value != still) { f.Stationary._Value = still; em.SetComponentData(_him, f); } // otherwise he walks on until he has caught up
        if (!still)
        {
            _facing = null;
            var free = em.GetComponentData<TargetDirection>(_him);
            if (free.DefaultRotationSpeed == 0f || math.lengthsq(free.ForcedDirection._Value) > 0f) (free.DefaultRotationSpeed, free.ForcedDirection._Value) = (Turning, default);
            else return;
            em.SetComponentData(_him, free);
            return;
        }
        // He turns without haste. The game leaves a waiting unit as it stopped, so the turn is ours.
        var at = em.GetComponentData<Translation>(_him).Value;
        var way = math.normalizesafe(new float3(toward.x - at.x, 0f, toward.z - at.z));
        if (math.lengthsq(way) < 0.5f) return;
        var now = _facing is { } was && was.who == _him ? was.at : em.GetComponentData<Rotation>(_him).Value;
        var to = quaternion.LookRotationSafe(way, new float3(0f, 1f, 0f));
        var angle = 2f * math.acos(math.min(1f, math.abs(math.dot(now, to))));
        now = angle < 0.02f ? to : math.slerp(now, to, math.saturate(math.radians(110f) * Time.deltaTime / angle));
        _facing = (_him, now);
        em.SetComponentData(_him, new Rotation { Value = now });
        var aim = em.GetComponentData<TargetDirection>(_him);
        aim.DefaultRotationSpeed = 0f; // his own mind still wants to walk after the spirit, and the game would turn him that way every frame: he stood between the two, up to 140 degrees off
        aim.ForcedDirection._Value = aim.Direction = aim.AimDirection = way; // forced, or after a fight he goes on facing where it took him
        em.SetComponentData(_him, aim);
    }

    private static void Decide(World world, EntityManager em)
    {
        var at = em.GetComponentData<Translation>(_him).Value;
        if (Castles.Claimed(world, at) != Entity.Null) { at = _outside; DevConsole.Place(em, _him, at); } // no dash and no blow carries him over the line
        else _outside = at;

        // The nearest vampire he may look at, whether anybody at all stands on open ground, and how far the nearest one is.
        var (near, far, open, any) = (Entity.Null, float.MaxValue, false, float.MaxValue);
        foreach (var c in Players(em))
        {
            var d = math.distance(em.GetComponentData<Translation>(c).Value, at);
            any = math.min(any, d);
            if (Castles.Claimed(world, em.GetComponentData<Translation>(c).Value) != Entity.Null) continue;
            if (d < 45f) open = true;
            if (d < far && Fair(em, c)) (near, far) = (c, d);
        }
        // Nobody strikes him from behind a wall he may not cross.
        var h = em.GetComponentData<Health>(_him);
        var blows = Quarrels.Listen(em, _him);
        var safe = blows.Where(b => Quarrels.Vampire(em, b.Who) && Castles.Claimed(world, em.GetComponentData<Translation>(b.Who).Value) != Entity.Null).ToArray();
        foreach (var b in safe) Quarrels.Forget(b.Who);
        var back = blows.Count == safe.Length && !open ? _health : math.min(_health, h.Value + safe.Sum(b => b.Harm) * h.MaxHealth._Value);
        if (back > h.Value + 0.5f) { h.Value = back; em.SetComponentData(_him, h); }
        _health = h.Value;
        var foe = Quarrels.Judge(em, _him, _mood == Mood.Fight ? _prey : Entity.Null);
        if (foe != Entity.Null && Quarrels.Vampire(em, foe) && !Fair(em, foe)) { Quarrels.Forget(foe); foe = Entity.Null; }

        var for_ = Time.time - _since;
        var prey = _prey != Entity.Null && em.Exists(_prey) && Players(em).Contains(_prey) ? _prey : Entity.Null;
        var there = prey != Entity.Null ? em.GetComponentData<Translation>(prey).Value : default;
        var gap = prey != Entity.Null ? math.distance(there, at) : float.MaxValue;
        var home = prey != Entity.Null && Castles.Claimed(world, there) != Entity.Null;
        switch (_mood)
        {
            case Mood.Road:
            case Mood.Leave:
                if (_mood == Mood.Leave && _way.Count == 0 && any > Sight) { Home(em); return; }
                if (foe != Entity.Null) { Draw(em, foe); return; }
                Calm(em);
                Stand(em, false, default);
                if (near != Entity.Null && far < Notice && Time.time > _ignoreUntil && Quarrels.Sees(em, _him, near)) Turn(em, Mood.Look, near); // whoever he has let go he walks past, however near
                return;
            case Mood.Look:
                if (foe != Entity.Null) { Draw(em, foe); return; }
                Calm(em);
                if (prey != Entity.Null && Quarrels.Sees(em, _him, prey)) _seen = Time.time;
                if (prey == Entity.Null || home || !Fair(em, prey) || gap > LetGo || Time.time - _seen > 2.5f) { _ignoreUntil = Time.time + Mercy; Resume(em); return; }
                Stand(em, true, there);
                if (_bowed == 0f && Has(em, prey, Bow, Surrender)) { _bowed = Time.time; Plugin.Logger.LogInfo($"DHAMPIR #{prey.Index} bows"); }
                if (_bowed > 0f)
                {
                    if (Time.time - _bowed > (Time.time < _staged ? 12f : 4.2f)) { _ignoreUntil = Time.time + Courtesy; Resume(em); } // he has answered it, and goes his way
                    return;
                }
                var bar = em.GetComponentData<AbilityBar_Shared>(prey);
                var cast = bar.CastStartedCounter != _casts;
                if (cast && bar.CastGroup._Entity is var group && em.Exists(group) && em.HasComponent<PrefabGUID>(group) && Gestures.Contains(em.GetComponentData<PrefabGUID>(group)._Value)) (_casts, cast) = (bar.CastStartedCounter, false); // a wave of the hand is no attack
                if (cast && !AtHim(em, prey, there, at)) (_casts, cast) = (bar.CastStartedCounter, false); // nor is what is meant for somebody else
                if (Has(em, prey, InCombat)) // he fights somebody else: neither that he is near nor where he strikes is a challenge; a blow that lands is
                {
                    _busy = Time.time;
                    (_casts, cast) = (bar.CastStartedCounter, false);
                }
                var stood = Mathf.Min(for_, Time.time - _busy);
                if (cast && gap < Notice || gap < Close && stood > 1.2f || gap < Challenge && stood > 4.5f) { Quarrels.Ask(prey); Draw(em, prey); }
                else if (for_ > 14f) { _ignoreUntil = Time.time + Mercy; Resume(em); }
                return;
            case Mood.Fight:
                if (prey != Entity.Null && home) { Quarrels.Forget(prey); Calm(em); Line(world, em, at, there); return; }
                if (foe == Entity.Null) // it is settled, one way or the other
                {
                    Calm(em);
                    if (prey != Entity.Null) _ignoreUntil = Time.time + (Fair(em, prey) ? 8f : 20f);
                    var (mood, whom) = _then;
                    _then = default;
                    if (mood == Mood.Vigil && em.Exists(whom) && Has(em, whom, Asleep)) Turn(em, mood, whom); else Resume(em);
                    return;
                }
                if (foe != _prey) Draw(em, foe); else Against(em, foe);
                if (em.GetComponentData<AggroConsumer>(_him).AggroTarget._Entity != Entity.Null) _idle = Time.time;
                else if (Time.time - _idle > 3f) { Quarrels.Clear(); _ignoreUntil = Time.time + 8f; Calm(em); Resume(em); }
                return;
            case Mood.Line:
            case Mood.Vigil:
                if (foe != Entity.Null) { Draw(em, foe); return; }
                Calm(em);
                Stand(em, _way.Count == 0 && math.distance(_lead, at) < 3.2f, prey != Entity.Null ? there : at);
                if (prey != Entity.Null && !home && gap < Notice && Fair(em, prey)) { Turn(em, Mood.Look, prey); return; }
                var dawn = Hour(em) is >= 8 and < 17;
                if (_mood == Mood.Line ? for_ > 25f || prey == Entity.Null || gap > 45f : dawn || prey == Entity.Null || !Has(em, prey, Asleep) && for_ > 45f) Depart(world, em, at);
                else if (_mood == Mood.Vigil && Has(em, prey, Asleep)) _since = Time.time; // he waits as long as the sleep lasts
                return;
        }
    }

    private static float _seen, _busy;
    private const int InCombat = 581443919;

    /// The other faces him as they strike, and has nothing nearer before them: no creature, no tree, no rock; and no creature close by at all.
    private static bool AtHim(EntityManager em, Entity who, float3 from, float3 at)
    {
        var facing = math.mul(em.GetComponentData<Rotation>(who).Value, new float3(0f, 0f, 1f));
        var way = math.normalizesafe(new float3(at.x - from.x, 0f, at.z - from.z));
        if (math.dot(facing, way) < 0.8f || !Phases.Clear(em, _him, from, from + way * math.min(2.5f, math.distance(from, at)), 0.1f)) return false;
        var gap = math.distance(from, at);
        return !DevConsole.All<AggroConsumer>(em).Any(e => e != _him && em.HasComponent<Translation>(e) && em.GetComponentData<Translation>(e).Value is var p && math.distance(p, from) is var far && far < gap
            && (far < 7f || math.dot(math.normalizesafe(p - from), facing) > 0.7f) && em.HasComponent<Health>(e) && !em.GetComponentData<Health>(e).IsDead);
    }

    private static void Resume(EntityManager em)
    {
        Stand(em, false, default);
        Turn(em, _errand ? Mood.Leave : Mood.Road, Entity.Null);
    }

    private static bool Fair(EntityManager em, Entity c) => !em.GetComponentData<Health>(c).IsDead && !Has(em, c, Wounded) && !Has(em, c, Asleep) && !Has(em, c, Burning);

    private static bool Has(EntityManager em, Entity c, params int[] buffs)
    {
        var b = em.GetBuffer<BuffBuffer>(c);
        for (var i = 0; i < b.Length; i++) if (Array.IndexOf(buffs, b[i].PrefabGuid._Value) >= 0) return true;
        return false;
    }

    private static float _playersAt = -1f;
    private static Entity[] _players = Array.Empty<Entity>();

    private static Entity[] Players(EntityManager em)
    {
        if (Time.time - _playersAt > 0.5f || _players.Any(c => !em.Exists(c)))
        {
            _playersAt = Time.time;
            _players = DevConsole.All<User>(em).Select(e => em.GetComponentData<User>(e)).Where(u => u.IsConnected).Select(u => u.LocalCharacter._Entity).Where(c => c != Entity.Null && em.Exists(c) && em.HasComponent<Translation>(c) && em.HasBuffer<BuffBuffer>(c)).ToArray();
        }
        return _players;
    }

    private static int Hour(EntityManager em)
    {
        var all = DevConsole.All<DayNightCycle>(em);
        return all.Length == 0 ? 0 : em.GetComponentData<DayNightCycle>(all[0]).GameDateTimeNow.Hour;
    }

    // ---- Errands: for a while the spirit follows our way instead of its own. ----

    private static void Begin(EntityManager em)
    {
        if (_errand) return;
        _errand = true;
        _roadAt = em.GetComponentData<Translation>(_spirit).Value;
        _patrol = em.GetComponentData<MovePatrolState>(_spirit);
        _ahead.Clear();
        var b = em.GetBuffer<WaypointTargetBufferEntry>(_spirit);
        for (var i = 0; i < b.Length; i++) _ahead.Add(b[i]);
    }

    private static void Home(EntityManager em)
    {
        _way.Clear();
        _errand = false;
        em.SetComponentData(_spirit, new Translation { Value = _roadAt });
        em.SetComponentData(_spirit, _patrol);
        var b = em.GetBuffer<WaypointTargetBufferEntry>(_spirit);
        b.Clear();
        foreach (var w in _ahead) b.Add(w);
        Turn(em, Mood.Road, Entity.Null);
    }

    private static float3 _lead;                                 // where the spirit is on an errand
    /// Development: ends whatever he is doing and takes him off the stage; the game brings him back on his road.
    internal static string Reset(EntityManager em, int from = -1)
    {
        if (_errand) Home(em);
        foreach (var e in DevConsole.Hunters(em)) ProjectM.Shared.DestroyUtility.Destroy(em, e); // also one that has only just taken shape
        if (_spirit != Entity.Null && em.Exists(_spirit))
        {
            em.GetBuffer<UnitCompositionActiveUnit>(_spirit).Clear();
            var spawner = em.GetComponentData<UnitCompositionSpawner>(_spirit);
            spawner.Initialized = false; // and no waiting for his return
            spawner.RespawnTime = default;
            spawner.SpawnerState = default;
            em.SetComponentData(_spirit, spawner);
            var stops = em.GetBuffer<PatrolBusStopNode>(_spirit);
            var graph = Lens.Graph(em);
            for (var i = from < 0 ? 0 : stops.Length - from; i < stops.Length; i++)
            {
                if (!graph.TryGetBusStopPosition(stops[i].BusStopId, out var at) || Players(em).Any(c => math.distance(em.GetComponentData<Translation>(c).Value, at) < 400f)) continue;
                Begins(em, _spirit, i, at);
                break;
            }
        }
        (_him, _mood, _prey, _ignoreUntil) = (Entity.Null, Mood.Road, Entity.Null, 0f);
        return "gone";
    }

    private static float3? _stage;                               // where a film wants him, and until when he is put back there
    private static float _staged;
    /// Development: puts him on a stage away from his road. The road calls him back at once, so he is held there until he has seen somebody.
    internal static string Bring(float3 at) { (_stage, _staged) = (at, Time.time + 30f); return "there"; }

    /// Development: a place beside his road, at least so many metres ahead of him, that can be walked to from it.
    internal static float3 Ahead(World world, float metres, float aside)
    {
        var em = world.EntityManager;
        var at = em.GetComponentData<Translation>(_spirit).Value;
        var points = new List<float3> { em.GetComponentData<MovePatrolState>(_spirit).ToPosition };
        var b = em.GetBuffer<WaypointTargetBufferEntry>(_spirit);
        for (var i = 0; i < b.Length; i++) points.Add(b[i].Position);
        var gone = 0f;
        foreach (var next in points)
        {
            var length = math.distance(at, next);
            var way = math.normalizesafe(next - at);
            for (var d = 0f; d < length; d += 2f)
            {
                if (gone + d < metres) continue;
                var road = at + way * d;
                foreach (var side in new[] { aside, -aside })
                {
                    var p = road + math.cross(new float3(0f, 1f, 0f), way) * side;
                    if (Castles.Claimed(world, p) == Entity.Null && Phases.CanWalk(em, Hunter.Prefab, road, p)) return p;
                }
            }
            gone += length;
            at = next;
        }
        return at;
    }

    private static MovePatrolState _patrol;
    private static readonly List<WaypointTargetBufferEntry> _ahead = new();

    /// The game goes on moving the spirit toward its own next point, so on an errand that point is wherever we want it.
    private static void Lead(EntityManager em)
    {
        var at = _lead = Step(em, _lead);
        em.SetComponentData(_spirit, new Translation { Value = at });
        var move = em.GetComponentData<MovePatrolState>(_spirit);
        move.Speed = Stride; // he walks as fast as this says, even while the spirit waits
        move.FromPosition = move.ToPosition = move.TargetPosition = at;
        em.SetComponentData(_spirit, move);
    }

    private static float3 Step(EntityManager em, float3 at)
    {
        if (_way.Count == 0 || (_mood != Mood.Leave || _strolls) && (_him == Entity.Null || !em.Exists(_him) || em.HasComponent<Disabled>(_him))) return at; // it waits for him
        if (_him != Entity.Null && em.Exists(_him) && math.distance(em.GetComponentData<Translation>(_him).Value, at) > 4.5f) return at; // he is not hurried
        var step = Stride * Time.deltaTime;
        while (_way.Count > 0 && step > 0f)
        {
            var d = math.distance(at, _way[0]);
            if (d > step) { at += (_way[0] - at) / d * step; break; }
            at = _way[0];
            step -= d;
            _way.RemoveAt(0);
        }
        return at;
    }

    /// His opponent has gone home. He walks to the edge of that ground and no further.
    private static void Line(World world, EntityManager em, float3 at, float3 there)
    {
        Begin(em);
        _lead = at;
        _way.Clear();
        _way.Add(Edge(world, em, at, there));
        Turn(em, Mood.Line, _prey);
    }

    /// The last free step on a straight walk toward a place inside a castle.
    private static float3 Edge(World world, EntityManager em, float3 from, float3 to)
    {
        var way = math.normalizesafe(new float3(to.x - from.x, 0f, to.z - from.z));
        var best = from;
        for (var d = 0.5f; d < math.distance(from.xz, to.xz); d += 0.5f)
        {
            var p = from + way * d;
            if (Castles.Claimed(world, p + way * 1.2f) != Entity.Null || !Phases.CanWalk(em, _him != Entity.Null ? _him : Hunter.Prefab, from, p)) break;
            best = p;
        }
        return best;
    }

    /// The way out of a castle, on foot: from a bed through the yard to the road, and on it the first free step past
    /// the border. That is where whoever wakes will come out. False if walls and doors shut the bed in.
    private static bool Gate(World world, EntityManager em, float3 bed, float3[] road, out float3 gate, out float3 outside)
    {
        const float step = 1.5f;
        const int reach = 32;
        var ground = math.min(bed.y, road[0].y);
        float3 At((int x, int z) c) => new(bed.x + c.x * step, ground, bed.z + c.z * step); // the walk map takes the lower level for both
        var came = new Dictionary<(int x, int z), (int x, int z)>();
        var open = new Queue<(int x, int z)>();
        for (var x = -2; x <= 2; x++) for (var z = -2; z <= 2; z++) if (Phases.CanWalk(em, Hunter.Prefab, At((x, z)), At((x, z)) + new float3(0.2f, 0f, 0f)) && came.TryAdd((x, z), (x, z))) open.Enqueue((x, z)); // the bed itself is in the way
        while (open.Count > 0)
        {
            var c = open.Dequeue();
            var here = At(c);
            foreach (var r in road)
            {
                if (math.distancesq(r.xz, here.xz) > 2.2f * 2.2f) continue;
                (gate, outside) = (r, r);
                for (; Castles.Claimed(world, At(c)) == Entity.Null; c = came[c]) { outside = At(c); if (came[c] == c) break; }
                return true;
            }
            foreach (var n in new[] { (x: c.x + 1, c.z), (x: c.x - 1, c.z), (c.x, z: c.z + 1), (c.x, z: c.z - 1) })
                if (math.abs(n.Item1) <= reach && math.abs(n.Item2) <= reach && !came.ContainsKey(n) && Phases.CanWalk(em, Hunter.Prefab, here, At(n))) { came[n] = c; open.Enqueue(n); }
        }
        gate = outside = default;
        return false;
    }

    private static void Depart(World world, EntityManager em, float3 at)
    {
        _way.Clear();
        _way.AddRange(Roads.Away(world, at, 110f));
        Resume(em);
    }

    /// At night, somebody lies down in a coffin. One time in three he is on that road.
    private static void Sleepers(World world)
    {
        var em = world.EntityManager;
        if (Hour(em) is >= 8 and < 18) { _visited.Clear(); return; }
        foreach (var c in Players(em))
            if (Has(em, c, Asleep) && _visited.Add(c) && UnityEngine.Random.value < Odds) Visit(world, c);
    }

    /// Development: he comes along these places of a road and passes whoever is there, as he passes everybody he has once let go.
    private static bool _strolls; // the way waits until he has taken shape
    internal static string Stroll(EntityManager em, float3[] way)
    {
        if (_errand) Home(em);
        Begin(em);
        _way.Clear();
        _way.AddRange(way.Skip(1));
        _lead = way[0];
        if (_him != Entity.Null && em.Exists(_him)) { Stand(em, false, default); DevConsole.Place(em, _him, way[0]); }
        Turn(em, Mood.Leave, Entity.Null);
        _ignoreUntil = Time.time + Courtesy;
        _strolls = true;
        return $"he comes from {way[0]}, {way.Length} places";
    }

    internal static float Odds = 0.34f; // of a visit, for each night somebody sleeps

    internal static string Visit(World world, Entity sleeper, float from = 70f)
    {
        var em = world.EntityManager;
        if (_errand || _mood != Mood.Road) return "he is busy";
        if (_him != Entity.Null && em.Exists(_him) && !em.HasComponent<Disabled>(_him) && Players(em).Any(c => math.distance(em.GetComponentData<Translation>(c).Value, em.GetComponentData<Translation>(_him).Value) < Sight)) return "somebody is watching him";
        var bed = em.GetComponentData<Translation>(sleeper).Value;
        var road = Roads.Near(world, bed, 45f).Where(r => Castles.Claimed(world, r) == Entity.Null).ToArray();
        if (road.Length == 0) return "no road passes there";
        // Before the gate, if the castle has one he could walk to; else at the line, as near to the bed as it comes.
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var open = Gate(world, em, bed, road, out var gate, out var stand);
        if (!open) (gate, stand) = road.Select(r => (r, at: Edge(world, em, r, bed))).OrderBy(x => math.distance(x.at.xz, bed.xz)).First();
        Plugin.Logger.LogInfo($"DHAMPIR a sleeper at {bed}: way out {(open ? "found" : "closed")} in {clock.Elapsed.TotalMilliseconds:F1} ms, he will stand at {stand}, {math.distance(stand.xz, bed.xz):F1} m away");
        Begin(em);
        var way = Roads.Away(world, gate, from);
        way.Reverse();
        _way.Clear();
        _way.AddRange(way.Skip(1));
        _way.Add(gate);
        _way.Add(stand);
        _lead = way[0];
        Turn(em, Mood.Vigil, sleeper);
        return $"he comes by {gate}, from {way[0]}, and will stand at {_way[^1]}";
    }
}
