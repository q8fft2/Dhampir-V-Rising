using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;

namespace Dhampir;

/// A rigged model built at run time from .glb files and posed by this mod.
internal sealed class Puppet
{
    internal readonly GameObject Root;
    internal readonly Dictionary<string, GameObject> Parts = new();
    internal readonly List<Glb.Clip> Clips;
    private readonly Dictionary<string, Transform> _bones = new();
    private readonly Transform[] _order;            // bones by index; parents come first
    private readonly Quaternion[] _restR, _nowR, _wasR; // rest pose, pose shown, pose shown the frame before
    private readonly Vector3[] _restP, _nowP, _wasP;
    private readonly Vector3[] _apartR, _apartP, _speedR, _speedP; // what a new motion still has to make up for, and how fast he was moving when it began
    private readonly Glb _skin;
    private readonly Dictionary<string, Matrix4x4> _rest; // bind poses by name
    private Retarget _retarget;
    private string _name;
    private Glb.Clip _clip;                          // set for the disc's motions, null for the game's
    private float _length, _time, _since = 9f, _blendTime = 0.15f, _frame = 1f / 60f, _face;
    private bool _loop, _pinned, _fresh;
    internal readonly Stride Gait;
    private readonly Cape _cape;
    internal Figure Figure { get; private set; } // how he is drawn; without it the old body shows
    internal float Rate = 1f; // playback speed of looping motions
    internal Bearing Bearing;  // applies to the game's clips only
    internal bool Lively = true; // off: the bearing is pressed on every moment of a loop, as it was before (Stage compares)

    private static readonly Dictionary<string, float> Paces = new();

    /// Metres of ground a clip covers per second on his own legs: how fast the planted sole moves back.
    internal float Pace(string clip, Bearing bearing)
    {
        if (Dancer.Shared == null || !Dancer.Shared.Has(clip)) return 0f;
        if (!Paces.TryGetValue(clip, out var pace))
        {
            Solver().Mirror = false;
            Paces[clip] = pace = Solver().Pace(clip, bearing);
            Plugin.Logger.LogInfo($"DHAMPIR pace of {clip}: {pace * Root.transform.lossyScale.y:F2} m/s");
        }
        return pace * Root.transform.lossyScale.y;
    }

    private Retarget Solver()
    {
        if (_retarget == null || !_retarget.Serves(Dancer.Shared)) _retarget = new Retarget(_skin, Dancer.Shared);
        return _retarget;
    }

    internal bool Alive => Root != null;
    internal Transform Bone(string name) => _bones[name];
    internal bool Finished => !_loop && _name != null && _time >= _length;

    /// skin: mesh, bones and texture. motion: the file that holds the clips, matched by bone name.
    internal Puppet(Glb skin, Glb motion, Material material, int layer)
    {
        Clips = motion.Clips;
        _skin = skin;
        _rest = skin.Bones.ToDictionary(b => b.Name, b => b.BindPose);
        Root = new GameObject("DhampirPuppet") { layer = layer };
        var bones = new Transform[skin.Bones.Count];
        for (var i = 0; i < bones.Length; i++)
        {
            bones[i] = new GameObject(skin.Bones[i].Name) { layer = layer }.transform;
            _bones[skin.Bones[i].Name] = bones[i];
        }
        for (var i = 0; i < bones.Length; i++)
        {
            var b = skin.Bones[i];
            bones[i].SetParent(b.Parent < 0 ? Root.transform : bones[b.Parent], false);
            bones[i].localPosition = b.Position;
            bones[i].localRotation = b.Rotation;
            bones[i].localScale = b.Scale;
        }
        var binds = skin.Bones.Select(b => b.BindPose).ToArray();
        foreach (var part in skin.Parts)
        {
            var mesh = new Mesh { name = part.Name, indexFormat = IndexFormat.UInt32 };
            mesh.vertices = part.Positions;
            mesh.normals = part.Normals;
            mesh.uv = part.Uv;
            mesh.boneWeights = part.Weights;
            mesh.bindposes = binds;
            mesh.triangles = part.Triangles;
            mesh.RecalculateTangents();
            mesh.RecalculateBounds();
            var go = new GameObject(part.Name) { layer = layer };
            go.transform.SetParent(Root.transform, false);
            var r = go.AddComponent<SkinnedMeshRenderer>();
            r.sharedMesh = mesh;
            r.bones = bones;
            r.rootBone = bones[0];
            r.sharedMaterial = material;
            r.updateWhenOffscreen = true;
            r.shadowCastingMode = ShadowCastingMode.On;
            Parts[part.Name] = go;
        }
        _order = bones;
        _restR = skin.Bones.Select(b => b.Rotation).ToArray();
        _restP = skin.Bones.Select(b => b.Position).ToArray();
        _nowR = _restR.ToArray(); _wasR = _restR.ToArray();
        _nowP = _restP.ToArray(); _wasP = _restP.ToArray();
        _apartR = new Vector3[_nowR.Length]; _apartP = new Vector3[_nowR.Length]; _speedR = new Vector3[_nowR.Length]; _speedP = new Vector3[_nowR.Length];
        Gait = new Stride(skin);
        _cape = new Cape(Root.transform, skin, _bones);
        Dress();
    }

