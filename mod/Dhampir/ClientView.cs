using System;
using System.Collections.Generic;
using System.Linq;
using ProjectM;
using ProjectM.Hybrid;
using Stunlock.Core;
using Unity.Entities;
using UnityEngine;

namespace Dhampir;

/// Client side: gives every unit with our PrefabGUID the external model. The game keeps driving its own
/// hidden model, so position, facing and the current action are read from it.
internal static class ClientView
{
    private sealed class View
    {
        internal GameObject Host;
        internal Puppet Puppet;
        internal Animator Animator;
        internal SkinnedMeshRenderer Body;
        internal HeroLights Lights;
        internal readonly MaterialPropertyBlock Block = new();
        internal Vector3 Last, Velocity;
        internal float Yaw, YawSpeed; // where his body is turned; the unit's own turn comes at once, his does not
        internal bool Running;
        internal Renderer[] Hidden = Array.Empty<Renderer>();
        internal float Speed;
        internal string Action = "";
        internal int Casts = -1, CastGroup, Group;
        internal readonly Dictionary<int, int> Used = new(); // ability group -> times cast
        internal float CastBegan = -99f, CastTime, PostTime;
        internal bool Rang = true; // the blade of this blow has been heard
        internal float Late, LastFight = -99f, Sheathing, Surge, Left = 1f, Struck;
        internal int Phase;
    }

    /// The game draws its human-shaped vampire lords 1.30 times the player (head joint 2.18 m against 1.68).
    /// His head joint is 1.018 units up, so this puts it at 2.14 m: above Tristan (1.96), far below Dracula (3.06).
    internal const float ModelScale = 2.1f;
    private static readonly Dictionary<Entity, View> Views = new();
    private static readonly HashSet<string> SeenActions = new();
    private static bool _broken;
    internal static string Forced; // development: motion name that overrides the automatic choice

    private static readonly System.Diagnostics.Stopwatch Busy = new();
    private static int _busyFrames;

    internal static string Describe() => $"{Views.Count} views, broken={_broken}, {Busy.Elapsed.TotalMilliseconds / Math.Max(1, _busyFrames):F2} ms per frame of {Time.smoothDeltaTime * 1000f:F1} | " + string.Join(" | ", Views.Select(v => $"{v.Key.Index} at {v.Value.Last} speed={v.Value.Speed:F1} action='{v.Value.Action}'"));

    internal static void Tick(World world)
    {
        if (_broken) return;
        Busy.Start();
        try
        {
            var em = world.EntityManager;
            if (Time.realtimeSinceStartup >= _nextLook)
            {
                _nextLook = Time.realtimeSinceStartup + 0.1f;
                Look(world, em);
            }
            Sparring.Other(em);
            Part();
            foreach (var (entity, view) in Views.ToArray())
            {
                var fallen = em.Exists(entity) && em.HasComponent<Health>(entity) && em.GetComponentData<Health>(entity).IsDead;
                if (view.Host != null && em.Exists(entity) && !fallen)
                {
                    var t = Measure.Now;
                    Follow(view, em, entity);
                    Measure.Spend("follow", t);
                    t = Measure.Now;
                    LeftHand.Tick(em, entity, view.Group, view.Phase);
                    Sparring.Tick(em, entity, view.Host.transform.position);
                    NamePlate.Apply(em, entity);
                    // The network sends the kind he is made from, and the journal would point to that boss's hunt whenever D is near.
                    if (em.HasComponent<VBloodConsumeSource>(entity)) em.RemoveComponent<VBloodConsumeSource>(entity);
                    Measure.Spend("plate", t);
                    continue;
                }
                var beaten = fallen || view.Left <= 0.001f;
                if (beaten && view.Puppet.Alive && view.Puppet.Figure != null) Farewells.Add(new Farewell { Puppet = view.Puppet, Lights = view.Lights });
                else if (view.Puppet.Alive) UnityEngine.Object.Destroy(view.Puppet.Root);
                Views.Remove(entity);
                Dialogue.Stop(); // whatever was being said is left there
                Sound.Quiet();
                if (fallen) { LeftHand.Tick(em, entity, 0, view.Phase); if (view.Host != null) foreach (var r in view.Host.GetComponentsInChildren<Renderer>(true)) r.enabled = false; }
                Nightfall.End();
                if (Views.Count == 0) Presence.Lost();
            }
        }
        catch (Exception e)
        {
            _broken = true; // report once instead of every frame
            Plugin.Logger.LogError($"DHAMPIR client view stopped: {e}");
        }
        finally { Busy.Stop(); _busyFrames++; }
    }

