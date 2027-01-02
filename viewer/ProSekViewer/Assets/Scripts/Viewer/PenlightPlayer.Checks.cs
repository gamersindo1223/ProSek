#if UNITY_EDITOR
using System.Collections.Generic;
using Sekai.Live;
using UnityEngine;
using UnityEngine.Playables;
using UnityEngine.Timeline;
using Object = UnityEngine.Object;
using static ProSek.Viewer.ViewerFeatureChecks;

namespace ProSek.Viewer
{
    internal sealed partial class PenlightPlayer
    {
        private static void TestBindings()
        {
            var root = new GameObject("Test audience") { hideFlags = HideFlags.HideAndDontSave };
            var timeline = ScriptableObject.CreateInstance<TimelineAsset>();
            var tracks = new List<AnimationTrack>();
            var section = timeline.CreateTrack<GroupTrack>(null, "Near");
            GameObject Child(GameObject parent, string name)
            {
                var child = new GameObject(name);
                child.transform.SetParent(parent.transform, false);
                return child;
            }
            AnimationTrack Label(string name, GroupTrack group = null)
            {
                var label = timeline.CreateTrack<AnimationTrack>(group, name);
                label.name = name;
                tracks.Add(label);
                return label;
            }
            try
            {
                var far = Child(root, "Far").AddComponent<PenlightParameter>();
                var near = Child(root, "Near").AddComponent<PenlightParameter>();
                var farKey = Child(far.gameObject, "Tint").AddComponent<PenlightColor>();
                var nearKey = Child(near.gameObject, "Tint").AddComponent<PenlightColor>();
                var first = Child(near.gameObject, "First").AddComponent<PenlightColor>();
                far.penlightColors = new[] { farKey };
                near.penlightColors = new[] { first, null, nearKey };
                var late = Child(near.gameObject, "Anim_1").AddComponent<PenlightAnimationKey>();
                var early = Child(near.gameObject, "Anim_0").AddComponent<PenlightAnimationKey>();
                var director = root.AddComponent<PlayableDirector>();
                director.enabled = false;
                director.playOnAwake = false;
                director.playableAsset = timeline;
                var keys = new PenlightPlayerRig.Keys(root);
                var motionOne = Label("Motion 1", section);
                var motionTwo = Label("Motion 2", section);
                var scoped = Label("Tint", section);
                var path = Label("Far/Tint");
                var ambiguous = Label("Tint");
                var missing = Label("Absent/Tint");
                var third = Label("Penlight 3", section);
                var hole = Label("Penlight 2", section);
                var start = Label("Near/Penlight 1");
                Label("Far/Penlight 0");
                Require(keys.MotionFor(far).Length == 0 && keys.MotionFor(near).Length == 2,
                    "unrelated renderer does not inherit a sibling's key bank");
                Require(keys.Resolve(motionOne, tracks) == early.gameObject && keys.Resolve(motionTwo, tracks) == late.gameObject,
                    "numbered penlight keys before hierarchy order across index conventions");
                Require(keys.Resolve(scoped, tracks) == nearKey.gameObject && keys.Resolve(path, tracks) == farKey.gameObject,
                    "penlight group and path disambiguate repeated key names");
                Require(!keys.Resolve(ambiguous, tracks) && !keys.Resolve(missing, tracks), "no arbitrary penlight leaf fallback");
                Require(keys.Resolve(start, tracks) == first.gameObject && !keys.Resolve(hole, tracks) &&
                    keys.Resolve(third, tracks) == nearKey.gameObject, "per-section reference order, one-based labels and sparse slots");
                var actual = early.gameObject.AddComponent<Animator>();
                director.SetGenericBinding(ambiguous, actual);
                Require(keys.Resolve(ambiguous, tracks) == actual.gameObject, "explicit penlight director binding beats labels");
                director.ClearGenericBinding(ambiguous);
                near.transform.SetAsFirstSibling();
                tracks.Reverse();
                keys = new PenlightPlayerRig.Keys(root);
                Require(keys.Resolve(start, tracks) == first.gameObject && keys.Resolve(path, tracks) == farKey.gameObject,
                    "penlight binding independent of track and hierarchy order");
                TestKeyOutputs(timeline, keys, tracks, scoped, path, nearKey, farKey);
            }
            finally
            {
                Object.DestroyImmediate(root);
                foreach (var track in tracks) Release(track);
                Release(section);
                Release(timeline);
            }
        }

