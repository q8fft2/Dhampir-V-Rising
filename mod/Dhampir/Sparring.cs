using System;
using System.Collections.Generic;
using System.Linq;
using ProjectM;
using ProjectM.Network;
using Stunlock.Core;
using Unity.Entities;
using Unity.Transforms;
using UnityEngine;

namespace Dhampir;

/// Development: a sparring partner at this screen. It presses the player's own keys, sees only what the game shows,
/// and answers no sooner than a human would: `React` after a blow begins, give or take a third of it. Its body,
/// gear and health are the player's own, so what kills it would kill a player.
///   spar <seconds> [reaction s] [chance to notice 0..1] [guid of another boss, 0 for none] [metres it keeps from him, as one who fights with spells]      then: spar     (what happened so far)
internal static class Sparring
{
    private static float _from, _until, _react, _notice, _dashReady, _next, _castAt = -99f, _wind, _castBefore = -99f, _ran;
    private static int _casts = -1, _seen, _answered, _dashes, _blows, _hits;
    private static float _health, _lost, _most;
    private static (float at, bool dash, Vector3 from) _plan;
    private static readonly List<(float at, float lost, string blow, float after)> Wounds = new();
    private static readonly List<string> Told = new(); // of every sign: how far off he was then, how far when the blow fell, and what it cost
    private static float _farThen, _judge;
    private static readonly System.Random Dice = new(7);

    internal static string Run(string[] a)
    {
        if (a.Length > 1)
        {
            _from = Time.time;
            _until = Time.time + DevConsole.F(a[1]);
            _react = a.Length > 2 ? DevConsole.F(a[2]) : 0.28f;
            _notice = a.Length > 3 ? DevConsole.F(a[3]) : 0.8f;
            _foe = a.Length > 4 ? int.Parse(a[4]) : 0;
            _apart = a.Length > 5 ? DevConsole.F(a[5]) : 0f;
            (_casts, _seen, _answered, _dashes, _blows, _hits, _health, _lost, _most) = (-1, 0, 0, 0, 0, 0, 0f, 0f, 0f);
            _plan = default;
            Wounds.Clear();
            Told.Clear();
            _judge = 0f;
            return "sparring";
        }
        var by = Wounds.GroupBy(w => w.blow).Select(g => $"{g.Key}x{g.Count()}:{g.Sum(w => w.lost):F0}");
        return FormattableString.Invariant($"{Math.Max(0f, _until - Time.time):F0}s left, {Time.time - _from:F0}s in, health {_health:F0} of {_most:F0}, wounds {_hits} for {_lost:F0}; he struck {_seen}, noticed {_answered}, dashed {_dashes}, own blows {_blows}; by blow {string.Join(" ", by)}; sooner than 0.25s {Wounds.Count(w => w.after < 0.25f)}, than 0.35s {Wounds.Count(w => w.after < 0.35f)}, soonest wound after a blow began {(Wounds.Count == 0 ? 0f : Wounds.Min(w => w.after)):F2}s; {string.Join(", ", Told)}");
    }

    private static readonly Queue<(float at, Vector3 where)> Seen = new(); // his places, seen a moment late
    private static Vector3 _aim;
    private static string _kind = ""; // his last blow
    private static float _down;

    /// A sign he gives that is not a blow of the game: where he will come down, for example.
    [System.Diagnostics.Conditional("BENCH")] internal static void Warn(Vector3 place)
    {
        if (Time.time > _until) return;
        _seen++;
        (_castBefore, _castAt, _wind) = (_castAt, Time.time, Leap.Up - 0.15f);
        (_farThen, _judge) = (0f, Leap.Fell > 0f ? 0f : Time.time + _wind);
        Notice(place);
    }

    /// A hair lies on the ground, and will not move any more: out of it, by the shorter way, on foot.
    [System.Diagnostics.Conditional("BENCH")] internal static void Warn(Vector3 middle, Vector3 way, float left)
    {
        if (Time.time > _until) return;
        _seen++;
        (_castBefore, _castAt, _wind, _kind) = (_castAt, Time.time, left, "hair");
        var off = Presence.At - middle;
        off -= way * Vector3.Dot(off, way);
        off.y = 0f;
        var side = off.magnitude > 0.1f ? off.normalized : Vector3.Cross(Vector3.up, way) * (Dice.Next(2) == 0 ? 1f : -1f);
        Notice(Presence.At - side);
        _hair = true;
    }

    private static bool _hair;

    /// He has gone through a hair: whoever still stood in it was struck.
    [System.Diagnostics.Conditional("BENCH")] internal static void Passed() { if (Time.time <= _until) (_castBefore, _castAt, _wind, _kind) = (_castAt, Time.time, 0f, "hair"); if (Time.time <= _until) Told.Add($"passed, I at {Presence.At}"); }

    private static void Notice(Vector3 from)
    {
        if (_plan.at >= Time.time || Dice.NextDouble() >= _notice) return;
        _answered++;
        _plan = (Time.time + _react * (0.67f + 0.66f * (float)Dice.NextDouble()), true, from);
    }

    private static string Key(Vector3 way) => Mathf.Abs(way.x) > Mathf.Abs(way.z) ? (way.x > 0f ? "D" : "A") : way.z > 0f ? "W" : "S";

    private static int _foe;
    private static float _apart;

