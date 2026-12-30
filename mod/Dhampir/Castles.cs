using System.Collections.Generic;
using ProjectM;
using ProjectM.CastleBuilding;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace Dhampir;

/// Whose ground is this? The world has 147 plots a castle can stand on; one belongs to somebody once it has a heart.
internal static class Castles
{
    private static readonly Dictionary<(int, int), Entity> Ground = new(); // block of 5 m -> its plot
    private static World _world;
    private static float _next;

    internal static bool Open; // for a film: as if nobody had claimed anything

    /// The plot under this place, if a vampire has claimed it; none otherwise.
    internal static Entity Claimed(World world, float3 at)
    {
        if (Open) return Entity.Null;
        if (world != _world || Ground.Count == 0) Read(world);
        var plot = Ground.GetValueOrDefault(Block(at));
        return plot != Entity.Null && world.EntityManager.Exists(plot) && world.EntityManager.GetComponentData<CastleTerritory>(plot).CastleHeart != Entity.Null ? plot : Entity.Null;
    }

    private static (int, int) Block(float3 at) => ((int)math.floor((at.x + 3200f) / 5f), (int)math.floor((at.z + 3200f) / 5f));

    private static void Read(World world)
    {
        if (UnityEngine.Time.time < _next) return;
        _next = UnityEngine.Time.time + 5f;
        _world = world;
        Ground.Clear();
        var em = world.EntityManager;
        foreach (var plot in DevConsole.All<CastleTerritory>(em))
        {
            if (!em.HasBuffer<CastleTerritoryBlocks>(plot)) continue;
            var blocks = em.GetBuffer<CastleTerritoryBlocks>(plot);
            for (var i = 0; i < blocks.Length; i++) Ground[(blocks[i].BlockCoordinate.x, blocks[i].BlockCoordinate.y)] = plot;
        }
        Plugin.Logger.LogInfo($"DHAMPIR castles: {Ground.Count} blocks of ground");
    }
}
