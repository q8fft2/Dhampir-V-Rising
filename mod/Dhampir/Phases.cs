using System;
using System.Collections.Generic;
using System.Linq;
using ProjectM;
using ProjectM.Pathfinding;
using ProjectM.Scripting;
using ProjectM.Tiles;
using Stunlock.Core;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Transforms;
using UnityEngine;

namespace Dhampir;

/// The fight grows with his wounds. At first he walks, and one blow at a time is enough. Below 60 % he runs, strikes in
/// series and steps out of the way of a blow. Below 25 % the blood he denies shows: he leaves the ground, the moon shows
/// where he will come down, and he comes down there. However fast he is, every blow is announced: a hand that knows him
/// has the time to answer. After every series he stands still, and that is where he can be hurt.
internal static class Phases
{
    private const float Second = 0.60f, Last = 0.25f;

    /// Both sides work the phase out from his health. It never falls back during a fight, only once he has healed.
    internal static int Next(int now, float left) => left > 0.99f ? 0 : Math.Max(now, left < Last ? 2 : left < Second ? 1 : 0);

    internal static float Left(EntityManager em, Entity e)
    {
        var h = em.GetComponentData<Health>(e);
        return h.MaxHealth._Value > 0f ? h.Value / h.MaxHealth._Value : 1f;
    }

    private const int StepLeft = -618038480, StepRight = 1915068828, Dash = 401668748;
    private const int CutBlow = -2097352908, ArcBlow = -847327302, WhirlBlow = -2029046970, WaveBlow = 364141768, WavesBlow = -1473399128, HandBlow = 851287157;
    private const int Fall = 1; // not one of the game's: Leap

    /// Wind: seconds between the first sign of a blow and the blow. Weight: how much harder it falls than the game made it.
    private readonly record struct Blow(int Ability, float Wind, float Weight);

    /// What he does in a phase. The blows of a series follow each other; after it he is still.
    private sealed class Temper
    {
        internal float Run, Evade, Gap, Rest; // m/s; seconds between two evasions, 0 for none; seconds inside and after a series
        internal float Reach;                 // beyond this he uses Far, up close Near; both in turn
        internal Blow[][] Near, Far;
    }

    private const float Arm = 3.2f;     // how far the blade reaches; he comes to rest about 3 m from whoever he fights
    private const float Planted = 0.3f; // m/s while he winds up and cuts, hardly a shift of weight: a blow is aimed at a place, and whoever leaves it in time has left it

    private const float Landed = 0.2f;  // between the landing of whoever his hand has drawn to him and the first sign of his next blow
    private const float Spin = 1.1f;    // how long he turns after the sign: the next blow waits for the end of this one, and does not lend it its weight

    private static Blow Cut(float wind, float weight = 2f) => new(CutBlow, wind, weight);
    private static Blow Arc(float wind, float weight = 1.6f) => new(ArcBlow, wind, weight);
    private static Blow Whirl(float wind, float weight = 1.2f) /* it cuts five times in a second: together a third of a strong vampire */ => new(WhirlBlow, wind, weight);
    private static Blow Wave(float wind) => new(WaveBlow, wind, 1.2f);
    private static Blow Waves(float wind) => new(WavesBlow, wind, 1.2f);
    private static Blow Hand(float wind) => new(HandBlow, wind, 1.2f);
    private static Blow Cross(float wind, float weight = 1.6f) => new(Dash, wind, weight); // through whoever stands before him
    private static readonly Blow Down = new(Fall, Leap.Fixed, 1f);

    private static readonly Temper[] Tempers =
    {
        new() { Run = 2.2f, Rest = 1.6f, Reach = 6f,
            Near = new[] { new[] { Arc(1.4f) }, new[] { Cut(0.8f) }, new[] { Cut(0.8f) } },
            Far = new[] { new[] { Wave(1f) }, new[] { Hand(0.9f) }, new[] { Wave(1f) } } },
        new() { Run = 5f, Evade = 6f, Gap = 0.12f, Rest = 1.5f, Reach = 5f,
            Near = new[] { new[] { Cut(0.78f), Cut(0.5f), Whirl(0.7f) }, new[] { Cut(0.78f), Arc(1.1f) }, new[] { Down, Cut(0.5f) } },
            Far = new[] { new[] { Cross(0.65f), Cut(0.5f) }, new[] { Waves(0.9f) }, new[] { Down, Cut(0.5f) }, new[] { Hand(0.9f) } } },
        new() { Run = 6.6f, Evade = 4f, Gap = 0.05f, Rest = 1.4f, Reach = 5f,
            Near = new[] { new[] { Cut(0.68f), Cut(0.42f), Down, Whirl(0.65f) }, new[] { Whirl(0.75f), Cut(0.42f), Arc(0.9f) }, new[] { Down, Down, Cut(0.5f) } },
            Far = new[] { new[] { Down, Cut(0.45f), Cut(0.42f) }, new[] { Waves(0.75f), Cross(0.5f), Cut(0.42f) }, new[] { Cross(0.5f), Down, Whirl(0.65f) } } },
    };