    private sealed class Farewell { internal Puppet Puppet; internal HeroLights Lights; internal float For; }
    private static readonly List<Farewell> Farewells = new();
    private const float Sinks = 0.5f, Kneels = 1.5f, Fades = 2.6f;

    /// The game takes a beaten unit away in one frame. He goes down on his sword, and then the ink takes him, from the hem to the hat.
    private static void Part()
    {
        for (var i = Farewells.Count - 1; i >= 0; i--)
        {
            var f = Farewells[i];
            var p = f.Puppet;
            f.For += Time.deltaTime;
            if (!p.Alive) { Farewells.RemoveAt(i); continue; }
            if (f.For > Sinks + Kneels + Fades) { UnityEngine.Object.Destroy(p.Root); Farewells.RemoveAt(i); continue; }
            p.Bearing = new Bearing(0.1f);
            p.Drawn = 1f;
            p.Gaze = null;
            if (p.Play("1H_FlipDownStab_Exec", false, 0.35f)) p.Seek(0.8f);
            var k = Mathf.Clamp01((f.For - Sinks - Kneels) / Fades);
            p.Lift = 0.5f * k;
            p.Figure.Flash = Color.black;
            p.Figure.Gone = k;
            f.Lights.Pendant(300f * (1f - Mathf.Clamp01(k * 2f)) + 1f);
            Silence.Hold(0.5f);
            // whatever his hand was at, it lets go; the word it has for this it says with its own mouth
            (p.Voice, p.HandVoice, p.Stirs, p.Lurks, p.Takes) = (Dialogue.HisLoud, Dialogue.HandLoud, Dialogue.Stirs, Dialogue.Lurks, false);
            (p.Reach, p.Pull) = (Mathf.MoveTowards(p.Reach, 0f, Time.deltaTime * 2f), 0f);
            p.Step(Time.deltaTime);
            Dialogue.Tick(p); // the hand may have a word for it
        }
    }

    private static float _nextLook;

    /// Finds hunters that came into view, and the renderers that have to stay hidden.
    private static HybridModelSystem _models;
    private static World _world;
    private static int _modelCount;

    /// A unit that has just come into view would show the body of the one it was made from until the next look
    /// around. It is caught in the very frame it appears: hidden now, dressed in the next.
    private static void Arrivals()
    {
        if (_broken || _models == null || _world == null || !_world.IsCreated) return;
        var count = _models._EntityToGameObject.Count;
        if (count == _modelCount) return;
        _modelCount = count;
        _nextLook = 0f;
        foreach (var kv in _models._EntityToGameObject)
            if (kv.Value != null && !Views.ContainsKey(kv.Key) && IsHunter(_world.EntityManager, kv.Key))
                foreach (var r in kv.Value.GetComponentsInChildren<Renderer>(true)) r.forceRenderingOff = true;
    }

    private static void Look(World world, EntityManager em)
    {
        var system = world.GetExistingSystemManaged<HybridModelSystem>();
        if (system == null) return;
        (_models, _world) = (system, world);
        Sound.Warm();
        Dancer.Prepare(world);
        Warm(world);
        foreach (var kv in system._EntityToGameObject)
        {
            if (kv.Value == null || Views.ContainsKey(kv.Key) || !IsHunter(em, kv.Key)) continue;
            Views[kv.Key] = Attach(kv.Key, kv.Value);
        }
        foreach (var v in Views.Values)
            if (v.Host != null) v.Hidden = v.Host.GetComponentsInChildren<Renderer>(true);
    }

    private static int _warmed;
    private static Puppet _understudy;

