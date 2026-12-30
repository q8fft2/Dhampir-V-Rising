using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TMPro;
using UnityEngine;
using UnityEngine.TextCore.LowLevel;
using UnityEngine.UI;

namespace Dhampir;

/// The words being said: a line at the foot of the screen. A language that the game's lettering cannot write brings
/// its own font, and one that is written from the right is laid out from the right.
internal static class Voice
{
    internal const string Name = "DhampirVoice";
    private const int Margin = 9; // of a glyph in the font's atlas
    private static GameObject _root;
    private static TextMeshProUGUI _text;
    private static TMP_FontAsset _gameFont;
    private static Material _gameInk;
    private static readonly Dictionary<string, TMP_FontAsset> Fonts = new();
    private static readonly Dictionary<(IntPtr, IntPtr), Material> Inks = new();
    private static float _from, _until;

    internal static void Say(Tongue tongue, string who, string line, float seconds)
    {
        if (!Make()) return;
        var name = tongue.Names.GetValueOrDefault(who, who);
        var font = tongue.Font == null ? null : Lettering(tongue.Font, _gameInk);
        _text.font = font ?? _gameFont;
        _text.fontSharedMaterial = font == null ? _gameInk : Ink(font, _gameInk);
        _text.fontSize = tongue.Size;
        _text.isRightToLeftText = tongue.Rtl;
        _text.lineSpacing = tongue.Rtl ? 22f : 6f; // marks stand above and below its letters
        if (tongue.Rtl) (name, line) = (Arabic.Shape(name), Arabic.Shape(line)); // its letters touch: no space may come between them
        else name = $"<cspace=0.35em>{name}</cspace>";
        _text.text = $"<size=58%>{name}</size>\n{(tongue.Italic ? "<i>" + line + "</i>" : line)}";
        (_from, _until) = (Time.time, Time.time + seconds);
        _root.SetActive(true);
    }

    /// Among the game's twelve thousand texts one is looked for to be followed, and a font is read: a quarter of a second, taken after the login.
    internal static void Prepare(string file) { if (Make() && file != null) Lettering(file, _gameInk); }

    internal static void Tick()
    {
        if (_root == null || !_root.activeSelf) return;
        _text.alpha = Mathf.Clamp01(Mathf.Min((Time.time - _from) / 0.35f, (_until - Time.time) / 0.9f));
        if (Time.time > _until) _root.SetActive(false);
    }

    internal static void Clear()
    {
        if (_root != null) UnityEngine.Object.Destroy(_root);
        foreach (var f in Fonts.Values) if (f != null) UnityEngine.Object.Destroy(f);
        foreach (var i in Inks.Values) if (i != null) UnityEngine.Object.Destroy(i);
        Fonts.Clear();
        Inks.Clear();
        _root = null;
    }

    internal static string Describe() => _text == null ? "no words yet" : $"font {_text.font.name} rtl={_text.isRightToLeftText} lines={_text.textInfo.lineCount} missing={(_text.font.HasCharacters(_text.GetParsedText(), out Il2CppSystem.Collections.Generic.List<char> gone) ? 0 : gone.Count)} | {_text.GetParsedText().Replace('\n', '/')}";

    /// The game's own ink, for the letters of one of our fonts.
    internal static Material Ink(TMP_FontAsset font, Material like)
    {
        if (Inks.TryGetValue((font.Pointer, like.Pointer), out var known) && known != null) return known;
        var ink = new Material(like);
        ink.SetTexture(ShaderUtilities.ID_MainTex, font.atlasTexture);
        ink.SetFloat(ShaderUtilities.ID_TextureWidth, 1024f);
        ink.SetFloat(ShaderUtilities.ID_TextureHeight, 1024f);
        ink.SetFloat(ShaderUtilities.ID_GradientScale, Margin + 1f);
        UnityEngine.Object.DontDestroyOnLoad(ink);
        return Inks[(font.Pointer, like.Pointer)] = ink;
    }

    /// A font from a file of the pack. Its glyphs are drawn as they are needed; the ink is the game's own.
    internal static TMP_FontAsset Lettering(string file, Material like)
    {
        if (Fonts.TryGetValue(file, out var known)) return known;
        TMP_FontAsset made = null;
        var path = Path.Combine(Tongue.Folder, "font", file);
        if (File.Exists(path))
            try
            {
                var font = new Font();
                Font.Internal_CreateFontFromPath(font, path);
                made = TMP_FontAsset.CreateFontAsset(font, 80, Margin, GlyphRenderMode.SDFAA, 1024, 1024, AtlasPopulationMode.Dynamic, true);
                if (made != null)
                {
                    made.name = Path.GetFileNameWithoutExtension(file);
                    made.material = Ink(made, like);
                    UnityEngine.Object.DontDestroyOnLoad(made);
                }
            }
            catch (Exception e) { made = null; Plugin.Logger.LogWarning($"DHAMPIR font {file}: {e.Message}"); }
        Plugin.Logger.LogInfo($"DHAMPIR font {file}: {(made == null ? "not usable, the game's own is used" : "ready")}");
        return Fonts[file] = made;
    }

    /// A soft dark edge, so that the words can be read over snow and torchlight as well as over night.
    private static Material Shadowed(Material ink)
    {
        ink.EnableKeyword("UNDERLAY_ON");
        ink.SetColor("_UnderlayColor", new Color(0f, 0f, 0.02f, 0.85f));
        ink.SetFloat("_UnderlayOffsetX", 0f);
        ink.SetFloat("_UnderlayOffsetY", 0f);
        ink.SetFloat("_UnderlayDilate", 0.55f);
        ink.SetFloat("_UnderlaySoftness", 0.6f);
        return ink;
    }

    private static bool Make()
    {
        if (_root != null) return true;
        var all = Resources.FindObjectsOfTypeAll<TextMeshProUGUI>();
        var like = all.FirstOrDefault(t => t.text != null && t.text.Contains("wake up")) ?? all.FirstOrDefault(t => t.isActiveAndEnabled);
        if (like == null) return false;
        (_gameFont, _gameInk) = (like.font, Shadowed(new Material(like.fontSharedMaterial)));
        _root = new GameObject(Name);
        UnityEngine.Object.DontDestroyOnLoad(_root);
        var canvas = _root.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 400;
        var scale = _root.AddComponent<CanvasScaler>();
        scale.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scale.referenceResolution = new Vector2(1920f, 1080f);
        var line = new GameObject("Line");
        line.transform.SetParent(_root.transform, false);
        _text = line.AddComponent<TextMeshProUGUI>();
        _text.color = new Color(0.86f, 0.9f, 1f);
        _text.alignment = TextAlignmentOptions.Bottom;
        _text.raycastTarget = false;
        var box = _text.rectTransform;
        (box.anchorMin, box.anchorMax, box.pivot) = (new Vector2(0.15f, 0f), new Vector2(0.85f, 0f), new Vector2(0.5f, 0f));
        (box.offsetMin, box.offsetMax) = (new Vector2(0f, 190f), new Vector2(0f, 330f));
        return true;
    }
}
