using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BepInEx;
using ProjectM.Audio;
using Stunlock.Fmod;
using UnityEngine;

namespace Dhampir;

/// What can be heard of him: two voices, boots, a cape and a sword, each placed in the world at the part of him
/// that makes it. Played through the game's own sound engine and turned down with the game's own volume sliders.
/// Far away he loses his high notes and the land answers more than he does; at a castle the stone answers late.
internal static class Sound
{
    internal sealed class Clip
    {
        internal IntPtr Handle;
        internal float Length;
        internal float[] Loud; // how loud it is, fifty times a second, 0 to 1
        internal float Word;   // when the word itself comes, if it opens with a murmur
    }

    internal static bool Mute;        // development
    private static readonly Dictionary<string, Clip> Clips = new();
    private static string Folder => Path.Combine(Plugin.Home, "sound");
    private static IntPtr _system, _all, _voices, _foley, _air, _room, _capeChannel;
    private static float _nextLook, _stone;
    internal static bool Stone;       // walls of a castle stand near
    internal static bool Walls;       // development: the same, wherever he stands
    internal static float Echo = 60f; // metres the sound travels to those walls and back
    internal static float Distance { get; private set; } = 99f;

    internal static bool Ready => _system != IntPtr.Zero;

    /// The engine as the game holds it; a world is only asked for it until it has been found.
    private static FMOD.Studio.System Studio
    {
        get
        {
            if (_studio.handle != IntPtr.Zero) return _studio;
            foreach (var w in Unity.Entities.World.s_AllWorlds)
                if (w.IsCreated && w.GetExistingSystemManaged<StudioManagerSystem>()?.StudioManager is { } manager) _studio = manager.StudioSystem;
            return _studio;
        }
    }

    private static FMOD.Studio.System _studio;
    internal static IntPtr Core => Studio.handle != IntPtr.Zero && Studio.getCoreSystem(out var core) == FMOD.RESULT.OK ? core.handle : IntPtr.Zero;

    /// The game's own sounds, all of them, this loud; the player's settings are other switches and stay as they are.
    internal static bool World(float level) => Studio.handle != IntPtr.Zero && Studio.getBus("bus:/", out var bus) == FMOD.RESULT.OK && bus.setVolume(level) == FMOD.RESULT.OK;

    /// Development: the game's music heard or not.
    internal static string Tune(bool on)
    {
        if (Studio.handle == IntPtr.Zero || Studio.getBus("bus:/Master_VCA_Surround_Mix/Music_SC_VCA", out var bus) != FMOD.RESULT.OK) return "no such bus";
        return bus.setMute(!on).ToString();
    }

    /// Development: every bus of the game and how loud it stands.
    internal static string Buses()
    {
        if (Studio.handle == IntPtr.Zero) return "no engine";
        var said = new List<string>();
        Studio.getBankList(out var banks);
        foreach (var bank in banks)
        {
            if (bank.getBusList(out var buses) != FMOD.RESULT.OK) continue;
            foreach (var bus in buses) { bus.getPath(out var path); bus.getVolume(out var v); bus.getMute(out var m); bus.getPaused(out var p); said.Add(FormattableString.Invariant($"{path}={v:F2}{(m ? " muted" : "")}{(p ? " paused" : "")}")); }
        }
        return string.Join(", ", said.Distinct());
    }

    /// Reading the clips takes more than a second. It is done while the world loads, not at his first step.
    internal static void Warm() { if (!Ready) Open(); }

    private static bool Open()
    {
        if (Ready) return true;
        if (Time.time < _nextLook) return false;
        _nextLook = Time.time + 2f;
        var system = Core;
        if (system == IntPtr.Zero || !Directory.Exists(Folder)) return false;
        var began = Measure.Now;
        _all = Fmod.Group(system, "dhampir");
        _voices = Fmod.Group(system, "dhampir voices");
        _foley = Fmod.Group(system, "dhampir foley");
        Fmod.FMOD_ChannelGroup_AddGroup(_all, _voices, 1, out _);
        Fmod.FMOD_ChannelGroup_AddGroup(_all, _foley, 1, out _);
        _air = Fmod.Effect(system, _all, Fmod.LowPass, Fmod.Tail);
        _room = Fmod.Effect(system, _all, Fmod.Reverb, Fmod.Head);
        foreach (var f in Directory.GetFiles(Folder, "*.wav"))
        {
            var name = Path.GetFileNameWithoutExtension(f);
            var clip = Read(File.ReadAllBytes(f));
            var read = Measure.Now;
            clip.Handle = Fmod.Sound(system, f, Fmod.Spatial | Fmod.Tapered | Fmod.Sample | (name == "cape" ? Fmod.Loop : 0));
            Measure.Hitch("sound " + name, read);
            if (clip.Handle != IntPtr.Zero) Clips[name] = clip;
        }
        _system = system;
        Fmod.FMOD_System_GetVersion(system, out var version);
        Plugin.Logger.LogInfo($"DHAMPIR sound: {Clips.Count} clips in {(Measure.Now - began) * 1000.0 / System.Diagnostics.Stopwatch.Frequency:F0} ms, engine {version:x}");
        return true;
    }

