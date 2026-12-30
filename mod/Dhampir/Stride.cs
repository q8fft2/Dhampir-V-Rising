using System;
using System.Linq;
using UnityEngine;

namespace Dhampir;

/// His own way of standing, turning and walking. Nothing is played back here: a planted boot stays on its spot of the
/// ground while the body travels over it, the next one is set down where the body will be, and hips, back, shoulders and
/// arms follow from that as they do in a living man. He is economical: everything moves, nothing swings.
/// Lengths inside are those of the unscaled model; the feet live in the world.
internal sealed class Stride
{
    internal const string Name = "stride";

    private sealed class Foot
    {
        internal int Hip;             // first of its six bones: socket, thigh, seam, calf, ankle, toes
        internal float Side;          // where it hangs, in the model's x
        internal Vector3 At, To;      // on the ground, in the world: where it stands, where it is going
        internal float Yaw, ToYaw, FromYaw, Pitch, FromPitch, Toes, FromToes;
        internal Vector3 From;        // the ankle in the world when it left the ground
        internal bool Down = true, Held;
        internal float U;             // share of the way through the air
        internal Vector3 Ankle;       // this frame, in the world
    }

    private readonly int _n;
    private readonly int[] _parent;
    private readonly Vector3[] _bindP, _localP, _p, _easeP;
    private readonly Quaternion[] _bindR, _r, _turn, _ease;
    private readonly Foot _right, _left;
    private readonly float _side;     // the sign of x on his right
    private readonly float _thigh, _calf, _ankle;
    private const float Ball = 0.079f, Heel = 0.057f; // from the ankle to where the boot rolls over, ahead and behind
    private const float Ahead = 0.40f; // of that way over the ground, how much lies in front of him

    private float _phase, _walk, _yaw, _yawSpeed, _drop, _shift, _shiftSpeed, _rest = 1f, _restUntil, _easing = 9f, _easeTime = 0.3f, _guard, _bank, _clock, _run, _beat, _brisk, _slope, _twist, _twistSpeed, _share = 0.62f; // _share: of a stride, how long a boot is on the ground
    private Vector3 _pos, _vel;
    private bool _walking, _set, _back;
    private float _size = 1f;

    internal float Yaw => _yaw;
    internal bool Cloaked;            // his cape hangs closed over his arms: they stay by his sides
    internal float Show;              // 0 to 1: his left hand has something to say and he lets it out: forearm level, palm up
    /// Development: one line of what the feet and the body are doing.
    internal string Report() => FormattableString.Invariant($"{_phase:F3} {_beat:F3} {_walk:F2} {_run:F2} {_drop:F4} {_right.Down} {_right.Held} {_right.U:F2} {_right.Pitch:F1} {_left.Down} {_left.Held} {_left.U:F2} {_left.Pitch:F1} {Dragged}");
    internal int Dragged; // frames in which a boot had to give up its place: should stay at none

    internal Stride(Glb skin)
    {
        _n = skin.Bones.Count;
        _parent = skin.Bones.Select(b => b.Parent).ToArray();
        _bindP = new Vector3[_n]; _localP = new Vector3[_n]; _p = new Vector3[_n]; _easeP = new Vector3[_n];
        _bindR = new Quaternion[_n]; _r = new Quaternion[_n]; _turn = new Quaternion[_n]; _ease = new Quaternion[_n];
        for (var i = 0; i < _n; i++)
        {
            var m = skin.Bones[i].BindPose.inverse;
            _bindP[i] = m.GetColumn(3);
            _bindR[i] = Quaternion.LookRotation(m.GetColumn(2), m.GetColumn(1));
            _localP[i] = _parent[i] < 0 ? _bindP[i] : Quaternion.Inverse(_bindR[_parent[i]]) * (_bindP[i] - _bindP[_parent[i]]);
            _turn[i] = Quaternion.identity;
        }
        _side = Mathf.Sign(_bindP[54].x);
        _thigh = (_bindP[56] - _bindP[54]).magnitude;
        _calf = (_bindP[57] - _bindP[56]).magnitude;
        _ankle = _bindP[57].y;
        _right = new Foot { Hip = 53, Side = _bindP[57].x };
        _left = new Foot { Hip = 59, Side = _bindP[63].x };
    }

