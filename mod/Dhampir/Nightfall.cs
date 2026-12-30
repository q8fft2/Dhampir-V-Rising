using System;
using System.Linq;
using ProjectM;
using Unity.Entities;
using UnityEngine;

namespace Dhampir;

/// What every screen shows of the night that holds its breath (the server's half is Night.cs). It reads the marks he
/// carries and where he is, nothing else, so that whoever comes upon it late sees what is left of it.
///
/// The means are few and drawn: the picture sinks into blue, white lines, black scars, two red eyes. What is told is told
/// by taking away: lamps, wind, at last every sound; the first thing heard again is the cut, half a second late.
internal static class Nightfall
{
    private const float Far = 46f, Full = 30f; // metres from him: beyond it nothing of this is seen; within it all of it
    private static float _breath = -99f, _hair = -99f, _passed = -99f, _price = -99f, _health, _share, _heard = -99f;
    private static bool _hadBreath, _hadHair, _hadPrice, _struck, _late, _hushed, _risen, _warned;
    private static int _hairs, _cut, _gulps;
    private static Vector3 _from, _middle, _way;
    private static Threads.Flock _dust, _sparks;
    private static readonly Threads.Strip[] Held = new Threads.Strip[3];
    private static readonly float[] Gone = new float[3];
    private static Threads.Strip _line, _white, _black, _eyes, _eyes2;
    private static readonly System.Collections.Generic.List<(Threads.Strip s, float born, Vector3[] at)> Scars = new();
    private static readonly Vector3[] Ground = new Vector3[Joints];
    private const int Joints = 40;

    private const float Breathing = Night.Wound + Night.Draws + Night.Hush;
    private static float T => Time.time;
    private static float Lies => Night.Trace + Night.Stands[Mathf.Clamp(_hairs - 1, 0, 2)];

    /// The hand is up, the lines are being laid, or he kneels.
    internal static bool On => T - _breath < Breathing + 0.4f || T - _hair < 3.2f || T - _price < Night.Kneels;
    private static bool Hidden => _hadHair && T - _hair < Lies + 0.4f && !_struck;
    internal static bool Kneeling => T - _price < Night.Kneels && _price > _breath && !Leap.Airborne;
    internal static float Since => T - _breath;
    internal static bool Aloft => T - _hair < 3.2f && _hair > _breath && !_struck;
    internal static bool Unseen => Hidden; // development: a sparring partner knows no more than an eye
    internal static bool Grand => _hairs > 0 && T - _hair < 4f; // the fall that follows is the last of it

    /// Before anything else is made of his movement. True while this decides where he is seen.
    internal static bool Watch(EntityManager em, Entity him, Puppet p, Transform host, float health)
    {
        bool breath = false, hair = false, price = false;
        if (em.HasBuffer<BuffBuffer>(him))
        {
            var marks = em.GetBuffer<BuffBuffer>(him);
            for (var i = 0; i < marks.Length; i++)
            {
                var g = marks[i].PrefabGuid;
                breath |= g == Night.Breath;
                hair |= g == Night.Hair;
                price |= g == Night.Price;
            }
        }
        var root = p.Root.transform;
        if (breath && !_hadBreath)
        {
            End();
            (_breath, _health, _hairs, _cut, _gulps, _hushed, _risen, _share) = (T, health, 0, 0, 0, false, false, 0f);
            Dialogue.Stop();
        }
        if (hair && !_hadHair)
        {
            (_hair, _from, _struck, _late, _warned) = (T, root.position, false, false, false);
            _hairs = Mathf.Min(_hairs + 1, 3);
        }
        if (price && !_hadPrice) _price = T;
        (_hadBreath, _hadHair, _hadPrice) = (breath, hair, price);
        if (!On) { if (_dust != null || Scars.Count > 0 || _line != null) Fade(); return false; }
        LeftHand.Mute = T - _price > 2f && _price > _breath ? false : true;
        _share = 1f - Mathf.SmoothStep(0f, 1f, (Vector3.Distance(Presence.At, _hair > _breath ? _middle : root.position) - Full) / (Far - Full));
        if (T - _hair < 3.2f && _hair > _breath)
        {
            var since = T - _hair;
            var way = host.forward;
            way.y = 0f;
            if (hair && since < Night.Trace + 0.12f && since > 0.05f || _way == default) (_way, _middle) = (way.normalized, host.position + way.normalized * Night.Half); // where he is put is where it begins
            if (!_warned && since >= Night.Trace) { _warned = true; Sparring.Warn(_middle, _way, Lies - since); }
            if (!_struck && (since >= Lies || !hair && since > 0.5f)) Pass(p);
            return !_struck || T - _passed < Night.After + 0.4f && !Leap.Airborne;
        }
        return false;
    }

