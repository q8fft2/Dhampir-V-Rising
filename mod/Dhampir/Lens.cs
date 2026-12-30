using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using ProjectM;
using ProjectM.Terrain;
using Stunlock.Core;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Transforms;

namespace Dhampir;

/// Development only: reads any entity of the game with its field values, so that the rules of the world are
/// studied from the running game and not guessed.
internal static class Lens
{
    private static Dictionary<string, Type> _types;
    private static Dictionary<int, string> _names;
    internal static int Most = 40; // elements shown of a buffer

    private static Type Find(string full)
    {
        if (_types == null)
        {
            _types = new();
            foreach (var a in AppDomain.CurrentDomain.GetAssemblies())
            {
                var n = a.GetName().Name;
                if (!n.StartsWith("ProjectM") && !n.StartsWith("Stunlock") && !n.StartsWith("Unity.")) continue;
                Type[] all;
                try { all = a.GetTypes(); } catch (ReflectionTypeLoadException x) { all = x.Types.Where(t => t != null).ToArray(); }
                foreach (var t in all) if (t.IsValueType && t.FullName != null) _types.TryAdd(t.FullName, t);
            }
        }
        return _types.GetValueOrDefault(full);
    }

    internal static string Name(World world, int guid)
    {
        if (guid == 0) return "0";
        if (_names == null)
        {
            _names = new();
            var sys = world.GetExistingSystemManaged<PrefabCollectionSystem>();
            var keys = sys._PrefabGuidToEntityMap.GetKeyArray(Allocator.Temp);
            foreach (var k in keys) if (sys._PrefabDataLookup.TryGetValue(k, out var d)) _names[k._Value] = d.AssetName.ToString();
        }
        return _names.TryGetValue(guid, out var n) ? n : guid.ToString();
    }

    private static object Read<T>(EntityManager em, Entity e)
    {
        var data = em.GetComponentData<T>(e);
        return data;
    }

    private static object[] Buffer<T>(EntityManager em, Entity e) where T : new()
    {
        var b = em.GetBuffer<T>(e);
        var r = new object[Math.Min(b.Length, Most)];
        for (var i = 0; i < r.Length; i++) r[i] = b[i];
        return r;
    }

