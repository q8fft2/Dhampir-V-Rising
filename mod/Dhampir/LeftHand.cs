using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BepInEx;
using ProjectM;
using ProjectM.Network;
using Unity.Entities;
using UnityEngine;

namespace Dhampir;

/// The thing in his left hand. It has watched for longer than anybody here has lived, and it is not a jester: most of
/// what it notices it keeps to itself. The game's events come here as moments; Muse weighs them; Dialogue says them.
internal static class LeftHand
{
    internal const int Pull = 851287157;
    private const float Hearing = 26f, Calling = 45f;
    private static Muse _muse;
    private static Entity _seen;
    private static int _stage, _pressed;
    private static bool _pulling, _down, _dead;
    internal static bool Mute; // development
    internal static readonly List<string> Forced = new(); // development: these talks are said at their next moments

    private static string Diary => Path.Combine(Paths.ConfigPath, Plugin.Id + ".memory.json");
    private static double Hour => (DateTime.UtcNow - DateTime.UnixEpoch).TotalHours;

    private static Muse Mind
    {
        get
        {
            if (_muse != null) return _muse;
            var file = Path.Combine(Tongue.Folder, "talks.json");
            if (!File.Exists(file)) return null;
            _muse = new Muse(File.ReadAllText(file));
            _muse.Load(Diary);
            return _muse;
        }
    }

    /// Reads the talks and what he remembers, before anybody needs them.
    internal static bool Prepare() => Mind != null;

    /// Something is gone through beforehand, and not a word is said about it.
    internal static void Rehearse(Action what)
    {
        var was = Mute;
        Mute = true;
        try { what(); } finally { Mute = was; }
    }

    internal static Muse.Past Memory => Mind?.Memory ?? new Muse.Past();
    private static void Count(string what) { if (Mind == null) return; Memory.Counts[what] = Memory.Counts.GetValueOrDefault(what) + 1; Mind.Save(Diary); }

    /// The fight, and what becomes of either of them.
    internal static void Tick(EntityManager em, Entity hunter, int group, int phase)
    {
        if (Mind == null) return;
        if (hunter != _seen) { _seen = hunter; _stage = 0; _dead = false; }
        var dead = em.HasComponent<Health>(hunter) && em.GetComponentData<Health>(hunter) is var his && (his.IsDead || his.Value <= 0f);
        var down = PlayerDown(em);
        if (Presence.Ours > 20f) _pressed = 0;
        Senses.Know("pressed", _pressed); // how far this fight has driven him: 2 is real danger
        if (dead && !_dead) { if (Presence.Ours < 20f) Count("wins"); Moment("felled"); }
        else if (down && !_down && Presence.Ours < 6f) { Count("losses"); Moment("won"); }
        else if (phase != _stage) { if (phase > 0) { if (Presence.Ours < 20f) _pressed = phase; Moment(phase == 2 ? "low" : "half"); } }
        else if (group == Pull && !_pulling) Moment("pull");
        (_dead, _down, _stage, _pulling) = (dead, down, phase, group == Pull);
    }

    /// Something changed between him and the one at this screen.
    internal static void Turn(Presence.Scene from, Presence.Scene to)
    {
        if (Mind == null) return;
        if (to is Presence.Scene.Look or Presence.Scene.Vigil || to == Presence.Scene.Fight && from == Presence.Scene.Away) { Mind.Meeting(); if (from != Presence.Scene.Passing) Count("meetings"); }
        var name = to switch
        {
            Presence.Scene.Look => "look", Presence.Scene.Fight => "fight", Presence.Scene.Vigil => "vigil", Presence.Scene.Woken => "woken", Presence.Scene.Line => "line",
            Presence.Scene.Passing => "spare", Presence.Scene.Away when from == Presence.Scene.Fight && !_down && !_dead => "quit", _ => null,
        };
        if (name != null) Moment(name);
    }

    /// A bow to the hunter: he inclines his head. It counts as a courtesy, not as a joke.
    internal static void Bowed(float near)
    {
        if (near > 20f || Presence.Now is Presence.Scene.Fight or Presence.Scene.Elsewhere or Presence.Scene.Woken) return;
        Count("bows");
        ClientView.Nod();
        Moment("bow");
    }

    /// True if something is said about it.
    private static readonly string[] Often = { "road", "region", "danger", "castle", "simon", "shade", "dawn" }; // asked again and again: only what comes of it is logged
    internal static bool Moment(string on)
    {
        if (Mute || Mind == null) return false;
        var m = Mind.Moments.GetValueOrDefault(on);
        var far = Senses.Fact("distance");
        if (m == null || far > (Presence.Now is Presence.Scene.Vigil or Presence.Scene.Line or Presence.Scene.Woken ? Calling : Hearing)) return false; // nobody would hear it
        if (Dialogue.Busy && m.Rank < 3) return false;
        Mind.Often = Tongue.Often;
        var asked = Mind.Talks.FirstOrDefault(t => t.On == on && Forced.Contains(t.Id));
        var talk = asked ?? (Forced.Count > 0 ? null : Mind.Choose(on, Senses.Fact, Time.time, Hour));
        if (asked != null || !Mind.Why.EndsWith("s ago") || !Often.Contains(on)) Plugin.Logger.LogInfo($"DHAMPIR moment {(asked != null ? $"{on}: {asked.Id} as asked" : Mind.Why)} | {Senses.Describe()}");
        if (talk == null) return false;
        Forced.Remove(talk.Id);
        Say(talk, (float)m.Wait);
        return true;
    }

    private static void Say(Muse.Talk talk, float wait)
    {
        Mind.Spoke(talk, Time.time, Dialogue.Begin(talk, wait), Hour);
        Mind.Save(Diary);
    }

    // ---- development ----
    internal static string Say(string id)
    {
        var talk = Mind?.Talks.FirstOrDefault(t => t.Id == id);
        return talk == null ? "no such talk" : $"{id}: {Dialogue.Begin(talk, 0f):F1}s";
    }

    /// What could be said of this moment as things stand now, whatever was said before: for a test of what each remark depends on.
    internal static string Fitting(string on) => string.Join(" ", Mind.Talks.Where(t => t.On == on && Muse.Fits(t, Senses.Fact)).Select(t => t.Id));
    internal static string Forget() { Mind?.Forget(); Mind?.Save(Diary); return "forgotten"; }
    internal static string Remember(string what, double n) { if (Mind != null) { Memory.Counts[what] = n; Mind.Save(Diary); } return "set"; }
    internal static string Said() => Mind == null ? "no talks" : $"{Mind.Talks.Count} talks, {Mind.Said.Count} said: " + string.Join(", ", Mind.Said.Select(s => $"{s.Id}@{s.At:F0}")) + $" | last: {Mind.Why} | {string.Join(" ", Memory.Counts.Select(c => c.Key + "=" + c.Value))}";
    internal static void Clear() { _muse = null; Senses.Clear(); }

    private static float _nextLook;
    private static bool _lastDown;

    private static bool PlayerDown(EntityManager em)
    {
        if (Time.time < _nextLook) return _lastDown;
        _nextLook = Time.time + 0.5f;
        _lastDown = false;
        foreach (var e in DevConsole.All<LocalCharacter>(em))
            if (em.HasComponent<Health>(e)) _lastDown = em.GetComponentData<Health>(e) is var h && (h.IsDead || h.Value <= 0f);
        return _lastDown;
    }
}
