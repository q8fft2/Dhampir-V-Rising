using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using BepInEx;
using BepInEx.Unity.IL2CPP.Utils.Collections;
using UnityEngine;
using UnityEngine.Rendering;

namespace Dhampir;

/// Development and capture: films the finished frames of this game, as they appear on screen, into
/// BepInEx/dhampir/NAME.mp4, with the sound the game itself mixes for the player's speakers. Frames are read back
/// without stalling the game and piped to ffmpeg.
internal static class Recorder
{
    private const int Fps = 30;
    private static int W = 1280, H = 720;
    private static bool _on;

    internal static string Start(string name, float seconds, int height = 720)
    {
        if (_on) return "already recording";
        (W, H) = (height * 16 / 9, height);
        var host = Resources.FindObjectsOfTypeAll<MonoBehaviour>().FirstOrDefault(m => m.GetIl2CppType().Name == "Driver");
        if (host == null) return "no host component";
        _on = true;
        host.StartCoroutine(Film(Path.Combine(Paths.BepInExRootPath, "dhampir", name + ".mp4"), seconds).WrapToIl2Cpp());
        return $"recording {seconds:F0}s at {W}x{H} from {Screen.width}x{Screen.height}";
    }

    private static readonly ConcurrentQueue<float[]> Heard = new();
    private static IntPtr _ear, _master;
    private static volatile int _channels;
    private static int _rate;

    /// Runs on the engine's mixing thread: passes the mix on untouched and keeps a copy.
    [UnmanagedCallersOnly]
    private static unsafe int Hear(IntPtr state, float* input, float* output, uint length, int channels, int* outChannels)
    {
        var n = (int)length * channels;
        var copy = new float[n];
        for (var i = 0; i < n; i++) copy[i] = output[i] = input[i];
        _channels = channels;
        Heard.Enqueue(copy);
        return 0;
    }

    private static unsafe void Listen()
    {
        Heard.Clear();
        var system = Sound.Core;
        Fmod.FMOD_System_GetSoftwareFormat(system, out _rate, out _, out _);
        Fmod.FMOD_System_GetMasterChannelGroup(system, out _master);
        delegate* unmanaged<IntPtr, float*, float*, uint, int, int*, int> hear = &Hear;
        _ear = Fmod.Listener(system, (IntPtr)hear);
        Fmod.FMOD_ChannelGroup_AddDSP(_master, Fmod.Head, _ear);
    }

    [System.Diagnostics.Conditional("BENCH")] internal static void Deafen()
    {
        if (_ear == IntPtr.Zero) return;
        Fmod.FMOD_ChannelGroup_RemoveDSP(_master, _ear);
        Fmod.FMOD_DSP_Release(_ear);
        _ear = IntPtr.Zero;
    }

    /// What was heard, as raw 32-bit samples; returns how ffmpeg has to read them.
    private static string Keep(string file)
    {
        using var f = File.Create(file);
        while (Heard.TryDequeue(out var block)) f.Write(MemoryMarshal.AsBytes<float>(block));
        return $"-f f32le -ar {_rate} -ac {_channels} -i \"{file}\"";
    }

    private static void Ffmpeg(string arguments)
    {
        using var p = Process.Start(new ProcessStartInfo("ffmpeg", "-v error -y " + arguments) { UseShellExecute = false, CreateNoWindow = true });
        p.WaitForExit(60000);
    }

    /// Sound alone, for measuring: NAME.wav.
    internal static string Listen(string name, float seconds)
    {
        if (_on || _ear != IntPtr.Zero) return "already recording";
        Resources.FindObjectsOfTypeAll<MonoBehaviour>().First(m => m.GetIl2CppType().Name == "Driver").StartCoroutine(Only(Path.Combine(Paths.BepInExRootPath, "dhampir", name), seconds).WrapToIl2Cpp());
        return $"listening for {seconds:F0}s";
    }

    private static IEnumerator Only(string file, float seconds)
    {
        Listen();
        var end = Time.realtimeSinceStartup + seconds;
        while (Time.realtimeSinceStartup < end) yield return null;
        Deafen();
        Ffmpeg($"{Keep(file + ".f32")} -c:a pcm_s16le \"{file}.wav\"");
        File.Delete(file + ".f32");
        Plugin.Logger.LogInfo($"DHAMPIR CMD heard {file}.wav, {_channels} channels at {_rate}");
    }

    private static IEnumerator Film(string file, float seconds)
    {
        var picture = Path.ChangeExtension(file, ".silent.mp4");
        var info = new ProcessStartInfo("ffmpeg", $"-v error -y -use_wallclock_as_timestamps 1 -f rawvideo -pix_fmt rgba -s {W}x{H} -i - -r {Fps} {(H > 720 ? "-c:v h264_nvenc -preset p4 -rc vbr -cq 18 -b:v 0" : "-c:v libx264 -preset veryfast -crf 18")} -pix_fmt yuv420p \"{picture}\"")
        { UseShellExecute = false, RedirectStandardInput = true, CreateNoWindow = true };
        var ffmpeg = Process.Start(info);
        var frames = new BlockingCollection<byte[]>(20);
        int taken = 0, lost = 0;
        var writer = new Thread(() =>
        {
            try
            {
                foreach (var f in frames.GetConsumingEnumerable()) ffmpeg.StandardInput.BaseStream.Write(f, 0, f.Length);
                ffmpeg.StandardInput.Close();
            }
            catch (IOException) { } // ffmpeg ended early; the missing file says so
            ffmpeg.WaitForExit(60000);
            var raw = Path.ChangeExtension(file, ".f32");
            Ffmpeg($"-i \"{picture}\" {Keep(raw)} -map 0:v -map 1:a -c:v copy -c:a aac -b:a 224k -ac 2 -shortest \"{file}\"");
            File.Delete(raw);
            File.Delete(picture);
            Plugin.Logger.LogInfo($"DHAMPIR recorded {taken} frames, lost {lost}, {file}");
        }) { IsBackground = true };
        writer.Start();
        Listen();
        var screen = new RenderTexture(Screen.width, Screen.height, 0, RenderTextureFormat.ARGB32);
        var small = new RenderTexture(W, H, 0, RenderTextureFormat.ARGB32);
        var end = Time.realtimeSinceStartup + seconds;
        var next = 0f;
        while (Time.realtimeSinceStartup < end)
        {
            yield return new WaitForEndOfFrame();
            if (Time.realtimeSinceStartup < next) continue;
            next = Math.Max(next + 1f / Fps, Time.realtimeSinceStartup - 1f / Fps);
            ScreenCapture.CaptureScreenshotIntoRenderTexture(screen);
            Graphics.Blit(screen, small);
            AsyncGPUReadback.Request(small, 0, TextureFormat.RGBA32, (Il2CppSystem.Action<AsyncGPUReadbackRequest>)new Action<AsyncGPUReadbackRequest>(r =>
            {
                if (r.hasError || frames.IsAddingCompleted) { lost++; return; }
                var bytes = new byte[W * H * 4];
                Marshal.Copy(r.GetDataRaw(0), bytes, 0, bytes.Length);
                if (frames.TryAdd(bytes)) taken++; else lost++;
            }));
        }
        for (var i = 0; i < 6; i++) yield return null; // the last reads arrive a few frames late
        Deafen();
        frames.CompleteAdding();
        UnityEngine.Object.Destroy(screen);
        UnityEngine.Object.Destroy(small);
        _on = false;
    }
}
