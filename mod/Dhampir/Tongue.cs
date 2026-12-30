using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using BepInEx;
using BepInEx.Configuration;
using Stunlock.Localization;

namespace Dhampir;

/// A language: a file talk/lang/CODE.json with the words, and a folder talk/voice/CODE with a clip for every line it
/// was dubbed in. Adding one takes no change here. The voice and the words on the screen are chosen apart.
internal sealed class Tongue
{
    internal const string First = "ja"; // the language it was written and played in
    internal string Code, Name, Font;
    internal bool Rtl, Italic;
    internal float Size;
    internal readonly Dictionary<string, string> Names = new(), Lines = new(), Texts = new(); // the speakers, the talks, and everything else the mod shows

    internal static string Folder => Path.Combine(Plugin.Home, "talk");
    private static readonly Dictionary<string, Tongue> All = new();
    private static ConfigFile _config;
    private static ConfigEntry<string> _voice, _text;
    private static ConfigEntry<float> _often;
    private static DateTime _read;
    private static float _next;

    internal static float Often { get { Open(); return _often.Value; } }
    internal static string Describe() { Open(); return $"voice={_voice.Value} words={_text.Value} ({Words()?.Code ?? "off"}) often={_often.Value}; languages: " + string.Join(", ", All.Values.Select(t => $"{t.Code} {t.Lines.Count} lines {Dubbed(t.Code)} clips")); }
    internal static string Choose(string what, string code) { Open(); (what == "voice" ? _voice : _text).Value = code; _config.Save(); _read = Stamp(); Script.Turn(); return Describe(); }

    private static int Dubbed(string code) => Directory.Exists(Path.Combine(Folder, "voice", code)) ? Directory.GetFiles(Path.Combine(Folder, "voice", code), "*.wav").Length : 0;
    private static DateTime Stamp() => File.Exists(_config.ConfigFilePath) ? File.GetLastWriteTimeUtc(_config.ConfigFilePath) : default;

    private static void Open()
    {
        if (_config == null)
        {
            _config = new ConfigFile(Path.Combine(Paths.ConfigPath, Plugin.Id + ".cfg"), true);
            _voice = _config.Bind("Talk", "Voice", First, "Language they speak: a folder of talk/voice. A line that has no voice there is spoken in ja.");
            _text = _config.Bind("Talk", "Subtitles", "auto", "Language of the words on the screen: ar, en or ja; 'auto' follows the game, and Windows where that is in Arabic; 'off' shows none. Also in the game: Options, General, at the end.");
            _often = _config.Bind("Talk", "HowOften", 1f, "How readily the Left Hand comments. 0 is never, 1 is as it was written, 2 is about twice as readily.");
            _read = Stamp();
            foreach (var f in Directory.Exists(Path.Combine(Folder, "lang")) ? Directory.GetFiles(Path.Combine(Folder, "lang"), "*.json") : Array.Empty<string>())
                try { Read(f); } catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException) { Plugin.Logger.LogWarning($"DHAMPIR language {Path.GetFileName(f)} cannot be read: {e.Message}"); }
        }
        if (UnityEngine.Time.time < _next) return;
        _next = UnityEngine.Time.time + 3f;
        if (Stamp() is var s && s != _read) { _read = s; var was = Shown; _config.Reload(); if (Shown != was) Script.Turn(); } // edited while the game runs
    }

    private static void Read(string file)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(file));
        var r = doc.RootElement;
        string Text(string k) => r.TryGetProperty(k, out var v) ? v.GetString() : null;
        bool Yes(string k) => r.TryGetProperty(k, out var v) && v.GetBoolean();
        var t = new Tongue { Code = Path.GetFileNameWithoutExtension(file), Name = Text("name"), Font = Text("font"), Rtl = Yes("rtl"), Italic = Yes("italic"), Size = r.TryGetProperty("size", out var s) ? s.GetSingle() : 34f };
        foreach (var n in r.GetProperty("names").EnumerateObject()) t.Names[n.Name] = n.Value.GetString();
        if (r.TryGetProperty("texts", out var texts)) foreach (var x in texts.EnumerateObject()) t.Texts[x.Name] = x.Value.GetString();
        foreach (var l in r.GetProperty("lines").EnumerateObject()) t.Lines[l.Name] = l.Value.GetProperty("text").GetString();
        All[t.Code] = t;
    }

    private static Tongue Words()
    {
        var want = _text.Value.Trim().ToLowerInvariant();
        return want is "off" or "" ? null : Of(want);
    }

    private static Tongue Of(string want)
    {
        if (want == "auto") want = Localization.CurrentLanguage == "Japanese" ? "ja" : UnityEngine.Application.systemLanguage == UnityEngine.SystemLanguage.Arabic ? "ar" : "en"; // the game has no Arabic to follow
        return All.GetValueOrDefault(want) ?? All.GetValueOrDefault("en") ?? All.GetValueOrDefault(First);
    }

    /// What the mod itself is written in, also while no talk is shown.
    internal static Tongue Shown { get { Open(); return Words() ?? Of("auto"); } }

    /// One of the mod's own texts: in the chosen language, else in English, else in the first; never nothing.
    internal static string Text(string key)
    {
        foreach (var t in new[] { Shown, All.GetValueOrDefault("en"), All.GetValueOrDefault(First) }) if (t != null && t.Texts.TryGetValue(key, out var s) && s.Length > 0) return s;
        return key;
    }

    /// For the options: what can be chosen, and what is.
    internal static string[] Choices { get { Open(); return new[] { "auto" }.Concat(new[] { "ar", "en", "ja" }.Where(All.ContainsKey)).Concat(All.Keys.Except(new[] { "ar", "en", "ja" }).OrderBy(c => c)).Append("off").ToArray(); } }
    internal static string Choice { get { Open(); var c = _text.Value.Trim().ToLowerInvariant(); return c == "" ? "off" : c; } }
    internal static string Called(string code) => code is "auto" or "off" ? Text(code) : All[code].Name;

    /// Whole talks only: two languages are never mixed inside one. The chosen one, or the language it was written in.
    internal static string VoiceFor(IEnumerable<string> keys)
    {
        Open();
        var all = keys.ToArray();
        foreach (var code in new[] { _voice.Value.Trim().ToLowerInvariant(), First })
            if (all.All(k => File.Exists(Path.Combine(Folder, "voice", code, k + ".wav")))) return code;
        return null; // it is only read
    }

    /// The same for the words: the chosen language, else English, else the language it was written in.
    internal static Tongue TextFor(IEnumerable<string> keys)
    {
        Open();
        var first = Words();
        if (first == null) return null;
        var all = keys.ToArray();
        return new[] { first, All.GetValueOrDefault("en"), All.GetValueOrDefault(First) }.FirstOrDefault(t => t != null && all.All(t.Lines.ContainsKey)) ?? first;
    }
}