    /// The drawn figure takes the place of the old body, whose bones go on carrying him.
    private void Dress()
    {
        if (Figure != null || !Figure.Ready) return;
        Figure = new Figure(Root.transform, _order, _skin, Root.layer);
        foreach (var part in Parts.Values) part.GetComponent<Renderer>().forceRenderingOff = true;
    }

    /// 0: the cape hangs, 1: something other than the wind holds it up.
    internal float Lift;

    /// 0: the sword is in the scabbard, 1: in his hand. In between it slides out and swings into the grip.
    internal float Drawn = 1f;
    private bool? _out;
    private float _drawnBefore;
    internal bool Ceremony; // the game itself sounds the sword he draws at the start of a fight

    /// The disc holds the sword twice: in the hand (part 1) and as a hilt above the scabbard (part 2).
    private void Wield()
    {
        var drawn = Drawn > 0f;
        if (Drawn < 1f && _drawnBefore >= 1f && _out == true) Sound.Play("sheathe", _bones["bone_23"].position, 0.7f, 5f, 40f);
        _drawnBefore = Drawn;
        if (_out != drawn)
        {
            if (_out == false && !Ceremony) Sound.Play("draw", _bones["bone_23"].position, 0.55f, 7f, 55f);
            _out = drawn;
            foreach (var (name, go) in Parts)
                if (name.StartsWith("part_1")) go.SetActive(drawn);
                else if (name.StartsWith("part_2")) go.SetActive(!drawn);
        }
        if (Drawn <= 0f || Drawn >= 1f) return;
        Transform sword = _bones["bone_12"], hand = _bones["bone_11"], back = _bones["bone_23"];
        Matrix4x4 swordRest = _rest["bone_12"], handRest = _rest["bone_11"], backRest = _rest["bone_23"];
        var grip = new Vector3(handRest.inverse.GetColumn(3).x, 0.60f, 0f);
        var bindR = Turn(swordRest.inverse);
        var hilt = back.TransformPoint(backRest.MultiplyPoint3x4(Retarget.Hilt));
        var onBack = back.rotation * Quaternion.Inverse(Turn(backRest.inverse)) * Retarget.Sheathed * bindR;
        if (Figure != null)
        {
            onBack = Figure.Back.rotation * Retarget.Sheathed * bindR;
            hilt = Figure.Back.TransformPoint(Retarget.Hilt - Figure.Hook);
        }
        var k = Mathf.Clamp01((Drawn - 0.35f) / 0.65f); // first straight out of the scabbard, then round
        var turned = Quaternion.Slerp(onBack, sword.rotation, k * k * (3f - 2f * k));
        var held = Vector3.Lerp(hilt, hand.TransformPoint(handRest.MultiplyPoint3x4(grip)), Drawn / 0.15f);
        sword.rotation = turned;
        sword.position = held + turned * Quaternion.Inverse(bindR) * ((Vector3)swordRest.inverse.GetColumn(3) - grip) * Root.transform.lossyScale.y;
    }

    private static Quaternion Turn(Matrix4x4 m) => Quaternion.LookRotation(m.GetColumn(2), m.GetColumn(1));

    /// name: motion_NN from the disc, or a clip of the game, carried over by Retarget; ~ at the end mirrors it.
    /// inStep: a loop that takes over from another one starts at the same point of the stride.
    internal bool Play(string name, bool loop, float blend = 0.15f, bool restart = false, bool inStep = false)
    {
        if (_name == name && !restart) return true;
        var disc = Clips.FirstOrDefault(c => c.Name == name);
        if (disc == null && (Dancer.Shared == null || !Dancer.Shared.Has(name.TrimEnd('~')))) return false;
        var first = _name == null;
        var walked = _name == Stride.Name;
        var phase = inStep && _loop && _length > 0f ? _time / _length : 0f;
        _name = name;
        _clip = disc;
        _length = disc?.Length ?? Dancer.Shared.Length(name.TrimEnd('~'));
        _loop = loop;
        _time = walked && inStep && disc == null ? Nearest() : phase * _length;
        _blendTime = Math.Max(0.01f, blend);
        _fresh = !first;
        _since = 9f;
        return true;
    }

