#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using UnityEngine.Playables;
using ProSek.Core;
using Sekai.Core.Live;
using Sekai.Live;
using Sekai.Timeline.Common;
using UnityEditor;
using UnityEngine;
using UnityEngine.Timeline;
using Object = UnityEngine.Object;
using static ProSek.Viewer.ViewerFeatureChecks;

namespace ProSek.Viewer
{
    /// <summary>Asset-independent regression fixtures. Run with a graphics device in Edit Mode.</summary>
    public static class ViewerFeatureChecks
    {
        public static void Require(bool ok, string what)
        {
            if (!ok) throw new InvalidOperationException("Viewer check failed: " + what);
        }

        [MenuItem("Tools/ProSek/Check viewer features")]
        public static void Run()
        {
            Require(!Application.isPlaying, "run in Edit Mode");
            int failures = 0;
            void Check(Action test)
            {
                try { test(); Debug.Log("[ProSek check] PASS " + test.Method.Name); }
                catch (Exception ex) { failures++; Debug.LogException(ex); }
            }
            Check(LivePvPlayer.CheckTransport);
            Check(LivePvPlayer.CheckDirectorTimeline);
            Check(CheckBranches);
            Check(ViewerMetadataChecks.CheckSetups);
            Check(CheckLocalMvIndex);
            Check(CheckLocalSongs);
            Check(CheckCutSlots);
            Check(LivePvPlayer.CheckDecorationSlots);
            Check(StageCues.CheckCameraBindings);
            Check(LivePvPlayer.CheckEffectClock);
            Check(LivePvPlayer.CheckEffectRoutes);
            Check(CharacterPlayer.CheckActorMotion);
            Check(ModelCast.CheckFormation);
            Check(PoseStudio.SelfTest);
            Check(PoseStudio.CheckWardrobeReload);
            Check(PoseStudio.CheckDirectPosing);
            Check(ViewerRuntimeCheck.CheckAssemblies);
            Check(NativeSprings.SelfTest);
            Check(NativeSprings.TestNativeComponents);
            Check(PenlightPlayer.TestSampling);
            Check(CheckPenlightRig);
            Check(PjskLiveMonitorUpdater.TestMonitorFeeds);
            Check(MonitorFeedRenderer.CheckGrid);
            Check(LivePvPlayer.CheckPhotoMode);
            Check(SceneDisplay.CheckScenery);
            Check(CheckCapture);
            Check(FrameSequence.CheckRecording);
            Check(ListeningChecks.CheckListening);
            Check(Live2DViewer.RunCubismChecks);
            Check(ScenarioSequence.SelfTest);
            Check(CheckEnsemble);
            Check(CheckModelFormats);
            Check(ModelFormatChecks.CheckLibMmdReaders);
            Check(RigFormatChecks.CheckRigFormats);
            Check(CheckMmdShaders);
            Check(LivePvPlayer.CheckCues);
            Check(CharacterPlayer.CheckRoutingWindows);
            Check(CheckShaders);
            Require(failures == 0, failures + " fixture(s)");
            Debug.Log("[ProSek check] All viewer feature checks passed");
        }

        static void CheckLocalMvIndex()
        {
            const string stage = "live_pv/model/stage/9100", prop = "live_pv/model/stage_decoration/9100";
            const string setup = "live_pv/mv_data/9100", shader = "shader/live", media = "music/long/fixture";
            LocalMvIndex.Row Row(string name, params string[] deps) => new LocalMvIndex.Row { name = name, size = 1, deps = deps };
            var overlay = new LocalMvIndex { baseVersion = "fixture", bundles = new[]
            {
                Row(stage, shader), Row(stage), Row(prop, stage), Row(setup), Row(media),
                Row("live_pv/timeline/9100/stage", media), Row("live_pv/../mv_data/9101"), Row("live_pv/mv_data/9102", "absent")
            } };
            string json = JsonUtility.ToJson(overlay);
            var names = new[] { shader, media };
            var rows = LocalMvIndex.Parse(json, "fixture", names, _ => true);
            Require(rows.Length == 3 && rows[0].deps[0] == shader && rows[1].deps[0] == stage && rows[2].name == setup,
                "local MV index keeps first edge and excludes invalid names and media");
            rows = LocalMvIndex.Parse(json, "fixture", names, name => name != stage);
            Require(rows.Length == 1 && rows[0].name == setup, "missing stage suppresses only its dependants");
            rows = LocalMvIndex.Parse(json, "fixture", new[] { shader, stage }, _ => true);
            Require(rows.Length == 2 && rows[0].name == prop, "primary stage cannot be overridden");
            try
            {
                LocalMvIndex.Parse(json, "other", names, _ => true);
                Require(false, "supplement using a different base version was accepted");
            }
            catch (System.IO.InvalidDataException) { }
        }