    /// What has to be worked out once is worked out right after the login, a little each time, on a copy nobody sees:
    /// the player should not feel in his frames that he is near.
    private static void Warm(World world)
    {
        if (Dancer.Shared == null || _warmed > MotionMap.Runs.Length + 7 || !Figure.Prepare()) return;
        if (_understudy == null)
        {
            _understudy = ModelLibrary.Create(0);
            _understudy.Root.transform.position = new Vector3(0f, -300f, 0f);
            _understudy.Root.transform.localScale = Vector3.one * ModelScale;
            _understudy.Bearing = MotionMap.Running;
            return;
        }
        if (_warmed < MotionMap.Runs.Length)
        {
            var clip = MotionMap.Runs[_warmed];
            if (_understudy.Play(clip, true)) { _understudy.Step(0f); _understudy.Pace(clip, _understudy.Bearing); }
        }
        else if (_warmed == MotionMap.Runs.Length) Castles.Claimed(world, _understudy.Root.transform.position);
        else if (_warmed == MotionMap.Runs.Length + 1) Senses.Prepare(world);
        else if (_warmed == MotionMap.Runs.Length + 2) { LeftHand.Prepare(); Afterimage.Leave(_understudy, false); }
        else if (_warmed == MotionMap.Runs.Length + 3) Leap.Prepare();
        else if (_warmed == MotionMap.Runs.Length + 4) { if (!Presence.Prepare(world, _understudy.Root.transform)) return; }
        else if (_warmed == MotionMap.Runs.Length + 5) _ = new HeroLights(_understudy, 0);
        else if (_warmed == MotionMap.Runs.Length + 6) Dialogue.Prepare();
        else
        {
            _understudy.Walk(_understudy.Root.transform.position, 0f, 0f, 0.02f);
            _understudy.Step(0.02f);
            UnityEngine.Object.Destroy(_understudy.Root);
            _understudy = null;
        }
        _warmed++;
    }

    /// Development: materials and lighting settings of the hidden model and of ours.
    internal static string Materials()
    {
        var lines = new List<string>();
        foreach (var v in Views.Values)
            foreach (var root in new[] { v.Host, v.Puppet.Root })
                foreach (var r in root.GetComponentsInChildren<Renderer>(true))
                {
                    var m = r.sharedMaterial;
                    lines.Add($"{r.name} type={r.GetIl2CppType().Name} layer={r.gameObject.layer} mask={r.renderingLayerMask} probes={r.lightProbeUsage} shader={(m == null ? "none" : m.shader.name)} size={r.bounds.size}");
                    if (m == null || lines.Count > 40) continue;
                    lines.Add("    texture slots: " + string.Join(" ", m.GetTexturePropertyNames()));
                    for (var i = 0; i < m.shader.GetPropertyCount(); i++)
                    {
                        var n = m.shader.GetPropertyName(i);
                        var t = m.shader.GetPropertyType(i);
                        if (t == UnityEngine.Rendering.ShaderPropertyType.Texture) { var x = m.GetTexture(n); if (x != null) lines.Add($"    {n} = {x.name} {x.width}x{x.height}"); }
                        else if (t == UnityEngine.Rendering.ShaderPropertyType.Color) lines.Add($"    {n} = {m.GetColor(n)}");
                        else if (r.transform.IsChildOf(v.Host.transform) && t is UnityEngine.Rendering.ShaderPropertyType.Float or UnityEngine.Rendering.ShaderPropertyType.Range) lines.Add($"    {n} = {m.GetFloat(n):G3}");
                    }
                }
        System.IO.File.WriteAllLines(System.IO.Path.Combine(BepInEx.Paths.BepInExRootPath, "dhampir", "materials.txt"), lines);
        return $"{lines.Count} lines";
    }

    /// Called right before the game renders: its systems switch the hidden model back on after our update.
    internal static void HideHosts()
    {
        Arrivals();
        foreach (var v in Views.Values)
            if (v.Host != null)
                foreach (var r in v.Hidden)
                    if (r != null) r.forceRenderingOff = true;
    }

    internal static string SetGlow(float strength)
    {
        foreach (var v in Views.Values)
            foreach (var part in v.Puppet.Parts.Values)
                part.GetComponent<Renderer>().sharedMaterial.SetColor("_EmissiveColor", ModelLibrary.Glow * (strength / 40f));
        return "set";
    }