    /// The moment of a loop in which the legs are nearest to where they are now.
    private float Nearest()
    {
        var best = float.MaxValue;
        var at = 0f;
        var r = new Quaternion[_nowR.Length];
        var p = new Vector3[_nowP.Length];
        var solver = Solver();
        solver.Mirror = _name.EndsWith('~');
        for (var i = 0; i < 16; i++)
        {
            Dancer.Shared.Pose(_name.TrimEnd('~'), _length * i / 16f);
            solver.Solve(r, p, Bearing);
            var off = 0f;
            foreach (var b in Legs) off += Quaternion.Angle(r[b], _nowR[b]);
            if (off < best) (best, at) = (off, _length * i / 16f);
        }
        return at;
    }

    private static readonly int[] Legs = { 54, 56, 60, 62 };

    /// The game gives a unit its whole speed in one frame and takes it back in one. A body does not start and stop like that:
    /// his comes after, by a hand's breadth on the road and hardly at all in a fight.
    internal Vector3 Lag { get; private set; }
    private Vector3 _pull, _stood;

    /// He stands, turns or walks of himself: see Stride. at, face: where the game has put and turned him; his body follows in its own time.
    internal void Walk(Vector3 at, float face, float guard, float dt, float blend = 0.35f)
    {
        dt = Mathf.Max(dt, 0.0001f); // a frame of no length would leave the springs without a number
        var root = Root.transform;
        var before = _name == Stride.Name ? _stood : at + Lag;
        if ((before - at).sqrMagnitude > 1f) { before = at; _pull = Vector3.zero; }
        var time = Mathf.Lerp(0.15f, 0.07f, guard);
        _stood = Vector3.SmoothDamp(before, at, ref _pull, time, 40f, Mathf.Max(dt, 0.0001f));
        _stood.y = at.y;
        Lag = _stood - at;
        root.position = _stood;
        if (_name != Stride.Name)
        {
            var first = _name == null;
            (_name, _clip, _length, _time, _loop, _fresh, _since) = (Stride.Name, null, 0f, 0f, true, false, 9f);
            if (!first) Gait.Begin(root, _nowR, _nowP, blend);
        }
        _face = face;
        Gait.Cloaked = Figure != null;
        Gait.Step(_stood, _pull, face, guard, root.lossyScale.y, dt);
        root.rotation = Quaternion.Euler(0f, Gait.Yaw, 0f);
    }

    /// He is somewhere else at once, and nothing of him notices: boots, cape, hair and stride go along.
    internal void Carry(Vector3 by)
    {
        _stood += by;
        for (var f = 0; f < 2; f++) { _held[f].At += by; _held[f].Was += by; }
        Gait.Carry(by);
        Figure?.Carry(by);
    }

    /// Pins the current motion to a point (0 to 1); Step then only advances the blend.
    internal void Seek(float fraction)
    {
        _time = fraction * _length;
        _pinned = true;
    }

    internal void Step(float dt)
    {
        if (_name == null) return;
        if (!_pinned) _time = Wrap(_time + dt * Rate, _length);
        _pinned = false;
        if (_fresh) // his present pose, and how it moves, before the new motion is asked for its own
            for (var i = 0; i < _order.Length; i++)
            {
                if (IsCape(i)) continue;
                (_speedR[i], _speedP[i]) = (Turn(_nowR[i] * Quaternion.Inverse(_wasR[i])) / _frame, (_nowP[i] - _wasP[i]) / _frame);
                (_wasR[i], _wasP[i]) = (_nowR[i], _nowP[i]);
            }
        else { Array.Copy(_nowR, _wasR, _nowR.Length); Array.Copy(_nowP, _wasP, _nowP.Length); }
        if (dt > 0.0001f) _frame = dt;
        if (_name != Stride.Name && dt > 0.0001f)
        {
            Lag *= Mathf.Exp(-5f * dt);
            var here = Root.transform.position;
            _pull = Vector3.Lerp(_pull, Vector3.ClampMagnitude((here - _stood) / dt, 4f), 1f - Mathf.Exp(-12f * dt));
            _stood = here;
        }
        if (_name == Stride.Name) Gait.Solve(_nowR, _nowP, _face, dt);
        else Sample();
        Join(dt);
        var began = Measure.Now;
        for (var i = 0; i < _order.Length; i++) _order[i].SetLocalPositionAndRotation(_nowP[i], _nowR[i]);
        if (Lively && _loop && _clip == null && MotionMap.IsRun(_name)) Grip(dt);
        else _held[0] = _held[1] = default;
        Look(dt);
        Extend();
        Tread(dt);
        Measure.Spend("write", began);
        began = Measure.Now;
        Dress();
        if (Figure != null)
        {
            Manner(dt);
            Figure.Step(dt);
        }
        else
        {
            _cape.Lift = Lift;
            _cape.Step(dt);
        }
        Wield();
        Measure.Spend("cape", began);
    }