        static void CheckLocalSongs()
        {
            var master = new MasterData { source = "fixture", songs = new[] { new SongInfo { id = 1 } } };
            var row = new LocalMvSongs.Row
            {
                id = 407, title = "Example", artist = "Fixture", mvCharacters = new[] { 5, 4 }, jacket = "cover_407",
                fillerSec = 8.25f, releaseConditionId = 3,
                vocals = new[] { new VocalInfo { id = 5, type = "test", assetbundleName = "test_voice" } }
            };
            var data = new LocalMvSongs { version = 1, baseSource = master.source, assetVersion = "2.1.0.2", dataVersion = "2.1.0.3", songs = new[] { row } };
            var added = LocalMvSongs.Parse(JsonUtility.ToJson(data), master)[0];
            Require(added.cameraBundle == PjskPaths.Timeline(row.id, "camera") && added.NeedsSetup && !added.MvPlayable &&
                added.DefaultStageChoice == 0 && added.dancerCount == 2 && !added.audioCached && master.songs.Length == 1,
                "a supplemental title is not a stage, local vocal or entitlement");
            void Reject()
            {
                try { LocalMvSongs.Parse(JsonUtility.ToJson(data), master); }
                catch (System.IO.InvalidDataException) { return; }
                Require(false, "invalid song supplement accepted");
            }
            data.songs = new[] { row, row }; Reject();
            data.songs = new[] { row }; row.id = 1; Reject();
            row.id = 407; data.baseSource = "different"; Reject();
            data.baseSource = master.source; row.vocals[0].assetbundleName = "../test"; Reject();
        }

        static void CheckCutSlots()
        {
            int[] children = { 51, 89 };
            Require(StageCues.ChildFor(8, children, 1, new[] { 0, 1 }) == 89 &&
                StageCues.ChildFor(8, children, 1, new[] { 1, 2 }) == 51, "track numbering with explicit bounds");
            Require(StageCues.ChildFor(8, children, 1, new[] { 1 }) == 0 &&
                StageCues.ChildFor(8, children, 0, new[] { 0, 2 }) == 0 &&
                StageCues.ChildFor(8, new[] { 8 }, 0, new[] { 0 }) == 0 &&
                StageCues.ChildFor(8, children, -1, new[] { -1 }) == 0, "mixed, ambiguous, cyclic or invalid slots");
        }

        static void CheckBranches()
        {
            var parent = ScriptableObject.CreateInstance<Sekai.Core.MusicVideoData>();
            var target = ScriptableObject.CreateInstance<Sekai.Core.MusicVideoData>();
            try
            {
                parent.id = 60; target.id = 100600;
                Require(!LivePvPlayer.IsDeclaredBranch(60, 100600, parent, target), "no inferred child");
                parent.cutinInfo.ChildIds = new[] { 100600, 60 };
                target.cutinInfo.ParentId = 60;
                Require(LivePvPlayer.IsDeclaredBranch(60, 100600, parent, target), "reciprocal setup");
                Require(!LivePvPlayer.IsDeclaredBranch(60, 60, parent, parent), "no cyclic branch");
                target.cutinInfo.ParentId = 61;
                Require(!LivePvPlayer.IsDeclaredBranch(60, 100600, parent, target), "conflicting child metadata");
            }
            finally { Object.DestroyImmediate(target); Object.DestroyImmediate(parent); }
        }

        static void CheckEnsemble() => EnsembleChecks.Run();
        static void CheckModelFormats() => ModelFormatChecks.Run();

        static void CheckMmdShaders()
        {
            const string folder = "Assets/Scripts/ExternalModels/UnityPMXRuntimeLoader/LibMMD/Resources/Shaders";
            var ids = AssetDatabase.FindAssets("t:Shader", new[] { folder });
            Require(ids.Length > 0, "no imported MMD shaders");
            int passes = 0;
            foreach (string id in ids)
            {
                string path = AssetDatabase.GUIDToAssetPath(id);
                var shader = AssetDatabase.LoadAssetAtPath<Shader>(path);
                Require(shader && shader.isSupported, path);
                var material = new Material(shader);
                try
                {
                    Require(material.passCount > 0, path + " has no passes");
                    for (int i = 0; i < material.passCount; i++)
                    {
                        ShaderUtil.CompilePass(material, i, true);
                        Require(ShaderUtil.IsPassCompiled(material, i) && !ShaderUtil.ShaderHasError(shader),
                            $"{path} pass {i}");
                        passes++;
                    }
                }
                finally { Object.DestroyImmediate(material); }
            }
            Debug.Log($"[ProSek MMD] {ids.Length} imported shaders, {passes} default material passes compiled");
        }

