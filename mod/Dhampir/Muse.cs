using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Dhampir;

/// Decides whether something is worth saying, and what. It knows no words, no sounds and no game: a moment has a
/// name, the world is a table of facts, and time is a number. Silence is a full answer, and the usual one.
/// What was said is remembered between evenings, so that a remark stays rare. (sound rules: talk/talks.json)
internal sealed class Muse
{
    internal sealed record Talk(string Id, string On, string[] If, string Tone, double Odds, double Rest, bool Once, bool Sure, string Idea, string[] Lines);
    internal sealed record Moment(double Silence, int Rank, double Again, double Wait);

    internal sealed class Past
    {
        public Dictionary<string, double> Last { get; set; } = new();     // talk -> hour it was last said
        public Dictionary<string, int> Times { get; set; } = new();
        public Dictionary<string, double> Counts { get; set; } = new();   // meetings, losses, wins, bows...
    }

    internal readonly Dictionary<string, Moment> Moments = new();
    internal readonly List<Talk> Talks = new();
    internal Past Memory = new();
    internal double Often = 1;                                             // the player's own wish: 0 never, 1 as written, 2 twice as readily
    internal string Why = "";
    internal readonly List<(double At, string Id, string Tone)> Said = new(); // this evening
    private readonly Dictionary<string, double> _asked = new();
    private readonly Random _dice;
    private double _gap, _breath, _spell, _ends = -9999;
    private int _meeting, _hour, _inMeeting;
    private bool _his;

    internal Muse(string json, int seed = 0)
    {
        _dice = seed == 0 ? new Random() : new Random(seed);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var m = root.GetProperty("manners");
        (_gap, _breath, _meeting, _hour, _spell) = (m.GetProperty("gap").GetDouble(), m.GetProperty("breath").GetDouble(), m.GetProperty("perMeeting").GetInt32(), m.GetProperty("perSpell").GetInt32(), m.GetProperty("spell").GetDouble());
        foreach (var x in root.GetProperty("moments").EnumerateObject())
            Moments[x.Name] = new Moment(x.Value.GetProperty("silence").GetDouble(), x.Value.GetProperty("rank").GetInt32(), x.Value.GetProperty("again").GetDouble(), x.Value.GetProperty("wait").GetDouble());
        foreach (var t in root.GetProperty("talks").EnumerateArray())
        {
            string[] List(string n) => t.TryGetProperty(n, out var a) ? a.EnumerateArray().Select(v => v.GetString()).ToArray() : Array.Empty<string>();
            bool Yes(string n) => t.TryGetProperty(n, out var a) && a.GetBoolean();
            double Number(string n, double or) => t.TryGetProperty(n, out var a) ? a.GetDouble() : or;
            Talks.Add(new Talk(t.GetProperty("id").GetString(), t.GetProperty("on").GetString(), List("if"), t.GetProperty("tone").GetString(), Number("odds", 1), Number("rest", 72), Yes("once"), Yes("sure"), t.TryGetProperty("idea", out var i) ? i.GetString() : null, List("lines")));
        }
    }

