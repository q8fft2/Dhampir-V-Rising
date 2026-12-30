using System;
using System.IO;
using System.Linq;
using BepInEx;
using HarmonyLib;
using Il2CppInterop.Runtime;
using ProjectM;
using ProjectM.UI;
using Stunlock.Core;
using Stunlock.Localization;
using Unity.Entities;
using UnityEngine;
using UnityEngine.UI;

namespace Dhampir;

/// His place on the V Blood page. The tree there is Dracula's: every boss hangs on it by level, and the highest is its crown. D is
/// higher than Dracula and is none of his, so he is not hung on it at all: he stands beside the crown, alone, with no branch to
/// him, while every other boss is exactly where the game puts it. All that he shows is the game's own: a piece of its page, filled by
/// its own code, so that lock, level, words, colours, click, distance and trail follow the rules of every other boss.
/// The game builds its page from one list each time. He is a guest in that list while it does (Scent does the same on the server), and
/// steps aside when it hangs the tree.
internal static unsafe class Page
{
    private const int Entry = 0x44, Chunk = 0x20, Task = 24;     // sizes of the elements of the page's two lists, and of the journal's
    // In the page's own measure, 1664 wide, from its top. A boss's picture is 224 high and wide, Dracula's 240 high; the frame the game draws around
    // a boss is 272. In a frame of that size D is a fifth taller than the tallest boss, and gives a little more than half the light Dracula does.
    private static readonly Vector2 Stands = new(861f, -908f), Size = new(272f, 272f);

    private static Sprite _small, _locked, _large;
    private static VBloodTrackingChunkEntry _own;
    private static VBloodTrackingUnitEntry[] _faces = Array.Empty<VBloodTrackingUnitEntry>();
    private static Entity _list;
    private static World _of;
    private static EntityQuery _rules;
    private static int _known = -1;                              // how many the journal knew when it was last looked through
    private static int _at = -1;                                 // his place in the game's list of entries
    private static readonly byte[] _aside = new byte[Entry];
    private static bool _broken;

    internal static void Guard()
    {
        Harmony.UnpatchID(Plugin.Id); // an earlier build's, after a reload
        var h = new Harmony(Plugin.Id);
        void On(string what, string before, string after) => h.Patch(AccessTools.Method(typeof(VBloodTrackingMenuMapperSystem), what), prefix: new HarmonyMethod(typeof(Page), before), postfix: new HarmonyMethod(typeof(Page), after));
        On("OnUpdate", nameof(Before), nameof(After));
        On("UpdateEntryChunks", nameof(StepAside), nameof(StepBack));
        h.Patch(AccessTools.Method(typeof(AchievementsSystem), "TryInitializeAllVBloods"), postfix: new HarmonyMethod(typeof(Page), nameof(NoTask)));
        foreach (var o in Resources.FindObjectsOfTypeAll<GameObject>()) if (o.name == "DhampirPage" && o.scene.IsValid()) UnityEngine.Object.Destroy(o);
    }

    /// What the page asks of a boss's prefab. Only this client's prefab bears it, and nothing that walks the world is made from that one here.
    internal static void Shape(EntityManager em, Entity prefab)
    {
        void Give<T>(T what) where T : unmanaged { if (em.HasComponent<T>(prefab)) em.SetComponentData(prefab, what); else em.AddComponentData(prefab, what); }
        Give(new VBloodUnit { CanBeTracked = true });
        Give(new VBloodConsumeSource { Source = Hunter.Guid });
        NamePlate.Apply(em, prefab);
        var hud = em.GetComponentData<CharacterHUD>(prefab);
        hud.LocalizedDesc = Script.Guid("page");
        em.SetComponentData(prefab, hud);
    }

    private static void Fail(Exception e) { _broken = true; Plugin.Logger.LogError($"DHAMPIR he has no place on the V Blood page any more: {e}"); if (_own != null) UnityEngine.Object.Destroy(_own.gameObject); }