        static void CheckShaders()
        {
            foreach (string name in new[] { "ProSek/Monitor", "ProSek/Stage", "Hidden/ProSek/StageCues", "Hidden/ProSek/PhotoBackdrop", "Hidden/ProSek/PhotoMatte", ProSek.Generated.PjskGeneratedConfig.Live2DSubstituteShader })
            {
                var shader = Shader.Find(name);
                Require(shader && shader.isSupported && !ShaderUtil.ShaderHasError(shader), name);
            }
        }

        static void CheckPenlightRig()
        {
            var root = new GameObject("Penlight rig fixture") { hideFlags = HideFlags.HideAndDontSave };
            var mesh = new Mesh();
            var material = new Material(Shader.Find("ProSek/Stage"));
            var rig = new PenlightPlayerRig();
            try
            {
                var renderer = root.AddComponent<MeshRenderer>();
                renderer.sharedMaterial = material;
                mesh.vertices = new[] { Vector3.zero, Vector3.up, Vector3.right * .1f,
                    Vector3.right, Vector3.one, Vector3.right * 1.1f };
                mesh.triangles = new[] { 0, 1, 2, 3, 4, 5 };
                root.AddComponent<MeshFilter>().sharedMesh = mesh;
                var param = root.AddComponent<PenlightParameter>();
                var red = root.AddComponent<PenlightColor>();
                var blue = root.AddComponent<PenlightColor>();
                red.color = Color.red; red.weight = 1;
                blue.color = Color.blue; blue.weight = 3;
                var key = root.AddComponent<PenlightAnimationKey>();
                key.weight = 1;
                param.penlightColors = new[] { red, blue };
                param.animationKeys = new[] { key };
                param.bloomIntensity = 2;
                rig.Bind(param, renderer, new PenlightPlayerRig.Keys(root), true, true);
                rig.Apply();
                var stream = renderer.additionalVertexStreams;
                var palette = material.GetTexture("_ColorTex") as Texture2D;
                Require(stream && palette && palette.GetPixel(0, 63).r > .99f && palette.GetPixel(0, 64).b > .99f,
                    "weighted penlight palette");
                red.weight = 0;
                key.handRoll = Mathf.PI * .5f;
                rig.Apply();
                Require(palette.GetPixel(0, 0).b > .99f && Mathf.Approximately(material.GetFloat("_Intensity"), 2), "palette update");
                Require(stream.vertices[1].x < -.8f && mesh.vertices[1] == Vector3.up, "instance-only penlight motion");
                key.weight = 0;
                rig.Apply();
                Require(stream.vertices[1] == Vector3.up, "restore penlight pose");
                rig.Clear();
                Require(!renderer.additionalVertexStreams && !palette, "penlight stream and palette release");
            }
            finally
            {
                rig.Clear();
                Object.DestroyImmediate(root);
                Object.DestroyImmediate(material);
                Object.DestroyImmediate(mesh);
            }
        }

        static void CheckCapture()
        {
            var root = new GameObject("Monitor fixture") { hideFlags = HideFlags.HideAndDontSave };
            var camera = root.AddComponent<Camera>();
            camera.enabled = false;
            camera.cullingMask = 1 << 29;
            var screen = new GameObject("Panel") { layer = 29 };
            screen.transform.position = Vector3.forward * 2f;
            var renderer = screen.AddComponent<MeshRenderer>();
            var monitor = screen.AddComponent<Sekai.Core.LiveMonitor>();
            monitor.imageType = PjskLiveMonitorUpdater.MainImage;
            var updater = root.AddComponent<PjskLiveMonitorUpdater>();
            var original = new Material(Shader.Find("ProSek/Monitor")) { mainTexture = Texture2D.blackTexture };
            var pixel = new Texture2D(1, 1, TextureFormat.RGB24, false);
            var previous = RenderTexture.active;
            try
            {
                renderer.sharedMaterial = original;
                updater.BindHierarchy(screen);
                updater.ConfigureFeeds(null, 0, camera, root.transform);
                foreach (var color in new[] { Color.red, Color.green })
                {
                    camera.backgroundColor = color;
                    updater.RenderFeeds(2f); // change the view while paused
                    var image = renderer.sharedMaterial.mainTexture as RenderTexture;
                    Require(image && image.IsCreated() && updater.FeedCount == 1, "live monitor allocation");
                    Require(RenderTexture.active == previous && !renderer.forceRenderingOff, "capture state restored");
                    RenderTexture.active = image;
                    pixel.ReadPixels(new Rect(0, 0, 1, 1), 0, 0);
                    pixel.Apply();
                    RenderTexture.active = previous;
                    var c = pixel.GetPixel(0, 0);
                    Require(Mathf.Abs(c.r - color.r) + Mathf.Abs(c.g - color.g) < 0.05f, "live monitor pixel " + c);
                }
                updater.FeedsEnabled = false;
                Require(renderer.sharedMaterial.mainTexture == Texture2D.blackTexture, "monitor texture release");
                updater.ClearBindings();
                Require(renderer.sharedMaterial == original, "monitor material release");
            }
            finally
            {
                RenderTexture.active = previous;
                updater.ClearBindings();
                Object.DestroyImmediate(pixel);
                Object.DestroyImmediate(screen);
                Object.DestroyImmediate(root);
                Object.DestroyImmediate(original);
            }
        }
    }