    /// Off the road and out of a fight the cape is closed and he hardly blinks. It goes behind him when he runs or fights.
    private float _blink = 3f;
    internal static float Told = -1f; // development: the hand speaks this loudly
    internal static float Raised;     // for a film: his hand is held up, open, to whoever stands before him, and does nothing yet; above 1 it drinks
    internal static float RaisedTo = 0.16f; // how high
    internal static float Dozes = -1f; // for a film: whoever lives in his palm is out, and asleep; so loud he snores
    internal static float Shown = 0.55f; // and so far the hand is held out meanwhile
    internal static float Clenched = -1f; // for a film: his left hand is so far closed, over whoever is in it
    private float _raised;
    private float _show;
    internal bool Stirs;             // his hand is about to speak, or speaks
    internal bool Takes;             // his hand draws somebody to him
    internal bool Lurks;             // he only murmurs so far, from under the skin
    internal bool Asleep => Figure != null && Drawn <= 0f && Figure.Wake < (Lurks ? 0.28f : 0.6f); // nobody is in his palm yet; with the sword out he does not wait to be shown
    internal float Voice, HandVoice; // how loud he and his left hand speak just now
    internal float Shut = -0.45f;    // how closed the cape is when nothing is asked of him

    private void Manner(float dt)
    {
        var f = Figure;
        f.Armed = Drawn > 0f;
        f.Lift = Lift;
        (f.Pull, f.PullTo) = (Pull, Fingers);
        var runs = _loop && _clip == null && MotionMap.IsRun(_name);
        if (Told >= 0f) HandVoice = Told;
        _raised = Mathf.MoveTowards(_raised, Mathf.Min(Raised, 1f), dt * 1.3f);
        Takes |= Raised > 1f;
        var talks = HandVoice > 0.02f || Stirs;
        _show = Mathf.MoveTowards(_show, talks && Drawn <= 0f ? 2.4f : 0f, dt * (talks ? 1.9f : 1f)); // it stays out through its own pauses
        Gait.Show = Mathf.Clamp01(_show);
        if (Dozes >= 0f || Clenched >= 0f) Gait.Show = Mathf.Max(Gait.Show, Shown);
        f.Way = Cloth is { } cloth ? cloth : Drawn > 0.02f ? 1f : runs ? 0.9f : Mathf.Lerp(Shut, 0.45f, Gait.Show);
        f.Grip = Mathf.MoveTowards(f.Grip, Drawn > 0f ? 1f : 0f, dt * 9f);
        f.Fist = Mathf.MoveTowards(f.Fist, Drawn > 0.5f && HandVoice < 0.02f && Reach < 0.1f && !Takes && f.Wake < 0.12f ? 0.55f : 0f, dt * 5f);
        f.Palm = Mathf.MoveTowards(f.Palm, talks || _show > 0f || Reach > 0.1f || _raised > 0.1f || Takes || f.Wake > 0.3f ? 1f : 0f, dt * (Takes ? 8f : 4f));
        f.Mouth = Mathf.Lerp(f.Mouth, Mathf.Clamp01(Voice * 1.3f), 1f - Mathf.Exp(-22f * dt));
        Lodger(f, talks, dt);
        if (Dozes >= 0f)
        {
            // In, long, with the mouth open; out, short.
            var breath = Mathf.Repeat(Time.time, 3.4f);
            (f.Wake, f.Squint, f.Leer, f.Brow, f.Palm) = (1f, 1f, 0f, 0.15f, 1f);
            f.Speak = Dozes * (breath < 1.5f ? Mathf.Sin(breath / 1.5f * Mathf.PI) : breath is > 1.8f and < 2.6f ? 0.35f * Mathf.Sin((breath - 1.8f) / 0.8f * Mathf.PI) : 0f);
        }
        if (Clenched >= 0f) (f.Fist, f.Palm) = (Clenched, 1f - Clenched);
        _blink -= dt;
        if (_blink < -0.17f) _blink = Drawn > 0f ? UnityEngine.Random.Range(5f, 11f) : UnityEngine.Random.Range(3.5f, 9f);
        f.Lids = _blink > 0f ? 0f : _blink > -0.05f ? -_blink / 0.05f : _blink > -0.09f ? 1f : Mathf.Clamp01((_blink + 0.17f) / 0.08f);
    }

    private float _wink = 2f, _heard, _smirk, _lift;