    /// Takes over from another motion: his boots are planted where they are, and the rest of him comes over from the pose he is in.
    internal void Begin(Transform root, Quaternion[] nowR, Vector3[] nowP, float over)
    {
        _size = root.lossyScale.y;
        _yaw = root.eulerAngles.y;
        _yawSpeed = 0f;
        _pos = root.position;
        for (var i = 0; i < _n; i++)
        {
            var up = _parent[i];
            _r[i] = up < 0 ? nowR[i] : _r[up] * nowR[i];
            _p[i] = up < 0 ? nowP[i] : _p[up] + _r[up] * nowP[i];
        }
        foreach (var f in new[] { _right, _left })
        {
            var turn = _r[f.Hip + 4] * Quaternion.Inverse(_bindR[f.Hip + 4]);
            f.At = World(_p[f.Hip + 4] + turn * new Vector3(0f, -_ankle, 0f));
            f.At.y = _pos.y;
            var ahead = turn * Vector3.forward;
            f.Yaw = _yaw + Mathf.Atan2(ahead.x, ahead.z) * Mathf.Rad2Deg;
            f.Pitch = f.Toes = 0f;
            f.Down = true;
            f.Held = false;
        }
        for (var i = 0; i < _n; i++) { _ease[i] = _r[i] * Quaternion.Inverse(_bindR[i]); _easeP[i] = _p[i]; }
        _easing = -1f; // the difference is taken when the first pose of the new motion is known
        _easeTime = over;
        _walk = 0f;
        _walking = false;
        _drop = 0f;
        _shift = _shiftSpeed = 0f;
        _set = true;
    }

    internal void Carry(Vector3 by)
    {
        _pos += by;
        foreach (var f in new[] { _right, _left }) { f.At += by; f.To += by; f.From += by; f.Ankle += by; }
    }

    private Vector3 World(Vector3 model) => _pos + Quaternion.Euler(0f, _yaw, 0f) * model * _size;
    private Vector3 Model(Vector3 world) => Quaternion.Inverse(Quaternion.Euler(0f, _yaw, 0f)) * (world - _pos) / _size;

    private static float Smooth(float k) { k = Mathf.Clamp01(k); return k * k * (3f - 2f * k); }
    private static float Wave(float phase) => Mathf.Cos(phase * 2f * Mathf.PI);
    private float Breath(float rate, float seed) => Mathf.PerlinNoise(_clock * rate, seed) * 2f - 1f;

