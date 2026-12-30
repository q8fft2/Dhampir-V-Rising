using System.Globalization;
using System.IO;
using BepInEx;
using ProjectM;
using UnityEngine;

namespace Dhampir;

/// Development, every screen: where the game has him and where he is drawn, how high each ankle and his hip are above the ground
/// (in his own size, so that 0.09 is a boot on the ground), and which motion shows it. One line for a frame, in dhampir/trace.csv.
///   trace <seconds>      see tools/run/kneel.py
internal static class Trace
{
    private static StreamWriter _to;
    private static float _began, _until;

    internal static string Start(float seconds)
    {
        _to?.Dispose();
        _to = new StreamWriter(Path.Combine(Paths.BepInExRootPath, "dhampir", "trace.csv"));
        _to.WriteLine("t,hx,hy,hz,rx,ry,rz,right,left,hip,kneels,away,lag,name,blow,night,gait");
        (_began, _until) = (Time.time, Time.time + seconds);
        return "tracing";
    }

    [System.Diagnostics.Conditional("BENCH")] internal static void Row(Puppet p, Transform host, int blow)
    {
        if (_to == null) return;
        if (Time.time > _until) { _to.Dispose(); _to = null; return; }
        Vector3 h = host.position, r = p.Root.transform.position;
        var (right, left, hip) = p.Heights(h.y);
        _to.WriteLine(string.Join(",", F(Time.time - _began), F(h.x), F(h.y), F(h.z), F(r.x), F(r.y), F(r.z), F(right), F(left), F(hip), Nightfall.Kneeling ? 1 : 0, Leap.Airborne || Nightfall.Aloft ? 1 : 0, F(p.Lag.magnitude), p.Name, Phases.Name(blow), F(Nightfall.Since), p.Gait.Report().Replace(',', ' ')));
    }

    private static string F(float x) => x.ToString("F3", CultureInfo.InvariantCulture);
}