    /// For whoever is not worth more: he walks up, cuts once, and looks whether it was enough.
    private static readonly Temper Trifle = new() { Run = 4f, Rest = 1.1f, Reach = 99f, Near = new[] { new[] { Cut(0.35f, 1f) } }, Far = Array.Empty<Blow[]>() };

    private sealed class State
    {
        internal int Phase = -1, Seen, Turn;
        internal Entity Target;
        internal float Ready, Began, Near, Looks; // since when he is in this phase, and how close he keeps
        internal int Fell, Asked, Casts, Own, Link, NearTurn, FarTurn;
        internal bool Planted;
        internal float Held, Waits, Died; internal bool Sized; internal int Lost; internal Entity Last; internal float Free, Fought = -99f, Patience, Power;
        internal Blow[] Series;
        internal readonly Leap.Flight Flight = new();
        internal readonly Night.Hour Night = new();
        internal readonly List<string> Blows = new();
    }

    private static readonly Dictionary<Entity, State> Fights = new();
    private static float _look;

    private static bool _broken;

    /// Server, every frame.
    internal static void Tick(World world)
    {
        if (_broken) return;
        try { Watch(world); }
        catch (Exception ex) { _broken = true; Plugin.Logger.LogError($"DHAMPIR phases stopped: {ex}"); } // the server goes on without them
    }

    private static void Watch(World world)
    {
        var now = Time.time;
        if (Hunter.Prefab == Entity.Null) return;
        Hunter.Fit(world);
        var em = world.EntityManager;
        Grasp.Measure(world);
        if (now > _look)
        {
            _look = now + 1f;
            foreach (var gone in Fights.Keys.Where(e => !em.Exists(e)).ToArray()) Fights.Remove(gone);
            var q = em.CreateEntityQuery(ComponentType.ReadOnly<AggroConsumer>(), ComponentType.ReadOnly<PrefabGUID>(), ComponentType.ReadOnly<Health>());
            var all = q.ToEntityArray(Allocator.Temp);
            foreach (var e in all) if (em.GetComponentData<PrefabGUID>(e) == Hunter.Guid) Fights.TryAdd(e, new State());
            all.Dispose();
            q.Dispose();
        }
        foreach (var (e, s) in Fights)
        {
            if (!em.Exists(e)) continue;
            if (em.GetComponentData<Health>(e).IsDead) // the game leaves a body lying for half a minute; of him nothing stays
            {
                if (s.Died == 0f) { s.Died = now; Scent.End(world); Plugin.Logger.LogInfo($"DHAMPIR {e.Index} is beaten"); }
                else if (now > s.Died + 0.5f) { s.Died = float.MaxValue; ProjectM.Shared.DestroyUtility.Destroy(em, e); }
                continue;
            }
            if (em.HasComponent<Disabled>(e)) continue;
            if (!s.Sized) s.Sized = Hunter.Harden(em, e);
            var game = world.GetExistingSystemManaged<ServerScriptMapper>().GetServerGameManager();
            if (s.Night.On)
            {
                if (Night.Carry(em, game, e, s.Night, s.Flight, now)) continue;
                s.Series = null;
                s.Free = now + 0.8f;
                SetRun(em, e, Tempers[s.Phase].Run);
            }
            if (s.Flight.On)
            {
                if (Leap.Carry(em, game, e, s.Flight, now)) continue;
                s.Fell++;
                Done(s, Tempers[s.Phase], now + Leap.Kneel);
                SetRun(em, e, Tempers[s.Phase].Run);
            }
            if (Left(em, e) > 0.99f) s.Night.Had = false;
            var phase = Next(Math.Max(s.Phase, 0), Left(em, e));
            if (phase != s.Phase) Enter(em, game, e, s, phase, now);
            if (now < s.Held && Grasp.Carry(em, e, s.Last)) s.Waits = now + Landed;
            Act(em, game, e, s, now);
        }
    }

