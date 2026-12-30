using System;
using System.IO;
using System.Runtime.Loader;
using BepInEx;
using BepInEx.Logging;
using Unity.Entities;
using UnityEngine;
using UnityEngine.Rendering;

namespace Dhampir;

/// The mod's frame loop. It is kept apart from the Unity component so that, during development, a newer
/// build can take over a running game (console command "reload").
public static class Entry
{
    private static World _world;
    private static bool _replaced;
    private static Action<Action, Action> _install;
    private static Il2CppSystem.Action<ScriptableRenderContext, Il2CppSystem.Collections.Generic.List<Camera>> _beforeRender;

    public static void Adopt(ManualLogSource log, bool server, Action<Action, Action> install)
    {
        Plugin.Logger = log;
        Plugin.IsServer = server;
        _install = install;
        install(Frame, server ? null : Late);
        if (server) { Saves.Guard(); return; }
        Page.Guard();
        Script.Guard();
        Options.Guard();
        foreach (var o in Resources.FindObjectsOfTypeAll<GameObject>()) // leftovers of an earlier build
            if (o.name is "DhampirPuppet" or "DhampirAfterimage" or "DhampirThread" or "DhampirDark" && o.transform.parent == null) UnityEngine.Object.Destroy(o);
        _beforeRender = (Il2CppSystem.Action<ScriptableRenderContext, Il2CppSystem.Collections.Generic.List<Camera>>)new Action<ScriptableRenderContext, Il2CppSystem.Collections.Generic.List<Camera>>((_, _) => ClientView.HideHosts());
        RenderPipelineManager.add_beginContextRendering(_beforeRender);
    }

    public static void Frame()
    {
        if (!Plugin.IsServer) ClientTest.Tick();
        DevConsole.Tick(_world);
        if (_replaced) return; // a newer build owns the scene from here on
        if (_world == null || !_world.IsCreated)
        {
            _world = null;
            foreach (var w in World.s_AllWorlds)
                if (w.Name == (Plugin.IsServer ? "Server" : "Client_0"))
                {
                    _world = w;
                    Plugin.Logger.LogInfo($"DHAMPIR world {w.Name} found at {Time.realtimeSinceStartup:F0}s");
                }
            if (!Plugin.IsServer) Options.Tick(_world != null);
            if (_world == null) return;
        }
        PrefabRegistry.Tick(_world);
        if (Plugin.IsServer) { ServerTest.Tick(_world); Phases.Tick(_world); Wanderer.Tick(_world); Lens.Tick(_world); }
        else
        {
            var began = Measure.Now;
            ClientView.Tick(_world); began = Measure.Hitch("frame: view", began);
            Afterimage.Tick(); began = Measure.Hitch("frame: afterimage", began);
            Voice.Tick(); Silence.Tick(); Dark.Tick(); began = Measure.Hitch("frame: voice", began);
            Stage.Tick(); Watched.Tick(); Director.Tick(_world); Figure.Tick(); Relic.Tick(); Measure.Hitch("frame: camera", began);
        }
    }

    public static void Late()
    {
        if (_replaced || _world == null || !_world.IsCreated) return;
        var began = Measure.Now;
        ClientView.Late();
        Measure.Hitch("late", began);
    }

    /// Development only: hands the frame loop to BepInEx/dhampir/hot/Dhampir.dll.
    internal static string Reload()
    {
        var file = Path.Combine(Paths.BepInExRootPath, "dhampir", "hot", "Dhampir.dll");
        using var stream = new MemoryStream(File.ReadAllBytes(file));
        var next = new AssemblyLoadContext($"dhampir-{DateTime.Now.Ticks}").LoadFromStream(stream);
        if (!Plugin.IsServer) { RenderPipelineManager.remove_beginContextRendering(_beforeRender); ClientView.Clear(); Stage.Clear(); Figure.Clear(); Afterimage.Clear(); Leap.Clear(); Nightfall.End(); Dark.Clear(); Threads.Clear(); Voice.Clear(); Dialogue.Stop(); LeftHand.Clear(); Sound.Clear(); Silence.Clear(); ClientCommands.RestoreCanvases(); Director.Look(new[] { "look", "off" }); }
        else if (_world != null && _world.IsCreated) Wanderer.Reset(_world.EntityManager); // an errand lives in the old build's memory
        next.GetType("Dhampir.Entry").GetMethod("Adopt").Invoke(null, new object[] { Plugin.Logger, Plugin.IsServer, _install });
        _replaced = true;
        return "newer build is running";
    }
}
