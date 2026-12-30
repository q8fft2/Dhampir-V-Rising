using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.Rendering.HighDefinition;

namespace Dhampir;

/// Development and capture: a second camera on the hunter, and key presses fed to this game only.
internal static class Director
{
    private static Camera _cam;
    internal static Camera Lens => _cam;
    internal static HDAdditionalCameraData.AntialiasingMode Smooth = HDAdditionalCameraData.AntialiasingMode.SubpixelMorphologicalAntiAliasing;
    private static Vector3 _offset, _aim, _aside;
    private static bool _zoom, _duel, _shoulder, _beside;
    private static float _tightest = 15f;
    private static Vector3 _smooth;
    private static readonly List<(float until, Key key)> Held = new();

    /// Nothing stands between the film's camera and him: whatever is nearer than he is, less a little, is left out of the
    /// picture. The ground stays, because the cut never goes farther than where it first comes into view.
    private static void Clear(Unity.Entities.World world)
    {
        if (_cam == null || Room < 0f) return;
        var t = _cam.transform;
        var nearest = 1e6f;
        void Mind(Transform who) { if (who != null && Mathf.Abs(who.position.y - _where.y) < 9f) nearest = Mathf.Min(nearest, Vector3.Dot(who.position + Vector3.up - t.position, t.forward)); }
        if (ClientView.TryFirst(out var him)) Mind(him);
        Mind(Stage.Middle);
        if (_beside || _duel || _shoulder) Mind(Stage.PlayerModel(world)?.transform);
        var down = _cam.fieldOfView * 0.5f - Mathf.Asin(t.forward.y) * Mathf.Rad2Deg; // the lower edge of the picture, below the horizon
        var above = Mathf.Max(t.position.y - _floor, 0.1f);
        var ground = down <= 0.5f ? 1e6f : above / Mathf.Sin(down * Mathf.Deg2Rad) * Mathf.Cos(_cam.fieldOfView * 0.5f * Mathf.Deg2Rad);
        var cut = nearest > 1e5f ? 0.3f : Mathf.Clamp(Mathf.Min(nearest - Room, ground * 0.97f), 0.3f, 40f);
        _cam.nearClipPlane = Mathf.Lerp(_cam.nearClipPlane, cut, 6f * Time.deltaTime);
    }

    internal static float Room = 1.8f; // metres kept clear before him; below zero nothing is left out
    private static float _floor;

    [System.Diagnostics.Conditional("BENCH")] internal static void Tick(Unity.Entities.World world)
    {
        Follow(world);
        _floor = _where.y;
        Clear(world);
    }

    /// Between two cuts, and in the air, he is kept far from the place: the camera stays where he was, or waits where he will come down.
    private static void Seek(Unity.Entities.World world)
    {
        var target = Stage.Middle;
        if (_cam == null || (target == null && !ClientView.TryFirst(out target))) return;
        var other = Stage.PlayerModel(world);
        if (Leap.Airborne) _where = Leap.Place;
        else if (!Nightfall.Unseen && (other == null || Mathf.Abs(target.position.y - other.transform.position.y) < 9f)) (_where, _faces) = (target.position, target.rotation);
    }

