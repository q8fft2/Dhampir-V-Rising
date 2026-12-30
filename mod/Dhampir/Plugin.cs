using System;
using System.Diagnostics;
using System.IO;
using BepInEx;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using UnityEngine;

namespace Dhampir;

[BepInPlugin(Id, Title, Version)]
public class Plugin : BasePlugin
{
    internal const string Id = "com.athbistudio.dhampir", Title = "Dhampir", Version = "1.0.0", Maker = "AthbiStudio";
    internal static ManualLogSource Logger;
    internal static bool IsServer;

    /// Everything he is made of: beside the library for a player; on the bench, where many builds share it, in BepInEx/dhampir.
#if BENCH
    internal static readonly string Home = Path.Combine(Paths.BepInExRootPath, "dhampir");
#else
    internal static readonly string Home = Path.GetDirectoryName(typeof(Plugin).Assembly.Location);
#endif

    public override void Load()
    {
        var server = Application.productName == "VRisingServer";
        if (server && Environment.GetEnvironmentVariable(Rehearsal) != null) { Process.GetCurrentProcess().Kill(); return; } // its files are made, and no world was asked for
        Log.LogInfo($"DHAMPIR loaded, side={(server ? "server" : "client")}, unity={Application.unityVersion}, game={Application.version}");
        // A private world runs in a server that this game starts, and that would take the loader's mark from it and start without any mod: he would not be in it.
        if (!server)
        {
            foreach (var mark in new[] { "DOORSTOP_DISABLE", "DOORSTOP_INITIALIZED" }) Environment.SetEnvironmentVariable(mark, null);
            try { Prepare(); } catch (Exception e) { Log.LogWarning($"DHAMPIR the server of private worlds is not prepared: {e.Message}"); }
        }
        Entry.Adopt(Log, server, (frame, late) => { Driver.Frame = frame; Driver.Late = late; });
        AddComponent<Driver>();
    }

    private const string Rehearsal = "DHAMPIR_REHEARSAL";

    /// The loader needs some minutes for a server's files, once and after each update of the game. The game waits 45 seconds for the server of
    /// a private world and then ends it, so those files would never be finished. They are made here, in the first start, which is long already.
    private void Prepare()
    {
        var folder = Path.Combine(Paths.GameRootPath, "VRising_Server");
        var (server, made) = (Path.Combine(folder, "VRisingServer.exe"), Path.Combine(folder, "BepInEx", "interop", "assembly-hash.txt"));
        if (!File.Exists(server) || !File.Exists(Path.Combine(folder, "winhttp.dll")) || !File.Exists(Path.Combine(folder, "BepInEx", "plugins", "Dhampir", "Dhampir.dll"))) { Log.LogWarning("DHAMPIR VRising_Server has no loader or no Dhampir in it: he will not be in private worlds"); return; }
        if (File.Exists(made) && File.GetLastWriteTimeUtc(made) >= File.GetLastWriteTimeUtc(Path.Combine(folder, "GameAssembly.dll"))) return;
        Log.LogMessage("Dhampir prepares private worlds. This is done once and takes some minutes; please leave the game open.");
        GC.Collect(); // the loader has just done the same for the game itself, and that takes much memory
        var clock = Stopwatch.StartNew();
        var how = new ProcessStartInfo(server, $"-batchMode -nographics -nolog -persistentDataPath \"{Path.Combine(Path.GetTempPath(), "Dhampir")}\"") { UseShellExecute = false, WorkingDirectory = folder };
        how.Environment[Rehearsal] = "1";
        using var it = Process.Start(how);
        if (!it.WaitForExit(15 * 60 * 1000)) it.Kill();
        if (File.Exists(made)) File.SetLastWriteTimeUtc(made, DateTime.UtcNow);
        Log.LogMessage($"Private worlds are {(File.Exists(made) ? "ready" : "not ready")} after {clock.Elapsed.TotalSeconds:F0} s.");
    }
}