    public partial class CharacterPlayer
    {
        // Exercise the viewer's routing on neutral renderer slots, never animated character models.
        internal static void CheckRoutingWindows() => CheckRoutingWindows(null);
        internal static void CheckRoutingWindows(TimelineAsset supplied)
        {
            var root = new GameObject("Routing fixture") { hideFlags = HideFlags.HideAndDontSave };
            var cast = root.AddComponent<CharacterPlayer>();
            root.AddComponent<Camera>().enabled = false;
            var reflection = root.AddComponent<PjskPlanarReflection>();
            var cues = new ActorCues();
            var timeline = ScriptableObject.CreateInstance<TimelineAsset>();
            var owned = new List<Object>();
            var renderers = new Renderer[11];
            double[] edges = { 0, 33.6833, 45.95, 73.5833, 85.55, 130 };
            try
            {
                for (int i = 0; i < renderers.Length; ++i)
                {
                    bool insert = i >= 5;
                    int slot = insert ? i - 5 : i;
                    string name = "Character" + slot + (insert ? "_insert" : "");
                    var actor = new GameObject(name);
                    actor.transform.SetParent(root.transform, false);
                    renderers[i] = actor.AddComponent<MeshRenderer>();
                    cast._actorByKey.Add((insert, slot), new ActorState { Root = actor, SlotIndex = slot, IsInsert = insert });
                    if (supplied) continue;
                    var cameraTrack = timeline.CreateTrack<CharacterDrawCameraSelectTrack>(null, name + " camera");
                    owned.Add(cameraTrack);
                    for (int k = 0; k < 5; ++k)
                    {
                        var clip = cameraTrack.CreateClip<CharacterDrawCameraSelectClip>();
                        owned.Add(clip.asset);
                        clip.start = edges[k];
                        clip.duration = edges[k + 1] - clip.start;
                        bool main = (k == 1 && insert) || (k == 3 && (!insert || i == 10));
                        ((CharacterDrawCameraSelectClip)clip.asset)._displayCameraLayerKind =
                            main ? DisplayCameraLayerKinds.MainCameraOnly : DisplayCameraLayerKinds.Both;
                    }
                    if (insert) continue;
                    var suppress = timeline.CreateTrack<CharacterReflectionOffTrack>(null, name + " reflection");
                    owned.Add(suppress);
                    foreach (var (begin, end) in new[] { (58.1167, 73.5667), (73.5667, 85.6167), (97.8167, 104.0) })
                    {
                        var clip = suppress.CreateClip<CharacterReflectionOffClip>();
                        owned.Add(clip.asset);
                        clip.start = begin;
                        clip.duration = end - begin;
                    }
                }
                cues.Bind(supplied ? supplied : timeline);
                Require(supplied ? cues.Count >= 70 : cues.Count == 70, "55 actor camera and 15 reflection clips");
                void At(float time, bool blocked, int cut = 0)
                {
                    cues.BeforeSample();
                    cues.Sample(time, cast, reflection);
                    for (int i = 0; i < renderers.Length; ++i)
                    {
                        var r = renderers[i];
                        bool mainOnly = cut == 1 ? i >= 5 : cut == 2 && (i < 5 || i == 10);
                        Require(!r.forceRenderingOff && ActorCues.VisibleInCamera(r, false) &&
                            ActorCues.VisibleInCamera(r, true) != mainOnly && reflection.ExcludedActors.Contains(r) == (blocked && i < 5),
                            $"route vs reflection at {time} for {r.name}");
                    }
                }
                At(33.6f, false); At(33.8f, false, 1); At(46, false);
                At(58.05f, false); At(58.25f, true); At(73.5667f, true); At(74, true, 2);
                At(85.60f, true); At(85.65f, false); At(98, true); At(104, false);
                cues.ReleaseCast();
                At(85.60f, true); At(74, true, 2); At(34, false, 1); At(0, false);
            }
            finally
            {
                cues.Clear();
                cast._actorByKey.Clear();
                for (int i = owned.Count - 1; i >= 0; --i) if (owned[i]) Object.DestroyImmediate(owned[i]);
                Object.DestroyImmediate(timeline);
                Object.DestroyImmediate(root);
            }
        }
    }