    /// guard: 0 on the road, 1 with an enemy before him. face: where the game has turned him.
    internal void Step(Vector3 pos, Vector3 velocity, float face, float guard, float size, float dt)
    {
        _size = size;
        _clock += dt;
        if (!_set || (pos - _pos).sqrMagnitude > 4f) // first time, or carried elsewhere
        {
            _yaw = face; _yawSpeed = 0f; _pos = pos;
            foreach (var f in new[] { _right, _left }) { f.At = Home(f); f.Yaw = f.ToYaw = _yaw + Toe(f); f.Down = true; f.Pitch = f.Toes = 0f; }
            _walking = false;
            _set = true;
        }
        // How the ground rises on his way, so that a boot is set down on it and not on the height he is at now.
        var gone = pos - _pos;
        var rise = gone.y;
        gone.y = 0f;
        if (gone.magnitude > 0.002f) _slope = Mathf.Lerp(_slope, Mathf.Clamp(rise / gone.magnitude, -0.6f, 0.6f), 1f - Mathf.Exp(-12f * dt));
        else if (velocity.sqrMagnitude < 0.01f) _slope = Mathf.Lerp(_slope, 0f, 1f - Mathf.Exp(-3f * dt));
        _pos = pos;
        velocity.y = 0f;
        _vel = velocity;
        var speed = velocity.magnitude;
        _guard = Mathf.MoveTowards(_guard, guard, dt / 0.45f);

        // Going round an enemy he does not cross his legs like a dancer: the hips turn to where he goes, chest and eyes stay on them.
        var aside = 0f;
        if (speed > 0.4f)
        {
            aside = Mathf.DeltaAngle(face, Mathf.Atan2(velocity.x, velocity.z) * Mathf.Rad2Deg);
            _back = Mathf.Abs(aside) > (_back ? 100f : 125f);
            if (_back) aside = Mathf.DeltaAngle(180f, aside);
            aside = Mathf.Clamp(aside, -52f, 52f) * Mathf.InverseLerp(0.4f, 1f, speed);
        }
        _twist = Mathf.SmoothDampAngle(_twist, aside, ref _twistSpeed, 0.16f, 300f, dt);
        var to = face + _twist;
        var before = _yaw;
        _yaw = Mathf.SmoothDampAngle(_yaw, to, ref _yawSpeed, guard > 0.5f ? 0.10f : speed > 0.25f ? 0.22f : 0.34f, 400f, dt);
        var turning = Mathf.DeltaAngle(before, _yaw) / Mathf.Max(dt, 1e-4f);
        _bank = Mathf.Lerp(_bank, Mathf.Clamp(Mathf.Atan(speed * turning * Mathf.Deg2Rad / 9.81f) * Mathf.Rad2Deg, -6f, 6f), 1f - Mathf.Exp(-5f * dt));

        // One stride for his length of leg at this speed: long and slow, as men of any size walk alike for their legs.
        var leg = _bindP[54].y * _size;
        var brisk = Mathf.Clamp(speed / Mathf.Sqrt(9.81f * leg), 0.06f, 0.9f);
        var step = 1.15f * Mathf.Sqrt(Mathf.Min(brisk, 0.5f)) * leg; // faster than that he takes more of them, not longer ones
        _share = Mathf.Lerp(0.62f, 0.54f, Mathf.InverseLerp(1.6f, 3f, speed));
        var period = 2f * step / Mathf.Max(speed, 0.2f);
        var ahead = speed > 0.05f ? Vector3.Dot(velocity / speed, Quaternion.Euler(0f, _yaw, 0f) * Vector3.forward) : 1f;
        _run = Mathf.Lerp(_run, Mathf.Clamp01(step / (0.8f * leg)), 1f - Mathf.Exp(-6f * dt));

        if (!_walking && speed > 0.30f)
        {
            _walking = true;
            // The foot that is further behind goes first, and only after his weight has left it.
            var way = velocity / speed;
            var first = Vector3.Dot(_right.At - _pos, way) <= Vector3.Dot(_left.At - _pos, way) ? _right : _left;
            if (!_right.Down) first = _left; else if (!_left.Down) first = _right;
            _phase = _share * (_brisk > 1.8f ? 0.98f : 0.86f) + (first == _right ? 0f : 0.5f);
            _beat = _phase;
            (first == _right ? _left : _right).Held = true;
        }
        else if (_walking && speed < 0.20f) { _walking = false; _right.Held = _left.Held = false; }
        _walk = Mathf.MoveTowards(_walk, _walking ? 1f : 0f, dt / 0.40f);
        if (_walking)
        {
            // Speed changes and bends do not wait for the beat: a leg left too far behind makes him step sooner.
            var most = (1f - Ahead) * _share * period * speed;
            float Behind(Foot f) => f.Down ? Vector3.Dot(_pos - f.At, velocity / Mathf.Max(speed, 0.01f)) / Mathf.Max(most, 0.05f) : 0f;
            var (r, l) = (Behind(_right), Behind(_left));
            // Where a boot ought to be by now against where it is: after a start he takes his first steps sooner.
            float Late(Foot f, float behind, float half) { var q = (_phase + half) % 1f / _share; return f.Down && q < 1f ? behind - (q - Ahead) / (1f - Ahead) : -9f; }
            var lag = Mathf.Max(Late(_right, r, 0f), Late(_left, l, 0.5f));
            _phase = (_phase + dt / period * Mathf.Clamp(1f + (1.5f + _guard) * lag, 0.85f, 2.2f + 0.8f * _guard)) % 1f;
            if (Mathf.Max(r, l) > 1.04f && _right.Down && _left.Down)
            {
                var late = r > l ? _right : _left;
                _phase = (_share + 0.002f + (late == _right ? 0f : 0.5f)) % 1f; // just past it: 0.54 + 0.5 + 0.5 comes back as 0.53999996, and then neither boot was ever lifted
                late.Held = false;
            }
            var apart = Mathf.Repeat(_phase - _beat + 0.5f, 1f) - 0.5f;
            _beat = Mathf.Repeat(_beat + dt / period + (apart - dt / period) * (1f - Mathf.Exp(-9f * dt)), 1f);
        }
        _brisk = speed;

        for (var k = 0; k < 2; k++)
        {
            var f = k == 0 ? _right : _left;
            var other = k == 0 ? _left : _right;
            float pitch = 0f, toes = 0f;
            if (_walking)
            {
                var p = (_phase + (k == 0 ? 0f : 0.5f)) % 1f;
                if (f.Held && p < _share && p > 0.12f * _share) f.Held = false;
                if (p < _share) // on the ground
                {
                    if (!f.Down) Land(f);
                    var q = p / _share;
                    if (!f.Held)
                    {
                        pitch = q < 0.13f ? -15f * _run * Mathf.Max(ahead, 0f) * (1f - q / 0.13f) : 46f * _run * Mathf.Max(ahead, 0f) * Mathf.Pow(Mathf.Clamp01((q - 0.58f) / 0.42f), 1.6f);
                        toes = 10f * _run * Mathf.Clamp01((q - 0.9f) / 0.1f);
                    }
                }
                else if (!f.Held)
                {
                    if (f.Down) Lift(f);
                    f.U = Mathf.Max(f.U, (p - _share) / (1f - _share));
                    var left = (1f - f.U) * (1f - _share) * period;
                    var body = Quaternion.Euler(0f, _yaw + Mathf.Clamp(turning * left * 0.6f, -40f, 40f), 0f);
                    f.To = _pos + velocity * (left + Ahead * _share * period) + body * new Vector3(Mathf.Lerp(Home(f, true).x, f.Side * 0.72f, _walk * Mathf.Abs(ahead)), 0f, 0f) * _size;
                    f.ToYaw = _yaw + Mathf.Clamp(turning * left * 0.6f, -40f, 40f) + Toe(f) * 0.6f;
                }
            }
            else if (!f.Down)
            {
                f.U = Mathf.Min(1f, f.U + dt / 0.52f);
                f.To = Home(f);
                f.ToYaw = _yaw + Toe(f);
                if (f.U >= 1f) Land(f);
            }
            else if (other.Down && Astray(f) > 1f && Astray(f) >= Astray(other)) Lift(f);

            if (f.Down)
            {
                f.Pitch = Mathf.MoveTowards(f.Pitch, pitch, 620f * dt);
                f.Toes = Mathf.MoveTowards(f.Toes, toes, 620f * dt);
                f.Ankle = Rolled(f.At, f.Yaw, f.Pitch);
            }
            else Fly(f, ahead);
        }
    }

