using System;
using System.IO;
using System.Linq;
using BepInEx;
using ProjectM;
using ProjectM.UI;
using Stunlock.Network;
using Unity.Entities;
using UnityEngine;

namespace Dhampir;

/// Client half of the development console.
internal static class ClientCommands
{
    private static readonly System.Collections.Generic.List<Canvas> Hidden = new();
    internal static bool Cinema => Hidden.Count > 0;

    /// Only the canvases this mod switched off are switched on again.
    internal static string RestoreCanvases()
    {
        var n = 0;
        foreach (var c in Hidden)
            if (c != null) { c.enabled = true; n++; }
        Hidden.Clear();
        return $"{n} canvases restored";
    }

    internal static string Run(World world, string[] a)
    {
        switch (a[0])
        {
            case "join": // join port   (always this computer)
            {
                var view = Resources.FindObjectsOfTypeAll<MainMenuNewView>().FirstOrDefault(v => v.gameObject.scene.IsValid());
                if (view == null) return "main menu not found";
                view.JoinGame(ConnectAddressUtility.CreateIPv4("127.0.0.1", ushort.Parse(a[1])), default);
                return "joining";
            }
            case "shot":
            {
                var file = Path.Combine(Paths.BepInExRootPath, "dhampir", a[1] + ".png");
                ScreenCapture.CaptureScreenshot(file);
                return file;
            }
            case "size": Screen.SetResolution(int.Parse(a[1]), int.Parse(a[2]), FullScreenMode.Windowed); return "set"; // size <width> <height> of the picture
            case "canvas": // canvas on|off
            {
                if (a[1] == "on") return RestoreCanvases();
                if (a[1] == "close") // canvas close <part of a name>
                {
                    var closed = Resources.FindObjectsOfTypeAll<Canvas>().Where(c => c.isRootCanvas && c.enabled && c.gameObject.scene.IsValid()).ToArray();
                    foreach (var c in closed) if (a.Length > 2 && c.name.Contains(a[2], StringComparison.OrdinalIgnoreCase)) c.enabled = false;
                    return string.Join(", ", closed.Select(c => c.name));
                }
                foreach (var c in Resources.FindObjectsOfTypeAll<Canvas>())
                    if (c.isRootCanvas && c.enabled && c.gameObject.scene.IsValid() && c.name != Voice.Name) { c.enabled = false; Hidden.Add(c); }
                return $"{Hidden.Count} canvases hidden";
            }
            case "cape": Cape.Wind = Figure.Wind = DevConsole.F(a[1]); if (a.Length > 2) Cape.Gravity = DevConsole.F(a[2]); return "set"; // cape <wind> [gravity]
            case "record": return Recorder.Start(a[1], DevConsole.F(a[2]), a.Length > 3 ? int.Parse(a[3]) : Screen.height >= 1080 ? 1080 : 720); // record <name> <seconds> [lines of the picture: 720 or 1080, as large as the window]
            case "skeleton": return ClientView.Skeleton(world, a.Length > 1);
            case "weapons": return ClientView.Weapons(world);
            case "dancer": Dancer.Prepare(world); return Dancer.Describe();
            case "blade": Retarget.Blade = new Vector3(DevConsole.F(a[1]), DevConsole.F(a[2]), DevConsole.F(a[3])); Retarget.Edge = new Vector3(DevConsole.F(a[4]), DevConsole.F(a[5]), DevConsole.F(a[6])); return "set";
            case "slip": return Measure.Slip(a[1], DevConsole.F(a[2])); // slip <motion> <m/s>
            case "watch": return Watched.Begin(world, int.Parse(a[1]), DevConsole.F(a[2]));
            case "trace": return Trace.Start(DevConsole.F(a[1])); // trace <seconds>: tools/run/kneel.py
            case "gait": return Carriage.Read(a[1], a.Length > 2 ? DevConsole.F(a[2]) : MotionMap.Walking.Upright, a.Length > 3 ? DevConsole.F(a[3]) : MotionMap.Walking.Calm); // gait <clip> [upright calm]
            case "clips": return Carriage.Clips(a.Skip(1)); // clips <word>...
            case "reach": return Measure.Reach(int.Parse(a[1]), int.Parse(a[2]));
            case "cost": return Measure.Cost();
            case "heights": return Measure.Heights(world);
            case "stage": return Stage.Run(world, a);
            case "page": return Page.Run(world, a); // page [open]: his place on the V Blood page
            case "drawn": return Figure.Run(a);
            case "relic": return Relic.Run(world, a); // relic [<name> x y z [ground] [wait]|off]: for a film, one thing the player wears lies or falls by itself
            case "click": return Director.Click(DevConsole.F(a[1]), DevConsole.F(a[2]));
            case "effects": ClientView.Effects = !ClientView.Effects; return ClientView.Effects.ToString();
            case "smooth": Director.Smooth = (UnityEngine.Rendering.HighDefinition.HDAdditionalCameraData.AntialiasingMode)int.Parse(a[1]); Director.Look(new[] { "look", "off" }); return Director.Smooth.ToString(); // smooth 0..3: how the next director camera smooths edges
            case "look": Presence.Locate(world.EntityManager); return Director.Look(a);
            case "language": Stunlock.Localization.Localization.LoadLanguage(a[1]); return Stunlock.Localization.Localization.CurrentLanguage; // language <English|Japanese|...>: the game's own, as its options change it
            case "press": // press <name> [n]: a button of the game's own windows, by name; without a name, all that are there
            {
                var all = Resources.FindObjectsOfTypeAll<UnityEngine.UI.Selectable>().Where(b => b.gameObject.scene.IsValid() && b.isActiveAndEnabled).ToArray();
                if (a.Length < 2) return string.Join(" | ", all.Select(b => $"{b.transform.parent?.name}/{b.name} at {b.transform.position.x:F0} {Screen.height - b.transform.position.y:F0}"));
                var it = all.Where(b => $"{b.transform.parent?.name}/{b.name}".Contains(a[1], StringComparison.OrdinalIgnoreCase)).Skip(a.Length > 2 ? int.Parse(a[2]) : 0).FirstOrDefault();
                if (it == null) return "none by that name";
                UnityEngine.EventSystems.ExecuteEvents.Execute(it.gameObject, new UnityEngine.EventSystems.PointerEventData(UnityEngine.EventSystems.EventSystem.current), UnityEngine.EventSystems.ExecuteEvents.pointerClickHandler);
                return $"pressed {it.transform.parent?.name}/{it.name}";
            }
            case "scroll": // scroll <part of a name> <0..1>: a list of the game's own windows, 1 is its top
            {
                var all = Resources.FindObjectsOfTypeAll<UnityEngine.UI.ScrollRect>().Where(b => b.gameObject.scene.IsValid() && b.isActiveAndEnabled).ToArray();
                foreach (var r in all) if (a.Length > 2 && $"{r.transform.parent?.name}/{r.name}".Contains(a[1], StringComparison.OrdinalIgnoreCase)) r.verticalNormalizedPosition = DevConsole.F(a[2]);
                return string.Join(" | ", all.Select(r => $"{r.transform.parent?.name}/{r.name} {r.verticalNormalizedPosition:F2}"));
            }
            case "aim": // aim x y z: the test player's pointer rests on that place
                Director.Point(Camera.main.WorldToScreenPoint(new Vector3(DevConsole.F(a[1]), DevConsole.F(a[2]), DevConsole.F(a[3]))), false);
                return "aimed";
            case "system": // system <part of a name> on|off: one of the client's own systems rests while a shot is taken (what opens a roof above the player)
            {
                var found = "";
                foreach (var s in world.Systems)
                {
                    var name = s.GetIl2CppType().Name;
                    if (!name.Contains(a[1], System.StringComparison.OrdinalIgnoreCase)) continue;
                    s.Enabled = a[2] == "on";
                    found += name + " ";
                }
                return found.Length == 0 ? "none by that name" : found + a[2];
            }
            case "stuff": // stuff <part of a name> [property value]: what the drawn things of that name are made of, or one number of it changed (for a film)
            {
                var text = new System.Collections.Generic.SortedDictionary<string, int>();
                foreach (var r in UnityEngine.Object.FindObjectsOfType<Renderer>())
                {
                    if (!r.name.Contains(a[1], StringComparison.OrdinalIgnoreCase)) continue;
                    var block = new MaterialPropertyBlock();
                    r.GetPropertyBlock(block);
                    foreach (var m in r.sharedMaterials)
                    {
                        if (m == null) continue;
                        if (a.Length > 3) { if (m.HasProperty(a[2])) { block.SetFloat(a[2], DevConsole.F(a[3])); r.SetPropertyBlock(block); } continue; }
                        var props = new System.Text.StringBuilder();
                        for (var i = 0; i < m.shader.GetPropertyCount(); i++)
                        {
                            var n = m.shader.GetPropertyName(i);
                            var t = m.shader.GetPropertyType(i);
                            if (t is UnityEngine.Rendering.ShaderPropertyType.Float or UnityEngine.Rendering.ShaderPropertyType.Range) props.Append(' ').Append(n).Append('=').Append(m.GetFloat(n).ToString("0.##")).Append('/').Append(block.GetFloat(n).ToString("0.##"));
                            else if (t == UnityEngine.Rendering.ShaderPropertyType.Texture && m.GetTexture(n) is { } x) props.Append(' ').Append(n).Append(':').Append(x.name);
                        }
                        var key = r.name + " | " + m.name + " | " + m.shader.name + " |" + props;
                        text[key] = text.TryGetValue(key, out var c) ? c + 1 : 1;
                    }
                }
                File.WriteAllLines(Path.Combine(BepInEx.Paths.BepInExRootPath, "dhampir", "stuff.txt"), text.Select(t => t.Value + "x " + t.Key));
                return text.Count + " kinds";
            }
            case "ui": // ui <part of a name> [off|on]: parts of the game's own windows, listed or put away while a shot is taken
            {
                var on = a.Length < 3 || a[2] == "on";
                var parts = Resources.FindObjectsOfTypeAll<RectTransform>().Where(t => t.gameObject.scene.IsValid() && t.name.Contains(a[1], StringComparison.OrdinalIgnoreCase) && (a.Length > 2 && on || t.gameObject.activeInHierarchy)).ToArray();
                if (a.Length > 2) foreach (var t in parts) t.gameObject.SetActive(on);
                return string.Join(" | ", parts.Take(40).Select(t => $"{(t.parent == null ? "" : t.parent.name)}/{t.name}"));
            }
            case "tree": // tree [part of a portrait's name]: how the game's V Blood tree is put together; with a name, those pictures are written to files
            {
                var menu = Resources.FindObjectsOfTypeAll<VBloodTrackingMenu>().FirstOrDefault(m => m.gameObject.scene.IsValid());
                if (menu == null) return "the menu has not been made yet";
                string Box(RectTransform r) => FormattableString.Invariant($"at=({r.anchoredPosition.x:F0},{r.anchoredPosition.y:F0}) size=({r.rect.width:F0}x{r.rect.height:F0}) anchor={r.anchorMin}-{r.anchorMax} pivot={r.pivot} scale={r.localScale.x:F2}");
                var said = new System.Collections.Generic.List<string>();
                if (a.Length > 1 && a[1] != "all")
                {
                    foreach (var s in Resources.FindObjectsOfTypeAll<Sprite>().Where(s => s.name.Contains(a[1], StringComparison.OrdinalIgnoreCase)).Take(12))
                    {
                        var file = Path.Combine(Paths.BepInExRootPath, "dhampir", "ui_" + s.name + ".png");
                        var rt = RenderTexture.GetTemporary(s.texture.width, s.texture.height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
                        Graphics.Blit(s.texture, rt);
                        var was = RenderTexture.active; RenderTexture.active = rt;
                        var t = new Texture2D(rt.width, rt.height, TextureFormat.RGBA32, false);
                        t.ReadPixels(new Rect(0, 0, rt.width, rt.height), 0, 0); t.Apply();
                        RenderTexture.active = was; RenderTexture.ReleaseTemporary(rt);
                        File.WriteAllBytes(file, ImageConversion.EncodeToPNG(t));
                        said.Add($"{s.name} texture={s.texture.width}x{s.texture.height} {s.texture.format} rect={s.rect} pivot={s.pivot} ppu={s.pixelsPerUnit}");
                    }
                    return string.Join("\n    ", said);
                }
                void Walk(Transform t, int deep)
                {
                    var r = t.TryCast<RectTransform>();
                    var parts = string.Join("+", t.GetComponents<Component>().Where(c => c != null).Select(c => c.GetIl2CppType().Name).Where(n => n is not ("RectTransform" or "CanvasRenderer")));
                    var image = t.GetComponent<UnityEngine.UI.Image>();
                    said.Add(new string(' ', deep * 2) + $"{t.name}{(t.gameObject.activeSelf ? "" : " (off)")} {(r == null ? "" : Box(r))} [{parts}]" + (image == null ? "" : $" sprite={(image.sprite == null ? "none" : image.sprite.name)} mat={image.material.name} color={image.color}"));
                    if (deep < 9) for (var i = 0; i < t.childCount; i++) Walk(t.GetChild(i), deep + 1);
                }
                var node = menu.VBloodEntriesNode;
                said.Add($"{node.name} in {node.parent.name} in {node.parent.parent.name}: {Box(node)}, {node.childCount} children");
                for (var i = 0; i < node.childCount && (a.Length > 1 || i < 4); i++) if (node.GetChild(i).gameObject.activeSelf) Walk(node.GetChild(i), 1);
                Walk(menu.SelectedUnitParent, 0);
                File.WriteAllLines(Path.Combine(Paths.BepInExRootPath, "dhampir", "tree.txt"), said);
                return $"{said.Count} lines written";
            }
            case "yaw": // yaw <degrees>: the game's own camera turned, as the player turns it with the right button held
            {
                var em = world.EntityManager;
                var n = 0;
                foreach (var e in DevConsole.All<ProjectM.TopdownCameraState>(em))
                {
                    var c = em.GetComponentData<ProjectM.TopdownCameraState>(e);
                    c.Yaw = DevConsole.F(a[1]) * Mathf.Deg2Rad;
                    em.SetComponentData(e, c);
                    n++;
                }
                return $"{n} turned";
            }
            case "wheel": // wheel <notches>: the player's mouse wheel, as they come closer with the game's own camera
                UnityEngine.InputSystem.InputSystem.QueueStateEvent(UnityEngine.InputSystem.Mouse.current, new UnityEngine.InputSystem.LowLevel.MouseState { position = UnityEngine.InputSystem.Mouse.current.position.ReadValue(), scroll = new Vector2(0f, 120f * DevConsole.F(a[1])) });
                return "turned";
            case "spar": return Sparring.Run(a); // spar [seconds] [reaction s] [chance to notice]
            case "key": return Director.Press(a[1], a.Length > 2 ? int.Parse(a[2]) : 120);
            case "light": // light hero|pendant lumen range
            {
                if (ClientView.Lights == null) return "no hunter in view";
                ClientView.Lights.Set(a[1], DevConsole.F(a[2]), DevConsole.F(a[3]));
                return "set";
            }
            case "score": return Sound.ScoreSheet(a.Length > 1); // score [again]: when each sound around him began
            case "moon": Leap.Glare = DevConsole.F(a[1]); Leap.Held = a.Length > 2; return "set"; // moon <candela> [hold]: how bright the place is where he will come down
            case "dark": // dark <0..1>|off [lamps]: the night as it is while he takes it away
                Dark.Held = a[1] == "off" ? null : DevConsole.F(a[1]);
                if (a.Length > 2) { Dark.Gather(Presence.At, 40f); Dark.Drink(DevConsole.F(a[2]), null); }
                if (a[1] == "off") Dark.Relight();
                return Dark.Describe();
            case "nightfall": return Nightfall.Describe();
            case "kneel": Night.Kneels = DevConsole.F(a[1]); return "set"; // kneel <seconds>: how long he pays, for a film; the server must be told the same
            case "thread": // thread <x> <z> [width]: a white line from the player so far
            {
                Threads.Clear();
                var from = Presence.At;
                var to = from + new Vector3(DevConsole.F(a[1]), 0f, DevConsole.F(a[2]));
                var s = Threads.Make(48, Color.white);
                var at = Enumerable.Range(0, 48).Select(i => Threads.Ground(Vector3.Lerp(from, to, i / 47f)) + Vector3.up * 0.06f).ToArray();
                s.Lay(i => (at[i], a.Length > 3 ? DevConsole.F(a[3]) : 0.05f));
                Threads.Color(s, Color.white * (a.Length > 4 ? DevConsole.F(a[4]) : 1f));
                return $"mask {Camera.main.cullingMask:x} layer {s.Go.layer} visible {s.Go.GetComponent<MeshRenderer>().isVisible} verts {s.Mesh.vertexCount} {s.Mesh.vertices[2]} {s.Mesh.vertices[3]} tris {s.Mesh.triangles.Length} eye {Threads.Eye()} {at[0]} to {at[47]}, {at.Max(p => p.y) - at.Min(p => p.y):F1} m up and down";
            }
            case "glow": return ClientView.SetGlow(DevConsole.F(a[1]));
            case "say": Dialogue.Only = a.Length > 2 ? int.Parse(a[2]) : 0; var spoken = LeftHand.Say(a[1]); Dialogue.Only = 0; return spoken; // say <talk> [n]: or its n-th line alone
            case "dump": // dump #<entity index> [component words...]: what this side of the game knows about it
                return Lens.Dump(world, world.EntityManager.GetEntityByEntityIndex(int.Parse(a[1][1..])), a[2..]);
            case "with": // with <component> [component words...]: who carries it here, the nearest to the player first
            {
                var em = world.EntityManager;
                return string.Join("\n  ", Lens.With(world, a[1]).OrderBy(e => em.HasComponent<Unity.Transforms.Translation>(e) ? Vector3.Distance(Presence.At, em.GetComponentData<Unity.Transforms.Translation>(e).Value) : 1e6f).Take(14).Select(e => $"#{e.Index} {(em.HasComponent<Stunlock.Core.PrefabGUID>(e) ? Lens.Name(world, em.GetComponentData<Stunlock.Core.PrefabGUID>(e)._Value) : "")} {(em.HasComponent<Unity.Transforms.Translation>(e) ? em.GetComponentData<Unity.Transforms.Translation>(e).Value.ToString() : "")} {(a.Length > 2 ? Lens.Dump(world, e, a[2..]) : "")}"));
            }
            case "trees": return Senses.Trees();
            case "fits": return string.Join(" | ", a.Skip(1).Select(LeftHand.Fitting)); // fits <moment>...: what could be said of it here and now
            case "facts": return Senses.Describe();
            case "self": return Senses.Self(world);
            case "said": return LeftHand.Said();
            case "forget": return LeftHand.Forget();
            case "remember": return LeftHand.Remember(a[1], DevConsole.F(a[2])); // remember losses 3
            case "voices": Sound.Takes = a[1] == "off" ? null : string.Join(' ', a.Skip(1)); return Sound.Takes ?? "the installed ones"; // voices <folder>|off: for a film, recordings that are not installed
            case "tongue": return a.Length > 2 ? Tongue.Choose(a[1], a[2]) : Tongue.Describe(); // tongue voice|words <code>
            case "moment": LeftHand.Moment(a[1]); return LeftHand.Said();
            case "music": return Silence.Describe();
            case "buses": if (a.Length > 1) Sound.World(DevConsole.F(a[1])); return Sound.Buses(); // buses [level of all]
            case "tune": return Sound.Tune(a[1] == "on"); // tune on|off: the game's own music, which the test client's settings keep mute
            case "plate": return NamePlate.Show(a[1] == "on"); // plate on|off: the letter over him, taken away for a film
            case "sound": return Sound.Describe() + "; " + Dialogue.Describe();
            case "walls": Sound.Walls = a[1] == "on"; return "set"; // as if he stood before a castle
            case "next": LeftHand.Forced.Clear(); LeftHand.Forced.AddRange(a.Skip(1)); return "set"; // next [talk]...: what will be said at its moment, and nothing else until then; for a film
            case "mute": Sound.Mute = a[1] == "on"; return "set"; // leaves only what the game itself makes of him
            case "events": return Sound.Overheard(a.Length > 1); // events [again]: the game's own sounds made where he stands
            case "words": return Voice.Describe(); // what the subtitle last showed, and in which font
            case "remarks": LeftHand.Mute = a[1] == "off"; return "set"; // for a test that says its own lines
            case "listen": return Recorder.Listen(a[1], DevConsole.F(a[2])); // listen <name> <seconds>: what the player hears, as a .wav
            case "presence": return Presence.Describe();
            case "materials": return ClientView.Materials();
            case "inspect": return ClientView.Inspect(world);
            case "views": return ClientView.Describe();
            case "motion": ClientView.Forced = a.Length > 1 ? a[1] : null; return "ok";
            case "cam":
            {
                var c = Camera.main;
                return c == null ? "none" : $"{c.name} pos={c.transform.position} fwd={c.transform.forward} fov={c.fieldOfView:F0}";
            }
            default: return "unknown command";
        }
    }
}