    /// The hair becomes a cut. No sound: that comes later.
    private static void Pass(Puppet p)
    {
        _struck = true;
        _passed = T;
        Dark.Frame = _share;
        _white ??= Threads.Make(Joints, Color.white);
        _black ??= Threads.Make(Joints, Color.black);
        var scar = Threads.Make(Joints, Color.black);
        Scars.Add((scar, T, (Vector3[])Ground.Clone()));
        var bends = Enumerable.Range(0, Joints).Select(i => 0.05f + 0.10f * Mathf.PerlinNoise(i * 0.7f, _hairs * 3.1f)).ToArray();
        scar.Lay(i => (Ground[i] + Vector3.up * 0.03f, bends[i] * Taper(i)), Vector3.Cross(Vector3.up, _way));
        Sparring.Passed();
    }

    private static float Taper(int i) => Mathf.Pow(Mathf.Sin(Mathf.PI * (i + 0.5f) / Joints), 0.45f);

    /// Where he is seen, and in which pose. False: somebody else's business.
    internal static bool Pose(Puppet p, Vector3 at, Quaternion facing)
    {
        var root = p.Root.transform;
        p.Reach = p.Bow = p.Pull = p.Upright = 0f;
        p.Cloth = null;
        if (T - _price < Night.Kneels && _price > _breath && !Leap.Airborne)
        {
            var k = T - _price;
            if (_knelt != _price) (_knelt, _knee, _kneeTurn) = (_price, at, facing);
            root.SetPositionAndRotation(_knee, _kneeTurn); // on his knees he is where he came down, whatever a late message of the server says
            p.Drawn = 1f;
            p.Bearing = new Bearing(0.1f);
            if (p.Play("1H_FlipDownStab_Exec", false, 0.12f)) p.Seek(0.8f);
            p.Upright = Smooth(k / 0.35f) * Smooth((Night.Kneels - k) / 0.5f);
            p.Bow = 10f + 24f * Smooth(k / 1.4f) * Smooth((Night.Kneels - k) / 1.3f);
            return true;
        }
        if (T - _hair < 3.2f && _hair > _breath)
        {
            if (Leap.Airborne) return false;
            var since = T - _hair;
            p.Drawn = 1f;
            if (!_struck)
            {
                const float rise = 0.24f;
                if (since < rise)
                {
                    var k = since / rise;
                    root.SetPositionAndRotation(_from + Vector3.up * (15f * k * k), root.rotation);
                    p.Bearing = new Bearing(0f);
                    p.Lift = 0.9f;
                    if (p.Play("Leap01_Travel", false, 0.05f)) p.Seek(k);
                    Afterimage.Leave(p, true);
                }
                else root.position = _middle + Vector3.up * 60f;
                return true;
            }
            var stood = T - _passed;
            if (stood > Night.After + 0.4f) return false;
            var end = _middle + _way * Night.Half;
            var there = new Vector2(at.x - end.x, at.z - end.z).sqrMagnitude < 9f; // until the server's word has come he is still seen at the other end
            root.SetPositionAndRotation(there ? at : Threads.Ground(end), Quaternion.LookRotation(_way)); // his back is to them; the ground there is not the ground they stand on
            p.Bearing = new Bearing(0.1f);
            p.Lift = 1.4f * Mathf.Exp(-stood * 3f);
            if (p.Play("2H_DashStrike_Post", false, 0.01f)) p.Seek(0.02f + 0.10f * stood);
            return true;
        }
        var t = T - _breath;
        if (t > Breathing + 0.4f) return false;
        // He stands. First the brim comes down and the cape closes; the hand comes out of it and is not lowered until there is nothing left.
        var up = Smooth((t - Night.Wound * 0.75f) / 0.9f) * (1f - Smooth((t - Night.Wound - Night.Draws) / 0.5f));
        p.Drawn = 1f;
        p.Walk(root.position - p.Lag, facing.eulerAngles.y, 0f, Mathf.Max(Time.deltaTime, 0.0001f));
        p.Reach = up;
        p.Cloth = Mathf.Lerp(-1f, 0.55f, up);
        p.Lift = 0.25f * up;
        p.Pull = up * Mathf.Lerp(12f, 36f, (t - Night.Wound) / Night.Draws) * Mathf.Clamp01((Night.Wound + Night.Draws - t) / 0.15f); // and at once everything hangs still
        p.Bow = 24f * Smooth(t / 0.9f) * (1f - Smooth((t - Breathing + 0.95f) / 0.5f)) - 30f * Smooth((t - Breathing + 0.95f) / 0.5f); // and at the very end he lifts his face
        return true;
    }

