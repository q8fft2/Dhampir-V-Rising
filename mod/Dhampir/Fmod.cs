using System;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using UnityEngine;

namespace Dhampir;

/// The few functions of the game's own sound engine that are needed, called directly in the library the game has
/// already loaded. Every handle is checked by the engine itself: a sound that has ended answers with an error.
internal static class Fmod
{
    internal const uint Loop = 2, Flat = 8, Spatial = 16, Sample = 256, Tapered = 8388608;
    internal const int LowPass = 20, Reverb = 19;      // FMOD.DSP_TYPE
    internal const int Head = -1, Tail = -3;           // ends of a group's chain: Tail comes first, Head last

    [StructLayout(LayoutKind.Sequential)]
    internal struct Vec
    {
        internal float X, Y, Z;
        internal static Vec Of(Vector3 v) => new() { X = v.x, Y = v.y, Z = v.z };
        internal Vector3 Unity => new(X, Y, Z);
    }

    // Looking through the modules of the process takes an eighth of a second, and every function asks once: the answer is kept.
    private static IntPtr _library;
    static Fmod() => NativeLibrary.SetDllImportResolver(Assembly.GetExecutingAssembly(), (name, _, _) =>
    {
        if (name != Dll) return IntPtr.Zero;
        if (_library == IntPtr.Zero) _library = NativeLibrary.Load(Process.GetCurrentProcess().Modules.Cast<ProcessModule>().First(m => m.ModuleName.Equals("fmodstudio.dll", StringComparison.OrdinalIgnoreCase)).FileName);
        return _library;
    });

    private const string Dll = "fmodstudio";
    [DllImport(Dll)] private static extern int FMOD_System_CreateSound(IntPtr system, byte[] name, uint mode, IntPtr info, out IntPtr sound);
    [DllImport(Dll)] internal static extern int FMOD_Sound_Release(IntPtr sound);
    [DllImport(Dll)] internal static extern int FMOD_System_PlaySound(IntPtr system, IntPtr sound, IntPtr group, int paused, out IntPtr channel);
    [DllImport(Dll)] private static extern int FMOD_System_CreateChannelGroup(IntPtr system, byte[] name, out IntPtr group);
    [DllImport(Dll)] internal static extern int FMOD_System_GetMasterChannelGroup(IntPtr system, out IntPtr group);
    [DllImport(Dll)] internal static extern int FMOD_System_CreateDSPByType(IntPtr system, int type, out IntPtr dsp);
    [DllImport(Dll)] internal static extern int FMOD_System_CreateDSP(IntPtr system, IntPtr description, out IntPtr dsp);
    [DllImport(Dll)] internal static extern int FMOD_System_Get3DListenerAttributes(IntPtr system, int listener, out Vec at, out Vec velocity, out Vec forward, out Vec up);
    [DllImport(Dll)] internal static extern int FMOD_System_GetSoftwareFormat(IntPtr system, out int rate, out int mode, out int raw);
    [DllImport(Dll)] internal static extern int FMOD_System_GetVersion(IntPtr system, out uint version);
    [DllImport(Dll)] internal static extern int FMOD_ChannelGroup_AddGroup(IntPtr group, IntPtr child, int propagate, out IntPtr connection);
    [DllImport(Dll)] internal static extern int FMOD_ChannelGroup_AddDSP(IntPtr group, int index, IntPtr dsp);
    [DllImport(Dll)] internal static extern int FMOD_ChannelGroup_RemoveDSP(IntPtr group, IntPtr dsp);
    [DllImport(Dll)] internal static extern int FMOD_ChannelGroup_SetVolume(IntPtr group, float volume);
    [DllImport(Dll)] internal static extern int FMOD_ChannelGroup_Stop(IntPtr group);
    [DllImport(Dll)] internal static extern int FMOD_ChannelGroup_Release(IntPtr group);
    [DllImport(Dll)] internal static extern int FMOD_DSP_SetParameterFloat(IntPtr dsp, int index, float value);
    [DllImport(Dll)] internal static extern int FMOD_DSP_SetActive(IntPtr dsp, int active);
    [DllImport(Dll)] internal static extern int FMOD_DSP_GetActive(IntPtr dsp, out int active);
    [DllImport(Dll)] internal static extern int FMOD_DSP_GetParameterFloat(IntPtr dsp, int index, out float value, IntPtr text, int length);
    [DllImport(Dll)] internal static extern int FMOD_DSP_Release(IntPtr dsp);
    [DllImport(Dll)] internal static extern int FMOD_Channel_Set3DAttributes(IntPtr channel, ref Vec at, ref Vec velocity);
    [DllImport(Dll)] internal static extern int FMOD_Channel_Set3DMinMaxDistance(IntPtr channel, float min, float max);
    [DllImport(Dll)] internal static extern int FMOD_Channel_SetVolume(IntPtr channel, float volume);
    [DllImport(Dll)] internal static extern int FMOD_Channel_SetPitch(IntPtr channel, float pitch);
    [DllImport(Dll)] internal static extern int FMOD_Channel_SetPaused(IntPtr channel, int paused);
    [DllImport(Dll)] internal static extern int FMOD_Channel_Stop(IntPtr channel);
    [DllImport(Dll)] internal static extern int FMOD_Channel_GetPosition(IntPtr channel, out uint position, uint unit);
    [DllImport(Dll)] internal static extern int FMOD_Channel_GetAudibility(IntPtr channel, out float audibility);

    internal static IntPtr Sound(IntPtr system, string file, uint mode)
    {
        var r = FMOD_System_CreateSound(system, Encoding.UTF8.GetBytes(file + "\0"), mode, IntPtr.Zero, out var sound);
        if (r == 0) return sound;
        Plugin.Logger.LogWarning($"DHAMPIR sound {file}: engine error {r}");
        return IntPtr.Zero;
    }

    internal static IntPtr Group(IntPtr system, string name)
    {
        FMOD_System_CreateChannelGroup(system, Encoding.UTF8.GetBytes(name + "\0"), out var group);
        return group;
    }

    internal static IntPtr Effect(IntPtr system, IntPtr group, int type, int index)
    {
        var made = FMOD_System_CreateDSPByType(system, type, out var dsp);
        var added = FMOD_ChannelGroup_AddDSP(group, index, dsp);
        FMOD_DSP_SetActive(dsp, 1); // made on its own, an effect sleeps until told otherwise
        if (made != 0 || added != 0) Plugin.Logger.LogWarning($"DHAMPIR effect {type}: engine errors {made} {added}");
        return dsp;
    }

    /// A DSP of our own that only listens: the engine calls read on its mixing thread.
    internal static IntPtr Listener(IntPtr system, IntPtr read)
    {
        var d = Marshal.AllocHGlobal(256); // FMOD_DSP_DESCRIPTION, 216 bytes, zero where unused
        for (var i = 0; i < 256; i += 8) Marshal.WriteInt64(d, i, 0);
        Marshal.WriteInt32(d, 0, 110);      // plug-in interface of the engine's 2.x line
        Marshal.Copy(Encoding.ASCII.GetBytes("dhampir ear"), 0, d + 4, 11);
        Marshal.WriteInt32(d, 40, 1);       // one input, one output
        Marshal.WriteInt32(d, 44, 1);
        Marshal.WriteIntPtr(d, 72, read);
        var r = FMOD_System_CreateDSP(system, d, out var dsp);
        Marshal.FreeHGlobal(d);
        FMOD_DSP_SetActive(dsp, 1);
        if (r != 0) Plugin.Logger.LogWarning($"DHAMPIR ear: engine error {r}");
        return dsp;
    }
}