    internal sealed partial class ModelCast
    {
        internal static void CheckFormation()
        {
            var song = new SongInfo { id = int.MaxValue, stageId = 5, dancerCount = 1,
                mvCharacters = new[] { 3, 9 }, vocals = new[] { new VocalInfo { id = 42 }, new VocalInfo { id = 77 } } };
            var stages = new[] { new StageInfo { id = 5 }, new StageInfo { id = 8 } };
            string key = FormationPref + song.id;
            Require(!PlayerPrefs.HasKey(key), "test preference already in use");
            try
            {
                var first = new ModelCast();
                first.SelectSong(song, stages, out _, out _);
                first.SlotLook(0).body = "test-outfit";
                first.Swap(song, 0, 1);
                first.RememberPlayback(song, 0, 8);
                Array.Reverse(song.vocals);
                var second = new ModelCast();
                second.SelectSong(song, stages, out int vocal, out int stage);
                Require(vocal == 1 && stage == 8, "stage and reordered vocal");
                Require(second.SlotLook(1).character == 3 && second.SlotLook(1).body == "test-outfit" &&
                    second.SlotLook(0).character == 9, "wardrobe travels with swapped slot");
                song.vocals = Array.Empty<VocalInfo>();
                second.SelectSong(song, Array.Empty<StageInfo>(), out vocal, out stage);
                Require(vocal == 0 && stage == 5, "missing selection fallback");
            }
            finally { PlayerPrefs.DeleteKey(key); PlayerPrefs.Save(); }
        }
    }

    public partial class LivePvPlayer
    {
        static void Curve(AnimationClip clip, string node, string property, float start, float end)
        {
            AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve(node, typeof(Transform), property),
                AnimationCurve.Linear(0, start, 12, end));
        }