    /// now: seconds of this evening. hour: hours on any clock that runs on between evenings.
    internal Talk Choose(string on, Func<string, double> fact, double now, double hour)
    {
        if (!Moments.TryGetValue(on, out var m)) return No($"{on}: unknown moment");
        if (_asked.TryGetValue(on, out var asked) && now - asked < m.Again) return No($"{on}: asked {now - asked:F0}s ago");
        if (Often <= 0) return No("asked to be silent");
        var since = now - _ends;
        if (since < (m.Rank >= 2 ? _breath : _gap / Often)) return No($"{on}: spoke {since:F0}s ago");
        var lately = Said.Count(s => now - s.At < _spell);
        if (m.Rank < 3 && lately >= _hour * Often) return No($"{on}: has said enough this while");
        if (m.Rank < 2 && _inMeeting >= _meeting * Often) return No($"{on}: has said enough to this one");
        _asked[on] = now;
        var free = Talks.Where(t => t.On == on && Fits(t, fact) && Rested(t, hour)).ToList();
        if (free.Count == 0) return No($"{on}: nothing new to say"); // a stale remark is worse than none
        var just = Said.Count(s => now - s.At < 600);
        var speak = (1 - m.Silence) * Math.Pow(m.Rank < 3 ? 0.55 : 0.8, just) * Math.Min(1.6, Often);
        if (free.FirstOrDefault(t => t.Sure) is { } sure) { Why = $"{on}: {sure.Id}, sure"; return sure; }
        if (_dice.NextDouble() > speak) return No($"{on}: lets it pass");
        var weights = free.Select(t => t.Odds * (1 + 1.5 * t.If.Length) * Mood(t.Tone) * (_his && t.Lines.Any(l => l[0] == 'D') ? 0.35 : 1) / (1 + 2 * Memory.Times.GetValueOrDefault(t.Id))).ToList();
        var pick = _dice.NextDouble() * weights.Sum();
        var i = 0;
        while (i < free.Count - 1 && (pick -= weights[i]) > 0) i++;
        if (free[i].Tone == "wry" && m.Rank < 3 && Said.Count > 1 && Said.TakeLast(2).All(t => t.Tone == "wry") && _dice.NextDouble() < 0.75) return No($"{on}: enough jokes for now");
        Why = $"{on}: {free[i].Id} of {free.Count}";
        return free[i];
    }

    /// Each time a remark has been made it stays away longer: three days, a week, three weeks, two months.
    /// Talks that turn on the same idea wait for each other.
    private bool Rested(Talk t, double hour) => (t.Idea == null || Talks.All(o => o.Idea != t.Idea || hour - Memory.Last.GetValueOrDefault(o.Id, -1e9) >= t.Rest)) && (!Memory.Times.TryGetValue(t.Id, out var n) || !t.Once && hour - Memory.Last[t.Id] >= t.Rest * Math.Pow(2.6, n - 1));

    /// The remark was made; it took this long.
    internal void Spoke(Talk t, double now, double seconds, double hour)
    {
        _ends = now + seconds;
        _his = t.Lines.Any(l => l[0] == 'D'); // he has just said something: that will do for a while
        if (Moments[t.On].Rank < 3) _inMeeting++;
        Said.Add((now, t.Id, t.Tone));
        Memory.Last[t.Id] = hour;
        Memory.Times[t.Id] = Memory.Times.GetValueOrDefault(t.Id) + 1;
    }

    internal void Meeting() => _inMeeting = 0;
    /// The clock starts again; what was said on other evenings is still remembered.
    internal void Evening() { Said.Clear(); _asked.Clear(); _ends = -9999; _inMeeting = 0; }
    internal void Forget() { Memory = new Past(); Evening(); }

    /// Nobody jokes all evening: after two dry remarks a third is unlikely, and gravity is not repeated either.
    private double Mood(string tone)
    {
        var last = Said.TakeLast(3).Select(s => s.Tone).ToArray();
        if (last.Length == 0) return 1;
        var run = last.Reverse().TakeWhile(t => t == tone).Count();
        return run switch { 0 => 1.6, 1 => tone == "wry" ? 0.7 : 0.35, _ => 0.12 };
    }

    private Talk No(string why) { Why = why; return null; }

    internal static bool Fits(Talk t, Func<string, double> fact) => t.If.All(c => Holds(c, fact));

    /// "level<45", "losses>=3", "simon", "!home"
    private static bool Holds(string c, Func<string, double> fact)
    {
        foreach (var op in new[] { ">=", "<=", "<", ">", "=" })
        {
            var i = c.IndexOf(op, StringComparison.Ordinal);
            if (i <= 0) continue;
            var (a, b) = (fact(c[..i]), double.Parse(c[(i + op.Length)..], System.Globalization.CultureInfo.InvariantCulture));
            return op switch { ">=" => a >= b, "<=" => a <= b, "<" => a < b, ">" => a > b, _ => Math.Abs(a - b) < 0.5 };
        }
        return c[0] == '!' ? fact(c[1..]) == 0 : fact(c) != 0;
    }

    internal void Load(string file) { try { if (File.Exists(file)) Memory = JsonSerializer.Deserialize<Past>(File.ReadAllText(file)) ?? new Past(); } catch (JsonException) { Memory = new Past(); } }
    internal void Save(string file) => File.WriteAllText(file, JsonSerializer.Serialize(Memory));
}