    /// How far a boot stands from where it should, 1 being as far as he puts up with.
    private float Astray(Foot f)
    {
        var d = f.At - Home(f);
        d.y = 0f;
        return Mathf.Max(d.magnitude / 0.13f, Mathf.Abs(Mathf.DeltaAngle(f.Yaw, _yaw + Toe(f))) / 24f);
    }

    private float Toe(Foot f) => (f == _right ? _side : -_side) * Mathf.Lerp(9f, 20f, _guard * (f == _right ? 1f : 0.2f));

    private Vector3 Home(Foot f, bool model = false)
    {
        // At rest the sword side stands half a boot behind; before an enemy he stands wider, and further back on it.
        var v = new Vector3(f.Side * Mathf.Lerp(0.95f, 1.45f, _guard), 0f, (f == _right ? -1f : 1f) * Mathf.Lerp(0.022f, 0.085f, _guard));
        return model ? v : World(v);
    }

    private void Lift(Foot f)
    {
        f.Down = false;
        f.U = 0f;
        f.From = f.Ankle;
        f.FromPitch = f.Pitch;
        f.FromToes = f.Toes;
        f.FromYaw = f.Yaw;
        f.To = f.At;
        f.ToYaw = f.Yaw;
    }

    private void Land(Foot f)
    {
        f.Down = true;
        f.At = f.To;
        f.At.y = Ground(f.To);
        f.Yaw = f.ToYaw;
        f.Held = false;
    }

