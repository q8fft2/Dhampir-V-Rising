using System.Collections.Generic;
using System.Linq;
using ProjectM;
using Unity.Entities;
using Unity.Mathematics;

namespace Dhampir;

/// The world's road network, as the game's patrols use it.
internal static class Roads
{
    private static float3[] _at;
    private static int[][] _next;

    /// The blob is read in place, as its arrays are offsets from where they lie.
    private static unsafe void Read(World world)
    {
        if (_at != null) return;
        var blob = (byte*)Lens.Graph(world.EntityManager).Blob.m_data.m_Ptr;
        var nodes = blob + *(int*)blob;
        var count = *(int*)(blob + 4);
        (_at, _next) = (new float3[count], new int[count][]);
        for (var i = 0; i < count; i++)
        {
            var n = nodes + i * 40;
            _at[i] = *(float3*)n;
            var list = n + 32;
            var next = new int[math.min(*(int*)(list + 4), 16)];
            for (var k = 0; k < next.Length; k++) next[k] = *(int*)(list + *(int*)list + k * 24);
            _next[i] = next;
        }
    }

    /// Points of the roads around a place, one every two metres.
    internal static List<float3> Near(World world, float3 to, float within)
    {
        Read(world);
        var all = new List<float3>();
        for (var i = 0; i < _at.Length; i++)
        {
            if (math.distancesq(_at[i].xz, to.xz) > (within + 40f) * (within + 40f)) continue;
            foreach (var j in _next[i])
            {
                if (j < i) continue; // each stretch is listed from both ends
                var steps = math.max(1, (int)(math.distance(_at[i], _at[j]) / 2f));
                for (var k = 0; k <= steps; k++)
                {
                    var p = math.lerp(_at[i], _at[j], k / (float)steps);
                    if (math.distancesq(p.xz, to.xz) < within * within) all.Add(p);
                }
            }
        }
        return all;
    }

    /// A way along the road from a place until it is that many metres away as the crow flies.
    internal static List<float3> Away(World world, float3 from, float metres)
    {
        Read(world);
        var start = Enumerable.Range(0, _at.Length).OrderBy(i => math.distancesq(_at[i], from)).First();
        var came = new Dictionary<int, int> { [start] = -1 };
        var open = new Queue<int>();
        open.Enqueue(start);
        var end = start;
        while (open.Count > 0)
        {
            var i = open.Dequeue();
            if (math.distancesq(_at[i], _at[start]) > math.distancesq(_at[end], _at[start])) end = i;
            if (math.distance(_at[i], from) >= metres) { end = i; break; }
            foreach (var j in _next[i]) if (came.TryAdd(j, i)) open.Enqueue(j);
        }
        var way = new List<float3>();
        for (var i = end; i >= 0; i = came[i]) way.Add(_at[i]);
        way.Reverse();
        return way;
    }
}
