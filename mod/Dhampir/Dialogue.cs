using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace Dhampir;

/// The two of them talking. What is said was chosen elsewhere (Muse); here it is performed. The hand is heard from
/// his left hand and the hunter from his head, and before the hunter says one of his few words the world holds its breath.
internal static class Dialogue
{
    private sealed record Line(string Key, bool His, float After);

    private static readonly Queue<Line> Next = new();
    private static Line _now;
    private static Sound.Clip _clip;
    private static IntPtr _channel;
    private static float _began, _ends, _free;
    private static bool _held;
    private static string _voice;
    private static Tongue _words;

    internal static bool Busy => _now != null || Next.Count > 0;
    internal static bool Speaking => _now != null;

    /// 0 to 1: how loud the hand is speaking at this moment; its light follows.
    internal static float HandLoud { get; private set; }

    /// The hand is about to say something, or is in the middle of it: whoever lives in it comes up before he opens his mouth, and
    /// a pause between two words does not send him back.
    internal static bool Stirs => _now is { } said ? !said.His : Next.Count > 0 && !Next.Peek().His && Time.time > _free + Next.Peek().After - 0.7f;

    /// He murmurs first, and is not out yet: the word that follows brings him out.
    internal static bool Lurks => _now is { } said ? !said.His && _clip?.Word > 0f && Time.time - _began < _clip.Word + 0.15f : Stirs && Clip(Next.Peek().Key)?.Word > 0f;

    /// And he himself; his lips follow.
    internal static float HisLoud { get; private set; }

    internal static int Only; // for a film: this line of the talk alone, 0: all of it

    /// What is no longer true goes unsaid, but no word is cut in half. Returns about how long it will take.
    internal static float Begin(Muse.Talk talk, float wait)
    {
        Next.Clear();
        var keys = talk.Lines.Select((_, i) => $"{talk.Id}.{i + 1}").ToArray();
        (_voice, _words) = (Tongue.VoiceFor(keys), Tongue.TextFor(keys));
        var length = wait;
        for (var i = 0; i < keys.Length; i++)
        {
            if (Only > 0 && i + 1 != Only) continue;
            var part = talk.Lines[i].Split(' ');
            var after = (part.Length > 1 ? DevConsole.F(part[1]) : 0f) + (i == 0 ? wait : 0f);
            Next.Enqueue(new Line(keys[i], part[0] == "D", after));
            length += after + (Clip(keys[i])?.Length ?? 2f);
        }
        if (_now == null) _free = Time.time;
        _held = false;
        return length;
    }

    internal static void Prepare() => Voice.Prepare(Tongue.TextFor(Array.Empty<string>())?.Font);

    private static Sound.Clip Clip(string key) => _voice == null ? null : Sound.Voice(_voice, key);

    internal static void Stop()
    {
        if (_now != null && _channel != IntPtr.Zero) Fmod.FMOD_Channel_Stop(_channel);
        _now = null;
        Next.Clear();
        HandLoud = HisLoud = 0f;
    }

    internal static void Tick(Puppet him)
    {
        if (_now == null && Next.Count > 0)
        {
            var next = Next.Peek();
            var at = _free + next.After;
            if (next.His && !_held && Time.time > at - 0.55f) { _held = true; Silence.Hold(0.55f + (Clip(next.Key)?.Length ?? 1f) + 0.7f); }
            if (Time.time < at || !next.His && him.Asleep) return;
            _now = Next.Dequeue();
            _held = false;
            _clip = Clip(_now.Key);
            _channel = _clip == null ? IntPtr.Zero : Sound.Play(_clip, him.Mouth(_now.His), 1f, 9f, 70f, voice: true);
            var text = _words?.Lines.GetValueOrDefault(_now.Key);
            _began = Time.time;
            _ends = Time.time + (_clip?.Length ?? 1.2f + 0.055f * (text?.Length ?? 0));
            if (text != null) Voice.Say(_words, _now.His ? "D" : "L", text, _ends - _began + (Next.Count > 0 ? 0.6f : 1.6f));
        }
        if (_now == null) return;
        if (_channel != IntPtr.Zero) Sound.Move(_channel, him.Mouth(_now.His));
        var frame = (int)((Time.time - _began) * 50f);
        var loud = _clip == null || frame >= _clip.Loud.Length ? 0f : _clip.Loud[frame];
        HisLoud = _now.His ? loud : 0f;
        if (_now.His) loud = 0f;
        HandLoud = Mathf.MoveTowards(HandLoud, loud, Time.deltaTime * (loud > HandLoud ? 14f : 5f));
        if (Time.time < _ends) return;
        (_now, _free, HandLoud, HisLoud) = (null, Time.time, 0f, 0f);
    }

    internal static string Describe() => _now == null ? $"silent, {Next.Count} lines waiting" : $"{_now.Key} in {_voice ?? "no voice"} for {Time.time - _began:F1}s of {_ends - _began:F1}";
}