    private static void Follow(Unity.Entities.World world)
    {
        StepClick();
        for (var i = Held.Count - 1; i >= 0; i--)
            if (Time.realtimeSinceStartup > Held[i].until) { Held.RemoveAt(i); Send(); }
        Seek(world);
        if (_cam != null && _still)
        {
            var k = _takes <= 0f ? 0f : Mathf.Clamp01((Time.time - _set) / _takes);
            k = k * k * (3f - 2f * k);
            _cam.transform.position = Vector3.Lerp(_stand[0], _stand[1], k);
            _cam.transform.LookAt(Vector3.Lerp(_mark[0], _mark[1], k));
            _cam.fieldOfView = Mathf.Lerp(_wide[0], _wide[1], k);
            return;
        }
        if (_cam != null && _palm && Figure.All.Count > 0)
        {
            var (at, outward, up) = Figure.All[0].Hollow;
            if (_out)
            {
                _cam.nearClipPlane = 0.01f;
                _cam.transform.position = at + outward * _offset.z;
                _cam.transform.rotation = Quaternion.Slerp(Quaternion.LookRotation(outward, Vector3.up), Quaternion.LookRotation(_mark[0] - _cam.transform.position, Vector3.up), _aim.x);
                return;
            }
            var from = Quaternion.AngleAxis(_offset.y, Vector3.Cross(up, outward)) * Quaternion.AngleAxis(_offset.x, up) * outward;
            _cam.transform.position = Vector3.Lerp(_cam.transform.position, at + from * _offset.z, _smooth == Vector3.zero ? 1f : 1f - Mathf.Exp(-_aim.x * Time.deltaTime));
            _smooth = _smooth == Vector3.zero ? at : Vector3.Lerp(_smooth, at, 1f - Mathf.Exp(-_aim.x * Time.deltaTime));
            _cam.transform.LookAt(_smooth, _upright ? up : Vector3.up);
            return;
        }
        var target = Stage.Middle;
        if (_cam == null || (target == null && !ClientView.TryFirst(out target))) return;
        var t = _cam.transform;
        if (_beside)
        {
            // From the ground and from the side, as a fight is drawn: both stand in the picture, and it turns with them without haste.
            var other = Stage.PlayerModel(world);
            var a = _where;
            var b = other != null ? other.transform.position : a;
            if ((a - b).sqrMagnitude > 400f) b = a;
            var middle = (a + b) * 0.5f;
            var line = Vector3.ProjectOnPlane(a - b, Vector3.up);
            if (line.sqrMagnitude > 1f) _side = Vector3.Slerp(_side, Vector3.Cross(line.normalized, Vector3.up) * (Vector3.Dot(Vector3.Cross(line, Vector3.up), _side) < 0f ? -1f : 1f), 0.9f * Time.deltaTime).normalized;
            _smooth = Vector3.Lerp(_smooth, middle, (_smooth - middle).sqrMagnitude > 100f ? 1f : 2.6f * Time.deltaTime);
            t.position = _smooth + _side * _offset.x + Vector3.up * _offset.y;
            var wide = 2f * Mathf.Atan(((a - b).magnitude * 0.34f + 1.5f) / _offset.x) * Mathf.Rad2Deg;
            _cam.fieldOfView = Mathf.Lerp(_cam.fieldOfView, Mathf.Clamp(wide, _tightest, 42f), 1.6f * Time.deltaTime);
            t.LookAt(_smooth + Vector3.up * _aim.y);
            return;
        }
        if (_duel && Camera.main != null)
        {
            // Both fighters stay in frame: aim between them, and widen only as far as they are apart.
            var other = Stage.PlayerModel(world);
            var a = _where;
            var b = other != null ? other.transform.position : a;
            if ((a - b).sqrMagnitude > 400f) b = a;
            t.position = Camera.main.transform.position + _offset;
            // Far from the player the game stops drawing what its own camera would not see.
            var middle = b + Vector3.ClampMagnitude((a - b) * 0.5f, 4.5f) + Vector3.up * 1.1f;
            _smooth = Vector3.Lerp(_smooth, middle, (_smooth - middle).sqrMagnitude > 100f ? 1f : 4f * Time.deltaTime);
            var wide = 2f * Mathf.Atan(((a - b).magnitude * 0.36f + 1.9f) / Vector3.Distance(t.position, _smooth)) * Mathf.Rad2Deg;
            _cam.fieldOfView = Mathf.Lerp(_cam.fieldOfView, Mathf.Clamp(wide, _tightest, 40f), 2.5f * Time.deltaTime);
            t.LookAt(_smooth);
            return;
        }
        if (_shoulder)
        {
            // Past the one he is looking at, towards him: a talk needs a face and somebody it is said to.
            var other = Stage.PlayerModel(world);
            if (other == null) return;
            var (him, them) = (_where, other.transform.position);
            var way = Vector3.ProjectOnPlane(him - them, Vector3.up).normalized;
            var side = Vector3.Cross(Vector3.up, way);
            var from = them - way * _offset.z + side * _offset.x + Vector3.up * _offset.y;
            t.position = Vector3.Lerp(t.position, from, (t.position - from).sqrMagnitude > 100f ? 1f : 2.5f * Time.deltaTime);
            var to = him + Vector3.up * _aim.y - side * (_offset.x * 0.35f);
            _smooth = Vector3.Lerp(_smooth, to, (_smooth - to).sqrMagnitude > 100f ? 1f : 4f * Time.deltaTime);
            t.LookAt(_smooth);
            return;
        }
        // Very close views turn black while the player's own camera is far out (`wheel 4` a dozen times brings it in), so the usual view is a
        // long lens from where the game's own camera stands: nothing there is ever in the way.
        t.position = _zoom && Camera.main != null ? Camera.main.transform.position + _offset : _where + (Stage.Walking ? Quaternion.identity : _faces) * _offset;
        _smooth = Vector3.Lerp(_smooth, _where + _aim + _faces * _aside + (Stage.Walking ? Stage.Beside : Stage.Even ? Vector3.right * 0.95f : Vector3.zero), (_smooth - _where).sqrMagnitude > 100f ? 1f : 6f * Time.deltaTime);
        t.LookAt(_smooth);
    }

