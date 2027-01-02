#if UNITY_EDITOR
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using UnityEngine.Timeline;
using static ProSek.Viewer.PjskLiveMonitorUpdater;
using static ProSek.Viewer.ViewerFeatureChecks;

namespace ProSek.Viewer
{
    internal sealed partial class MonitorFeedRig
    {
        internal static void CheckMetadata(int id, AssetBundle bundle)
        {
            if (id != 10 && id != 51 && id != 110 && id != 662 && id != 729) return;
            var rig = new MonitorFeedRig { _id = id };
            var dest = new GameObject("Probe output").AddComponent<Camera>();
            dest.enabled = false;
            try
            {
                rig.ReadTracks(bundle);
                rig.CreateRig();
                Input fields = 0;
                foreach (var track in rig._tracks)
                foreach (var take in track)
                {
                    var binding = rig.Resolve(take.Clip);
                    foreach (var write in binding.Writes) fields |= write.keys;
                    if (binding.Pose == null) continue;
                    float t = (float)(.5 * (take.Start + take.End));
                    rig.Sample(t, dest, null);
                    Require(rig.Source != "live fallback", "sub-camera pose " + id);
                }
                Debug.Log($"[ProSek metadata] sub {id:0000} {fields}, adjustments={rig._adjustments.Count}");
                Input expected = id switch
                {
                    51 or 110 => Input.Pose | Input.LowerTarget | Input.Aim | Input.Fov,
                    662 => Input.Pose | Input.Fov | Input.Focal | Input.Focus,
                    729 => Input.Pose | Input.UseParameter | Input.Parameter,
                    _ => Input.Pose
                };
                Require((fields & expected) == expected && (id != 662 || rig._adjustments.Count == 1), "sub-camera fields " + id);
            }
            finally { rig.Release(); Object.DestroyImmediate(dest.gameObject); }
        }