    private static void Leave(EntityManager em)
    {
        var b = em.GetBuffer<BloodHuntBuffer>(_list);
        for (var i = b.Length - 1; i >= 0; i--) if (b[i].BloodHuntTarget == Hunter.Guid) b.RemoveAt(i);
    }

    private static void Before(VBloodTrackingMenuMapperSystem __instance)
    {
        if (_broken || Hunter.Prefab == Entity.Null) return;
        try
        {
            var em = __instance.EntityManager;
            if (_of != __instance.World)
            {
                (_of, _list) = (__instance.World, __instance.World.GetExistingSystemManaged<PrefabCollectionSystem>()._PrefabGuidToEntityMap[Scent.Hunts]);
                _rules = em.CreateEntityQuery(ComponentType.ReadOnly<ServerGameBalanceSettings>());
            }
            // The server's difficulty gives every V Blood levels, and the game raises only its own here (Hunter.Fit does it on the server).
            if (!_rules.IsEmptyIgnoreFilter) Hunter.Raise(em, _rules.GetSingleton<ServerGameBalanceSettings>().UnitModifiers_VBlood.LevelIncrease);
            Leave(em);
            _at = -1;
            if (!Pictures()) return;
            em.GetBuffer<BloodHuntBuffer>(_list).Add(new BloodHuntBuffer { BloodHuntTarget = Hunter.Guid });
        }
        catch (Exception e) { Fail(e); }
    }

    // ---- the tree is hung without him. The two lists are the game's own; they are read and written where they lie.

    private static byte* Items(IntPtr list) => (byte*)*(IntPtr*)(list + 0x10) + 0x20;
    private static ref int Count(IntPtr list) => ref *(int*)(list + 0x18);

    private static void StepAside(Il2CppSystem.Collections.Generic.List<VBloodTrackingEntry> vBloods)
    {
        if (_broken || vBloods == null) return;
        var at = Items(vBloods.Pointer);
        var n = Count(vBloods.Pointer);
        _at = -1;
        for (var i = 0; i < n; i++)
        {
            if (*(int*)(at + i * Entry) != Hunter.Guid._Value) continue;
            _at = i;
            fixed (byte* to = _aside) Buffer.MemoryCopy(at + i * Entry, to, Entry, Entry);
            Buffer.MemoryCopy(at + (i + 1) * Entry, at + i * Entry, (n - i - 1) * Entry, (n - i - 1) * Entry);
            Count(vBloods.Pointer) = n - 1;
            return;
        }
    }

    private static void StepBack(Il2CppSystem.Collections.Generic.List<VBloodTrackingEntry> vBloods, Il2CppSystem.Collections.Generic.List<VBloodTrackerEntryChunk> entryChunks)
    {
        if (_broken || _at < 0 || vBloods == null) return;
        var at = Items(vBloods.Pointer);
        var n = Count(vBloods.Pointer);
        Buffer.MemoryCopy(at + _at * Entry, at + (_at + 1) * Entry, (n - _at) * Entry, (n - _at) * Entry);
        fixed (byte* from = _aside) Buffer.MemoryCopy(from, at + _at * Entry, Entry, Entry);
        Count(vBloods.Pointer) = n + 1; // it held him a moment ago, so there is room
        var chunk = Items(entryChunks.Pointer);
        for (var i = 0; i < Count(entryChunks.Pointer); i++, chunk += Chunk) if (*(int*)(chunk + 0x14) >= _at) ++*(int*)(chunk + 0x14); // where its first one is
    }

    // ---- and he stands beside it

