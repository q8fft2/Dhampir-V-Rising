using System;
using System.Linq;
using ProjectM;
using ProjectM.Network;
using Unity.Entities;
using Unity.Transforms;
using UnityEngine;

namespace Dhampir;

/// Client side of his life outside a fight: what is going on between him and the one at this screen, where his
/// eyes go, and what the left hand has to say about it. The server decides; this only reads what can be seen.
internal static class Presence
{
    internal enum Scene { Away, Passing, Look, Fight, Line, Vigil, Woken, Elsewhere } // Elsewhere: his quarrel is with somebody else

    private static readonly int[] Asleep = { 845443603, 569692162, 381160212 }; // logged in asleep; lying down in the stone coffin and in the wooden one
    private const float Within = 45f;

    internal static Scene Now;
    private static float _since, _next, _still, _fought = -999f, _ours = -999f, _slept = -999f, _least;
    private static bool _asleep, _fled, _wasHome;
    private static Entity _me;
    private static Vector3 _at;
    internal static Vector3 At => _at;
    private static string _why = "";
    internal static float Fought => Time.time - _fought; // seconds since the last blow between him and anyone
    internal static float Ours => Time.time - _ours;     // and since he last had the one at this screen for an opponent

    internal static string Describe() => $"{Now} for {Time.time - _since:F1}s, asleep={_asleep}, last fight {Time.time - _fought:F0}s ago, with us {Time.time - _ours:F0}s, fled={_fled}; {_why}";

    /// He is no longer in view: whatever was between them is over, and the next time is a new meeting.
    internal static void Lost() { if (Now != Scene.Away) (Now, _since, _why) = (Scene.Away, Time.time, "out of view"); }

    /// The first look at the player costs fifty milliseconds. It is taken once after the login, from so far away that it means nothing.
    internal static bool Prepare(World world, Transform stand)
    {
        var em = world.EntityManager;
        var me = DevConsole.All<LocalCharacter>(em).FirstOrDefault(e => em.HasComponent<Translation>(e));
        if (me == Entity.Null) return false;
        var p = em.GetComponentData<Translation>(me).Value;
        stand.position = new Vector3(p.x + 5000f, -300f, p.z);
        LeftHand.Rehearse(() => { Tick(world, em, me, stand, 0f, false); LeftHand.Tick(em, me, 0, 0); });
        return true;
    }

    /// Development: where the player stands, also when no hunter is in view.
    internal static void Locate(EntityManager em)
    {
        var me = DevConsole.All<LocalCharacter>(em).FirstOrDefault(e => em.HasComponent<Translation>(e));
        if (me == Entity.Null) return;
        var p = em.GetComponentData<Translation>(me).Value;
        _at = new Vector3(p.x, p.y, p.z);
    }

    /// Every frame, for the hunter in view. Returns what he looks at, if anything.
    internal static Vector3? Tick(World world, EntityManager em, Entity hunter, Transform him, float speed, bool fighting)
    {
        _still = speed < 0.3f ? _still + Time.deltaTime : 0f;
        if (fighting) _fought = Time.time;
        if (Time.time >= _next)
        {
            if (Time.time - _next > 10f) _fled = false; // he was out of sight meanwhile: what the other fled from is over
            _next = Time.time + 0.2f;
            _me = DevConsole.All<LocalCharacter>(em).FirstOrDefault(e => em.HasComponent<Translation>(e));
            if (_me == Entity.Null) return null;
            var p = em.GetComponentData<Translation>(_me).Value;
            _at = new Vector3(p.x, p.y, p.z);
            _asleep = false;
            var coffin = false;
            if (em.HasBuffer<BuffBuffer>(_me))
            {
                var b = em.GetBuffer<BuffBuffer>(_me);
                for (var i = 0; i < b.Length; i++) { _asleep |= Asleep.Contains(b[i].PrefabGuid._Value); coffin |= Asleep.AsSpan(1).Contains(b[i].PrefabGuid._Value); }
            }
            if (_asleep) _slept = Time.time;
            if (fighting && em.HasComponent<AggroConsumer>(hunter) && em.GetComponentData<AggroConsumer>(hunter).AggroTarget._Entity == _me) _ours = Time.time;
            var away = Vector3.Distance(_at, him.position);
            var facing = Vector3.Angle(him.forward, Vector3.ProjectOnPlane(_at - him.position, Vector3.up)) < 50f;
            var home = Castles.Claimed(world, p) != Entity.Null;
            if (!home) _fled = false;
            else if (!_wasHome) _fled = Ours < 12f; // over his own line with the hunter behind him, and not merely at home
            _wasHome = home;
            Senses.Know("fled", _fled ? 1 : 0);
            Senses.Know("coffin", coffin ? 1 : 0);
            var stands = _still > 0.6f && facing && away < Within;
            var scene = Time.time - _fought < 2.5f ? Ours < 6f ? Scene.Fight : Scene.Elsewhere
                : _asleep && stands ? Scene.Vigil
                : stands && Time.time - _slept < 40f && _fought < _slept ? Scene.Woken
                : stands && home && _fled ? Scene.Line
                : stands && !home && away < 20f ? Scene.Look
                : Now is Scene.Look or Scene.Passing && away < 24f && Time.time - _fought > 20f ? Scene.Passing
                : Scene.Away;
            _why = $"{away:F1} m, still {_still:F1}s, facing {facing}, home {home}";
            _least = scene != Scene.Look ? _least : Now != Scene.Look ? away : Mathf.Min(_least, away);
            if (scene == Scene.Passing && Now == Scene.Look) Senses.Know("backed", away - _least > 2f ? 1 : 0); // it was the other who gave way
            if (scene != Now)
            {
                var was = Now;
                (Now, _since) = (scene, Time.time);
                LeftHand.Turn(was, scene);
            }
        }
        var near = Vector3.Distance(_at, him.position);
        Senses.Tick(world, em, hunter, him.position, _me, _at);
        if (near < Silence.Within) Silence.Near();
        Sound.Stone = Now is Scene.Vigil or Scene.Woken or Scene.Line; // he stands before a castle, and it answers
        Sound.Echo = 2f * near;
        return Now is not (Scene.Fight or Scene.Elsewhere) && (near < 17f || Now is Scene.Vigil or Scene.Woken or Scene.Line) ? _at + Vector3.up * 1.5f : null;
    }
}
