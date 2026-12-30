using ProjectM.Audio;
using UnityEngine;

namespace Dhampir;

/// Other bosses are announced by their music. He is announced by its end: as he comes near, the score fades out,
/// and the wind, the insects and the steps stay. Its own volume is turned down, never the player's settings; the
/// game itself puts back the switch that would stop the music.
internal static class Silence
{
    internal const float Within = 30f;    // a little beyond the edge of the screen: it is quiet before he is seen
    private static float _near = -999f, _level = 1f;

    internal static void Near() => _near = Time.time;

    private static float _held, _breath = 1f;

    /// Before he says one of his few words the wind and the insects stop too.
    internal static void Hold(float seconds) => _held = Time.time + seconds;

    internal static void Tick()
    {
        var air = Time.time < _held ? 0.12f : 1f;
        if (_breath != air || air < 1f) Breathe(Mathf.MoveTowards(_breath, air, Time.deltaTime / (air < 1f ? 0.5f : 2.5f)));
        var to = Time.time - _near < 2f ? 0f : 1f;
        if (_level != to) Set(Mathf.MoveTowards(_level, to, Time.deltaTime / (to == 0f ? 2.5f : 6f)));
        else if (to == 0f) Set(0f); // the game may start another piece meanwhile
    }

    internal static void Set(float level)
    {
        _level = level;
        MusicAmbienceSystem.MusicInstance?._EventInstance.setVolume(level * level);
    }

    private static float _world = 1f;

    /// Every sound of the game, not only its score: for the few seconds in which there is none. His own sounds are not part of it.
    internal static void World(float level)
    {
        if (Mathf.Abs(level - _world) < 0.01f && (level < 1f || _world == 1f)) return;
        if (!Sound.World(level)) return;
        _world = level;
    }

    private static void Breathe(float level)
    {
        _breath = level;
        MusicAmbienceSystem.AmbienceInstance?._EventInstance.setVolume(level);
    }

    internal static void Clear()
    {
        Set(1f);
        Breathe(1f);
        World(1f);
    }

    internal static string Describe()
    {
        if (MusicAmbienceSystem.MusicInstance == null) return "no music system";
        string One(MusicAmbienceInstance i) { i._EventInstance.getPlaybackState(out var state); i._EventInstance.getVolume(out var v); return $"{state} volume={v:F2} track={i.GetNewData().Track}"; }
        return $"score: {One(MusicAmbienceSystem.MusicInstance)}; ambience: {One(MusicAmbienceSystem.AmbienceInstance)}";
    }
}