    private float Ground(Vector3 at)
    {
        var speed = _vel.magnitude;
        return _pos.y + (speed < 0.05f ? 0f : Vector3.Dot(at - _pos, _vel / speed) * _slope);
    }

    /// The ankle above a boot that rolls over its ball (heel up) or stands on its heel (toes up).
    private Vector3 Rolled(Vector3 at, float yaw, float pitch)
    {
        var turn = Quaternion.Euler(0f, yaw, 0f);
        var pivot = pitch > 0f ? Ball : -Heel;
        return at + turn * (new Vector3(0f, 0f, pivot) + Quaternion.Euler(pitch, 0f, 0f) * new Vector3(0f, _ankle, -pivot)) * _size;
    }

    private void Fly(Foot f, float ahead)
    {
        var u = f.U;
        var way = u * u * u * (u * (u * 6f - 15f) + 10f) * 0.55f + Smooth(u) * 0.45f;
        var strike = _walking ? -15f * _run * Mathf.Max(ahead, 0f) : 0f;
        f.Pitch = u < 0.5f ? Mathf.Lerp(f.FromPitch * (1f + 0.5f * u), 0f, Smooth(u / 0.5f) * 0.85f + 0.15f * u) * 1f : Mathf.Lerp(0f, strike, Smooth((u - 0.5f) / 0.42f));
        f.Toes = Mathf.Lerp(f.FromToes, 0f, Smooth(u / 0.3f));
        f.Yaw = Mathf.LerpAngle(f.FromYaw, f.ToYaw, Smooth(u));
        var to = f.To;
        to.y = Ground(to);
        var end = Rolled(to, f.ToYaw, strike);
        f.Ankle = Vector3.Lerp(f.From, end, way);
        // As low as a boot can go: this man lifts nothing higher than he must.
        var high = (_walking ? 0.020f + 0.018f * _run : 0.026f) * _size;
        f.Ankle.y = Mathf.Lerp(f.From.y, end.y, Smooth(u * 1.15f)) + high * Mathf.Sin(Mathf.PI * Mathf.Pow(u, 0.85f));
    }

    private Quaternion Forward(float degrees) => Quaternion.Euler(degrees, 0f, 0f);                         // leans to the front
    private Quaternion RightAhead(float degrees) => Quaternion.AngleAxis(-_side * degrees, Vector3.up);       // his right side goes forward
    private Quaternion RightUp(float degrees) => Quaternion.AngleAxis(_side * degrees, Vector3.forward);      // his right side rises

