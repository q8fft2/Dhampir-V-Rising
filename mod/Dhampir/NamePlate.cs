using ProjectM;
using Stunlock.Core;
using Stunlock.Localization;
using Unity.Entities;

namespace Dhampir;

/// Gives the unit its own name on this client, through the game's own text table (in memory only; Script keeps it there).
internal static class NamePlate
{
    private static readonly AssetGuid Key = AssetGuid.FromString("d4a1d4a1-0d00-4d00-8d00-000000000001");

    private static string _name = "D";

    /// For a film: the letter over him is taken away, or put back. He carries it from the next time he appears.
    internal static string Show(bool on) { _name = on ? "D" : ""; Lay(); return "set"; }

    internal static void Lay() => Localization._LocalizedStrings[Key] = _name;

    internal static void Apply(EntityManager em, Entity e)
    {
        if (!em.HasComponent<CharacterHUD>(e)) return;
        var hud = em.GetComponentData<CharacterHUD>(e);
        if (hud.LocalizedName == Key) return;
        hud.LocalizedName = Key;
        em.SetComponentData(e, hud);
    }
}