    private static MethodInfo Generic(string name, Type t) => typeof(Lens).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Static).MakeGenericMethod(t);

    /// what: words that a component's name must contain, any of them; none shows all.
    internal static string Dump(World world, Entity e, params string[] what)
    {
        var em = world.EntityManager;
        var lines = new List<string>();
        var types = em.GetComponentTypes(e, Allocator.Temp);
        foreach (var t in types)
        {
            var shown = t.ToString();
            var full = shown.Replace(" [Buffer]", "").Replace(" [B]", "").Trim();
            if (what.Length > 0 && !what.Any(w => full.Contains(w, StringComparison.OrdinalIgnoreCase))) continue;
            var type = Find(full);
            if (type == null) { lines.Add($"{full} (type not found)"); continue; }
            try
            {
                if (t.IsBuffer)
                {
                    var all = (object[])Generic(nameof(Buffer), type).Invoke(null, new object[] { em, e });
                    lines.Add($"{type.Name}[{all.Length}] " + string.Join(" ; ", all.Select(x => Show(world, x, 0))));
                }
                else if (t.IsZeroSized) lines.Add(type.Name);
                else lines.Add($"{type.Name} {Show(world, Generic(nameof(Read), type).Invoke(null, new object[] { em, e }), 0)}");
            }
            catch (Exception x) { lines.Add($"{type.Name} (unreadable: {(x.InnerException ?? x).GetType().Name})"); }
        }
        return string.Join("\n    ", lines);
    }

    private static string Show(World world, object v, int depth)
    {
        switch (v)
        {
            case null: return "null";
            case PrefabGUID g: return Name(world, g._Value);
            case float f: return f.ToString("0.###");
            case double d: return d.ToString("0.###");
            case float2 a: return $"({a.x:0.##},{a.y:0.##})";
            case float3 a: return $"({a.x:0.##},{a.y:0.##},{a.z:0.##})";
            case int2 a: return $"({a.x},{a.y})";
            case Entity e:
            {
                var em = world.EntityManager;
                if (e == Entity.Null) return "none";
                return $"#{e.Index}" + (em.Exists(e) && em.HasComponent<PrefabGUID>(e) ? ":" + Name(world, em.GetComponentData<PrefabGUID>(e)._Value) : "");
            }
        }
        var t = v.GetType();
        if (t.IsPrimitive || t.IsEnum || v is string) return v.ToString();
        var fields = t.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
        var value = fields.FirstOrDefault(f => f.Name is "_Value" or "_Entity");
        if (value != null) return Show(world, value.GetValue(v), depth);
        if (depth > 3) return "..";
        return "{" + string.Join(" ", fields.Where(f => !f.Name.Contains("ModificationId")).Select(f => $"{f.Name}={Show(world, f.GetValue(v), depth + 1)}")) + "}";
    }

    /// Every stop on the world's roads that some patrol uses, with its place, and who passes there.
    internal static string Roads(World world, string file)
    {
        var em = world.EntityManager;
        var graph = Graph(em);
        var stops = new Dictionary<string, (BusStopId id, float3 at, HashSet<string> users)>();
        foreach (var e in DevConsole.All<GlobalPatrolState>(em))
        {
            if (!em.HasBuffer<PatrolBusStopNode>(e)) continue;
            var who = "?";
            if (em.HasBuffer<UnitCompositionGroupUnitEntry>(e)) { var u = em.GetBuffer<UnitCompositionGroupUnitEntry>(e); if (u.Length > 0) who = Name(world, u[0].Unit._Value).Replace("CHAR_", ""); }
            var b = em.GetBuffer<PatrolBusStopNode>(e);
            for (var i = 0; i < b.Length; i++)
            {
                var id = b[i].BusStopId;
                var key = $"{id.Chunk.X} {id.Chunk.Y} {id.BusStopGuid._a} {id.BusStopGuid._b} {id.BusStopGuid._c} {id.BusStopGuid._d}";
                if (!stops.TryGetValue(key, out var s)) stops[key] = s = (id, graph.TryGetBusStopPosition(id, out var at) ? at : default, new HashSet<string>());
                s.users.Add($"{who}#{e.Index}@{i}");
            }
        }
        System.IO.File.WriteAllLines(file, stops.Select(s => FormattableString.Invariant($"{s.Key}\t{s.Value.at.x:F1}\t{s.Value.at.y:F1}\t{s.Value.at.z:F1}\t{string.Join(" ", s.Value.users)}")));
        return $"{stops.Count} stops";
    }

    /// The whole road network: one line per node, with its neighbours. The blob is read in place, as its arrays
    /// are offsets from where they lie.
    internal static unsafe string RoadNodes(World world, string file)
    {
        var graph = Graph(world.EntityManager);
        var blob = (byte*)graph.Blob.m_data.m_Ptr;
        var nodes = blob + *(int*)blob;
        var count = *(int*)(blob + 4);
        using var w = new System.IO.StreamWriter(file);
        for (var i = 0; i < count; i++)
        {
            var n = nodes + i * 40;
            var at = (float*)n;
            var list = n + 32;
            var many = *(int*)(list + 4);
            var first = list + *(int*)list;
            var next = new List<string>();
            for (var k = 0; k < many && k < 16; k++) next.Add($"{*(int*)(first + k * 24)}:{*(first + k * 24 + 20)}");
            w.WriteLine(FormattableString.Invariant($"{i}\t{at[0]:F1}\t{at[1]:F1}\t{at[2]:F1}\t{at[7]:F1}\t{string.Join(" ", next)}"));
        }
        return $"{count} nodes";
    }

    internal static WorldRoadGraph Graph(EntityManager em)
    {
        var q = em.CreateEntityQuery(new EntityQueryDesc { All = new[] { ComponentType.ReadOnly<WorldRoadGraph>() }, Options = EntityQueryOptions.IncludeSystems });
        var g = q.GetSingleton<WorldRoadGraph>();
        q.Dispose();
        return g;
    }

    private static int _tracked;
    private static float _trackUntil, _trackNext, _trackFrom;
    private static System.IO.StreamWriter _track;

    /// Follows the nearest unit of a kind for a while: where it is, what it wants, and what its patrol does.
    internal static string Track(int guid, float seconds, string file)
    {
        _track?.Dispose();
        _track = new System.IO.StreamWriter(file);
        (_tracked, _trackFrom, _trackUntil) = (guid, UnityEngine.Time.time, UnityEngine.Time.time + seconds);
        return "watching";
    }

    private static float _quietUntil, _quietNext, _quietWithin;
    private static bool _quietThings;

    internal static void Quiet(float seconds, float within, bool things = false) => (_quietUntil, _quietWithin, _quietThings, _quietNext) = (UnityEngine.Time.time + seconds, within, things, 0f);

    /// Only while filming on the isolated server.
    private static void KeepQuiet(EntityManager em)
    {
        if (_quietWithin <= 0f || UnityEngine.Time.time > _quietUntil || UnityEngine.Time.time < _quietNext) return; // the very first frame has time 0
        _quietNext = UnityEngine.Time.time + (_quietThings ? 0f : 0.4f);
        var at = em.GetComponentData<Translation>(DevConsole.Player(em)).Value;
        foreach (var e in DevConsole.All<AggroConsumer>(em).Where(e => em.GetComponentData<PrefabGUID>(e) != Hunter.Guid && !em.HasComponent<PlayerCharacter>(e) && !_quietThings).Concat(DevConsole.All<ItemPickup>(em)))
            if (em.HasComponent<Translation>(e) && math.distance(em.GetComponentData<Translation>(e).Value, at) < _quietWithin) ProjectM.Shared.DestroyUtility.Destroy(em, e);
    }

    [System.Diagnostics.Conditional("BENCH")] internal static void Tick(World world)
    {
        KeepQuiet(world.EntityManager);
        if (_track == null || UnityEngine.Time.time < _trackNext) return;
        var now = UnityEngine.Time.time;
        _trackNext = now + 0.25f;
        var em = world.EntityManager;
        var me = DevConsole.Player(em);
        var at = em.GetComponentData<Translation>(me).Value;
        var line = FormattableString.Invariant($"{now - _trackFrom:F1}s player=({at.x:F1},{at.z:F1})");
        foreach (var e in DevConsole.All<AggroConsumer>(em).Where(e => em.HasComponent<PrefabGUID>(e) && em.GetComponentData<PrefabGUID>(e)._Value == _tracked && em.HasComponent<Translation>(e)).OrderBy(e => math.distance(em.GetComponentData<Translation>(e).Value, at)).Take(1))
        {
            var p = em.GetComponentData<Translation>(e).Value;
            var g = em.GetComponentData<AggroConsumer>(e);
            var lead = em.GetComponentData<Follower>(e).Followed._Value;
            var road = "";
            if (lead != Entity.Null && em.Exists(lead) && em.HasComponent<Translation>(lead))
            {
                var l = em.GetComponentData<Translation>(lead).Value;
                road = FormattableString.Invariant($" lead=#{lead.Index}({l.x:F1},{l.z:F1})") + (em.HasComponent<MovePatrolState>(lead) ? " " + em.GetComponentData<MovePatrolState>(lead).Status : "");
            }
            var h = em.GetComponentData<Health>(e);
            line += FormattableString.Invariant($" #{e.Index} at=({p.x:F1},{p.z:F1}) far={math.distance(p, at):F1} {em.GetComponentData<ProjectM.Behaviours.BehaviourTreeState>(e).Value} target={g.AggroTarget._Entity.Index} why={g.DeaggroReason} home=({g.PreCombatPosition.x:F0},{g.PreCombatPosition.z:F0}) level={em.GetComponentData<UnitLevel>(e).Level._Value} health={h.Value:F0}/{h.MaxHealth._Value:F0} casting={em.GetComponentData<AbilityBar_Shared>(e).CastGroupPrefabGuid._Value} off={em.HasComponent<Disabled>(e)}{road}");
            var ahead = math.mul(em.GetComponentData<Rotation>(e).Value, new float3(0f, 0f, 1f)).xz;
            line += FormattableString.Invariant($" turned={math.degrees(math.acos(math.clamp(math.dot(math.normalizesafe(ahead), math.normalizesafe(at.xz - p.xz)), -1f, 1f))):F0} {Wanderer.Describe(em)}");
        }
        _track.WriteLine(line);
        if (now > _trackUntil) { _track.Dispose(); _track = null; Plugin.Logger.LogInfo("DHAMPIR watching ended"); }
    }

    /// Every living entity that carries a component, one line each, by the name of the component.
    internal static Entity[] With(World world, string component)
    {
        var type = Find(component) ?? _types.Values.First(t => t.Name == component);
        return (Entity[])typeof(DevConsole).GetMethod("All", BindingFlags.NonPublic | BindingFlags.Static).MakeGenericMethod(type).Invoke(null, new object[] { world.EntityManager });
    }
}