    /// face: how far the game has turned him beyond where his body has come yet, in degrees; the chest and the head go first.
    internal void Solve(Quaternion[] localR, Vector3[] localP, float face, float dt)
    {
        dt = Mathf.Max(dt, 0.0001f);
        var w = _walk * Mathf.Lerp(0.55f, 1f, _run);
        var still = 1f - _walk;
        var lead = Mathf.Clamp(Mathf.DeltaAngle(_yaw, face), -70f, 70f);

        // At rest his weight goes over to the other leg now and then, never on the beat.
        if (_clock > _restUntil) { _rest = -_rest * UnityEngine.Random.Range(0.75f, 1.1f); _rest = Mathf.Clamp(_rest, -1f, 1f); if (Mathf.Abs(_rest) < 0.5f) _rest = Mathf.Sign(_rest) * 0.8f; _restUntil = _clock + UnityEngine.Random.Range(8f, 19f); }
        var on = !_right.Down ? -1.1f : !_left.Down ? 1.1f : _rest * (1f - 0.8f * _guard);
        _shift = Mathf.SmoothDamp(_shift, on * still, ref _shiftSpeed, !_right.Down || !_left.Down ? 0.12f : 0.75f, 9f, dt); // 1: all on the right leg

        var breath = Mathf.Sin(_clock * 2f * Mathf.PI * (0.21f + 0.06f * _guard));
        var pelvis = RightAhead(5.5f * w * Wave(_beat) + 2f * _guard * -1f)
                   * RightUp(2.6f * w * Wave(_beat - 0.14f) + 1.7f * _shift - _bank * 0.35f * _side)
                   * Forward(1.0f + 1.0f * w * Wave(2f * (_beat - 0.05f)) + 3.5f * _guard);
        var chest = Quaternion.AngleAxis(lead * Mathf.Lerp(0.4f, 0.8f, _guard), Vector3.up)
                  * RightAhead(-4.6f * w * Wave(_beat - 0.035f) - 9f * _guard + 1.1f * Breath(0.11f, 2.3f))
                  * RightUp(-1.3f * w * Wave(_beat - 0.17f) - 1.0f * _shift - _bank * 0.8f * _side)
                  * Forward(0.4f + 1.6f * w * _run + 0.8f * w * Wave(2f * (_beat - 0.09f)) - 0.55f * breath + 6f * _guard);
        // The brim stays level; his head is the quietest thing about him.
        var head = Quaternion.AngleAxis(lead * Mathf.Lerp(0.75f, 1f, _guard), Vector3.up)
                 * RightAhead(-0.9f * w * Wave(_beat - 0.06f) + 1.6f * Breath(0.07f, 7.7f) * still)
                 * RightUp(0.35f * w * Wave(_beat - 0.2f) + 0.5f * _shift)
                 * Forward((Cloaked ? 3.5f : 7f) + 0.5f * w * Wave(2f * (_beat - 0.16f)) + 0.25f * breath - 2f * _guard);

        var hips = _bindP[1];
        hips.x += _side * (0.016f * w * Wave(_beat - 0.31f) + 0.020f * _shift);
        hips.y += -0.0015f - 0.0115f * w - 0.034f * _guard - 0.002f * Mathf.Abs(_shift) + 0.0105f * w * Wave(2f * (_beat - 0.31f)) + 0.0012f * breath * still;
        hips.z += 0.010f * w * _run + 0.004f * w * Wave(2f * (_beat - 0.45f));

        // Nobody walks on legs longer than they are: where one would not reach the ground the whole body comes down.
        var need = 0f;
        foreach (var f in new[] { _right, _left })
        {
            if (!f.Down && f.U < 0.8f) continue;
            var a = Model(f.Ankle);
            var socket = hips + pelvis * (_bindP[f.Hip + 1] - _bindP[1]);
            var flat = new Vector2(a.x - socket.x, a.z - socket.z).sqrMagnitude;
            var reach = 0.994f * (_thigh + _calf);
            // Rather than sit down for a boot that is out of reach, he lets it come along.
            var late = Mathf.Sqrt(flat) / (0.82f * reach);
            if (late > 1f && f.Down) { var pull = new Vector3(a.x - socket.x, 0f, a.z - socket.z) * (1f - 1f / late); f.At -= Quaternion.Euler(0f, _yaw, 0f) * pull * _size; f.Ankle -= Quaternion.Euler(0f, _yaw, 0f) * pull * _size; var down = Ground(f.At) - f.At.y; f.At.y += down; f.Ankle.y += down; a = Model(f.Ankle); flat = new Vector2(a.x - socket.x, a.z - socket.z).sqrMagnitude; Dragged++; }
            need = Mathf.Max(need, socket.y - (a.y + Mathf.Sqrt(Mathf.Max(reach * reach - flat, 0.01f))));
        }
        _drop = Mathf.Lerp(_drop, need, 1f - Mathf.Exp((need > _drop ? -45f : -9f) * dt));
        hips.y -= _drop;

        void Put(int bone, Quaternion turn) => _turn[bone] = turn;
        Put(1, pelvis);
        Put(2, Quaternion.Slerp(pelvis, chest, 0.5f));
        Put(3, chest);
        Put(4, Quaternion.Slerp(chest, head, 0.5f));
        Put(5, head);
        Put(6, head);
        Arm(7, 10, new[] { 10 }, 11, 1f, chest, w, breath);
        Arm(17, 20, new[] { 20, 21 }, 22, -1f, chest, w, breath);

        // What is left of the pose he came from.
        if (_easing < 0f)
        {
            for (var i = 1; i <= 22; i++) if (i is <= 11 or >= 17) _ease[i] = _ease[i] * Quaternion.Inverse(_turn[i]);
            _easeP[1] -= hips;
            _easing = 0f;
        }
        var over = 1f;
        if (_easing < _easeTime)
        {
            _easing += dt;
            over = Smooth(_easing / _easeTime);
            for (var i = 1; i <= 22; i++) if (i is <= 11 or >= 17) _turn[i] = Quaternion.Slerp(_ease[i], Quaternion.identity, over) * _turn[i];
            hips += _easeP[1] * (1f - over);
        }

        for (var i = 0; i < _n; i++)
        {
            var up = _parent[i];
            if (i is >= 1 and <= 11 or >= 17 and <= 22) _r[i] = _turn[i] * _bindR[i];
            else if (i == 12) _r[i] = chest * Retarget.Trailing * _bindR[i];
            else if (i is >= 53 and <= 64) { if (i is 53 or 59) Leg(i == 53 ? _right : _left, hips); continue; }
            else _r[i] = up < 0 ? _bindR[i] : _r[up] * Quaternion.Inverse(_bindR[up]) * _bindR[i];
            _p[i] = up < 0 ? _bindP[i] : i == 1 ? hips : _p[up] + _r[up] * _localP[i];
            if (i is 7 or 17) _p[i] += chest * new Vector3(0f, 0.0025f * (1f - breath) * -1f, -0.004f); // shoulders back, and they rise with his breath
            if (i != 12) continue;
            var grip = new Vector3(_bindP[11].x, 0.60f, 0f);
            _p[i] = _p[11] + _turn[11] * (grip - _bindP[11]) + _r[i] * Quaternion.Inverse(_bindR[i]) * (_bindP[i] - grip);
        }
        for (var i = 0; i < _n; i++)
        {
            var up = _parent[i];
            localR[i] = up < 0 ? _r[i] : Quaternion.Inverse(_r[up]) * _r[i];
            localP[i] = up < 0 ? _p[i] : Quaternion.Inverse(_r[up]) * (_p[i] - _p[up]);
        }
    }