    internal static Vector3? Eye => _cam == null ? null : _cam.transform.position;

    private static bool _still, _palm, _upright, _out;
    private static readonly Vector3[] _stand = new Vector3[2], _mark = new Vector3[2];
    private static readonly float[] _wide = new float[2];
    private static float _set, _takes;
    private static Vector3 _side = Vector3.back, _where;
    private static Quaternion _faces = Quaternion.identity;

    /// look still x y z  x y z  fov [x y z  x y z  fov seconds]    a camera on its own feet: where it stands, what it looks at (from where the player stands now), and where to it moves
    /// look beside [metres] [height] [tightest fov] [aim height] [x z]   from the ground, from the side of a fight
    /// look side up front [aimHeight] [fov] [aim side] [aim front]   offsets are relative to the hunter's facing
    /// look palm [metres] [fov] [degrees aside] [degrees above] [quickness]
    /// look zoom fov [dx dy dz]               from the game camera, shifted in world directions
    internal static string Look(string[] a)
    {
        if (a[1] == "room") { Room = F(a[2]); if (_cam != null && Room < 0f) _cam.nearClipPlane = 0.3f; return "set"; } // look room <metres>|-1: how much is kept clear before him
        if (a[1] == "off")
        {
            if (_cam != null) UnityEngine.Object.Destroy(_cam.gameObject);
            _cam = null;
            Rest(false);
            return "game camera";
        }
        var main = Camera.main;
        if (_cam == null)
        {
            var go = new GameObject("DhampirDirectorCamera");
            _cam = go.AddComponent<Camera>();
            _cam.CopyFrom(main);
            _cam.depth = main.depth + 10f;
            var hd = go.AddComponent<HDAdditionalCameraData>();
            var from = main.GetComponent<HDAdditionalCameraData>();
            if (from != null) from.CopyTo(hd);
            hd.fullscreenPassthrough = false;
            Rest(true);
            Plugin.Logger.LogInfo($"DHAMPIR the game smooths its picture by {(from == null ? "nothing" : from.antialiasing + " " + from.SMAAQuality + " dynamic=" + from.allowDynamicResolution)}");
            hd.antialiasing = Smooth;
            hd.SMAAQuality = HDAdditionalCameraData.SMAAQualityLevel.High;
        }
        _aside = Vector3.zero;
        _still = a[1] == "still";
        if (_still)
        {
            Vector3 At(int i) => Presence.At + new Vector3(F(a[i]), F(a[i + 1]), F(a[i + 2]));
            (_stand[0], _mark[0], _wide[0]) = (At(2), At(5), F(a[8]));
            var moves = a.Length > 16;
            (_stand[1], _mark[1], _wide[1]) = moves ? (At(9), At(12), F(a[15])) : (_stand[0], _mark[0], _wide[0]);
            (_set, _takes) = (Time.time, moves ? F(a[16]) : 0f);
            return "on its own feet";
        }
        _out = _palm = a[1] == "out"; // look out x y z [fov] [metres before the palm] [0..1: 0 where the palm points, 1 at that place]: what is seen from inside his left hand
        if (_out)
        {
            _mark[0] = Presence.At + new Vector3(F(a[2]), F(a[3]), F(a[4]));
            (_offset, _aim) = (new Vector3(0f, 0f, a.Length > 6 ? F(a[6]) : 0.05f), new Vector3(a.Length > 7 ? F(a[7]) : 1f, 0f, 0f));
            _cam.fieldOfView = a.Length > 5 ? F(a[5]) : 70f;
            return "out of his palm";
        }
        _palm = a[1] == "palm"; // look palm [metres] [fov] [degrees aside] [degrees above] [how quickly it goes with it] [1: the face stands upright, however he holds his hand]: into his left palm
        if (_palm)
        {
            float N(int i, float or) => a.Length > i ? F(a[i]) : or;
            (_offset, _smooth, _aim) = (new Vector3(N(4, 0f), N(5, 0f), N(2, 1.2f)), Vector3.zero, new Vector3(N(6, 60f), 0f, 0f));
            _cam.fieldOfView = N(3, 20f);
            _upright = N(7, 0f) > 0f;
            return "into his palm";
        }
        _beside = a[1] == "beside"; // look beside [metres] [height] [tightest fov] [aim height] [x z: the side it begins on]
        if (_beside)
        {
            float N(int i, float or) => a.Length > i ? F(a[i]) : or;
            _offset = new Vector3(N(2, 12f), N(3, 0.7f), 0f);
            _tightest = N(4, 18f);
            _aim = new Vector3(0f, N(5, 1.35f), 0f);
            if (a.Length > 7) _side = new Vector3(N(6, 0f), 0f, N(7, -1f)).normalized;
            _cam.fieldOfView = 26f;
            return "beside them";
        }
        _duel = a[1] == "duel"; // look duel [tightest fov] [dx dy dz]
        if (_duel)
        {
            _tightest = a.Length > 2 ? F(a[2]) : 15f;
            _offset = a.Length > 5 ? new Vector3(F(a[3]), F(a[4]), F(a[5])) : Vector3.zero;
            _cam.fieldOfView = 26f;
            return "both in frame";
        }
        _shoulder = a[1] == "shoulder"; // look shoulder [fov] [side] [up] [back] [aim height]
        if (_shoulder)
        {
            float N(int i, float or) => a.Length > i ? F(a[i]) : or;
            _cam.fieldOfView = N(2, 24f);
            _offset = new Vector3(N(3, 1.3f), N(4, 2f), N(5, 4.5f));
            _aim = new Vector3(0f, N(6, 1.25f), 0f);
            _zoom = false;
            return "over a shoulder";
        }
        _zoom = a[1] == "zoom";
        if (_zoom)
        {
            _cam.fieldOfView = F(a[2]);
            _offset = a.Length > 5 ? new Vector3(F(a[3]), F(a[4]), F(a[5])) : Vector3.zero;
            _aim = new Vector3(0f, 1f, 0f);
            return "long lens";
        }
        _offset = new Vector3(F(a[1]), F(a[2]), F(a[3]));
        _aim = new Vector3(0f, a.Length > 4 ? F(a[4]) : 1.1f, 0f);
        _cam.fieldOfView = a.Length > 5 ? F(a[5]) : 40f;
        if (a.Length > 7) _aside = new Vector3(F(a[6]), 0f, F(a[7]));
        return "director camera";
    }