    /// The same partner against one of the game's own bosses, so that the two can be compared.
    [System.Diagnostics.Conditional("BENCH")] internal static void Other(EntityManager em)
    {
        if (_foe == 0 || Time.time > _until) return;
        var him = DevConsole.All<AbilityBar_Shared>(em).FirstOrDefault(e => em.HasComponent<PrefabGUID>(e) && em.GetComponentData<PrefabGUID>(e)._Value == _foe && em.HasComponent<Translation>(e));
        if (him != Entity.Null) Tick(em, him, em.GetComponentData<Translation>(him).Value);
    }

    /// Client, every frame, with the hunter in view.
    [System.Diagnostics.Conditional("BENCH")] internal static void Tick(EntityManager em, Entity him, Vector3 where)
    {
        if (Time.time > _until || Camera.main == null) return;
        var me = DevConsole.All<LocalCharacter>(em).FirstOrDefault(e => em.HasComponent<Translation>(e));
        if (me == Entity.Null) return;
        var h = em.GetComponentData<Health>(me);
        _most = Mathf.Max(_most, h.MaxHealth._Value);
        var bar = em.GetComponentData<AbilityBar_Shared>(him);
        if (_health > 0f && h.Value < _health - 1f)
        {
            _hits++;
            _lost += _health - h.Value;
            Told.Add(FormattableString.Invariant($"[-{_health - h.Value:F0} at +{Time.time - _castAt:F2}, {Vector3.Distance(where, em.GetComponentData<Translation>(me).Value):F1} m]"));
            // A wound that comes before a blow can have landed belongs to the one before it.
            Wounds.Add((Time.time, _health - h.Value, Time.time - Leap.Fell < 0.25f ? "fall" : _kind, Time.time - (Time.time - _castAt < _wind * 0.9f ? _castBefore : _castAt)));
        }
        _health = h.Value;
        if (h.IsDead || h.Value <= 0f)
        {
            Plugin.Logger.LogInfo($"DHAMPIR sparring over after {Time.time - _from:F1}s, fell: {Run(new[] { "spar" })}");
            _until = 0f;
            Director.Point(_aim, false);
            return;
        }

        // The pointer follows him as late as the eye does.
        Seen.Enqueue((Time.time, where));
        while (Seen.Count > 1 && Seen.Peek().at < Time.time - _react) _aim = Camera.main.WorldToScreenPoint(Seen.Dequeue().where + Vector3.up);
        Director.Point(_aim, Time.time < _down);

        var here = (Vector3)em.GetComponentData<Translation>(me).Value;
        var far = Vector3.Distance(where, here);
        if (_judge > 0f && Time.time >= _judge)
        {
            _judge = 0f;
            Told.Add(FormattableString.Invariant($"{(Leap.Airborne ? "fall" : _kind)} {_farThen:F1}>{Vector3.Distance(Leap.Airborne ? Leap.Place : where, here):F1}{(_plan.at > 0f || _ran > _castAt ? " ran" : "")}"));
        }
        if (bar.CastStartedCounter != _casts)
        {
            if (_casts >= 0 && !(Leap.Airborne && bar.CastTime < 0.2f)) // the blow he falls with was announced on the ground
            {
                _seen++;
                (_castBefore, _castAt, _wind, _kind) = (_castAt, Time.time, bar.CastTime, Phases.Name(bar.CastGroupPrefabGuid._Value));
                (_farThen, _judge) = (far, Time.time + bar.CastTime + 0.05f);
                if (far < 9f || _apart > 0f) Notice(where);
                if (_kind == "hand" && _plan.at > 0f) _plan.at += _wind; // it is the mark that is slipped out of, not the reaching hand
            }
            _casts = bar.CastStartedCounter;
        }
        if (_plan.dash && Time.time >= _plan.at)
        {
            var away = here - _plan.from;
            _plan = default;
            _ran = Time.time;
            if (far > 5f && !Leap.Airborne && !_hair) away = Vector3.Cross(Vector3.up, away) * (Dice.Next(2) == 0 ? 1f : -1f); // out of the line of what is thrown; away from a blade
            if (away.magnitude < 0.5f) away = Dice.Next(2) == 0 ? Vector3.right : Vector3.left; // it is on him: any way will do
            Told.Add(FormattableString.Invariant($"{(_hair ? "hair" : "")} {Key(away)} {away} from {here} at +{Time.time - _castAt:F2} of {_wind:F2}"));
            Director.Press(Key(away), Leap.Airborne ? 900 : Math.Clamp((int)(1000f * (_castAt + _wind + 0.15f - Time.time)), 450, 1600)); // out of the light, or away until the blow has fallen: nobody stops half way
            if (_hair) _hair = false; // what is quick is kept for the end
            else if (Time.time >= _dashReady)
            {
                _dashReady = Time.time + 8f; // what a veil costs; between two of them only the feet are left
                _dashes++;
                Director.Press("Space", 90);
            }
            _next = Time.time + 0.4f;
            _down = 0f;
        }
        else if (Time.time >= _next && !_plan.dash && !Leap.Airborne && !Nightfall.Unseen && // nobody walks back into the light
                 Time.time - _castAt > bar.CastTime + (_kind == "whirlwind" && _castAt + 2f > Time.time ? 1.2f : 0.1f)) // and nobody into a blade that is still turning
        {
            _next = Time.time + 0.5f;
            if (_apart > 0f) { if (far < _apart) Director.Press(Key(here - where), 450); }
            else if (far < 3.2f) { _down = Time.time + 0.35f; _blows++; }
            else Director.Press(Key(where - here), 450);
        }
    }
}
