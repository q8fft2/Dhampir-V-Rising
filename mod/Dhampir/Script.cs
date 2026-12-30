using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using Stunlock.Core;
using Stunlock.Localization;
using TMPro;
using UnityEngine;

namespace Dhampir;

/// The mod's own texts among the game's: his name, his page, the options. They lie in the game's table of texts, which it reads anew
/// from its own file whenever its language changes; so they are laid in again each time, before anything on the screen looks them up.
internal static class Script
{
    private static readonly string[] Lines = { "words", "auto", "off", "by", "site", "x", "youtube", "open", "support" }; // of a single line
    private static readonly string[] Long = { "page", "words.about", "support.about", "rights" };
    private static readonly Dictionary<string, AssetGuid> Keys = Lines.Concat(Long).Append("title").Select((k, i) => (k, i)).ToDictionary(x => x.k, x => AssetGuid.FromString($"d4a1d4a1-0d00-4d00-8d00-0000000001{x.i:x2}"));
    private static readonly AssetGuid[] Paragraphs = Long.Select(k => Keys[k]).ToArray();

    internal static LocalizationKey Key(string what) => new(Keys[what]);
    internal static AssetGuid Guid(string what) => Keys[what];

    internal static void Guard()
    {
        var h = new Harmony(Plugin.Id);
        h.Patch(AccessTools.Method(typeof(Localization), nameof(Localization.LoadLocalization)), postfix: new HarmonyMethod(typeof(Script), nameof(Lay)));
        Lay();
    }

    /// Everything the mod shows, in the language of its words.
    internal static void Lay()
    {
        try
        {
            var all = Localization._LocalizedStrings;
            if (all == null) return; // the game has read no language yet
            var rtl = Tongue.Shown.Rtl;
            foreach (var k in Lines) all[Keys[k]] = Line(Tongue.Text(k));
            foreach (var k in Long) all[Keys[k]] = rtl ? Arabic.Shape(Tongue.Text(k)) : Tongue.Text(k);
            all[Keys["title"]] = $"{Plugin.Title} {Plugin.Version}";
            NamePlate.Lay();
        }
        catch (Exception e) { Plugin.Logger.LogError($"DHAMPIR its texts are not in the game's table: {e}"); }
    }

    /// The language was changed in the options: every label on the screen looks its text up again.
    internal static void Turn() { Lay(); Localization._Version_k__BackingField++; }

    /// A label of the game is laid out from the left; a single line in Arabic is therefore handed over already turned round.
    internal static string Line(string text)
    {
        if (!text.Any(c => c is >= '\u0600' and <= '\u06FF')) return text;
        var a = Arabic.Shape(text).ToCharArray();
        Array.Reverse(a);
        return new string(a);
    }

    private static readonly Dictionary<IntPtr, (TMP_FontAsset Font, Material Ink, TextAlignmentOptions Side, float Gap, float Size)> Before = new();

    /// A paragraph has to break into lines, so a label that shows one of ours is laid out from the right for as long as it does.
    internal static void Dress(LocalizedText label)
    {
        if (label == null || label.Text is not { } t) return;
        var tongue = Tongue.Shown;
        var ours = false;
        if (tongue.Rtl && !label._IsForceSet) { var shows = label._LocalizedString.GetLocalizationGUID(); foreach (var p in Paragraphs) ours |= p == shows; }
        if (ours == Before.ContainsKey(label.Pointer)) return;
        if (ours)
        {
            Before[label.Pointer] = (t.font, t.fontSharedMaterial, t.alignment, t.lineSpacing, t.fontSize);
            var ink = t.fontSharedMaterial;
            if (tongue.Font != null && Voice.Lettering(tongue.Font, ink) is { } font) (t.font, t.fontSharedMaterial, t.lineSpacing, t.fontSize) = (font, Voice.Ink(font, ink), 4f, t.fontSize * 1.25f); // its letters are drawn smaller than the game's
            t.alignment = t.alignment switch { TextAlignmentOptions.TopLeft => TextAlignmentOptions.TopRight, TextAlignmentOptions.Left => TextAlignmentOptions.Right, var other => other };
        }
        else
        {
            Before.Remove(label.Pointer, out var was);
            (t.font, t.fontSharedMaterial, t.alignment, t.lineSpacing, t.fontSize) = (was.Font, was.Ink, was.Side, was.Gap, was.Size);
        }
        t.isRightToLeftText = ours;
    }
}