        // Called from TestMonitorFeeds, including the combined Edit Mode checks.
        internal static void CheckDirectedFeed()
        {
            var root = new GameObject("Directed monitor fixture") { hideFlags = HideFlags.HideAndDontSave };
            var previous = RenderTexture.active;
            bool fog = RenderSettings.fog;
            var sample = new Texture2D(1, 1, TextureFormat.RGBA32, false);
            var red = new Material(Shader.Find("Unlit/Color")) { color = Color.red };
            var blue = new Material(red) { color = Color.blue };
            var original = new Material(Shader.Find("ProSek/Monitor")) { mainTexture = Texture2D.blackTexture };
            var bezel = new Material(original);
            var owner = root.AddComponent<PjskLiveMonitorUpdater>();
            var main = Child(root.transform, "Main").gameObject.AddComponent<Camera>();
            main.enabled = false;
            main.cullingMask = 1 << 29;
            main.transform.SetPositionAndRotation(Vector3.left * 6, Quaternion.LookRotation(Vector3.right));
            var lens = Child(root.transform, "Optical head").gameObject.AddComponent<Camera>();
            lens.enabled = false;
            lens.cullingMask = (1 << 28) | (1 << 29);
            lens.clearFlags = CameraClearFlags.SolidColor;
            lens.backgroundColor = Color.green;
            lens.transform.position = Vector3.left * 4;
            lens.orthographic = true;
            lens.orthographicSize = 1.5f;
            var controller = root.AddComponent<Sekai.Core.SubCamera>();
            controller.currentCamera = lens;
            controller.activeTarget = true;
            controller.target = Child(root.transform, "Aim");
            controller.isRenderManyCharacter = true;

            Renderer Box(Transform parent, float x, Material material, int layer)
            {
                var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
                go.transform.SetParent(parent, false);
                go.transform.position = new Vector3(x, 0, 0);
                go.layer = layer;
                var renderer = go.GetComponent<Renderer>();
                renderer.sharedMaterial = material;
                return renderer;
            }
            Color Read(RenderTexture rt, int x = 128)
            {
                Require(rt && rt.IsCreated() && rt.width == 256 && rt.height == 128, "created sub target");
                try
                {
                    RenderTexture.active = rt;
                    sample.ReadPixels(new Rect(x, 64, 1, 1), 0, 0);
                    sample.Apply();
                    return sample.GetPixel(0, 0);
                }
                finally { RenderTexture.active = previous; }
            }
            void Retire(Camera camera)
            {
                if (camera.targetTexture && camera.targetTexture.name == "Monitor.Sub") owner.FeedsEnabled = false;
            }
            try
            {
                RenderSettings.fog = false;
                CheckShotCuts(owner, root.transform);
                Box(root.transform, 0, red, 28); // visible to the supplied camera only
                var panel = Child(root.transform, "Panel");
                var monitor = panel.gameObject.AddComponent<Sekai.Core.LiveMonitor>();
                monitor._material = original;
                monitor.imageType = SubImage;
                monitor.brightness = 1;
                var trim = Child(panel, "Bezel").gameObject.AddComponent<MeshRenderer>();
                trim.sharedMaterial = bezel;
                var screen = Box(panel, -2, original, 29);
                var props = new MaterialPropertyBlock();
                props.SetFloat("_Intensity", .75f);
                screen.SetPropertyBlock(props);
                var receiver = Child(root.transform, "Second screen").gameObject;
                receiver.layer = 29;
                var other = receiver.AddComponent<MeshRenderer>();
                other.sharedMaterial = original;
                receiver.AddComponent<Sekai.Core.LiveMonitor>().imageType = SubImage;
                owner.BindHierarchy(root);
                owner.ConfigureFeeds(null, 0, main, root.transform);
                var clone = screen.sharedMaterial;
                Require(clone != original && trim.sharedMaterial == bezel, "explicit screen wins over first child");
                clone.SetFloat("_HasBgTex", 1); // a post-bind override
                owner.RenderFeeds(0);
                var rt = clone.mainTexture as RenderTexture;
                var center = Read(rt);
                Require(other.sharedMaterial.mainTexture == rt && owner.ManyRequested && !owner.PerformerGrid &&
                    center.r > .95f && center.g < .05f && center.a > .95f && Read(rt, 5).a < .05f,
                    "sub target, layer, shared image and transparent background: " + center);
                controller.activeTarget = false;
                owner.RenderFeeds(0);
                Require(Read(rt).g > .95f && lens.transform.rotation == Quaternion.identity && !lens.targetTexture,
                    "paused target change and passive lens");
                var reverse = Child(root.transform, "Reverse").gameObject.AddComponent<Camera>();
                reverse.enabled = false;
                reverse.cullingMask = 1 << 28;
                reverse.clearFlags = CameraClearFlags.SolidColor;
                reverse.backgroundColor = Color.blue;
                reverse.transform.position = Vector3.right * 4;
                controller.currentCamera = reverse;
                owner.RenderFeeds(0);
                Require(Read(rt).b > .95f && !reverse.enabled && !reverse.targetTexture, "switch passive camera while paused");
                controller.currentCamera = lens;
                controller.activeTarget = true;
                var prop = Box(main.transform, -1, blue, 29);
                owner.RenderFeeds(0);
                Require(Read(rt).r > .95f && !prop.forceRenderingOff, "late camera decoration excluded and restored");
                prop.transform.SetParent(root.transform, true);
                owner.RenderFeeds(0);
                Require(Read(rt).b > .95f, "detached decoration is scenery again");
                monitor.currentTexture = rt; // a stale alias cannot become the sheet
                monitor.imageType = SheetImage;
                owner.RenderFeeds(0); // no UpdateAll or frame advance between seeks
                Require(clone.mainTexture == Texture2D.blackTexture && Read(rt).maxColorComponent < .05f,
                    "sheet is real scenery, not the previous render target");
                monitor.currentTexture = null;
                monitor.imageType = SubImage;
                Camera.onPreCull += Retire;
                owner.RenderFeeds(0);
                Camera.onPreCull -= Retire;
                Require(!owner.FeedsEnabled && !rt && !screen.forceRenderingOff && !other.forceRenderingOff &&
                    clone.mainTexture == Texture2D.blackTexture && RenderTexture.active == previous, "retire during capture");
                owner.FeedsEnabled = true;
                owner.RenderFeeds(0);
                var resumed = clone.mainTexture as RenderTexture;
                Require(Read(resumed).b > .95f, "resume after capture retirement");
                other.sharedMaterial = bezel; // somebody else now owns this slot
                owner.ClearBindings();
                screen.GetPropertyBlock(props);
                Require(Mathf.Approximately(props.GetFloat("_Intensity"), .75f), "unrelated material property block preserved");
                Require(!resumed && !clone && screen.sharedMaterial == original && other.sharedMaterial == bezel &&
                    owner.FeedCount == 0 && !main.targetTexture && !lens.enabled, "release only owned materials and targets");
            }
            finally
            {
                Camera.onPreCull -= Retire;
                RenderTexture.active = previous;
                RenderSettings.fog = fog;
                owner.ClearBindings();
                DestroyOwned(root);
                DestroyOwned(original);
                DestroyOwned(bezel);
                DestroyOwned(red);
                DestroyOwned(blue);
                DestroyOwned(sample);
            }
        }