    /// An arm hangs; it goes against its own leg, the forearm a little after the upper arm, and less than other men's.
    private void Arm(int shoulder, int elbow, int[] forearm, int hand, float right, Quaternion chest, float w, float breath)
    {
        var own = right > 0f;
        var go = -right * w * Wave(_beat - 0.03f); // 1: as far to the front as it goes
        var late = -right * w * Wave(_beat - 0.10f);
        var wide = own ? 6.5f : 9f;
        wide *= 0.75f + 0.5f * Mathf.PerlinNoise(_clock * 0.35f, own ? 11.1f : 17.7f); // no two swings are the same
        var hid = Cloaked ? 1f - _guard : 0f;
        wide *= 1f - 0.40f * hid;
        var show = own ? 0f : Smooth(Show) * (1f - _guard);
        var ahead = 2f - 6f * hid + wide * go + (own ? 8f : 16f) * _guard + 0.7f * Breath(0.13f, right * 3f + 5f);
        var bend = 13f - 8f * hid + 4f * Mathf.Max(late, -0.6f) + (own ? 12f : 26f) * _guard - 0.8f * breath;
        var off = 4.5f - 7f * hid + (own ? 11f : 7f) * _guard + 0.5f * breath;
        (ahead, bend) = (Mathf.Lerp(ahead, 14f, show), Mathf.Lerp(bend, 62f, show));
        var facing = Quaternion.Slerp(Quaternion.identity, chest, 0.8f);
        Quaternion Out(float degrees) => Quaternion.AngleAxis(right * _side * degrees, Vector3.forward);
        var upper = facing * Out(off) * Forward(-ahead);
        var fore = facing * Out(off * 0.35f) * Quaternion.AngleAxis(-right * _side * 6f, Vector3.up) * Forward(-ahead - bend);
        var palm = facing * Out(off * 0.2f) * Forward(-(2f + wide * late * 1.1f + bend * 0.8f + (own ? 8f : 16f) * _guard));
        if (show > 0f)
        {
            var open = facing * Quaternion.AngleAxis(-right * _side * 18f * show, Vector3.up) * Quaternion.AngleAxis(84f * show, Vector3.forward) * Forward(-ahead - bend - 6f * show);
            palm = Quaternion.Slerp(palm, open, show);
            fore = Quaternion.Slerp(fore, facing * Quaternion.AngleAxis(-right * _side * 18f, Vector3.up) * Forward(-ahead - bend), show);
        }
        _turn[shoulder] = Quaternion.Slerp(chest, upper, 0.6f);
        _turn[shoulder + 1] = upper;
        _turn[shoulder + 2] = Quaternion.Slerp(upper, fore, 0.5f);
        foreach (var i in forearm) _turn[i] = i == 21 ? Quaternion.Slerp(fore, palm, 0.5f * show) : fore;
        _turn[hand] = palm;
    }