    internal static string Name(int ability) => ability switch { CutBlow => "cut", ArcBlow => "arc", Fall => "fall", WhirlBlow => "whirlwind", StepLeft => "left", StepRight => "right", HandBlow => "hand", Dash => "cross", WaveBlow => "wave", WavesBlow => "waves", _ => ability.ToString() };

    private static readonly Dictionary<int, float> Winds = new();

    /// The game's own wind-up of an ability, from its prefab.
    private static float Natural(World world, int ability)
    {
        if (Winds.TryGetValue(ability, out var w)) return w;
        var em = world.EntityManager;
        var prefabs = world.GetExistingSystemManaged<PrefabCollectionSystem>()._PrefabGuidToEntityMap;
        w = 0.2f;
        if (prefabs.TryGetValue(new PrefabGUID(ability), out var group) && em.HasBuffer<AbilityGroupStartAbilitiesBuffer>(group) && em.GetBuffer<AbilityGroupStartAbilitiesBuffer>(group) is { Length: > 0 } first
            && prefabs.TryGetValue(first[0].PrefabGUID, out var cast) && em.HasComponent<AbilityCastTimeData>(cast)) w = em.GetComponentData<AbilityCastTimeData>(cast).MaxCastTime._Value;
        return Winds[ability] = Math.Max(w, 0.05f);
    }

    /// A blow is begun at the pace that gives its sign the time it needs, and with its own weight.
    private static void Cast(EntityManager em, ServerGameManager game, Entity e, State s, Blow b, float now)
    {
        s.Free = now + 0.4f; // until the game reports the cast, or refuses it
        s.Asked++;
        if (b.Ability == Fall) { Begin(em, game, e, s, s.Link > 0 && s.Series[s.Link - 1].Ability == Fall ? 0.18f : Leap.Crouch, now); return; } // from one he goes straight into the next
        Pace(em, e, Mathf.Clamp(Natural(em.World, b.Ability) / b.Wind, 0.05f, 3f));
        SetPower(em, e, s, b.Weight);
        if (b.Ability == HandBlow) s.Held = now + 6f;
        if (b.Ability is CutBlow or WhirlBlow or ArcBlow) { SetRun(em, e, Planted); s.Planted = true; }
        game.ForceCastAbilityGroup(e, new PrefabGUID(b.Ability));
    }

    private static void Begin(EntityManager em, ServerGameManager game, Entity e, State s, float crouch, float now)
    {
        SetPower(em, e, s, 1f);
        SetRun(em, e, 0f);
        s.Blows.Add($"fall@{now - s.Began:F1}");
        Leap.Begin(em, game, e, s.Target, s.Flight, crouch, now);
    }

    /// What he keeps for one who has earned it. forced: development.
    private static void Hold(EntityManager em, ServerGameManager game, Entity e, State s, Entity target, float now)
    {
        SetPower(em, e, s, 1f);
        SetRun(em, e, 0f);
        s.Series = null;
        s.Blows.Add($"night@{now - s.Began:F1}");
        Night.Begin(em, game, e, target, s.Night, now);
    }

    internal static string Force(World world) // development: the night at once, whatever anybody has earned
    {
        var em = world.EntityManager;
        foreach (var (e, s) in Fights)
            if (em.Exists(e) && s.Target != Entity.Null && !s.Night.On && !s.Flight.On) { Hold(em, world.GetExistingSystemManaged<ServerScriptMapper>().GetServerGameManager(), e, s, s.Target, Time.time); return "begun"; }
        return "he fights nobody";
    }

    internal static void Kneel(EntityManager em, ServerGameManager game, Entity e, float3 way) { if (Fights.TryGetValue(e, out var s)) Night.Kneel(em, game, e, s.Night, way, Time.time); } // development
    private static bool _reach; // development: his next series is the pull alone
    internal static string Reach() { _reach = true; return "next"; }

    private static void Pace(EntityManager em, Entity e, float haste)
    {
        var bar = em.GetComponentData<AbilityBar_Shared>(e);
        bar.AbilityAttackSpeed._Value = bar.PrimaryAttackSpeed._Value = haste;
        em.SetComponentData(e, bar);
    }

    private static void SetRun(EntityManager em, Entity e, float run)
    {
        var speeds = em.GetComponentData<AiMoveSpeeds>(e);
        speeds.Run._Value = run;
        em.SetComponentData(e, speeds);
    }