    /// Who lives in his palm. The skin is bare until he comes: he rises out of it with his eyes closed, opens them, and only then
    /// speaks; he has said his word before the hand is lowered, and sinks back first. Between two words he smirks. If all he does at
    /// first is murmur, he does it from under the skin, as a few wrinkles, and comes out with the word.
    private void Lodger(Figure f, bool talks, float dt)
    {
        var drinks = Reach > 0.45f || Takes;
        var awake = talks || drinks || _show > 1.6f;
        if (f.Wake <= 0f) f.Hangs = Hangs(Reach > 0.1f || _raised > 0.1f);
        f.Wake = Mathf.MoveTowards(f.Wake, !awake ? 0f : Lurks && !drinks ? Mathf.Max(f.Wake, 0.3f) : 1f, dt * (drinks ? 4.5f : awake ? 1.3f : Drawn > 0.5f ? 2.4f : 1.05f));
        f.Drink = Mathf.Lerp(f.Drink, drinks ? 1f : 0f, 1f - Mathf.Exp(-(drinks ? 13f : 8f) * dt));
        f.Speak = Mathf.Lerp(f.Speak, Mathf.Clamp01(HandVoice * 1.35f) * (1f - f.Drink), 1f - Mathf.Exp(-26f * dt));
        // A word that starts loud lifts his brows; silence leaves him pleased with himself.
        if (HandVoice > _heard + 0.35f) _lift = UnityEngine.Random.Range(0.35f, 1f);
        _heard = Mathf.Lerp(_heard, HandVoice, 1f - Mathf.Exp(-6f * dt));
        _lift *= Mathf.Exp(-2.4f * dt);
        f.Brow = Mathf.Lerp(f.Brow, _lift + 0.25f * (Mathf.PerlinNoise(Time.time * 0.9f, 4.4f) - 0.4f), 1f - Mathf.Exp(-12f * dt));
        _smirk = Mathf.MoveTowards(_smirk, HandVoice > 0.05f ? 0.2f : 1f, dt * (HandVoice > 0.05f ? 5f : 2.2f));
        f.Leer = _smirk * f.Wake * (1f - f.Drink);
        _wink -= dt;
        if (_wink < -0.2f) _wink = UnityEngine.Random.Range(1.6f, 5f);
        var blink = _wink > 0f ? 0f : _wink > -0.06f ? -_wink / 0.06f : Mathf.Clamp01((_wink + 0.2f) / 0.1f);
        f.Squint = Mathf.Max(blink, 1f - Mathf.SmoothStep(0f, 1f, awake ? (f.Wake - 0.62f) / 0.38f : (f.Wake - 0.80f) / 0.20f)) * (1f - f.Drink);
    }

    /// He comes the right way up for whoever watches. The hand he speaks or draws with points ahead and a little down, the hand that
    /// drinks a whole field points to the sky; if that is downwards to them, his brows are at the wrist.
    private bool Hangs(bool up)
    {
        var cam = Director.Lens ?? Camera.main;
        return !up && cam != null && Vector3.Dot(Root.transform.rotation * new Vector3(0f, -0.14f, 0.99f), cam.transform.up) < 0f;
    }

    private static bool IsCape(int bone) => bone is >= 25 and <= 52;

    /// The shortest turn as an axis whose length is its angle in degrees.
    private static Vector3 Turn(Quaternion q)
    {
        q.ToAngleAxis(out var angle, out var axis);
        if (angle > 180f) angle -= 360f;
        return Mathf.Abs(angle) < 0.001f || float.IsInfinity(axis.x) ? Vector3.zero : axis * angle;
    }

    /// A new motion runs from its first frame, and what still parts him from it dies away with the momentum he had:
    /// no limb stops dead because another motion was chosen.
    private void Join(float dt)
    {
        if (_fresh)
        {
            _fresh = false;
            _since = 0f;
            for (var i = 0; i < _order.Length; i++)
            {
                if (IsCape(i)) continue;
                _apartR[i] = Turn(_wasR[i] * Quaternion.Inverse(_nowR[i]));
                _apartP[i] = _wasP[i] - _nowP[i];
                _speedR[i] = Vector3.ClampMagnitude(_speedR[i] * 0.6f, 500f);
                _speedP[i] = Vector3.ClampMagnitude(_speedP[i] * 0.6f, 1.5f);
            }
        }
        if (_since > _blendTime * 1.6f) return;
        _since += dt;
        var quick = 5f / _blendTime;
        var left = Mathf.Exp(-quick * _since);
        for (var i = 0; i < _order.Length; i++)
        {
            if (IsCape(i)) continue;
            var turn = (_apartR[i] + (_speedR[i] + _apartR[i] * quick) * _since) * left;
            var angle = turn.magnitude;
            if (angle > 0.01f) _nowR[i] = Quaternion.AngleAxis(angle, turn / angle) * _nowR[i];
            _nowP[i] += (_apartP[i] + (_speedP[i] + _apartP[i] * quick) * _since) * left;
        }
    }