        private static void TestKeyOutputs(TimelineAsset timeline, PenlightPlayerRig.Keys keys, List<AnimationTrack> tracks,
            AnimationTrack near, AnimationTrack far, PenlightColor a, PenlightColor b)
        {
            var player = new PenlightPlayer();
            var owned = new List<Object>();
            Animator Output(AnimationTrack track, float from, float to)
            {
                var clip = new AnimationClip();
                owned.Add(clip);
                UnityEditor.AnimationUtility.SetEditorCurve(clip,
                    UnityEditor.EditorCurveBinding.FloatCurve("", typeof(PenlightColor), "weight"),
                    AnimationCurve.Linear(0, from, 2, to));
                var placement = track.CreateClip(clip);
                owned.Add(placement.asset);
                var target = keys.Resolve(track, tracks).AddComponent<Animator>();
                target.cullingMode = AnimatorCullingMode.AlwaysAnimate;
                return target;
            }
            try
            {
                player._root = new GameObject("Penlight output check") { hideFlags = HideFlags.HideAndDontSave };
                var targets = new Dictionary<TrackAsset, Animator> { [far] = Output(far, 1, 0), [near] = Output(near, 0, 1) };
                player._end = timeline.duration;
                player.BuildGraph(targets);
                player.Sample(1.5f);
                Require(player.ClipCount == 2 && Mathf.Abs(a.weight - .75f) < .001f && Mathf.Abs(b.weight - .25f) < .001f,
                    "distinct bound penlight outputs");
                player.Sample(.5f);
                Require(Mathf.Abs(a.weight - .25f) < .001f && Mathf.Abs(b.weight - .75f) < .001f,
                    "reverse seek on actual penlight weight curves");
            }
            finally
            {
                player.Clear();
                for (int i = owned.Count - 1; i >= 0; --i) Release(owned[i]);
            }
        }

        private static void TestPoseBlend()
        {
            var root = new GameObject("Test poses") { hideFlags = HideFlags.HideAndDontSave };
            var mesh = new Mesh();
            var material = new Material(Shader.Find("ProSek/Stage"));
            var rig = new PenlightPlayerRig();
            try
            {
                var renderer = root.AddComponent<MeshRenderer>();
                renderer.sharedMaterial = material;
                mesh.vertices = new[] { Vector3.zero, Vector3.up, Vector3.right * .1f,
                    Vector3.right, Vector3.right + Vector3.up, Vector3.right * 1.1f };
                mesh.triangles = new[] { 0, 1, 2, 3, 4, 5 };
                root.AddComponent<MeshFilter>().sharedMesh = mesh;
                var rest = renderer.localBounds;
                var p = root.AddComponent<PenlightParameter>();
                var a = root.AddComponent<PenlightAnimationKey>();
                var b = root.AddComponent<PenlightAnimationKey>();
                var tint = root.AddComponent<PenlightColor>();
                tint.color = new Color(2f, .25f, 0f, 1f);
                tint.weight = a.weight = b.weight = 1;
                a.handRoll = 170 * Mathf.Deg2Rad;
                b.handRoll = -170 * Mathf.Deg2Rad;
                a.elbowPosition = Vector3.right * 4;
                p.animationKeys = new[] { a, b };
                p.penlightColors = new[] { tint };
                rig.Bind(p, renderer, new PenlightPlayerRig.Keys(root), true, true);
                rig.Apply();
                var palette = (Texture2D)material.GetTexture("_ColorTex");
                var stream = renderer.additionalVertexStreams;
                var blended = stream.vertices;
                Vector3 axis = blended[1] - blended[0];
                Require((axis - Vector3.down).sqrMagnitude < .00001f && blended[0].x > 2 &&
                    renderer.localBounds.max.x >= blended[4].x - .0001f, "rigid penlight blend across angle wrap and extended culling bounds");
                if (SystemInfo.SupportsTextureFormat(TextureFormat.RGBAFloat))
                    Require(Mathf.Approximately(palette.GetPixel(0, 0).r, 2f), "HDR penlight key retained");
                a.weight = b.weight = tint.weight = 0;
                rig.Apply();
                Require(stream.vertices[1] == Vector3.up && palette.GetPixel(0, 0) == Color.clear, "zero-weight penlight keys reset pose and palette");
                a.weight = b.weight = tint.weight = 1;
                rig.Apply();
                Require(stream.vertices[1] == blended[1] && palette.GetPixel(0, 0).r >= .99f, "penlight resample restores pose and palette");
                rig.Clear();
                Require(renderer.localBounds.Equals(rest) && mesh.vertices[1] == Vector3.up && !renderer.additionalVertexStreams,
                    "penlight culling restoration and shared mesh isolation");
            }
            finally
            {
                rig.Clear();
                Object.DestroyImmediate(root);
                Release(mesh);
                Release(material);
            }
        }
    }
}
#endif