    /// Length and loudness of a 16-bit mono clip.
    private static Clip Read(byte[] wav)
    {
        int rate = BitConverter.ToInt32(wav, 24), at = 12;
        while (BitConverter.ToInt32(wav, at) != 0x61746164) at += 8 + BitConverter.ToInt32(wav, at + 4); // "data"
        int samples = Math.Min(BitConverter.ToInt32(wav, at + 4), wav.Length - at - 8) / 2, step = rate / 50;
        var loud = new float[samples / step + 1];
        for (var i = 0; i < samples; i++)
        {
            var x = BitConverter.ToInt16(wav, at + 8 + i * 2) / 32768f;
            loud[i / step] += x * x / step;
        }
        for (var i = 0; i < loud.Length; i++) loud[i] = Mathf.Clamp01(Mathf.Sqrt(loud[i]) * 5f);
        return new Clip { Length = (float)samples / rate, Loud = loud, Word = Word(loud) };
    }

    /// When the word itself comes, in seconds, if the clip opens with a murmur of up to half a second and then a silence; otherwise 0.
    private static float Word(float[] loud)
    {
        float top = 0f;
        foreach (var x in loud) top = Mathf.Max(top, x);
        var last = -1;
        for (var i = 0; i < loud.Length; i++)
        {
            if (loud[i] < top * 0.12f) continue;
            if (last >= 0 && i - last > 25) return i / 50f;
            if (i > 25) return 0f;
            last = i;
        }
        return 0f;
    }

    internal static Clip Find(string name) => Open() && Clips.TryGetValue(name, out var c) ? c : null;

    /// For a film: a folder whose recordings are heard instead of the installed ones, line by line.
    internal static string Takes;

    /// A spoken line. It is read when it is first needed: the packs of several languages would fill the memory for nothing.
    internal static Clip Voice(string language, string line)
    {
        if (!Open()) return null;
        var take = Takes == null ? null : Path.Combine(Takes, line + ".wav");
        if (take != null && !File.Exists(take)) take = null;
        var name = (take ?? language) + "/" + line;
        if (Clips.TryGetValue(name, out var c)) return c;
        var began = Measure.Now;
        var f = take ?? Path.Combine(Tongue.Folder, "voice", language, line + ".wav");
        if (!File.Exists(f)) return null;
        c = Read(File.ReadAllBytes(f));
        c.Handle = Fmod.Sound(_system, f, Fmod.Spatial | Fmod.Tapered | Fmod.Sample);
        Measure.Hitch("line " + line, began);
        return Clips[name] = c.Handle == IntPtr.Zero ? null : c;
    }

    /// near: up to here it is at full strength. far: here it is gone.
    internal static IntPtr Play(string name, Vector3 at, float volume, float near, float far, float pitch = 1f, bool voice = false)
    {
        if (Attend) Score.Add(FormattableString.Invariant($"{Time.time - _scoreFrom:F2} own {name} at {volume:F2}"));
        return Play(Find(name), at, volume, near, far, pitch, voice);
    }

    internal static IntPtr Play(Clip clip, Vector3 at, float volume, float near, float far, float pitch = 1f, bool voice = false)
    {
        if (clip == null) return IntPtr.Zero;
        Fmod.FMOD_System_PlaySound(_system, clip.Handle, voice ? _voices : _foley, 1, out var channel);
        Fmod.FMOD_Channel_Set3DMinMaxDistance(channel, near, far);
        Move(channel, at);
        Fmod.FMOD_Channel_SetVolume(channel, volume);
        Fmod.FMOD_Channel_SetPitch(channel, pitch);
        Fmod.FMOD_Channel_SetPaused(channel, 0);
        return channel;
    }

    internal static void Move(IntPtr channel, Vector3 at)
    {
        Fmod.Vec p = Fmod.Vec.Of(at), still = default;
        Fmod.FMOD_Channel_Set3DAttributes(channel, ref p, ref still);
    }

    private static Vector3 Ear()
    {
        Fmod.FMOD_System_Get3DListenerAttributes(_system, 0, out var at, out _, out _, out _);
        return at.Unity;
    }