    /// Bends one leg so that the boot is where it was put, with the knee over it.
    private void Leg(Foot f, Vector3 hips)
    {
        var h = f.Hip;
        var yaw = Mathf.DeltaAngle(_yaw, f.Yaw);
        var boot = Quaternion.Euler(0f, yaw, 0f) * Quaternion.Euler(f.Pitch, 0f, 0f);
        _r[h] = _turn[1] * _bindR[h];
        _p[h] = hips + _turn[1] * (_bindP[h] - _bindP[1]);
        var from = hips + _turn[1] * (_bindP[h + 1] - _bindP[1]);
        var to = Model(f.Ankle);
        var d = to - from;
        var far = Mathf.Min(d.magnitude, 0.9985f * (_thigh + _calf));
        var way = d.normalized;
        var ahead = Quaternion.Euler(0f, yaw * 0.6f + Mathf.DeltaAngle(0f, _turn[1].eulerAngles.y) * 0.4f, 0f) * Vector3.forward;
        var out_ = (ahead - way * Vector3.Dot(ahead, way)).normalized;
        var along = (_thigh * _thigh - _calf * _calf + far * far) / (2f * far);
        var knee = from + way * along + out_ * Mathf.Sqrt(Mathf.Max(_thigh * _thigh - along * along, 0f));
        to = from + way * far;
        var thigh = Quaternion.LookRotation(knee - from, ahead) * Quaternion.Inverse(Quaternion.LookRotation(_bindP[h + 3] - _bindP[h + 1], Vector3.forward));
        var calf = Quaternion.LookRotation(to - knee, ahead) * Quaternion.Inverse(Quaternion.LookRotation(_bindP[h + 4] - _bindP[h + 3], Vector3.forward));
        _r[h + 1] = thigh * _bindR[h + 1]; _p[h + 1] = from;
        var seam = Quaternion.Slerp(thigh, calf, 0.5f);
        _r[h + 2] = seam * _bindR[h + 2]; _p[h + 2] = knee + seam * (_bindP[h + 2] - _bindP[h + 3]);
        _r[h + 3] = calf * _bindR[h + 3]; _p[h + 3] = knee;
        _r[h + 4] = boot * _bindR[h + 4]; _p[h + 4] = to;
        // The toes stay flat while the heel rises over them.
        var ball = new Vector3(_bindP[h + 4].x, 0.012f, _bindP[h + 4].z + Ball);
        var toe = f.Pitch > 0f ? Quaternion.Euler(0f, yaw, 0f) * Quaternion.Euler(f.Down ? f.Toes : Mathf.Lerp(f.Toes, f.Pitch, Smooth(f.U / 0.35f)), 0f, 0f) : boot;
        _r[h + 5] = toe * _bindR[h + 5];
        _p[h + 5] = to + boot * (ball - _bindP[h + 4]) + toe * (_bindP[h + 5] - ball);
    }
}
