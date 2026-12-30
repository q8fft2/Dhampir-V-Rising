using UnityEngine;
using UnityEngine.Rendering.HighDefinition;

namespace Dhampir;

/// The hunter wears black in a game that is played at night. Two lights keep him readable: the blue
/// pendant he is known for, and a soft key on the viewer's side. The game renders without light layers,
/// so the key also touches the ground around him and must stay weak.
internal sealed class HeroLights
{
    private readonly HDAdditionalLightData _hero, _pendant, _palm;

    internal HeroLights(Puppet puppet, int layer)
    {
        _hero = Make("HeroKey", layer, new Color(0.72f, 0.82f, 1f));
        _hero.transform.SetParent(puppet.Root.transform, false);
        _pendant = Make("Pendant", layer, new Color(0.25f, 0.6f, 1f));
        _pendant.transform.SetParent(puppet.Bone("bone_03"), false);
        _pendant.transform.localPosition = ModelLibrary.Skin.Bones[3].BindPose.MultiplyPoint3x4(new Vector3(0f, 0.945f, 0.085f)); // before the stone on his breast
        _palm = Make("Palm", layer, new Color(0.62f, 1f, 0.86f));
        _palm.transform.SetParent(puppet.Hand, false);
        Set("palm", 0f, 2.2f);
        Set("hero", 0f, 7f); // off: only worth raising for a staged shot
        Set("pendant", 300f, 3f);
    }

    internal void Set(string which, float lumen, float range)
    {
        var l = which switch { "hero" => _hero, "palm" => _palm, _ => _pendant };
        l.SetIntensity(lumen, LightUnit.Lumen);
        l.SetRange(range);
    }

    private float _shown, _spoken;

    /// The hand glows with its own voice, so that it is plain who is talking.
    internal void Palm(float loud)
    {
        if (Mathf.Abs(loud - _spoken) < 0.02f && (loud > 0f || _spoken == 0f)) return;
        _spoken = loud;
        Set("palm", 1500f * loud, 2.2f);
    }

    /// The pendant answers his state; the light is only touched when it really changes.
    internal void Pendant(float lumen)
    {
        if (Mathf.Abs(lumen - _shown) < 0.03f * lumen) return;
        _shown = lumen;
        Set("pendant", lumen, 3f);
    }

    /// The key stays above the viewer's left shoulder whichever way the hunter turns.
    internal void Follow(Transform hunter)
    {
        var cam = Camera.main;
        if (cam == null) return;
        var toCam = cam.transform.position - hunter.position;
        toCam.y = 0f;
        toCam = toCam.sqrMagnitude < 0.01f ? hunter.forward : toCam.normalized;
        _hero.transform.position = hunter.position + toCam * 2.6f + Vector3.Cross(Vector3.up, toCam) * 1.8f + Vector3.up * 3.4f;
    }

    private static HDAdditionalLightData Make(string name, int layer, Color color)
    {
        var go = new GameObject("Dhampir" + name) { layer = layer };
        var light = go.AddComponent<Light>();
        light.type = LightType.Point;
        light.color = color;
        light.shadows = LightShadows.None;
        return go.AddComponent<HDAdditionalLightData>();
    }
}