    private struct Held
    {
        internal bool Down;
        internal float For;           // how long it has been down, or up
        internal Vector3 At, Off;     // the spot of the ground under the ball of the boot; how far the boot is from where the clip has it
        internal Vector3 Was, Speed;  // where the clip had it the frame before; how fast that distance changes in the air
    }
    private readonly Held[] _held = new Held[2];
    private static readonly int[] Thighs = { 54, 60 };
    private const float Ball = 0.079f; // from the ankle to the ball of the boot

    /// No clip of a run sets its boots down at the speed of this ground. While a boot carries him it stays on its spot,
    /// the leg follows, and what this parted it from the clip is made up for in the air.
    private void Grip(float dt)
    {
        var size = Root.transform.lossyScale.y;
        var ground = Root.transform.position.y;
        for (var f = 0; f < 2; f++)
        {
            ref var h = ref _held[f];
            var at = Thighs[f];
            Transform thigh = _order[at], seam = _order[at + 1], calf = _order[at + 2], ankle = _order[at + 3];
            Vector3 a = thigh.position, b = calf.position, c = ankle.position;
            var boot = ankle.rotation;
            var bind = _rest[Feet[f]].inverse;
            var turned = boot * Quaternion.Inverse(Turn(bind));
            var high = ((Vector3)bind.GetColumn(3)).y;
            var ball = c + turned * new Vector3(0f, -high, Ball) * size;
            var heel = c + turned * new Vector3(0f, -high, -0.057f) * size;
            var low = (Mathf.Min(ball.y, heel.y) - ground) / size;
            h.For += dt;
            if (!h.Down && low < 0.012f && h.For > 0.08f) (h.Down, h.For, h.At) = (true, 0f, ball + h.Off);
            else if (h.Down && (low > 0.022f || h.For > 0.6f))
            {
                (h.Down, h.For) = (false, 0f);
                h.Speed = Vector3.ClampMagnitude((h.Was - ball) / Mathf.Max(dt, 0.001f), 4f); // it leaves the ground from rest, whatever the clip is doing
                h.Speed.y = 0f;
            }
            h.Was = ball;
            if (h.Down)
            {
                var off = h.At - ball;
                off.y = 0f;
                // It is caught within a few hundredths of a second, not nailed down in the middle of its flight.
                var caught = 1f - Mathf.Exp(-60f * dt);
                if (h.For < 0.06f) h.At = Vector3.Lerp(h.At, ball + h.Off, 1f - Mathf.Clamp01(h.For / 0.06f));
                h.Off = Vector3.Lerp(h.Off, Vector3.ClampMagnitude(off, 0.17f * size), h.For < 0.06f ? caught : 1f);
            }
            else h.Off = Vector3.SmoothDamp(h.Off, Vector3.zero, ref h.Speed, 0.13f, 20f, Mathf.Max(dt, 0.0001f));
            var to = c + h.Off + Vector3.up * Mathf.Max(0f, -low * size); // and it does not sink into the ground
            if ((to - c).sqrMagnitude < 1e-6f) continue;

            float upper = (b - a).magnitude, lower = (c - b).magnitude;
            var way = to - a;
            var far = Mathf.Min(way.magnitude, 0.999f * (upper + lower));
            way = way.normalized;
            var bent = b - a;
            bent -= way * Vector3.Dot(bent, way);
            if (bent.sqrMagnitude < 1e-5f) { bent = Root.transform.forward; bent -= way * Vector3.Dot(bent, way); }
            var along = (upper * upper - lower * lower + far * far) / (2f * far);
            var knee = a + way * along + bent.normalized * Mathf.Sqrt(Mathf.Max(upper * upper - along * along, 0f));
            to = a + way * far;
            var first = Quaternion.FromToRotation(b - a, knee - a);
            var second = Quaternion.FromToRotation(c - b, to - knee);
            Quaternion thighTurn = first * thigh.rotation, seamTurn = Quaternion.Slerp(first, second, 0.5f) * seam.rotation, calfTurn = second * calf.rotation;
            thigh.rotation = thighTurn;
            seam.rotation = seamTurn;
            calf.SetPositionAndRotation(knee, calfTurn);
            ankle.SetPositionAndRotation(to, boot);
            for (var i = at; i < at + 4; i++) (_nowR[i], _nowP[i]) = (_order[i].localRotation, _order[i].localPosition); // the next motion starts from what was shown
        }
    }