    private static void SetPower(EntityManager em, Entity e, State s, float weight)
    {
        var stats = em.GetComponentData<UnitStats>(e);
        if (s.Power <= 0f) s.Power = stats.PhysicalPower._Value;
        stats.PhysicalPower._Value = stats.SpellPower._Value = s.Power * weight;
        em.SetComponentData(e, stats);
    }

    private static EntityQuery _tiles;

    internal static bool CanWalk(EntityManager em, Entity e, float3 from, float3 to) => Clear(em, e, from, to, 0.5f);

    /// Nothing on a straight way between two places, so many metres to either side of it.
    internal static bool Clear(EntityManager em, Entity e, float3 from, float3 to, float room)
    {
        if (_tiles == default) _tiles = em.CreateEntityQuery(new EntityQueryDesc { All = new[] { ComponentType.ReadOnly<TileWorldSingleton>() }, Options = EntityQueryOptions.IncludeSystems }); // kept on the system's own entity
        var tiles = _tiles.GetSingleton<TileWorldSingleton>().GetTileWorld();
        var ground = em.GetComponentData<Pathfinder>(e).TerrainData;
        return PathfindingUtility.LineOfSight(ref tiles, from, to, room, ref ground);
    }

    private static void Enter(EntityManager em, ServerGameManager game, Entity e, State s, int phase, float now)
    {
        var rising = s.Phase >= 0 && phase > s.Phase;
        if (s.Phase >= 0) Plugin.Logger.LogInfo($"DHAMPIR was {Pace(em, e, s, now)}");
        s.Phase = phase;
        s.Began = now;
        s.Near = s.Looks = 0f;
        s.Blows.Clear();
        s.Asked = s.Link = s.Fell = 0;
        s.Series = null;
        s.Free = now;
        SetRun(em, e, Tempers[phase].Run);
        s.Casts = em.GetComponentData<AbilityBar_Shared>(e).CastStartedCounter;
        if (rising && s.Target != Entity.Null) Evade(em, game, e, s, now); // the change is seen before it is felt
        Plugin.Logger.LogInfo($"DHAMPIR phase {phase} on {e.Index} at {Left(em, e):P0}, power {em.GetComponentData<UnitStats>(e).PhysicalPower._Value:F0}");
    }

    /// One blow of the series is over at `free`; after the last he stands still.
    private static void Done(State s, Temper t, float free)
    {
        s.Link++;
        var last = s.Series == null || s.Link >= s.Series.Length;
        if (last) s.Series = null;
        s.Free = free + (last ? t.Rest : t.Gap);
        s.Patience = s.Free + 1.5f;
    }