    private static float _knelt = -99f;
    private static Vector3 _knee;
    private static Quaternion _kneeTurn;

    private static float Smooth(float k) { k = Mathf.Clamp01(k); return k * k * (3f - 2f * k); }

    /// After he has been posed for this frame: the dark, the sounds, the lines.
    internal static void Show(Puppet p, float health)
    {
        if (!On && Dark.Level <= 0f) return;
        var t = T - _breath;
        var breathing = t < Breathing + 0.4f && _hair < _breath && _breath > 0f;
        var pays = _price > _breath && _price > 0f;
        float dark, world;
        if (pays) { var k = (T - _price) / Mathf.Min(Night.Kneels, 4.5f); dark = 0.62f * (1f - Smooth(k * 1.05f)); world = Smooth(k * 1.4f - 0.1f); }
        else if (breathing) { dark = t < Night.Wound ? 0.32f * Smooth(t / Night.Wound) : Mathf.Lerp(0.32f, 0.82f, (t - Night.Wound) / Night.Draws) + 0.18f * Smooth((t - Night.Wound - Night.Draws) / 0.3f); world = Mathf.Lerp(1f, 0.16f, t / (Night.Wound + Night.Draws)) * (t < Night.Wound + Night.Draws ? 1f : 0f); }
        else if (On) { dark = 0.92f; world = T - _heard < 0.4f ? 0.5f : 0f; }
        else (dark, world) = (0f, 1f);
        Dark.Set(dark * _share);
        Silence.World(Mathf.Lerp(1f, world, _share));
        if (!On) return;
        if (!pays || T - _price < 1f) Silence.Hold(0.4f); // while he kneels the wind and the insects come back
        var hand = p.Fingers;
        if (breathing) Breathe(p, hand, t, health);
        else if (_dust != null || Held[0] != null) Put(false);
        Line(p);
        Eyes(p, breathing ? Smooth((t - Breathing + 0.9f) / 0.25f) : pays ? 1f - Smooth((T - _price) / 1.6f) : _struck && T - _passed < Night.After ? 1f : 0f);
        if (pays)
        {
            Dark.Drink(1f - Mathf.Clamp01((T - _price - 0.8f) / 2.6f), null);
            if (!_late && T - _price > 0.5f) { _late = true; Sound.Play("exhale", p.Root.transform.position + Vector3.up, 0.8f, 12f, 70f); }
        }
        Sparkle();
    }

    // ---- the breath