    internal string Name => _name ?? "";
    /// Development: how high his ankles and his hip are above the ground, in his own size.
    internal (float Right, float Left, float Hip) Heights(float ground)
    {
        var size = Root.transform.lossyScale.y;
        return ((_bones[Feet[0]].position.y - ground) / size, (_bones[Feet[1]].position.y - ground) / size, (_order[Thighs[0]].position.y - ground) / size);
    }

    /// Where the voices come from: his mouth, and the palm of his left hand.
    internal Vector3 Mouth(bool his) => _bones[his ? "bone_05" : "bone_21"].position;
    internal Transform Hand => _bones["bone_21"];
    internal float CapeSpeed => Figure?.CapeSpeed ?? _cape.Speed;

    private static readonly string[] Feet = { "bone_57", "bone_63" };
    private readonly bool[] _up = new bool[2];
    private readonly float[] _soleBefore = new float[2];
    private float _stepped;
    private int _step;

    /// On the road his heaviest step. In a blow the foot comes down many times faster, and a boot as loud as the sword
    /// at the same instant is only noise: there the sword is heard, and the boot under it.
    private const float Stamp = 0.55f;

    /// A boot is heard when it comes down, whatever motion brought it there; not when he falls from the sky, which has its own sound.
    private void Tread(float dt)
    {
        if (Leap.Airborne || Time.time - Leap.Fell < 0.35f) return;
        _stepped += dt;
        var size = Root.transform.lossyScale.y;
        for (var f = 0; f < 2; f++)
        {
            var above = (_bones[Feet[f]].position.y - Root.transform.position.y) / size - _rest[Feet[f]].inverse.GetColumn(3).y;
            var falling = (_soleBefore[f] - above) * size / Mathf.Max(dt, 0.001f); // metres a second
            _soleBefore[f] = above;
            if (above > 0.035f) _up[f] = true;
            if (!_up[f] || above > 0.018f) continue;
            _up[f] = false;
            if (_stepped < 0.13f) continue;
            _stepped = 0f;
            Sound.Play($"step{_step = (_step + UnityEngine.Random.Range(1, 5)) % 5}", _bones[Feet[f]].position, Mathf.Clamp(0.35f + falling * 0.25f, 0.35f, Stamp), 5f, 45f, UnityEngine.Random.Range(0.94f, 1.05f));
        }
    }

    internal float Upright;          // 0 to 1: how much of the head's carriage is his and not the motion's
    internal float Reach, Bow;       // 0 to 1: his left hand is raised, open, towards what he faces; degrees his head is bent forward (or lifted)
    internal float Pull;             // how strongly his cape and hair are drawn to that hand, m/s2
    internal float? Cloth;           // how the cape is held, whatever his state would have
    internal Vector3 Fingers => Figure != null ? Figure.Maw : _bones["bone_22"].position + _bones["bone_22"].rotation * Quaternion.Inverse(Turn(_rest["bone_22"].inverse)) * new Vector3(0f, -0.05f, 0f) * Root.transform.lossyScale.y;

    /// The hand goes up, open, the palm to whoever stands before him. Whatever the rest of him does goes on.
    private void Extend()
    {
        var reach = Mathf.Max(Reach, Mathf.SmoothStep(0f, 1f, _raised));
        if (reach <= 0.001f) return;
        Transform upper = _bones["bone_18"], elbow = _bones["bone_20"], twist = _bones["bone_21"], hand = _bones["bone_22"];
        var root = Root.transform.rotation;
        var to = root * new Vector3(-0.16f, _raised > 0f && Reach < 0.01f ? RaisedTo : 0.16f, 1f).normalized;
        void Aim(Transform joint, Transform end, Vector3 way) { var now = (end.position - joint.position).normalized; joint.rotation = Quaternion.FromToRotation(now, Vector3.Slerp(now, way, reach)) * joint.rotation; }
        Aim(upper, elbow, (to + root * new Vector3(-0.10f, -0.22f, 0f)).normalized);
        Aim(elbow, hand, to);
        var up = root * new Vector3(0f, 0.97f, 0.26f).normalized; // his fingers point up, a little towards them
        var normal = Vector3.Cross(root * Vector3.left, up).normalized; // out of his palm
        if (Vector3.Dot(normal, root * Vector3.forward) < 0f) normal = -normal;
        var open = Quaternion.LookRotation(Vector3.Cross(normal, -up), -up) * Turn(_rest["bone_22"].inverse);
        twist.rotation = Quaternion.Slerp(twist.rotation, Quaternion.LookRotation(Vector3.Cross(normal, -to), -to) * Turn(_rest["bone_21"].inverse), reach * 0.5f);
        hand.rotation = Quaternion.Slerp(hand.rotation, open, reach);
    }