    private static void After(VBloodTrackingMenuMapperSystem __instance)
    {
        if (Time.time < Scent._watch) Scent.Watch(__instance.World);
        if (_broken || _of is not { IsCreated: true } || _list == Entity.Null) return;
        try
        {
            Leave(_of.EntityManager);
            if (_at < 0) return;
            var menu = __instance.Menu;
            if (menu == null) return;
            Script.Dress(menu.SelectedUnitDescText);
            if (_own == null) Make(menu);
            VBloodTrackingEntry him;
            fixed (byte* from = _aside) him = *(VBloodTrackingEntry*)from;
            var player = (int)Math.Round(__instance.GetPlayerLevel());
            var piece = new VBloodTrackerEntryChunk { UnitState = him.UnitState, Level = him.Level, PlayerLevel = player, HideLevel = him.HideLevel, Act = him.Act, StartIndex = _at, Length = 1 };
            foreach (var f in _faces) if (f != null) f.UnknownUnitSprite = him.UnitState == VBloodUnitTrackingState.Hidden ? _locked : _small;
            Fill(__instance, piece, menu.UsingController);
            if (_own.OnEntryClicked == null) // a click on him goes where a click on any other goes
                foreach (var other in menu.VBloodEntriesNode.GetComponentsInChildren<VBloodTrackingChunkEntry>(true))
                    if (other.OnEntryClicked != null) { _own.OnEntryClicked = other.OnEntryClicked; break; }
            foreach (var f in _faces)
            {
                if (f == null || !f.gameObject.activeInHierarchy || f.UnitPrefabGuid != Hunter.Guid) continue;
                var open = him.UnitState != VBloodUnitTrackingState.Hidden;
                f.Button.interactable = open;
                var image = f.Icon.CurrentImage;
                var cloth = !open ? f.VBloodIcon_Material_Standard : f.IsHovered ? f.VBloodIcon_Material_Effect_Hovered : f.VBloodIcon_Material_Effect;
                if (image.material != cloth) image.material = cloth;
                image.preserveAspect = true;
            }
            if (__instance._SelectedVBloodUnit != Hunter.Guid) return;
            menu.SelectedUnitImage.SetSprite(_large, Color.white, menu.Large_VBloodIcon_Material_Effect);
        }
        catch (Exception e) { Fail(e); }
    }

    /// page | page watch <seconds> | page open: how he stands on the page now, and which boss's own page is open; "open" asks for his
    internal static string Run(World world, string[] a)
    {
        var mapper = world.GetExistingSystemManaged<VBloodTrackingMenuMapperSystem>();
        if (a.Length > 2) Scent._watch = Time.time + DevConsole.F(a[2]);
        else if (a.Length > 1) mapper._SelectedVBloodUnit = Hunter.Guid;
        fixed (byte* from = _aside)
        {
            var him = *(VBloodTrackingEntry*)from;
            return $"{(_broken ? "broken" : _own == null ? "not made" : "stands")} at {_at} of {mapper._VBloods?.Count}, level {him.Level}, {him.UnitState}, followed {him.IsTracking}, {him.Direction} {him.Distance} m, act {him.Act}; " +
                $"open {mapper._SelectedVBloodUnit._Value}, followed {mapper._ActiveTrackGuid._Value}, {mapper._EntryChunks?.Count} pieces, click {(_own == null ? "-" : _own.OnEntryClicked == null ? "leads nowhere" : "answers")}; " + Journal(world);
        }
    }

    /// The journal makes a task of every V Blood it finds among the prefabs, and D's looks like one here. He is nobody's task.
    private static void NoTask(AchievementsSystem __instance)
    {
        var list = *(IntPtr*)(__instance._State.Pointer + 24);
        ref var n = ref *(int*)(list + 8);
        if (n == _known) return;
        var first = *(byte**)list;
        for (var i = n - 1; i >= 0; i--)
        {
            if (*(int*)(first + i * Task) != Hunter.Guid._Value) continue;
            Buffer.MemoryCopy(first + (i + 1) * Task, first + i * Task, (n - i - 1) * Task, (n - i - 1) * Task);
            n--;
        }
        _known = n;
    }

    private static string Journal(World world)
    {
        var state = world.GetExistingSystemManaged<AchievementsSystem>()._State;
        var list = *(IntPtr*)(state.Pointer + 24);
        var his = 0;
        for (var i = 0; i < *(int*)(list + 8); i++) if (*(int*)(*(byte**)list + i * Task) == Hunter.Guid._Value) his++;
        return $"the journal knows {*(int*)(list + 8)}, him {his} times, nearest {state.ClosestVBloodSourceAchievement._Value}, follows {state.TrackVBloodSource._Value}";
    }