    internal static void Nod() { foreach (var v in Views.Values) v.Puppet.Nod(); }

    internal static HeroLights Lights => Views.Values.Select(v => v.Lights).FirstOrDefault();

    internal static bool TryFirst(out Transform target)
    {
        target = null;
        foreach (var v in Views.Values)
            if (v.Puppet.Alive) { target = v.Puppet.Root.transform; return true; }
        return false;
    }

    internal static void Clear()
    {
        foreach (var v in Views.Values)
            if (v.Puppet.Alive) UnityEngine.Object.Destroy(v.Puppet.Root);
        foreach (var f in Farewells) if (f.Puppet.Alive) UnityEngine.Object.Destroy(f.Puppet.Root);
        Farewells.Clear();
        Views.Clear();
        Dancer.Drop();
    }

    internal static void Late() { }

    /// Development: where the blade points in the space of the game's weapon joints.
    internal static string Weapons(World world)
    {
        var lines = new List<string>();
        foreach (var host in Views.Values.Select(v => v.Host).Append(Stage.PlayerModel(world)))
            foreach (var t in host.GetComponentsInChildren<Transform>(true).Where(t => t.name.StartsWith("Weapon0")))
                foreach (var r in t.GetComponentsInChildren<Renderer>(true))
                {
                    var mesh = r.TryCast<SkinnedMeshRenderer>()?.sharedMesh ?? r.GetComponent<MeshFilter>()?.sharedMesh;
                    if (mesh == null) continue;
                    var b = mesh.bounds;
                    var m = t.worldToLocalMatrix * r.transform.localToWorldMatrix;
                    lines.Add($"{t.name} {r.name} min={m.MultiplyPoint3x4(b.min)} max={m.MultiplyPoint3x4(b.max)}");
                }
        return string.Join("\n  ", lines);
    }