    /// Every frame for the hunter in view: the air between, the walls around, and the cloth.
    internal static void Follow(Puppet him)
    {
        if (!Open()) return;
        var at = him.Root.transform.position;
        Distance = Vector3.Distance(Ear(), at);
        Fmod.FMOD_ChannelGroup_SetVolume(_voices, Slider(FmodHelper.VoiceOverGuid));
        Fmod.FMOD_ChannelGroup_SetVolume(_foley, Slider(FmodHelper.SoundEffectsGuid));
        Fmod.FMOD_ChannelGroup_SetVolume(_all, Mute ? 0f : Slider(FmodHelper.MasterVcaGuid));
        var away = Mathf.Clamp01((Distance - 12f) / 40f);
        _stone = Mathf.MoveTowards(_stone, Stone || Walls ? 1f : 0f, Time.deltaTime);
        Fmod.FMOD_DSP_SetParameterFloat(_air, 0, 16000f * Mathf.Exp(-2.1f * away));
        void Room(int what, float open, float stone) => Fmod.FMOD_DSP_SetParameterFloat(_room, what, Mathf.Lerp(open, stone, _stone));
        Room(0, 750f, 2600f);                                  // how long it rings, in milliseconds
        Room(1, 12f, Mathf.Clamp(Echo / 343f * 1000f, 12f, 280f)); // when the walls first answer
        Room(4, 35f, 62f);                                     // how much of that is high notes
        Room(9, 3200f, 5200f);
        Room(11, Mathf.Lerp(-20f, -11f, away), Mathf.Lerp(-7f, -3f, away));
        Room(12, 0f, 0f);
        var flow = Mathf.Clamp01((him.CapeSpeed - 0.9f) / 6f);
        if (_capeChannel == IntPtr.Zero) _capeChannel = Play("cape", at, 0f, 5f, 38f);
        Move(_capeChannel, at + Vector3.up);
        Fmod.FMOD_Channel_SetVolume(_capeChannel, Cloth(0.9f * Mathf.Pow(flow, 1.2f)) + 0.3f * flow * _gust);
        if (Attend && Time.time > _nextNote) { _nextNote = Time.time + 1f; Score.Add(FormattableString.Invariant($"{Time.time - _scoreFrom:F2} own cape flow {flow:F2}")); }
        _gust = Mathf.MoveTowards(_gust, 0f, Time.deltaTime / 0.5f);
        Fmod.FMOD_Channel_SetPitch(_capeChannel, 0.8f + 0.5f * flow);
    }

    /// On the road the cloth is heard as it moves. In a fight it never rests, and a rustle without a pause is noise that
    /// fills the silence between two blows: above a murmur it hardly grows any more.
    private static float Cloth(float v) => v < 0.1f ? v : 0.1f + 0.09f * (1f - Mathf.Exp((0.1f - v) / 0.25f));

    private static float _gust;

    /// The one moment that belongs to the cape: he leaves the ground, or comes down.
    internal static void Gust() => _gust = 1f;

    /// The player's own volume setting, as the game applies it.
    private static float Slider(FMOD.GUID id)
    {
        if (Studio.getVCAByID(id, out var vca) != FMOD.RESULT.OK) return 1f;
        return vca.getVolume(out var set, out var final) == FMOD.RESULT.OK ? Mathf.Min(set, final) : 1f;
    }

    internal static void Quiet()
    {
        if (_capeChannel != IntPtr.Zero) Fmod.FMOD_Channel_Stop(_capeChannel);
        _capeChannel = IntPtr.Zero;
        Stone = false;
        Distance = 99f;
    }

    internal static void Clear()
    {
        if (!Ready) return;
        Recorder.Deafen();
        Fmod.FMOD_ChannelGroup_Stop(_all);
        foreach (var c in Clips.Values) Fmod.FMOD_Sound_Release(c.Handle);
        Clips.Clear();
        foreach (var d in new[] { _air, _room }) { Fmod.FMOD_ChannelGroup_RemoveDSP(_all, d); Fmod.FMOD_DSP_Release(d); }
        foreach (var g in new[] { _voices, _foley, _all }) Fmod.FMOD_ChannelGroup_Release(g);
        _system = _capeChannel = IntPtr.Zero;
    }

    private static int _hushed, _leaked;