        internal static void CheckDirectorTimeline()
        {
            var root = new GameObject("Director fixture") { hideFlags = HideFlags.HideAndDontSave };
            var p = root.AddComponent<LivePvPlayer>();
            var timeline = ScriptableObject.CreateInstance<TimelineAsset>();
            var objects = new List<Object> { timeline };
            bool fog = RenderSettings.fog;
            AnimationClip Clip(string name)
            {
                var clip = new AnimationClip { name = name, frameRate = 30 };
                objects.Add(clip);
                return clip;
            }
            TimelineClip Bind(string name, AnimationClip clip, double start, double duration, bool mute = false)
            {
                var track = timeline.CreateTrack<AnimationTrack>(null, name);
                objects.Add(track);
                track.muted = mute;
                var take = track.CreateClip(clip);
                objects.Add(take.asset);
                take.start = start;
                take.duration = duration;
                return take;
            }
            try
            {
                var main = Clip("main_camera_0001");
                var adjustment = Clip("camera_adjustment_0001");
                var sub = Clip("camera_Sub_adjustment_0001");
                var lens = Clip("main_camera_near_0001");
                var muted = Clip("camera_adjustment_0002");
                Curve(main, "mainCam", "m_LocalPosition.x", 0, 12);
                Curve(main, "mainCam/CamParam", "m_LocalPosition.z", .4f, .52f);
                Curve(adjustment, "mainCam/CamParam", "m_LocalScale.x", 1, 13);
                Curve(sub, "mainCam", "m_LocalPosition.x", 90, 120);
                Curve(muted, "mainCam", "m_LocalPosition.x", 80, 108);
                AnimationUtility.SetEditorCurve(lens, EditorCurveBinding.FloatCurve("mainCam/Camera", typeof(Camera), "near clip plane"),
                    AnimationCurve.Linear(0, .12f, 12, .24f));
                var assets = new[] { sub, lens, muted, main, adjustment };
                // Serialized spelling varies. A sub adjustment is never a valid main adjustment.
                foreach (int id in new[] { 2, 10, 19, 26, 110 })
                {
                    main.name = $"main_camera_{id:0000}";
                    adjustment.name = $"camera_abjustment_{id:0000}";
                    muted.name = "unrelated";
                    p.BindDirector(null, assets, id);
                    Require(p._cameraAdjustClip == adjustment && p._cameraClip == main, "raw adjustment alias " + id);
                }
                main.name = "main_camera_0001";
                adjustment.name = "camera_abjustment_0001";
                muted.name = "camera_adjustment_0001";
                Bind("SubCamera", sub, 0, 180);
                Bind("Muted", muted, 0, 180, true);
                var take = Bind("MainCamera", main, 6, 129.6);
                var offset = Bind("MainCamera adjustment", adjustment, 5.733333, 122);
                Bind("MainCamera lens", lens, 6, 12);
                p.BindDirector(timeline, assets, 1);
                Require(p._director.Clips.Count == 1 && p._adjustment.Clips.Count == 1 && p._cameraAdjustClip == adjustment,
                    "director rejects sub, auxiliary and muted channels");
                Require(Math.Abs(p.CameraDuration - 135.6) < .001 && p.StartTime == 6, "director end excludes secondary tails");
                var shots = StageCues.ReadShotTakes(timeline, 1);
                Require(shots.Count == 1 && shots[0].Clip == main && shots[0].Local(8) == 2, "cut-in rejects near, adjustment and sub tracks");
                Require(ActiveAnimation(p._director.Clips, 4) == 0 && p._director.Clips[0].Local(4) == 0, "pre-hold");
                p.BuildRig();
                p.StartCameraGraph();
                Require(p.AttachCameraToBinding(), "timed camera binding");
                p.Seek(6);
                Require(Math.Abs(p._cameraPlayable.GetTime()) < .0001 && Math.Abs(p._adjustment.Clips[0].Playable.GetTime() - .266667) < .0001,
                    "independent director and adjustment in-points");
                p.Seek(8);
                Require(Mathf.Abs(p.ActiveCamera.transform.position.x - 2f) < .001f && Mathf.Abs(p.ActiveCamera.nearClipPlane - .14f) < .001f,
                    "local position and auxiliary optical curve");
                p.Seek(130);
                Require(Mathf.Abs(p.ActiveCamera.transform.position.x - 12f) < .001f && p.CameraTime == 130, "long take holds final pose without stopping transport");
                p.Seek(7);
                Require(Mathf.Abs(p.ActiveCamera.transform.position.x - 1f) < .001f, "reverse seek");
                p.StopCamera();
                take.duration = 3;
                take.clipIn = 1;
                take.timeScale = 2;
                offset.GetParentTrack().muted = true;
                p.BindDirector(timeline, assets, 1);
                Require(!p._cameraAdjustClip && p.CameraDuration == 9 && Math.Abs(p._director.Clips[0].Local(7) - 3) < 1e-5,
                    "trim, scale, clip-in and muted fallback");
                Require(ActiveAnimation(p._director.Clips, 10) == 0 && Math.Abs(p._director.Clips[0].Local(10) - 7) < 1e-5, "post-hold");
                timeline.durationMode = TimelineAsset.DurationMode.FixedLength;
                timeline.fixedDuration = 11;
                p.BindDirector(timeline, assets, 1);
                Require(Mathf.Abs(p.CameraDuration - 11) < .001f, "explicit fixed director length");
            }
            finally
            {
                p.StopCamera();
                if (p._rigRoot) Object.DestroyImmediate(p._rigRoot);
                Object.DestroyImmediate(root);
                for (int i = objects.Count - 1; i >= 0; --i) if (objects[i]) Object.DestroyImmediate(objects[i]);
                RenderSettings.fog = fog;
            }
        }

        internal static void CheckEffectClock()
        {
            var root = new GameObject("Effect fixture");
            try
            {
                var ps = root.AddComponent<ParticleSystem>();
                var child = new GameObject("Nested");
                child.transform.SetParent(root.transform, false);
                child.AddComponent<ParticleSystem>();
                var effect = new EffectClip { Instance = root };
                effect.BindParticles();
                Require(effect.Particles.Length == 1 && !ps.useAutoRandomSeed, "single deterministic particle root");
                effect.SampleParticles(.5f);
                effect.SampleParticles(.625f);
                effect.SampleParticles(.625f);
                Require(!ps.isPlaying && Math.Abs(ps.time - .625f) < .001f, "manual particle clock and stationary pause");
                effect.SampleParticles(.125f);
                Require(Math.Abs(ps.time - .125f) < .001f, "particle reverse seek");
            }
            finally { Object.DestroyImmediate(root); }
        }

