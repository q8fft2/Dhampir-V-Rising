using System;
using System.IO;
using BepInEx;
using UnityEngine;

namespace Dhampir;

/// Loads the model files once. They live outside the mod, in BepInEx/dhampir/model: skin.glb, motion.glb
/// and, optionally, albedo.png, normal.png and mask.png.
internal static class ModelLibrary
{
    private static readonly string Dir = Path.Combine(Plugin.Home, "model");
    private static Glb _skin, _motion;
    internal static Glb Skin => _skin ??= new Glb(Path.Combine(Dir, "skin.glb"));
    private static Texture2D _albedo, _normal, _mask;

    /// like: a character material of the game to follow, so light, hit flashes and dissolves match.
    internal static Puppet Create(int layer, Material like = null)
    {
        _motion ??= new Glb(Path.Combine(Dir, "motion.glb"));
        if (_albedo == null)
        {
            _albedo = Load("albedo.png", false) ?? Decode(Skin.Image, false);
            _normal = Load("normal.png", true);
            _mask = Load("mask.png", true);
        }
        return new Puppet(Skin, _motion, MakeMaterial(like), layer);
    }

    /// Colour and strength of the mask's glow channel: the pendant, and a trace of it on the clothes.
    internal static Color Glow = new Color(0.34f, 0.62f, 1f) * 40f;

    private static Texture2D Load(string name, bool linear)
    {
        var file = Path.Combine(Dir, name);
        return File.Exists(file) ? Decode(File.ReadAllBytes(file), linear) : null;
    }

    private static Texture2D Decode(byte[] image, bool linear)
    {
        var t = new Texture2D(2, 2, TextureFormat.RGBA32, true, linear) { filterMode = FilterMode.Trilinear, anisoLevel = 8, wrapMode = TextureWrapMode.Clamp };
        if (!ImageConversion.LoadImage(t, image)) throw new InvalidDataException("texture could not be decoded");
        return t;
    }

    private static Material MakeMaterial(Material like)
    {
        Material m;
        if (like != null) m = new Material(like);
        else
        {
            var shader = Shader.Find("HDRP/Lit") ?? throw new InvalidOperationException("no usable shader in this build");
            m = new Material(shader);
            m.SetFloat("_Smoothness", 0.35f);
        }
        m.name = "DhampirBody";
        m.SetTexture("_BaseColorMap", _albedo);
        m.SetColor("_BaseColor", Color.white);
        if (like != null)
        {
            m.SetTexture("_NormalMap", _normal);
            m.SetTexture("_MaskMap", _mask);
            m.SetColor("_EmissiveColor", _mask == null ? Color.black : Glow);
        }
        Plugin.Logger.LogInfo($"DHAMPIR material shader={m.shader.name} texture={_albedo.width}x{_albedo.height} normal={_normal != null} mask={_mask != null}");
        return m;
    }
}