    private static void Breathe(Puppet p, Vector3 hand, float t, float health)
    {
        var draw = (t - Night.Wound) / Night.Draws;
        if (_dust == null)
        {
            _dust = new Threads.Flock(220, new Color(0.62f, 0.78f, 1f));
            for (var i = 0; i < 3; i++) { Held[i] = Threads.Make(14, Color.white); Gone[i] = -1f; }
            Dark.Gather(p.Root.transform.position, 34f);
        }
        if (draw > 0f && !_risen) { _risen = true; Sound.Play("breath", hand, 0.85f, 14f, 60f); }
        if (draw >= 1f && !_hushed) { _hushed = true; }
        Dark.Drink(Mathf.Clamp01(draw * 1.1f), lamp => { _gulps++; _dust.Send(lamp, 0.7f); if (_gulps < 7) Sound.Play("gulp", lamp, 0.7f, 8f, 45f, 1.15f - 0.05f * _gulps); });
        _dust.Drift(hand, Mathf.Clamp01(draw * 3f) * (draw < 1f ? 1f : 0f), 13f, 1f + 1.6f * Mathf.Clamp01(draw), p.Root.transform.position.y);
        // Three threads run out of his fingers into the dark. Whoever cuts at him cuts them.
        var left = Night.Left(_health, health);
        var ahead = p.Root.transform.forward;
        for (var i = 0; i < 3; i++)
        {
            var s = Held[i];
            if (s == null) continue;
            if (i >= left && Gone[i] < 0f && draw < 1f) { Gone[i] = T; Sound.Play("snap", hand, 0.9f, 8f, 40f, 1f + 0.06f * i); }
            var off = Gone[i] < 0f ? 0f : T - Gone[i];
            var grown = Smooth((t - Night.Wound - 0.35f * i) / 1.1f);
            var out_ = Quaternion.AngleAxis((i - 1) * 27f, Vector3.up) * ahead;
            var end = hand + out_ * (6.5f * grown);
            end.y = Mathf.Lerp(hand.y, p.Root.transform.position.y + 0.08f, grown);
            var bright = off > 0f ? Mathf.Clamp01(1f - off / 0.45f) : draw < 1f ? 1f : 1f - Smooth((t - Night.Wound - Night.Draws) / 0.4f);
            s.Go.SetActive(grown > 0.01f && bright > 0.01f);
            s.Color(Color.white * (0.9f * bright));
            s.Lay(j =>
            {
                var u = j / 13f;
                var at = Vector3.Lerp(hand, end, u) + Vector3.up * (0.012f * Mathf.Sin(u * 9f + T * 41f + i) * Mathf.Sin(Mathf.PI * u)); // taut, and humming
                if (off > 0f) at += Quaternion.AngleAxis(70f * i, out_) * Vector3.up * (off * 2.6f * Mathf.Sin(u * 7f + off * 22f) * u) + Vector3.down * (off * off * 6f * u);
                return (at, 0.028f);
            });
        }
    }

    // ---- the hair, and the cut

    private static void Line(Puppet p)
    {
        var since = T - _hair;
        var lies = !_struck && _hair > _breath && since < 3f && !Leap.Airborne;
        if (lies && since > 0.06f)
        {
            _line ??= Threads.Make(Joints, Color.white);
            _line.Go.SetActive(true);
            for (var i = 0; i < Joints; i++) Ground[i] = Lay(i / (Joints - 1f) * 2f - 1f);
            var grown = Smooth(since / Night.Trace);
            var still = since > Night.Trace;
            var soon = Mathf.Clamp01((since - Lies + 0.22f) / 0.22f); // it draws tight and burns just before
            _line.Color(Color.white * (still ? 1.5f + 1.5f * soon : 0.6f));
            var tight = still ? 0f : 0.10f * (1f - grown);
            _line.Lay(i =>
            {
                var u = i / (Joints - 1f) * 2f - 1f;
                return (Lay(u * grown) + Vector3.up * (0.16f + tight * Mathf.Sin(u * 14f + T * 40f)), (still ? 0.085f : 0.045f) + 0.05f * soon);
            });
        }
        else if (_line != null && _line.Go.activeSelf) _line.Go.SetActive(false);
        var cut = T - _passed;
        var shown = _struck && cut < 0.24f;
        if (_white != null && _white.Go.activeSelf != shown) { _white.Go.SetActive(shown); _black.Go.SetActive(shown); }
        if (shown)
        {
            var k = cut / 0.24f;
            var wide = cut < 0.05f ? 1f : Mathf.Pow(1f - (cut - 0.05f) / 0.19f, 1.6f);
            var run = Mathf.Clamp01(cut / 0.045f); // from one end to the other within three frames
            _white.Color(Color.white * 2.2f);
            Vector3 At(int i) => Lay(Mathf.Lerp(-1f, -1f + 2f * run, i / (Joints - 1f))) + Vector3.up * 1.15f;
            _white.Lay(i => (At(i), 1.05f * wide * Taper(i)));
            _black.Lay(i => (At(i) - (Threads.Eye() - At(i)).normalized * 0.5f, (1.05f * wide + 0.16f * (1f - k)) * Taper(i)));
        }
        if (_struck && !_late && cut > 0.5f && !(_price > _breath)) // and now it is heard
        {
            (_late, _heard) = (true, T);
            Sound.Play("late", Presence.At + Vector3.up * 0.3f + (_middle - Presence.At) * 0.4f, 1f, 16f, 80f, UnityEngine.Random.Range(0.96f, 1.03f));
            _sparks ??= new Threads.Flock(70, new Color(1f, 0.93f, 0.8f));
            _sparks.Burst(Ground, _way);
        }
        for (var i = Scars.Count - 1; i >= 0; i--)
        {
            var age = T - Scars[i].born;
            if (age < 14f) continue;
            Scars[i].s.Drop();
            Scars.RemoveAt(i);
        }
    }