        internal static void CheckTransport()
        {
            var root = new GameObject("Transport fixture") { hideFlags = HideFlags.HideAndDontSave };
            bool fog = RenderSettings.fog;
            var p = root.AddComponent<LivePvPlayer>();
            var audio = root.AddComponent<PjskAudio>();
            var clip = new AnimationClip { frameRate = 30 };
            try
            {
                Curve(clip, "mainCam", "m_LocalPosition.x", 0, 12);
                Curve(clip, "mainCam/CamParam", "m_LocalPosition.z", .4f, .52f);
                p.BuildRig();
                p._cameraClip = clip;
                p.StartCameraGraph();
                Require(p.AttachCameraToBinding(), "synthetic camera binding");
                p.PlaybackRate = 2;
                p.AddSink(audio);
                p.Seek(6);
                p.Play();
                p.Tick(.25f);
                Require(p.Frame == 195 && Math.Abs(p.CameraTime - 6.5) < 1e-5, "2x clock");
                Require(audio.WantsPlayback && Mathf.Abs(audio.RequestedTime - 6.5f) < .0001f, "follow timeline during load");
                p.Pause();
                p.Tick(1f);
                Require(p.Frame == 195 && !p.IsPlaying, "pause");
                // The actual audio device is tested in the player; check pending transport here.
                Require(!audio.WantsPlayback && Mathf.Abs(audio.RequestedTime - 6.5f) < .0001f && audio.PlaybackRate == 2, "pending vocal in-point");
                p.StepFrame(1);
                Require(p.Frame == 196 && !p.IsPlaying && Math.Abs(audio.RequestedTime - p.CameraTime) < .0001, "single sample seek");
                p.StepFrame(-1);
                Require(p.Frame == 195, "reverse step");
                p.SetFreeView(true);
                var position = new Vector3(-1, 10, -3);
                var rotation = Quaternion.Euler(5, 20, 10);
                p.SetViewPose(position, rotation, 84);
                p.Seek(8);
                var tr = p.ActiveCamera.transform;
                Require((tr.position - position).sqrMagnitude < 1e-6 && Quaternion.Angle(rotation, tr.rotation) < .1f &&
                    Mathf.Abs(p.ActiveCamera.fieldOfView - 84) < .01f, "camera takeover");
                p.SetFreeView(false);
                Require(Mathf.Abs(tr.position.x - 8) < .001f && Mathf.Abs(p.ActiveCamera.fieldOfView - 48) < .01f,
                    "return to current director sample");
                p.RemoveSink(audio);
                p.Seek(11.75f);
                p.Play();
                p.Tick(.25f);
                Require(Math.Abs(p.CameraTime - 6.25) < 1e-5 && p.IsPlaying, "loop overshoot");
                p.Loop = false;
                p.Tick(6);
                Require(!p.IsPlaying && p.CameraTime == 12, "stop at end");
                p.PlaybackRate = .01f;
                p.Play();
                Require(p.PlaybackRate == .25f && p.CameraTime == 6, "rate bound and resume at end");
                p.Seek(-1);
                p.StepFrame(-1);
                Require(p.Frame == 0 && !p.IsPlaying, "step at start");
                p.StopCamera();
            }
            finally
            {
                if (p._graph.IsValid()) p._graph.Destroy();
                if (p._rigRoot) Object.DestroyImmediate(p._rigRoot);
                Object.DestroyImmediate(root);
                Object.DestroyImmediate(clip);
                RenderSettings.fog = fog;
            }
        }