    /// The game shouts for him with the voice of the unit he was built on. He does not shout: whatever voice line
    /// it hangs on him is stopped in the frame it is made, before the engine has mixed any of it.
    internal static void Hush(Unity.Entities.EntityManager em, Unity.Entities.Entity him)
    {
        if (!em.HasComponent<CurrentVoiceLine>(him)) return;
        var line = em.GetComponentData<CurrentVoiceLine>(him).VoiceLineEntity;
        if (!em.Exists(line) || !em.HasComponent<StudioEventInstance>(line)) return;
        var instance = em.GetComponentData<StudioEventInstance>(line).Master.Instance;
        if (instance.handle == IntPtr.Zero || instance.getPlaybackState(out var state) != FMOD.RESULT.OK || state is FMOD.Studio.PLAYBACK_STATE.STOPPED or FMOD.Studio.PLAYBACK_STATE.STOPPING) return;
        if (instance.getTimelinePosition(out var played) == FMOD.RESULT.OK) _leaked = Math.Max(_leaked, played);
        if (instance.stop(FMOD.Studio.STOP_MODE.IMMEDIATE) == FMOD.RESULT.OK) _hushed++;
    }

    private static readonly Dictionary<string, int> Events = new();
    private static readonly HashSet<IntPtr> Counted = new();
    private static readonly List<string> Score = new(); // every sound that began, with its second since "score again" and how far from him
    private static float _scoreFrom, _nextNote;

    internal static string ScoreSheet(bool again)
    {
        var s = string.Join("; ", Score);
        if (again) { Score.Clear(); Counted.Clear(); _scoreFrom = Time.time; }
        Attend = true;
        return s.Length == 0 ? "none yet" : s;
    }
    internal static bool Attend; // development

    /// Development: names the game's own sound events within three metres of him.
    internal static void Overhear(Unity.Entities.EntityManager em, Vector3 him)
    {
        if (!Attend) return;
        foreach (var e in DevConsole.All<StudioEventInstance>(em))
        {
            var instance = em.GetComponentData<StudioEventInstance>(e).Master.Instance;
            if (instance.handle == IntPtr.Zero || Counted.Contains(instance.handle) || instance.get3DAttributes(out var where) != FMOD.RESULT.OK) continue;
            if (Vector3.Distance(new Vector3(where.position.x, where.position.y, where.position.z), him) is var off && off > 25f) continue;
            Counted.Add(instance.handle);
            if (instance.getDescription(out var what) != FMOD.RESULT.OK || what.getPath(out var path) != FMOD.RESULT.OK) path = "unnamed";
            if (path.StartsWith("event:/VO/")) path += instance.getPlaybackState(out var state) == FMOD.RESULT.OK ? $" ({state})" : "";
            if (off <= 3f) Events[path] = Events.GetValueOrDefault(path) + 1;
            Score.Add(FormattableString.Invariant($"{Time.time - _scoreFrom:F2} {off:F1}m {path[(path.LastIndexOf('/') + 1)..]}"));
        }
    }

    internal static string Overheard(bool again)
    {
        var s = string.Join(", ", Events.OrderByDescending(x => x.Value).Select(x => $"{x.Key} x{x.Value}"));
        if (again) { Events.Clear(); Counted.Clear(); }
        Attend = true;
        return $"{_hushed} shouts stopped, the latest after {_leaked} ms; " + (s.Length == 0 ? "none yet" : s);
    }

    internal static string Describe()
    {
        if (!Open()) return $"no sound: studio={Studio.handle:x} core={Core:x} folder={Directory.Exists(Folder)}";
        Fmod.FMOD_System_Get3DListenerAttributes(_system, 0, out var at, out _, out var forward, out _);
        Fmod.FMOD_Channel_GetAudibility(_capeChannel, out var cape);
        string Shown(IntPtr dsp, params int[] which) => string.Join(" ", which.Select(i => Fmod.FMOD_DSP_GetParameterFloat(dsp, i, out var v, IntPtr.Zero, 0) is var r && r == 0 ? $"{v:F0}" : $"error {r}"));
        Fmod.FMOD_DSP_GetActive(_room, out var on);
        var room = $"room on={on} rings={Shown(_room, 0)} ms first={Shown(_room, 1)} ms wet={Shown(_room, 11)} dry={Shown(_room, 12)} dB, air={Shown(_air, 0)} Hz";
        var me = Studio.getVCAByID(FmodHelper.VoiceOverGuid, out _);
        return $"{Clips.Count} clips, ear at {at.Unity} facing {forward.Unity}, he is {Distance:F1} m away, stone={_stone:F1} echo={Echo:F0} m, {room}, cape heard {cape:F3}, sliders master={Slider(FmodHelper.MasterVcaGuid):F2} voice={Slider(FmodHelper.VoiceOverGuid):F2} ({me}) effects={Slider(FmodHelper.SoundEffectsGuid):F2}";
    }
}