    private static Vector3 Lay(float u) => Threads.Ground(_middle + _way * (Night.Half * u));

    private static void Sparkle() { if (_sparks != null) _sparks.Fly(); }

    // ---- his eyes

    private static void Eyes(Puppet p, float k)
    {
        if (k <= 0.01f || p.Figure == null || Hidden) { if (_eyes != null) { _eyes.Go.SetActive(false); _eyes2.Go.SetActive(false); } return; }
        _eyes ??= Threads.Make(9, Color.red);
        _eyes2 ??= Threads.Make(9, Color.red);
        var n = 0;
        foreach (var s in new[] { _eyes, _eyes2 })
        {
            var (at, side, ahead) = p.Figure.Eye(n++ == 0);
            var to = (Threads.Eye() - at).normalized;
            var seen = Mathf.Clamp01(Vector3.Dot(to, ahead) * 4f + 0.6f);
            s.Go.SetActive(seen > 0.02f);
            s.Color(new Color(1.5f, 0f, 0.015f) * (k * seen * Dark.Gain * 0.5f));
            var wide = Mathf.Clamp(0.0011f * Vector3.Distance(Threads.Eye(), at), 0.006f, 0.022f) + 0.004f * k;
            s.Lay(i => { var u = i / 4f - 1f; return (at + to * 0.10f + side * (u * 0.024f) + Vector3.up * (0.006f * u * (n == 1 ? 1f : -1f)), wide * (1f - u * u) + 0.002f); });
        }
    }

    // ----

    private static void Put(bool all)
    {
        _dust?.Drop();
        _dust = null;
        for (var i = 0; i < 3; i++) { Held[i]?.Drop(); Held[i] = null; }
        if (!all) return;
        foreach (var s in new[] { _line, _white, _black, _eyes, _eyes2 }) s?.Drop();
        _line = _white = _black = _eyes = _eyes2 = null;
        _sparks?.Drop();
        _sparks = null;
    }

    /// It is over, one way or another: whatever is still there goes.
    private static void Fade()
    {
        Put(true);
        Dark.Relight();
        LeftHand.Mute = false;
        for (var i = Scars.Count - 1; i >= 0; i--) if (T - Scars[i].born > 14f) { Scars[i].s.Drop(); Scars.RemoveAt(i); }
    }

    /// He is out of sight, or dead, or another build takes over.
    internal static void End()
    {
        Put(true);
        foreach (var s in Scars) s.s.Drop();
        Scars.Clear();
        Dark.Relight();
        if (_breath > 0f) LeftHand.Mute = false;
        _breath = _hair = _passed = _price = _heard = -99f;
        _hadBreath = _hadHair = _hadPrice = _struck = false;
        _way = default;
        Silence.World(1f);
    }

    internal static string Describe() => $"on={On} breath {T - _breath:F1} hair {_hairs} {T - _hair:F1} struck={_struck} price {T - _price:F1} share {_share:F2} way {_way} middle {_middle}; {Dark.Describe()}";
}