    /// He answers the beginning of a blow, not the blow; and otherwise strikes in series, with a stillness after each.
    private static void Act(EntityManager em, ServerGameManager game, Entity e, State s, float now)
    {
        var target = em.GetComponentData<AggroConsumer>(e).AggroTarget._Entity;
        if (target == Entity.Null || !em.Exists(target) || !em.HasComponent<AbilityBar_Shared>(target)) { if (s.Target != Entity.Null) s.Lost++; s.Target = Entity.Null; return; }
        var far = math.distance(em.GetComponentData<Translation>(e).Value, em.GetComponentData<Translation>(target).Value);
        s.Near += far;
        s.Looks++;
        var casts = em.GetComponentData<AbilityBar_Shared>(target).CastStartedCounter;
        var t = Quarrels.Worthy(em, target) ? Tempers[s.Phase] : Trifle;
        var bar = em.GetComponentData<AbilityBar_Shared>(e);
        if (bar.CastStartedCounter != s.Own)
        {
            s.Own = bar.CastStartedCounter;
            var what = bar.CastGroupPrefabGuid._Value;
            s.Blows.Add($"{Name(what)}@{now - s.Began:F1}/{bar.CastTime:F2}");
            if (what is StepLeft or StepRight) s.Free = now + bar.CastTime + bar.PostCastTime;
            else Done(s, t, now + bar.CastTime + Math.Min(bar.PostCastTime, 0.4f) + (what == WhirlBlow ? Spin : 0f));
        }
        // The game drops its target for a moment and takes it up again, several times a second at worst. Whoever he fought a moment
        // ago is no stranger: to look him over anew each time would leave him standing there and being cut.
        var known = target == s.Last && now - s.Fought < 6f;
        var struck = known && casts != s.Seen;
        if (!known)
        {
            s.Free = Math.Max(s.Free, now + (now - s.Fought < 6f || t == Trifle ? 0.5f : 2.2f)); // time to draw, and to look at whoever it is
            s.Series = null;
        }
        s.Fought = now;
        s.Target = s.Last = target;
        s.Seen = casts;
        if (struck && t.Evade > 0f && now >= s.Ready && far <= 7f && now >= s.Free - 0.5f) { Evade(em, game, e, s, now); return; }
        if (now < s.Free) return;
        if (s.Phase == 2 && !s.Night.Had && Night.Earned(em, e, target)) { Hold(em, game, e, s, target, now); return; }
        if (s.Planted) { SetRun(em, e, t.Run); s.Planted = false; }
        if (s.Series == null)
        {
            var ranged = far > Arm && t.Far.Length > 0;
            if (far > Arm && (far <= t.Reach || !ranged) && (now < s.Free + 1.2f || far > Arm + (ranged ? 99f : 1f))) return; // he is on his way; but nobody finds a place just out of his reach and strikes from it
            s.Series = ranged ? t.Far[s.FarTurn++ % t.Far.Length] : t.Near[s.NearTurn++ % t.Near.Length];
            if (_reach) (_reach, s.Series) = (false, new[] { Hand(0.9f) });
            s.Link = 0;
            s.Patience = now + 1.5f;
        }
        var b = s.Series[s.Link];
        if (now < s.Waits) // he has chosen, and stands: whoever is on the way to his hand sees the whole of the sign once they have landed
        {
            SetRun(em, e, Planted);
            (s.Planted, s.Patience) = (true, now + 1.5f);
            return;
        }
        if (b.Ability is CutBlow or WhirlBlow or ArcBlow && far > Arm + (t.Far.Length > 0 ? 0f : 1f))
        {
            if (now > s.Patience) s.Series = null; // whoever got away from the rest of it has got away
            return;
        }
        Cast(em, game, e, s, b, now);
    }

    // Lucie's roll carries it: nothing can touch him while it lasts. Without it the blow he answers still lands.
    private static readonly PrefabGUID Untouchable = new(1947116110);

    /// He answers the beginning of a blow: a step aside, and in the end also straight up.
    private static void Evade(EntityManager em, ServerGameManager game, Entity e, State s, float now)
    {
        s.Turn++;
        s.Ready = now + Tempers[s.Phase].Evade;
        if (s.Phase == 2 && s.Turn % 2 == 0 && s.Target != Entity.Null) { s.Series = null; Begin(em, game, e, s, 0f, now); return; }
        if (game.TryInstantiateBuffEntityImmediate(e, e, Untouchable, out var buff) && em.HasComponent<LifeTime>(buff))
            em.SetComponentData(buff, new LifeTime { Duration = 0.45f, EndAction = LifeTimeEndAction.Destroy });
        Pace(em, e, 1f);
        s.Free = now + 0.4f;
        s.Asked++;
        game.ForceCastAbilityGroup(e, new PrefabGUID(s.Turn % 4 < 2 ? StepLeft : StepRight));
    }

    /// How hard he fights, measured: blows per second and the distance he keeps.
    private static string Pace(EntityManager em, Entity e, State s, float now)
    {
        var casts = em.GetComponentData<AbilityBar_Shared>(e).CastStartedCounter - s.Casts + s.Fell;
        var time = Math.Max(now - s.Began, 0.01f);
        return $"lost him {s.Lost} times, free in {s.Free - now:F1}, phase {s.Phase} for {time:F1}s: {casts} casts of {s.Asked} asked, {casts / time:F2}/s, {(s.Looks > 0 ? s.Near / s.Looks : 0f):F1} m away: {string.Join(" ", s.Blows)}";
    }

    internal static string Describe(EntityManager em) => Fights.Count == 0 ? "no hunter" : string.Join(" | ", Fights.Where(f => em.Exists(f.Key)).Select(f =>
    {
        var bar = em.GetComponentData<AbilityBar_Shared>(f.Key);
        return $"{f.Key.Index} phase={f.Value.Phase} health={Left(em, f.Key):P0} run={em.GetComponentData<AiMoveSpeeds>(f.Key).Run._Value:F1} haste={bar.PrimaryAttackSpeed._Value:F2}/{bar.AbilityAttackSpeed._Value:F2} evasions={f.Value.Turn}, {Pace(em, f.Key, f.Value, Time.time)}";
    }));
}
