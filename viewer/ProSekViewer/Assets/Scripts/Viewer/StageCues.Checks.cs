#if UNITY_EDITOR
using System.Collections.Generic;
using Sekai.Core.Live;
using UnityEngine;
using UnityEngine.Playables;
using UnityEngine.Timeline;
using Object = UnityEngine.Object;
using static ProSek.Viewer.ViewerFeatureChecks;

namespace ProSek.Viewer
{
    internal sealed partial class StageCues
    {
        [UnityEditor.MenuItem("Tools/ProSek/Test stage camera bindings")]
        public static void CheckCameraBindings()
        {
            var cues = new StageCues();
            var timeline = ScriptableObject.CreateInstance<TimelineAsset>();
            var owned = new List<Object> { timeline };
            var root = new GameObject("Synthetic stage") { hideFlags = HideFlags.HideAndDontSave };
            GameObject Node(string name, GameObject parent)
            {
                var node = new GameObject(name);
                node.transform.SetParent(parent.transform, false);
                return node;
            }
            MeshRenderer Marker(string name, GameObject parent)
            {
                var node = Node(name, parent);
                node.AddComponent<StageObjDrawCameraSelectController>();
                return node.AddComponent<MeshRenderer>();
            }
            StageObjDrawCameraSelectTrack RouteTrack(string name, DisplayCameraLayerKinds mode, GroupTrack group = null)
            {
                var track = timeline.CreateTrack<StageObjDrawCameraSelectTrack>(group, name);
                track.name = name; // Timeline uniquifies names shared with a group on creation.
                owned.Add(track);
                var clip = track.CreateClip<StageObjDrawCameraSelectClip>();
                owned.Add(clip.asset);
                clip.start = 1;
                clip.duration = 1;
                ((StageObjDrawCameraSelectClip)clip.asset)._displayCameraLayerKind = mode;
                return track;
            }
            const DisplayCameraLayerKinds main = DisplayCameraLayerKinds.MainCameraOnly;
            const DisplayCameraLayerKinds sub = DisplayCameraLayerKinds.SubCameraOnly;
            try
            {
                var other = Node("StageDecoration4", root);
                var target = Node("StageDecoration1", root);
                cues._roots.Add(other);
                cues._roots.Add(target);
                var decoy = Marker("Panel", Node("Left", other));
                var right = Marker("Panel", Node("Right", target));
                var left = Marker("Panel", Node("Left", target));
                var hidden = Node("Hidden", left.gameObject).AddComponent<MeshRenderer>();
                hidden.forceRenderingOff = true;
                var group = timeline.CreateTrack<GroupTrack>(null, "StageDecoration 1");
                owned.Add(group);
                RouteTrack("Left/Panel", sub, group);
                RouteTrack("StageDecoration1/Right/Panel", main);
                var weak = RouteTrack("StageDecoration4/Left/Panel", sub);
                var director = target.AddComponent<PlayableDirector>();
                director.enabled = false;
                director.playOnAwake = false;
                director.playableAsset = timeline;
                director.SetGenericBinding(weak, right.GetComponent<StageObjDrawCameraSelectController>());
                var direct = cues.CameraTargets(new[] { weak });
                Require(direct.TryGetValue(weak, out var bound) && bound == right.transform, "explicit stage director takes precedence");
                director.ClearGenericBinding(weak);
                weak.muted = true;
                cues.Bind(timeline);
                cues.Bind(timeline);
                cues.Sample(1.5f);
                Require(cues.Count == 2 && left.forceRenderingOff && VisibleInCamera(left, true) &&
                    !right.forceRenderingOff && !VisibleInCamera(right, true) && !decoy.forceRenderingOff &&
                    VisibleInCamera(decoy, true), "qualified paths, muted track and duplicated leaves across decorations");
                cues.BeforeSample();
                cues.Sample(2);
                Require(VisibleInCamera(right, true) && !left.forceRenderingOff && hidden.forceRenderingOff,
                    "half-open stage camera routes preserve existing suppression");
                cues.BeforeSample();
                cues.Sample(1);
                Require(left.forceRenderingOff && !VisibleInCamera(right, true), "stage camera route on reverse seek");
                cues.BeforeSample();

                var missing = RouteTrack("StageDecoration2/Left/Panel", sub);
                var ambiguous = RouteTrack("Panel", main);
                Require(cues.CameraTargets(new[] { missing, ambiguous }).Count == 0, "no fallback across missing or ambiguous stage paths");
                var invalid = RouteTrack("StageDecoration4/Missing", sub);
                Require(cues.CameraTargets(new[] { invalid }).Count == 0, "missing explicit path never selects a singleton marker");
                var section = timeline.CreateTrack<GroupTrack>(null, "StageDecoration1/Left/Panel");
                owned.Add(section);
                var grouped = RouteTrack("Camera route", sub, section);
                Require(cues.CameraTargets(new[] { grouped }).TryGetValue(grouped, out var found) && found == left.transform,
                    "controller path carried by parent group");
                var named = RouteTrack("Right/Panel", main);
                var anonymous = RouteTrack("Camera route", sub);
                var mixed = cues.CameraTargets(new[] { anonymous, named });
                Require(mixed.Count == 2 && mixed[named] == right.transform && mixed[anonymous] == left.transform,
                    "reserve named controller before unique-cohort fallback");
                var second = RouteTrack("Camera route B", main);
                var fallback = cues.CameraTargets(new[] { anonymous, second });
                Require(fallback.Count == 2 && fallback[anonymous] == right.transform && fallback[second] == left.transform,
                    "legacy order within the only matching controller cohort");
                Marker("Elsewhere", other);
                Require(cues.CameraTargets(new[] { anonymous, second }).Count == 0, "equally sized decorations do not select by root order");
                Marker("Panel", Node("Left", Node("Nested", target)));
                var anchored = RouteTrack("StageDecoration1/Left/Panel", sub);
                Require(cues.CameraTargets(new[] { anchored }).TryGetValue(anchored, out var exact) && exact == left.transform,
                    "absolute decoration path beats a nested suffix");
                var duplicate = Marker("Panel", left.transform.parent.gameObject);
                Require(cues.CameraTargets(new[] { anchored }).Count == 0,
                    "identical sibling paths are not unique");
                Require(!duplicate.forceRenderingOff && hidden.forceRenderingOff, "unrelated renderers untouched");
                var bank = Node("StageDecoration7", root);
                cues._roots.Add(bank);
                var two = Marker("Bank_2", bank);
                var one = Marker("Bank_1", bank);
                var bankOne = RouteTrack("StageDecoration[7]/Bank 01", sub);
                var bankTwo = RouteTrack("StageDecoration7/Bank 02", main);
                var numbered = cues.CameraTargets(new[] { bankOne, bankTwo });
                Require(numbered.Count == 2 && numbered[bankOne] == one.transform && numbered[bankTwo] == two.transform,
                    "numbered stage labels beat controller order");
            }
            finally
            {
                cues.Clear();
                Object.DestroyImmediate(root);
                for (int i = owned.Count - 1; i >= 0; --i) if (owned[i]) Object.DestroyImmediate(owned[i]);
            }
        }
    }
}
#endif