        internal static void CheckCues()
        {
            var root = new GameObject("Cue fixture") { hideFlags = HideFlags.HideAndDontSave };
            var p = root.AddComponent<LivePvPlayer>();
            var dancers = root.AddComponent<CharacterPlayer>();
            var targets = (List<GameObject>)dancers.Dancers;
            var timeline = ScriptableObject.CreateInstance<TimelineAsset>();
            var owned = new List<Object>();
            bool fog = RenderSettings.fog;
            GameObject Child(string name)
            {
                var child = new GameObject(name);
                child.transform.SetParent(root.transform, false);
                return child;
            }
            TClip Add<TTrack, TClip>(string name) where TTrack : TrackAsset, new() where TClip : ScriptableObject, UnityEngine.Playables.IPlayableAsset, new()
            {
                var track = timeline.CreateTrack<TTrack>(null, name);
                owned.Add(track);
                var clip = track.CreateClip<TClip>();
                owned.Add(clip.asset);
                clip.start = 1; clip.duration = 1;
                return (TClip)clip.asset;
            }
            try
            {
                var actor = Child("Actor").AddComponent<MeshRenderer>();
                targets.Add(actor.gameObject);
                var panel = Child("Panel").AddComponent<MeshRenderer>();
                var label = Child("Caption").AddComponent<TextMesh>();
                label.text = "Initial";
                p._stageRoot = root;
                p._camera = Child("Camera").AddComponent<Camera>();
                p._camera.enabled = false;
                var post = p._camera.gameObject.AddComponent<PjskPostProcess>();
                var water = Child("Water").AddComponent<MeshRenderer>();
                var surface = new Material(Shader.Find("ProSek/Stage"));
                owned.Add(surface);
                surface.SetFloat("_HasReflection", 1);
                surface.SetFloat("_ReflectionMode", 1);
                water.sharedMaterial = surface;
                var block = new MaterialPropertyBlock();
                block.SetFloat("_Smoothness", .25f);
                water.SetPropertyBlock(block, 0);
                var wall = new Material(Shader.Find("ProSek/Stage"));
                owned.Add(wall);
                wall.SetFloat("_HasLightMap", 1);
                panel.sharedMaterial = wall;
                Add<WaterSurfaceTrack, WaterSurfaceClip>("Water")._smoothness = new ReferenceFloatBlend { beginValue = .75f };
                Add<StageSpecularActiveTrack, StageSpecularActiveClip>("Stage");
                Add<HeightFogTrack, HeightFogClip>("Fog").fogIntensity = new ReferenceFloatBlend { beginValue = .8f };
                var control = Add<SpringBoneControlTrack, SpringBoneControlClip>("Character0");
                control.overrideDragForce = true;
                control._dragForce = new ReferenceFloatBlend { blendType = 1, beginValue = .5f, endValue = 1f };
                var writer = Add<TypeWriterTrack, TypeWriterClip>("Caption");
                writer.Duration = .25f; writer.Text = "ABCD";
                Add<StageObjDrawCameraSelectTrack, StageObjDrawCameraSelectClip>("Panel")._displayCameraLayerKind = DisplayCameraLayerKinds.SubCameraOnly;
                Add<CharacterDrawCameraSelectTrack, CharacterDrawCameraSelectClip>("Character0");
                Add<CharacterHeelOffsetOffTrack, CharacterHeelOffsetOffClip>("Character0");
                p._stageCues.Initialize(p, null, 0);
                for (int i = 0; i < 2; i++) { p._stageCues.Bind(timeline); p._actorCues.Bind(timeline); }
                Require(p._stageCues.Count == 5 && p._actorCues.Count == 3,
                    $"expected 5 stage / 3 actor cues after rebind, got {p._stageCues.Count} / {p._actorCues.Count}");
                p._stageCues.Sample(1.5f);
                p._actorCues.Sample(1.5f, dancers, null);
                float height = 1.6f, heel = .1f;
                ActorCues.AdjustMetrics(0, ref height, ref heel);
                Require(label.text == "AB" && panel.forceRenderingOff && StageCues.VisibleInCamera(panel, true), "stage effects");
                Require(!actor.forceRenderingOff && !ActorCues.VisibleInCamera(actor, true) && heel == 0, "actor effects");
                Require(ActorCues.TryGetSpringParams(actor.gameObject, true, out _, out float drag, out _) &&
                    Mathf.Approximately(drag, .75f), "spring curve override");
                Require(post.StageComposite && Mathf.Approximately(post.StageComposite.GetVector("_DistanceRange").w, .8f), "height fog");
                water.GetPropertyBlock(block, 0);
                Require(Mathf.Approximately(block.GetFloat("_Smoothness"), .75f) &&
                    Mathf.Approximately(block.GetFloat("_WaterSurfaceTime"), 1.5f), "water surface");
                panel.GetPropertyBlock(block, 0);
                Require(block.GetFloat("_StageSpecular") == 1f, "specular");
                p._stageCues.BeforeSample();
                p._actorCues.ReleaseCast();
                water.GetPropertyBlock(block, 0);
                Require(!post.StageComposite && Mathf.Approximately(block.GetFloat("_Smoothness"), .25f), "restore water and fog");
                panel.GetPropertyBlock(block, 0);
                Require(block.isEmpty && !ActorCues.TryGetSpringParams(actor.gameObject, true, out _, out _, out _), "restore specular and spring");
                Require(!panel.forceRenderingOff && label.text == "Initial" && ActorCues.VisibleInCamera(actor, true), "restore on seek and cast change");
                p._actorCues.Sample(1.25f, dancers, null);
                Require(!ActorCues.VisibleInCamera(actor, true), "rebind after cast change");
            }
            finally
            {
                p.ClearPerformance();
                targets.Clear();
                Object.DestroyImmediate(root);
                for (int i = owned.Count - 1; i >= 0; --i) if (owned[i]) Object.DestroyImmediate(owned[i]);
                Object.DestroyImmediate(timeline);
                RenderSettings.fog = fog;
            }
        }
    }
}
#endif
