using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using HarmonyLib;
using Il2CppInterop.Runtime;
using ProjectM.UI;
using Stunlock.Localization;
using TMPro;
using UnityEngine;

namespace Dhampir;

/// The mod's section at the end of the game's own options (General), made of the game's own rows: the language of the subtitles, and
/// who made this. And one small line in the main menu. Nothing of it is seen in play, and a link opens only when it is clicked.
internal static class Options
{
    private static Dictionary<string, string> _links;

    /// links.json, beside the library: a link that is not there has no row.
    private static Dictionary<string, string> Links
    {
        get
        {
            if (_links != null) return _links;
            _links = new();
            try
            {
                foreach (var (k, v) in JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(Path.Combine(Plugin.Home, "links.json"))))
                    if (Uri.TryCreate(v, UriKind.Absolute, out var u) && u.Scheme == "https") _links[k] = v;
            }
            catch (Exception e) when (e is IOException or JsonException) { Plugin.Logger.LogWarning($"DHAMPIR no links: {e.Message}"); }
            return _links;
        }
    }

    internal static void Guard()
    {
        var h = new Harmony(Plugin.Id);
        h.Patch(AccessTools.Method(typeof(OptionsPanel_Interface), "Start"), postfix: new HarmonyMethod(typeof(Options), nameof(Add)));
        h.Patch(AccessTools.Method(typeof(OptionsMenu), "UpdateDetails"), postfix: new HarmonyMethod(typeof(Options), nameof(Details)));
        h.Patch(AccessTools.Method(typeof(VersionString), "Start"), postfix: new HarmonyMethod(typeof(Options), nameof(Sign)));
#if BENCH
        foreach (var v in Resources.FindObjectsOfTypeAll<VersionString>()) if (v.gameObject.scene.IsValid()) { if (v.transform.parent.Find(Plugin.Title + "Sign") is { } old) UnityEngine.Object.DestroyImmediate(old.gameObject); Sign(v); } // after a reload
#endif
    }

    private static void Details(OptionsMenu __instance) => Script.Dress(__instance.DetailsDescription);

    private static Il2CppSystem.Collections.Generic.List<string> Names()
    {
        var all = new Il2CppSystem.Collections.Generic.List<string>();
        foreach (var c in Tongue.Choices) all.Add(Script.Line(Tongue.Called(c)));
        return all;
    }

    private static void Add(OptionsPanel_Interface __instance)
    {
        try
        {
            var (panel, codes) = (__instance, Tongue.Choices);
            void Row(SettingsEntryBase row) => panel.EntriesSelectionGroup.AddEntry(ref row, false);
            panel.AddHeader(Script.Key("title"));
            SettingsEntry_Dropdown choice = null;
            choice = OptionsHelper.AddDropdown(panel.ContentNode, panel.DropdownPrefab, false, Script.Key("words"), Script.Key("words.about"), Names(), 0, Math.Max(0, Array.IndexOf(codes, Tongue.Choice)),
                DelegateSupport.ConvertDelegate<Il2CppSystem.Action<int>>((int i) =>
                {
                    if (i < 0 || i >= codes.Length || codes[i] == Tongue.Choice) return;
                    Tongue.Choose("words", codes[i]);
                    choice.SetOptions(Names(), i);
                }));
            // The rows of the list are low, and the game shrinks a text until it fits: Arabic, whose lines are taller, would be too small to read.
            var item = choice.Dropdown.itemText;
            (item.enableAutoSizing, item.fontSize, item.overflowMode) = (false, choice.Dropdown.captionText.fontSize, TextOverflowModes.Overflow);
            Row(choice);
            panel.AddHeader(Script.Key("by"));
            var button = panel.GetComponentInParent<OptionsMenu>(true).ControlsPanel.ButtonPrefab;
            foreach (var (what, about) in new[] { ("site", "rights"), ("x", "rights"), ("youtube", "rights"), ("support", "support.about") })
            {
                if (!Links.TryGetValue(what, out var link)) continue;
                Row(OptionsHelper.AddButton(panel.ContentNode, button, false, Script.Key(what), new(Script.Key(about)), new(), Script.Key("open"),
                    DelegateSupport.ConvertDelegate<Il2CppSystem.Action>(() => Application.OpenURL(link)), true, true));
            }
        }
        catch (Exception e) { Plugin.Logger.LogError($"DHAMPIR its options are not shown; {Plugin.Id}.cfg does the same: {e}"); }
    }

    /// In the main menu, in the corner across from the game's own version number and in its letters. The game keeps that corner on the screen in play; the line does not stay there with it.
    private static GameObject _sign;
    internal static void Tick(bool playing) { if (_sign != null && _sign.activeSelf == playing) _sign.SetActive(!playing); }

    private static void Sign(VersionString __instance)
    {
        try
        {
            var (like, name) = (__instance.Text, Plugin.Title + "Sign");
            if (like == null || __instance.GetComponentInParent<MainMenuCanvasBase>(true) == null || __instance.transform.parent.Find(name) != null) return;
            var o = _sign = new GameObject(name);
            o.transform.SetParent(__instance.transform.parent, false);
            var t = o.AddComponent<TextMeshProUGUI>();
            (t.font, t.fontSharedMaterial, t.fontSize, t.color, t.alignment, t.raycastTarget) = (like.font, like.fontSharedMaterial, like.fontSize, like.color, TextAlignmentOptions.BottomLeft, false);
            t.alpha = 0.55f;
            t.text = $"{Plugin.Title} {Plugin.Version} · {Plugin.Maker}";
            var r = t.rectTransform;
            r.anchorMin = r.anchorMax = r.pivot = Vector2.zero;
            r.sizeDelta = new Vector2(600f, like.fontSize * 1.4f);
            r.anchoredPosition = new Vector2(like.fontSize * 0.4f, 0f);
        }
        catch (Exception e) { Plugin.Logger.LogWarning($"DHAMPIR no line in the main menu: {e.Message}"); }
    }
}