    /// While the film has its own camera, the game's own need not draw the same place a second time.
    private static void Rest(bool rests)
    {
        var hd = Camera.main == null ? null : Camera.main.GetComponent<HDAdditionalCameraData>();
        if (hd != null) hd.fullscreenPassthrough = rests;
    }

    /// The game's window need not be in front. A device that was put to sleep when the window lost the focus is woken as well.
    private static void Awake()
    {
        InputSystem.settings.backgroundBehavior = InputSettings.BackgroundBehavior.IgnoreFocus;
        if (Keyboard.current is { enabled: false } keys) InputSystem.EnableDevice(keys);
        if (Mouse.current is { enabled: false } mouse) InputSystem.EnableDevice(mouse);
    }

    internal static string Press(string key, int ms)
    {
        if (Keyboard.current == null) return "no keyboard device";
        Awake();
        Held.Add((Time.realtimeSinceStartup + ms / 1000f, Enum.Parse<Key>(key, true)));
        Send();
        return $"pressed; keyboard on={Keyboard.current.enabled} focus={Application.isFocused} background={Application.runInBackground} mode={InputSystem.settings.updateMode}";
    }

    /// Clicks a point of the game's own window, in pixels from the top left.
    internal static string Click(float x, float y)
    {
        if (Mouse.current == null) return "no mouse device";
        Awake();
        _click = new Vector2(x, Screen.height - y);
        _clickStep = 0;
        return $"clicking {_click}";
    }

    /// The sparring partner's hand: where the pointer is, and whether the button is down.
    internal static void Point(Vector2 at, bool down)
    {
        if (Mouse.current == null) return;
        Awake();
        InputSystem.QueueStateEvent(Mouse.current, new MouseState { position = at, buttons = (ushort)(down ? 1 : 0) });
    }

    private static Vector2 _click;
    private static int _clickStep = 99;

    private static void StepClick()
    {
        if (_clickStep > 30) return;
        var down = _clickStep is >= 8 and < 20;
        InputSystem.QueueStateEvent(Mouse.current, new MouseState { position = _click, buttons = (ushort)(down ? 1 : 0) });
        _clickStep++;
    }

    /// The managed keyboard state carries only its first byte, so the keys are written into the event itself.
    private static unsafe void Send()
    {
        const int head = 24, bytes = 14; // of a state event: what precedes the keys, one bit each
        var buffer = StateEvent.From(Keyboard.current, out var ev, Unity.Collections.Allocator.Temp);
        var keys = (byte*)ev.m_EventPtr + head;
        for (var i = 0; i < bytes; i++) keys[i] = 0;
        foreach (var (_, key) in Held) keys[(int)key >> 3] |= (byte)(1 << ((int)key & 7));
        InputSystem.QueueEvent(ev);
        buffer.Dispose();
    }

    private static float F(string s) => float.Parse(s, CultureInfo.InvariantCulture);
}