    /// What his eyes are on; without it his head does what the motion says.
    internal Vector3? Gaze;
    private float _yaw, _pitch, _nod = 9f;
    internal void Nod() => _nod = -0.9f; // the beat before he answers a courtesy

    /// The head turns, and the neck a little: slowly, and never further than a man can.
    private void Look(float dt)
    {
        var (yaw, pitch) = (0f, 0f);
        if (Gaze is Vector3 to)
        {
            var d = Quaternion.Inverse(Root.transform.rotation) * (to - _bones["bone_05"].position);
            yaw = Mathf.Atan2(d.x, d.z) * Mathf.Rad2Deg;
            yaw = Mathf.Abs(yaw) > 120f ? 0f : Mathf.Clamp(yaw, -70f, 70f); // what is behind him he does not turn for
            pitch = Mathf.Clamp(-Mathf.Atan2(d.y, new Vector2(d.x, d.z).magnitude) * Mathf.Rad2Deg, -14f, Figure != null ? 4f : 14f); // he looks down with his eyes, not with the brim
        }
        var k = 1f - Mathf.Exp(-2.6f * dt);
        _yaw = Mathf.Lerp(_yaw, yaw, k);
        _pitch = Mathf.Lerp(_pitch, pitch, k);
        _nod += dt;
        if (Upright > 0f) // whatever the motion makes of his head, it is carried as he carries it: to the front, bent by Bow
        {
            var head = _bones["bone_05"];
            head.rotation = Quaternion.Slerp(head.rotation, Quaternion.AngleAxis(Bow, Root.transform.right) * Root.transform.rotation * Quaternion.Inverse(Turn(_rest["bone_05"].inverse)), Upright);
            return;
        }
        var bow = _nod is > 0f and < 2.6f ? 17f * Mathf.SmoothStep(0f, 1f, Mathf.Min(_nod / 0.8f, (2.6f - _nod) / 1.1f)) : 0f;
        bow += Bow;
        if (Mathf.Abs(_yaw) < 0.3f && Mathf.Abs(_pitch) < 0.3f && bow == 0f) return;
        var up = Root.transform.up;
        if (bow != 0f) _bones["bone_04"].rotation = Quaternion.AngleAxis(bow * 0.5f, Root.transform.right) * _bones["bone_04"].rotation;
        _bones["bone_04"].rotation = Quaternion.AngleAxis(_yaw * 0.35f, up) * _bones["bone_04"].rotation;
        _bones["bone_05"].rotation = Quaternion.AngleAxis(_yaw * 0.65f, up) * Quaternion.AngleAxis(_pitch + bow, Quaternion.AngleAxis(_yaw * 0.35f, up) * Root.transform.right) * _bones["bone_05"].rotation;
    }

    private void Sample()
    {
        if (_clip == null)
        {
            if (Dancer.Shared == null) return; // the player's model is being replaced; hold the last pose
            var t = Measure.Now;
            Dancer.Shared.Pose(_name.TrimEnd('~'), _time);
            Measure.Spend("pose", t);
            t = Measure.Now;
            Solver().Mirror = _name.EndsWith('~');
            Solver().Solve(_nowR, _nowP, Bearing, _loop && Lively ? Solver().Mean(_name.TrimEnd('~')) : null);
            Measure.Spend("solve", t);
            return;
        }
        for (var i = 0; i < _order.Length; i++)
        {
            var bone = _skin.Bones[i].Name;
            _nowR[i] = _clip.Rotations.TryGetValue(bone, out var r) ? Rotation(r, _time) : _restR[i];
            _nowP[i] = _clip.Positions.TryGetValue(bone, out var p) ? Position(p, _time) : _restP[i];
        }
    }

    private float Wrap(float t, float length) => _loop && length > 0f ? t % length : Math.Min(t, length);

    private static (int, int, float) Find(float[] times, float t)
    {
        if (t <= times[0]) return (0, 0, 0f);
        for (var i = 1; i < times.Length; i++)
            if (t < times[i]) return (i - 1, i, (t - times[i - 1]) / (times[i] - times[i - 1]));
        return (times.Length - 1, times.Length - 1, 0f);
    }

    private static Quaternion Rotation(Glb.Track k, float t)
    {
        var (a, b, f) = Find(k.Times, t);
        return a == b ? k.Rotations[a] : Quaternion.Slerp(k.Rotations[a], k.Rotations[b], f);
    }

    private static Vector3 Position(Glb.Track k, float t)
    {
        var (a, b, f) = Find(k.Times, t);
        return a == b ? k.Positions[a] : Vector3.Lerp(k.Positions[a], k.Positions[b], f);
    }
}