        private static void CheckShotCuts(PjskLiveMonitorUpdater owner, Transform parent)
        {
            var timeline = ScriptableObject.CreateInstance<TimelineAsset>();
            var objects = new List<Object> { timeline };
            var rig = new MonitorFeedRig();
            var dest = Child(parent, "Sample").gameObject.AddComponent<Camera>();
            dest.enabled = false;
            AnimationTrack Track(string name)
            {
                var t = timeline.CreateTrack<AnimationTrack>(null, name);
                objects.Add(t);
                return t;
            }
            AnimationClip Clip(string name)
            {
                var clip = new AnimationClip { name = name };
                objects.Add(clip);
                return clip;
            }
            TimelineClip BindClip(AnimationTrack track, AnimationClip clip, double start, double duration)
            {
                var tc = track.CreateClip(clip);
                objects.Add(tc.asset);
                tc.start = start;
                tc.duration = duration;
                return tc;
            }
            void Curve(AnimationClip clip, string path, System.Type type, string key, float from, float to) =>
                AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve(path, type, key), AnimationCurve.Linear(0, from, 4, to));
            try
            {
                var poses = Track("SubCamera");
                var a = Clip("First");
                Curve(a, "mainCam", typeof(Transform), "m_LocalPosition.x", -4, -4);
                Curve(a, "mainCam/CamParam", typeof(Transform), "m_LocalPosition.y", 70, 70);
                Curve(a, "Target", typeof(Transform), "m_LocalPosition.x", 0, 0);
                Curve(a, "subCam/Target", typeof(Transform), "m_LocalPosition.z", -8, -8);
                Curve(a, "", typeof(Sekai.Core.SubCamera), "activeTarget", 1, 1);
                BindClip(poses, a, 0, 2);
                var b = Clip("Origin");
                Curve(b, "subCam", typeof(Transform), "m_LocalPosition.x", 0, 0);
                Curve(b, "subCam/CamParam", typeof(Transform), "m_LocalPosition.y", 30, 30);
                BindClip(poses, b, 2, 2);
                var nested = Clip("Nested optical head");
                Curve(nested, "subCam", typeof(Transform), "m_LocalPosition.x", 3, 3);
                Curve(nested, "subCam/Camera", typeof(Transform), "m_LocalPosition.x", 1, 1);
                Curve(nested, "subCam/Camera", typeof(Camera), "field of view", 41, 41);
                Curve(nested, "subCam/Camera", typeof(Sekai.Core.SubCamera), "activeTarget", 1, 1);
                Curve(nested, "subCam/target", typeof(Transform), "m_LocalPosition.x", -2, -2);
                BindClip(poses, nested, 4, 2);
                var lens = Clip("Independent optics");
                Curve(lens, "", typeof(Camera), "near clip plane", .25f, 1.25f);
                Curve(lens, "", typeof(Camera), "field of view", 40, 80);
                var optics = BindClip(Track("SubCamera Lens"), lens, .5, 3.5);
                optics.clipIn = .5;
                optics.timeScale = 2;
                ((AnimationPlayableAsset)optics.asset).loop = AnimationPlayableAsset.LoopMode.On;
                var muted = Track("SubCamera muted");
                muted.muted = true;
                BindClip(muted, a, 2, 2);
                var seen = new HashSet<AnimationClip>();
                foreach (var t in timeline.GetRootTracks()) rig.ReadTrack(t, "", seen);
                rig.Configure(new Sekai.Core.CameraInfo { useSubCamera = true, subCameraResolution = Custom,
                    subCameraCustomWidth = 320, subCameraCustomHeight = 180 });
                rig.CreateRig();
                foreach (float time in new[] { 1f, 2f, 3f, 1f })
                {
                    bool first = time < 2;
                    rig.Sample(time, dest, owner);
                    Require(dest.transform.position == (first ? Vector3.left * 4 : Vector3.zero) &&
                        Vector3.Dot(dest.transform.forward, first ? Vector3.right : Vector3.forward) > .999f,
                        "selected pose, zero target and incoming cut at " + time);
                    Require(Mathf.Approximately(dest.aspect, 320f / 180) && Mathf.Approximately(dest.farClipPlane, first ? 70 : 30) &&
                        Mathf.Abs(dest.fieldOfView - (time == 2 ? 75 : 55)) < .01f &&
                        Mathf.Abs(dest.nearClipPlane - (time == 2 ? 1.125f : .625f)) < .001f, "independent looping optics at " + time);
                }
                rig.Sample(5, dest, owner);
                Require(Mathf.Abs(dest.transform.position.x - 4) < .001f && Vector3.Dot(dest.transform.forward, Vector3.left) > .999f &&
                    Mathf.Abs(dest.fieldOfView - 41) < .01f, "nested camera head, target and optics");
                rig.Sample(1, dest, owner);
                Require(dest.transform.position == Vector3.left * 4 && Mathf.Abs(dest.fieldOfView - 55) < .01f, "release child keys across seek");
                var sampler = rig._container;
                Require(!sampler.activeInHierarchy && rig._bindings.Count == 4, "inert sampled cameras and cached bindings");
                rig.Release();
                Require(!sampler, "sampling hierarchy destroyed");
            }
            finally
            {
                rig.Release();
                for (int i = objects.Count - 1; i >= 0; --i) DestroyOwned(objects[i]);
            }
        }
    }
}
#endif
