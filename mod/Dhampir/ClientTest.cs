using System;
using System.IO;
using System.Linq;
using BepInEx;
using UnityEngine;
using UnityEngine.Rendering.HighDefinition;

namespace Dhampir;

/// Development check, enabled by DHAMPIR_TEST=menu: builds the model in front of the main menu camera
/// and saves frames rendered by the game itself.
internal static class ClientTest
{
#if BENCH
    private static readonly bool Enabled = Environment.GetEnvironmentVariable("DHAMPIR_TEST") == "menu";
#else
    private const bool Enabled = false;
#endif
    private static readonly string Dir = Path.Combine(Paths.BepInExRootPath, "dhampir");
    private static Puppet _puppet;
    private static float _start = -1f;
    private static int _shot;
    private static HDAdditionalLightData _light;
    private static readonly float[] Lux = { 9000f, 20000f, 20000f, 20000f };

    [System.Diagnostics.Conditional("BENCH")] internal static void Tick()
    {
        if (!Enabled) return;
        try
        {
            var cam = Camera.main;
            if (_puppet == null)
            {
                if (cam == null || Time.realtimeSinceStartup < 25f) return;
                Directory.CreateDirectory(Dir);
                var names = Resources.FindObjectsOfTypeAll<Shader>().Select(s => s.name).Distinct().OrderBy(s => s).ToArray();
                File.WriteAllLines(Path.Combine(Dir, "shaders.txt"), names);
                _puppet = ModelLibrary.Create(0);
                _puppet.Root.transform.localScale = Vector3.one * 1.65f;
                _puppet.Play("motion_00", true);
                var lamp = new GameObject("DhampirKeyLight");
                var basic = lamp.AddComponent<Light>();
                basic.type = LightType.Directional;
                basic.color = new Color(0.78f, 0.87f, 1f);
                _light = lamp.AddComponent<HDAdditionalLightData>();
                _start = Time.realtimeSinceStartup;
                Plugin.Logger.LogInfo($"DHAMPIR model built: parts={_puppet.Parts.Count} clips={_puppet.Clips.Count} camera={cam.name} at {cam.transform.position} shaders={names.Length}");
            }
            var t = cam.transform;
            _puppet.Root.transform.position = t.position + t.forward * 4f - t.up * 1f;
            _puppet.Root.transform.rotation = Quaternion.LookRotation(-t.forward, t.up) * Quaternion.Euler(0f, -25f, 0f);
            _light.transform.rotation = t.rotation * Quaternion.Euler(28f, 32f, 0f);
            _light.SetIntensity(Lux[Math.Min(_shot, 3)], LightUnit.Lux);
            _puppet.Play(new[] { "motion_00", "motion_00", "motion_03", "motion_05" }[Math.Min(_shot, 3)], true);
            _puppet.Step(Time.deltaTime);
            if (Time.realtimeSinceStartup - _start > 2f * (_shot + 1) && _shot < 4)
            {
                var file = Path.Combine(Dir, $"menu_{_shot++}.png");
                ScreenCapture.CaptureScreenshot(file);
                Plugin.Logger.LogInfo($"DHAMPIR frame {file}");
            }
            if (_shot == 4 && Time.realtimeSinceStartup - _start > 11f) { _shot++; Plugin.Logger.LogInfo("DHAMPIR menu test done"); }
        }
        catch (Exception e)
        {
            Plugin.Logger.LogError($"DHAMPIR menu test failed: {e}");
            _shot = 9;
            _start = float.MaxValue;
        }
    }
}