    private static IntPtr _fill, _loader;

    /// The game's own code for one piece of the page. It is asked for by name: it wants a type of the game that .NET cannot load.
    private static void Fill(VBloodTrackingMenuMapperSystem mapper, VBloodTrackerEntryChunk piece, bool pad)
    {
        if (_fill == IntPtr.Zero)
        {
            _fill = IL2CPP.il2cpp_class_get_method_from_name(IL2CPP.il2cpp_object_get_class(_own.Pointer), "SetData", 8);
            _loader = IL2CPP.il2cpp_class_get_field_from_name(IL2CPP.il2cpp_object_get_class(mapper.Pointer), "_UIAssetSubSceneLoader");
            if (_fill == IntPtr.Zero || _loader == IntPtr.Zero) throw new MissingMethodException("SetData");
        }
        var (side, row) = (2, 1); // to the right, and not the crown
        var following = mapper._ActiveTrackGuid;
        IntPtr loader, wrong = IntPtr.Zero;
        IL2CPP.il2cpp_field_get_value(mapper.Pointer, _loader, &loader);
        var with = stackalloc void*[] { &side, &row, (void*)mapper._VBloods.Pointer, &following, &piece, (void*)mapper.GameDataSystem.Pointer, (void*)loader, &pad };
        IL2CPP.il2cpp_runtime_invoke(_fill, _own.Pointer, with, ref wrong);
        Il2CppException.RaiseExceptionIfNecessary(wrong);
    }

    /// One more piece of the game's page, beside the others and not of their row, without its trunk and branch.
    private static void Make(VBloodTrackingMenu menu)
    {
        var o = UnityEngine.Object.Instantiate(menu.VBloodChunkPrefab.gameObject, menu.VBloodEntriesNode);
        o.name = "DhampirPage";
        _own = o.GetComponent<VBloodTrackingChunkEntry>();
        o.AddComponent<LayoutElement>().ignoreLayout = true;
        var r = o.GetComponent<RectTransform>();
        r.anchorMin = r.anchorMax = new Vector2(0f, 1f);
        r.pivot = new Vector2(0.5f, 0f);
        r.sizeDelta = new Vector2(1664f, 500f);
        r.anchoredPosition = Stands;
        foreach (var t in o.GetComponentsInChildren<Transform>(true)) if (t.name is "VBloodTracking_Trunk" or "ActFrameFull") t.gameObject.SetActive(false);
        foreach (var g in o.GetComponentsInChildren<GridLayoutGroup>(true)) g.cellSize = Size;
        _faces = o.GetComponentsInChildren<VBloodTrackingUnitEntry>(true).ToArray();
        o.SetActive(true);
        _own.InitializeUI();
        Plugin.Logger.LogInfo($"DHAMPIR stands on the V Blood page, {_faces.Length} faces ready");
    }

    private static bool Pictures()
    {
        if (_small != null) return true;
        Sprite Read(string name)
        {
            var file = Path.Combine(Plugin.Home, "drawn", "page", name + ".png");
            if (!File.Exists(file)) return null;
            var t = new Texture2D(2, 2, TextureFormat.RGBA32, true, false) { wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.HideAndDontSave };
            ImageConversion.LoadImage(t, File.ReadAllBytes(file));
            var s = Sprite.Create(t, new Rect(0f, 0f, t.width, t.height), new Vector2(0.5f, 0.5f), 100f);
            s.hideFlags = HideFlags.HideAndDontSave;
            return s;
        }
        (_locked, _large, _small) = (Read("locked"), Read("large"), Read("small"));
        if (_small != null && _locked != null && _large != null) return true;
        _broken = true;
        Plugin.Logger.LogWarning("DHAMPIR no pictures for the V Blood page: he is not shown there");
        return false;
    }
}