    /// Development: the hidden model's bones, animator and clips, written to skeleton.txt.
    internal static string Skeleton(World world, bool ofPlayer)
    {
        var host = ofPlayer ? Stage.PlayerModel(world) : Views.Values.Select(v => v.Host).FirstOrDefault();
        if (host == null) return "no model";
        var lines = new List<string> { host.name };
        foreach (var a in host.GetComponentsInChildren<Animator>(true))
        {
            lines.Add($"animator {a.name} human={a.isHuman} culling={a.cullingMode} hierarchy={a.hasTransformHierarchy} rootMotion={a.applyRootMotion} avatar={(a.avatar == null ? "none" : a.avatar.name)} layers={a.layerCount}");
            if (a.runtimeAnimatorController == null) continue;
            foreach (var c in a.runtimeAnimatorController.animationClips) lines.Add($"clip {c.name} {c.length:F2}s loop={c.isLooping} human={c.isHumanMotion}");
        }
        foreach (var r in host.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            lines.Add($"skin {r.name} bones={r.bones.Length} root={(r.rootBone == null ? "none" : r.rootBone.name)} verts={(r.sharedMesh == null ? 0 : r.sharedMesh.vertexCount)} size={r.bounds.size}");
        void Walk(Transform t, int depth)
        {
            var p = host.transform.InverseTransformPoint(t.position);
            var q = Quaternion.Inverse(host.transform.rotation) * t.rotation;
            lines.Add($"{new string(' ', depth)}{t.name} at {p.x:F3} {p.y:F3} {p.z:F3} rot {q.x:F3} {q.y:F3} {q.z:F3} {q.w:F3} scale {t.lossyScale.x:F2}");
            for (var i = 0; i < t.childCount; i++) Walk(t.GetChild(i), depth + 1);
        }
        Walk(host.transform, 0);
        System.IO.File.WriteAllLines(System.IO.Path.Combine(BepInEx.Paths.BepInExRootPath, "dhampir", ofPlayer ? "skeleton-player.txt" : "skeleton.txt"), lines);
        return $"{lines.Count} lines";
    }

    /// Development: how the game's drawn models relate to entities and prefab guids.
    internal static string Inspect(World world)
    {
        var em = world.EntityManager;
        var lines = new List<string>();
        foreach (var kv in world.GetExistingSystemManaged<HybridModelSystem>()._EntityToGameObject)
        {
            var e = kv.Key;
            var chain = $"{e.Index}:{e.Version} exists={em.Exists(e)}";
            if (em.Exists(e))
            {
                if (em.HasComponent<PrefabGUID>(e)) chain += $" guid={em.GetComponentData<PrefabGUID>(e)._Value}";
                if (em.HasComponent<HybridModelSeed>(e)) chain += $" seed={em.GetComponentData<HybridModelSeed>(e).Seed}";
                if (em.HasComponent<HybridModel>(e))
                {
                    var g = em.GetComponentData<HybridModel>(e).GameplayEntity;
                    chain += $" gameplay={g.Index}:{g.Version} guid={(em.Exists(g) && em.HasComponent<PrefabGUID>(g) ? em.GetComponentData<PrefabGUID>(g)._Value : 0)}";
                }
            }
            lines.Add($"{chain} go={(kv.Value == null ? "null" : kv.Value.name)}");
        }
        var mine = DevConsole.All<PrefabGUID>(em).Where(e => em.GetComponentData<PrefabGUID>(e) == Hunter.Guid).Select(e => $"{e.Index}:{e.Version} prefab={em.HasComponent<Prefab>(e)}");
        return $"{lines.Count} models\n  " + string.Join("\n  ", lines) + "\n  entities with our guid: " + string.Join(", ", mine);
    }

    private static bool IsHunter(EntityManager em, Entity e) =>
        em.Exists(e) && !(em.HasComponent<Health>(e) && em.GetComponentData<Health>(e).IsDead) && em.HasComponent<HybridModelSeed>(e) && em.GetComponentData<HybridModelSeed>(e).Seed == Hunter.Seed;

    private static View Attach(Entity entity, GameObject host)
    {
        var view = new View { Host = host, Last = host.transform.position, Animator = host.GetComponentInChildren<Animator>() };
        // The largest renderer is the body; its material and light layers are what the game gives a character.
        view.Body = host.GetComponentsInChildren<SkinnedMeshRenderer>(true).OrderByDescending(r => r.sharedMesh == null ? 0 : r.sharedMesh.vertexCount).First();
        view.Puppet = ModelLibrary.Create(view.Body.gameObject.layer, view.Body.sharedMaterial);
        foreach (var part in view.Puppet.Parts.Values) part.GetComponent<Renderer>().renderingLayerMask = view.Body.renderingLayerMask;
        view.Lights = new HeroLights(view.Puppet, view.Body.gameObject.layer);
        view.Puppet.Root.transform.localScale = Vector3.one * ModelScale;
        view.Puppet.Play("motion_00", true);
        Plugin.Logger.LogInfo($"DHAMPIR model attached to {entity.Index}:{entity.Version} host={host.name} animator={(view.Animator != null)}");
        view.Hidden = host.GetComponentsInChildren<Renderer>(true);
        view.Puppet.Drawn = 0f;
        foreach (var steps in host.GetComponentsInChildren<HybridModelFootstepComponent>(true)) steps.LastFootstepTime = 1e9f; // the hidden body treads no more; his boots are heard from his own feet (Puppet.Tread)
        return view;
    }

    private static void Follow(View v, EntityManager em, Entity entity)
    {
        var t0 = Measure.Now;
        MirrorEffects(v);
        Measure.Spend("mirror", t0);
        v.Lights.Follow(v.Puppet.Root.transform);
        var t = v.Host.transform;
        var dt = Mathf.Max(Time.deltaTime, 0.0001f);
        var move = t.position - v.Last;
        move.y = 0f;
        var leaping = Leap.Watch(em, entity, v.Puppet.Root.transform.position, t.position);
        if (Nightfall.Watch(em, entity, v.Puppet, t, v.Left) || leaping) move = Vector3.zero;
        if (move.sqrMagnitude > 1.2f * 1.2f && move.sqrMagnitude < 12f * 12f)
        {
            Afterimage.Trail(v.Puppet, v.Phase == 2, move);
            move = Vector3.zero; // a jump is not a stride
        }
        // The picture stood still for a moment, and the game now puts him where he has walked to meanwhile, metres in one
        // frame. Nobody runs that: he is set down there with his stride, his cape and his hair as they were.
        if (Time.deltaTime > 0.2f) v.Late = Time.time + 0.4f;
        var step = Mathf.Min(Time.deltaTime, 0.05f);
        if (v.Group == 0 && move != Vector3.zero && (Time.deltaTime > 0.2f || move.magnitude > 10f * dt && (Time.time < v.Late || Time.time - v.LastFight > 1f)))
        {
            var usual = Vector3.ClampMagnitude(v.Velocity, 6f);
            v.Puppet.Carry(move - usual * step);
            (move, dt) = (usual * step, step);
        }
        v.Speed = Mathf.Lerp(v.Speed, move.magnitude / dt, 0.25f);
        v.Last = t.position;
        var p = v.Puppet.Root.transform;
        var facing = t.eulerAngles.y;
        v.Yaw = Mathf.SmoothDampAngle(v.Yaw, facing, ref v.YawSpeed, 0.045f, 2000f, dt);
        p.SetPositionAndRotation(t.position + v.Puppet.Lag, Quaternion.Euler(0f, v.Yaw, 0f));
        v.Puppet.Root.SetActive(v.Host.activeInHierarchy);
        var action = CurrentAction(v.Animator, out var progress);
        if (action != v.Action)
        {
            v.Action = action;
            if (SeenActions.Add(action)) Plugin.Logger.LogInfo($"DHAMPIR base action '{action}' speed={v.Speed:F1}");
        }
        v.Group = 0;
        if (em.HasComponent<AbilityBar_Shared>(entity))
        {
            var bar = em.GetComponentData<AbilityBar_Shared>(entity);
            if (bar.CastStartedCounter != v.Casts)
            {
                v.Casts = bar.CastStartedCounter;
                v.CastBegan = Time.time;
                v.Rang = false;
                v.CastGroup = bar.CastGroupPrefabGuid._Value;
                v.Used[v.CastGroup] = v.Used.GetValueOrDefault(v.CastGroup) + 1;
                if (SeenActions.Add($"ability {v.CastGroup}")) Plugin.Logger.LogInfo($"DHAMPIR ability group {v.CastGroup} cast={bar.CastTime:F2} post={bar.PostCastTime:F2}");
            }
            v.CastTime = bar.CastTime;
            v.PostTime = bar.PostCastTime;
            if (Time.time - v.CastBegan < v.CastTime + v.PostTime) v.Group = v.CastGroup;
            if (!v.Rang && Time.time - v.CastBegan >= v.CastTime && v.CastTime > 0f) // the blade itself: the game gives his blows their brightness, this their weight, by how heavy they are
            {
                v.Rang = true;
                if (v.Group != 0 && MotionMap.Weight(v.Group) is > 0f and var heavy) Sound.Play("blade", p.position + Vector3.up * 1.2f + p.forward, heavy, 8f, 55f, UnityEngine.Random.Range(0.94f, 1.04f) * (heavy < 0.7f ? 1.16f : 1f));
            }
        }
        Wield(v, action, progress);
        Show(v, em, entity);
        v.Puppet.Rate = 1f;
        if (Nightfall.Pose(v.Puppet, t.position, t.rotation)) v.LastFight = Time.time;
        else if (Leap.Pose(v.Puppet, t.rotation, v.Group != 0, v.Phase == 2)) v.LastFight = Time.time;
        else if (Forced != null) { v.Puppet.Bearing = MotionMap.Standing; v.Puppet.Play(Forced, true); }
        else if (MotionMap.TryFindAbility(v.CastGroup, v.Used.GetValueOrDefault(v.CastGroup), Time.time - v.CastBegan, v.CastTime, v.PostTime, out var motion, out var at, out var bearing)
              || MotionMap.TryFindBase(action, progress, out motion, out at, out bearing))
        {
            v.Puppet.Bearing = bearing;
            var blend = motion == MotionMap.Draw ? 0.6f : motion.EndsWith("_Antip") ? 0.18f : 0.05f;
            if (v.Puppet.Play(motion, false, blend) || motion == MotionMap.Draw && v.Puppet.Play("motion_14", false, blend)) v.Puppet.Seek(at);
        }
        else if (!Sheathe(v)) Move(v, move / dt, step);
        v.Puppet.Gaze = Presence.Tick(_world, em, entity, p, v.Speed, Time.time - v.LastFight < 0.5f);
        (v.Puppet.Voice, v.Puppet.HandVoice, v.Puppet.Stirs, v.Puppet.Lurks, v.Puppet.Takes) = (Dialogue.HisLoud, Dialogue.HandLoud, Dialogue.Stirs, Dialogue.Lurks, v.Group == LeftHand.Pull);
        v.Puppet.Step(step);
        Trace.Row(v.Puppet, t, v.Group);
        Nightfall.Show(v.Puppet, v.Left);
        t0 = Measure.Now;
        Sound.Follow(v.Puppet);
        Sound.Hush(em, entity);
        Sound.Overhear(em, t.position);
        Dialogue.Tick(v.Puppet);
        v.Lights.Palm(Dialogue.HandLoud);
        Measure.Spend("sound", t0);
        if (v.Speed > (v.Phase == 2 ? 3f : 8f) || action.EndsWith("_Exec") || MotionMap.IsBurst(v.Group, Time.time - v.CastBegan, v.CastTime)) Afterimage.Leave(v.Puppet, v.Phase == 2);
    }

    /// The sword stays on his back until there is a reason.
    private static void Wield(View v, string action, float progress)
    {
        v.Puppet.Ceremony = action.EndsWith("_OnAggro");
        if (v.Puppet.Ceremony)
        {
            v.LastFight = Time.time;
            MotionMap.TryFindBase(action, progress, out _, out var at, out _);
            v.Puppet.Drawn = v.Puppet.Drawn < 1f ? Mathf.Clamp01(at / MotionMap.Slide) : 1f;
            return;
        }
        if (v.Group != 0 || action.EndsWith("_Ready") || action.EndsWith("_Antip") || action.EndsWith("_Exec") || action.EndsWith("_Post")) v.LastFight = Time.time;
        if (Time.time - v.LastFight < Watchful) v.Puppet.Drawn = Mathf.MoveTowards(v.Puppet.Drawn, 1f, Time.deltaTime / 0.15f); // struck first: no time for ceremony
    }

    private const float Watchful = 6f; // seconds after a fight before he puts it away

    /// Puts the sword back once the fight is over: without haste if he stands, on the way if he walks.
    private static bool Sheathe(View v)
    {
        if (v.Puppet.Drawn <= 0f || Time.time - v.LastFight < Watchful) { v.Sheathing = 0f; return false; }
        if (v.Speed > 0.35f)
        {
            v.Puppet.Drawn = Mathf.MoveTowards(v.Puppet.Drawn, 0f, Time.deltaTime / 0.4f);
            v.Sheathing = 1f - v.Puppet.Drawn * MotionMap.Slide; // should he stop now, he goes on from here
            return false;
        }
        v.Sheathing += Time.deltaTime / 1.8f;
        var at = Mathf.Max(1f - v.Sheathing, 0f);
        v.Puppet.Bearing = new Bearing(0.5f);
        if (v.Puppet.Play(MotionMap.Sheathe, false, 0.5f)) v.Puppet.Seek(at);
        v.Puppet.Drawn = Mathf.Clamp01(at / MotionMap.Slide);
        return true;
    }

    /// What his state does to him: the cape stirs without wind, the pendant burns, and he leaves himself behind.
    private static void Show(View v, EntityManager em, Entity entity)
    {
        var left = Phases.Left(em, entity);
        if (left < v.Left - 0.0002f) v.Struck = 1f;
        v.Left = left;
        v.Struck = Mathf.MoveTowards(v.Struck, 0f, Time.deltaTime / 0.11f);
        if (v.Puppet.Figure != null) v.Puppet.Figure.Flash = new Color(0.42f, 0.47f, 0.56f) * (v.Struck * v.Struck); // a blow that lands is one pale frame of the film
        var phase = Phases.Next(v.Phase, left);
        if (phase > v.Phase) v.Surge = 1f;
        v.Phase = phase;
        v.Surge = Mathf.MoveTowards(v.Surge, 0f, Time.deltaTime / 1.6f);
        v.Puppet.Lift = Mathf.Lerp(v.Puppet.Lift, v.Surge * 1.6f + (phase == 2 ? 0.35f : 0f), 1f - Mathf.Exp(-6f * Time.deltaTime));
        v.Lights.Pendant(300f + 120f * phase + 1500f * v.Surge); // much more and his black turns blue
    }

    private static void Move(View v, Vector3 velocity, float dt)
    {
        v.Velocity = Vector3.Lerp(v.Velocity, velocity, 1f - Mathf.Exp(-10f * dt));
        var fighting = v.Puppet.Drawn > 0.5f && Time.time - v.LastFight < Watchful;
        var t = v.Host.transform;
        Go(v.Puppet, ref v.Running, v.Velocity, t.position, t.eulerAngles.y, fighting ? 1f : 0f, dt);
        if (!v.Running) (v.Yaw, v.YawSpeed) = (v.Puppet.Gait.Yaw, 0f);
    }

    /// Standing, turning and walking are his own (Stride). He runs with a clip of the game, at the speed at which his feet keep their grip.
    internal static void Go(Puppet p, ref bool running, Vector3 velocity, Vector3 at, float face, float guard, float dt)
    {
        var speed = velocity.magnitude;
        running = speed > (running ? 2.7f : 3.2f);
        if (running)
        {
            p.Bearing = MotionMap.Running;
            var clip = MotionMap.Gait(Quaternion.Euler(0f, -face, 0f) * velocity);
            if (p.Play(clip, true, 0.25f, inStep: true))
            {
                var pace = p.Pace(clip, p.Bearing);
                if (pace > 0.1f) p.Rate = Mathf.Clamp(speed / pace, 0.5f, 2.2f);
                return;
            }
        }
        p.Walk(at, face, guard, dt);
    }

    /// The game flashes, dissolves and fades its own renderer; ours repeats whatever that one shows.
    private static void MirrorEffects(View v)
    {
        if (v.Body == null) return;
        v.Body.GetPropertyBlock(v.Block);
        var from = v.Body.sharedMaterial;
        foreach (var part in v.Puppet.Parts.Values)
        {
            var m = part.GetComponent<Renderer>().sharedMaterial;
            foreach (var id in Floats) m.SetFloat(id, v.Block.HasFloat(id) ? v.Block.GetFloat(id) : from.GetFloat(id));
            foreach (var id in Colors) m.SetColor(id, v.Block.HasColor(id) ? v.Block.GetColor(id) : from.GetColor(id));
            break; // all parts share one material
        }
        if (v.Puppet.Figure == null) return;
        var words = "";
        foreach (var id in Floats) words += $" {(v.Block.HasFloat(id) ? v.Block.GetFloat(id) : from.GetFloat(id)):F2}";
        foreach (var id in Colors) words += $" {(v.Block.HasColor(id) ? v.Block.GetColor(id) : from.GetColor(id))}";
        if (Effects && words != _effects) Plugin.Logger.LogInfo($"DHAMPIR effects {Time.time:F2}{_effects = words}");
    }

    internal static bool Effects; // development: say every change of what the game does to its own body
    private static string _effects;
    private static readonly int[] Floats = new[] { "_DitherAlpha", "_HideableVisibility", "_DissolveLineWidth", "_DissolveHeightMultiplier" }.Select(Shader.PropertyToID).ToArray();
    private static readonly int[] Colors = new[] { "_BlinkColor", "_DissolveColor" }.Select(Shader.PropertyToID).ToArray();

    /// Clip on the topmost active layer of the hidden model, and how far through it is (0 to 1).
    private static string CurrentAction(Animator a, out float progress)
    {
        progress = 0f;
        if (a == null || !a.isActiveAndEnabled) return "";
        for (var layer = a.layerCount - 1; layer >= 0; layer--)
        {
            if (layer > 0 && a.GetLayerWeight(layer) < 0.5f) continue;
            var clips = a.GetCurrentAnimatorClipInfo(layer);
            if (clips.Length == 0 || clips[0].clip == null) continue;
            progress = Mathf.Clamp01(a.GetCurrentAnimatorStateInfo(layer).normalizedTime);
            return clips[0].clip.name;
        }
        return "";
    }
}
