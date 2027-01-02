#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using UnityEngine;
using Object = UnityEngine.Object;
using static ProSek.Viewer.ViewerFeatureChecks;

namespace ProSek.Viewer
{
    internal sealed partial class SceneDisplay
    {
        internal static void CheckScenery()
        {
            var root = new GameObject("Display fixture") { hideFlags = HideFlags.HideAndDontSave };
            GameObject Node(string name, GameObject parent)
            {
                var child = new GameObject(name);
                child.transform.SetParent(parent.transform, false);
                return child;
            }
            var display = new SceneDisplay();
            SceneDisplayScenery scenery = null;
            Material native = null, animated = null, crowd = null, glow = null;
            var clip = new AnimationClip { name = "Synthetic movement", legacy = true };
            var player = root.AddComponent<CharacterPlayer>();
            var actors = (List<GameObject>)player.Dancers;
            var actor = Node("Actor", root);
            var camera = Node("Camera", root).AddComponent<Camera>();
            camera.enabled = false;
            int previousAA = QualitySettings.antiAliasing;
            bool allowAA = camera.allowMSAA;
            try
            {
                Require(PjskMaterialRemap.CharacterToon && PjskMaterialRemap.Transparent, "display shaders");
                native = new Material(PjskMaterialRemap.CharacterToon) { name = "Sleeve" };
                animated = new Material(native) { name = "Animated" };
                animated.SetFloat(Width, .002f);
                crowd = new Material(PjskMaterialRemap.Transparent) { name = "Audience" };
                glow = new Material(crowd) { name = "Audience_Penlight" };
                var skin = actor.AddComponent<MeshRenderer>();
                skin.sharedMaterials = new[] { native, native };
                var guest = Node("Guest", actor);
                guest.AddComponent<ImportedDancer>();
                var guestSkin = guest.AddComponent<MeshRenderer>();
                guestSkin.sharedMaterial = native;
                var joint = Node("Joint", actor).transform;
                var pose = Node("Pose", actor).transform;
                actors.Add(actor);
                clip.SetCurve("Joint", typeof(Transform), "localPosition.x", AnimationCurve.Linear(0, 0, 1, 1));
                ((List<AnimationClip>)player.AvailableClips).Add(clip);
                player.SelectClip(0);
                player.SeekStandalone(.375f);
                player.StandalonePlaying = true;
                pose.localRotation = Quaternion.Euler(18, 27, 9);
                var held = pose.localRotation;
                var sampled = joint.localPosition;
                Require(Mathf.Approximately(sampled.x, .375f), "synthetic standalone animation sample");

                var prefab = Node("Scene", root);
                prefab.AddComponent<MeshRenderer>().sharedMaterials = new[] { crowd, glow };
                prefab.AddComponent<Camera>().enabled = false;
                SceneDisplayScenery.Replace(ref scenery, SceneDisplayScenery.Create("One", new[] { prefab }, true));
                var first = scenery.Root;
                var stage = first.GetComponentInChildren<Renderer>();
                var original = stage.sharedMaterials;
                Require(original[0] != crowd && !first.GetComponentInChildren<Camera>().enabled, "isolated scene");
                display.Bind(actors, first, null);
                Require(display.AudienceCount == 1 && display.Slots.Count == 5, "separate audience and penlight");
                display.Slots[0].Hidden = true;
                var guestSlot = display.Slots.Find(s => s.Layer == Layer.Guest);
                Require(guestSlot != null, "imported material slot");
                guestSlot.Hidden = true;
                display.AudienceVisible = false;
                display.OutlineScale = .5f;
                display.Apply();
                // A cue has replaced a material since the controls were indexed.
                skin.sharedMaterials = new[] { native, animated };
                var lighting = new MaterialPropertyBlock();
                lighting.SetColor("_ActorAmbient", Color.red);
                skin.SetPropertyBlock(lighting);
                stage.forceRenderingOff = true;
                display.BeforeCamera(camera);
                var masked = skin.sharedMaterials;
                Require(masked[0] == display._invisible && guestSkin.sharedMaterial == display._invisible &&
                    Mathf.Approximately(masked[1].GetFloat(Width), .001f), "slot mask and outline multiplier");
                Require(stage.sharedMaterial == display._invisible && stage.sharedMaterials[1] == original[1] &&
                    stage.forceRenderingOff, "audience respects independent camera routing");
                display.AfterCamera(camera);
                skin.GetPropertyBlock(lighting);
                Require(lighting.GetColor("_ActorAmbient") == Color.red, "renderer-wide actor light survives mask");
                Require(stage.sharedMaterial == original[0] && stage.forceRenderingOff &&
                    skin.sharedMaterials[1] == animated && guestSkin.sharedMaterial == native &&
                    Mathf.Approximately(animated.GetFloat(Width), .002f), "animated materials restored");
                var second = SceneDisplayScenery.Create("Two", new[] { prefab }, false);
                SceneDisplayScenery.Replace(ref scenery, second);
                display.Bind(actors, scenery.Root, null);
                Require(!first && !original[0] && crowd && display.Slots[0].Hidden, "swap keeps actor edits and releases only owned copies");
                try
                {
                    SceneDisplayScenery.Replace(ref scenery, SceneDisplayScenery.Create("Bad", Array.Empty<GameObject>(), false));
                }
                catch (InvalidOperationException) { }
                Require(scenery == second && scenery.Root.activeSelf, "failed load leaves prior scenery");
                SceneDisplayScenery.Replace(ref scenery, null);
                display.Bind(actors, null, null);
                Require(player.Dancers[0] == actor && player.ActiveClip == clip && player.StandalonePlaying &&
                    Mathf.Approximately(player.StandaloneTime, .375f) && joint.localPosition == sampled && pose.localRotation == held,
                    "swap and unload preserve model, sampled pose, clip and clock");
                display.SetSamples(0, camera);
                Require(!camera.allowMSAA, "disable MSAA");
                skin.enabled = false;
                display.BeforeCamera(camera);
                display.Reset();
                Require(!skin.enabled && skin.sharedMaterials[0] == native && guestSkin.sharedMaterial == native &&
                    !display.Slots[0].Hidden && display.AudienceVisible && camera.allowMSAA == allowAA &&
                    QualitySettings.antiAliasing == previousAA, "display reset preserves animator state and camera defaults");
            }
            finally
            {
                display.Dispose();
                scenery?.Dispose();
                // CharacterPlayer.Clear uses delayed destruction in play mode; this fixture owns its own actor.
                actors.Clear();
                Object.DestroyImmediate(root);
                Object.DestroyImmediate(clip);
                Object.DestroyImmediate(native);
                Object.DestroyImmediate(animated);
                Object.DestroyImmediate(crowd);
                Object.DestroyImmediate(glow);
            }
        }
    }
}
#endif
