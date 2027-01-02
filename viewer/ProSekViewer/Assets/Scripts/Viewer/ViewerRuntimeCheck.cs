using System;
using System.Collections;
using System.IO;
using ProSek.Core;
using UnityEngine;

namespace ProSek.Viewer
{
    public partial class CharacterPlayer
    {
        internal void AddProbeActor(GameObject actor) => _dancers.Add(actor);
#if UNITY_EDITOR
        internal void ForgetProbeActors() => _dancers.Clear();
#endif
    }

    public partial class LivePvPlayer
    {
        // A paused test clock for exercising the controls without binding a song.
        internal void SetProbeView(Camera camera)
        {
            _camera = camera;
            _performanceEnd = 15f;
            CameraTime = 6d;
            IsLoaded = true;
        }
    }

    internal sealed partial class PoseStudio
    {
        internal void ShowProbeBones(CharacterPlayer cast)
        {
            _owner = cast;
            _open = _overlay = true;
            _tab = 1;
        }
    }

    public partial class ViewerBootstrap
    {
        bool _uiProbe;
        int _probeRepaints;

        IEnumerator CheckViewerUi(string[] args)
        {
            _uiProbe = true;
            Application.runInBackground = true;
            string failure = null;
            void Watch(string message, string stack, LogType kind)
            {
                if (kind == LogType.Exception || kind == LogType.Error || kind == LogType.Assert ||
                    message.Contains("Invalid GUILayout") || message.Contains("GUIClips than you are pushing"))
                    failure ??= message;
            }
            Application.logMessageReceived += Watch;
            var probe = ExerciseUi(args);
            try
            {
                while (failure == null)
                {
                    try { if (!probe.MoveNext()) break; }
                    catch (Exception ex) { failure = ex.ToString(); break; }
                    yield return probe.Current;
                }
            }
            finally { Application.logMessageReceived -= Watch; }
            if (failure == null) Debug.Log("[ProSek UI] PASS");
            else Debug.LogError("[ProSek UI] FAIL " + failure);
            Application.Quit(failure == null ? 0 : 1);
        }

        IEnumerator ExerciseUi(string[] args)
        {
            // Normal Update + OnGUI, but no catalog, file dialogs, saved preferences or bundle loads.
            int index = Array.IndexOf(args, "--ui-frames");
            string directory = null;
            if (index >= 0 && index + 1 < args.Length)
            {
                directory = System.IO.Path.Combine(args[index + 1], "panels-" + Guid.NewGuid().ToString("N"));
                System.IO.Directory.CreateDirectory(directory);
                Debug.Log("[ProSek UI] frames: " + directory);
            }
            SetUpScene();
            _player = gameObject.AddComponent<LivePvPlayer>();
            _recorder = gameObject.AddComponent<PjskRecorder>();
            _selected = new SongInfo
            {
                id = 1, title = "Studio test", hasMv = true, characterCached = true, stageCached = true,
                cameraCached = true, mvDataCached = true, dancerCount = 1, stageId = 1, mvCharacters = new[] { 1 },
                vocals = new[] { new VocalInfo { id = 1, type = "Silent", assetbundleName = "test" } }
            };
            _allSongs.Add(_selected);
            _selectedStageOverrideId = 1;
            _status = "Studio test · local controls only";
            _player.SetProbeView(_freeCamera);
            _showLayers = true;
            _showRecordingOptions = true;
            _listeningOpen = true;
            float initialScale = Time.timeScale;
            Material probeMaterial = null;
            foreach (string state in new[] { "transport", "audio", "motion", "pose", "scenery", "camera", "photo", "export", "story", "hidden" })
            {
                switch (state)
                {
                    case "audio":
                        SwitchMode(Mode.Audio);
                        break;
                    case "motion":
                        SwitchMode(Mode.Characters);
                        _dancers = gameObject.AddComponent<CharacterPlayer>();
                        var actor = new GameObject("Test rig");
                        var joint = new GameObject("Hips");
                        joint.transform.SetParent(actor.transform, false);
                        joint.transform.localPosition = Vector3.up;
                        var cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
                        cube.name = "Head";
                        cube.transform.SetParent(joint.transform, false);
                        cube.transform.localPosition = .55f * Vector3.up;
                        cube.transform.localScale = Vector3.one * .35f;
                        probeMaterial = new Material(Shader.Find("ProSek/Monitor")) { color = Color.cyan };
                        cube.GetComponent<Renderer>().sharedMaterial = probeMaterial;
                        _dancers.AddProbeActor(actor);
                        FocusOnDancer();
                        _motionExpanded = true;
                        break;
                    case "pose": _dancers.Studio.ShowProbeBones(_dancers); break;
                    case "scenery": _showScenery = _showSurfaces = true; break;
                    case "camera": _showLightingPanel = true; break;
                    case "photo":
                        EnterPhotoMode();
                        if (!_photoActive || Time.timeScale != 0) throw new InvalidOperationException("Cannot enter photo session");
                        break;
                    case "export":
                        ExitPhotoMode();
                        if (Time.timeScale != initialScale) throw new InvalidOperationException("Clock not restored");
                        _showLightingPanel = false;
                        _showExportPanel = _showFormatTools = _ensembleOptions = true;
                        break;
                    case "story":
                        _showExportPanel = false;
                        SwitchMode(Mode.Live2D);
                        if (_dancers.HasDancer) throw new InvalidOperationException("3D actor leaked into story");
                        Destroy(probeMaterial);
                        _scenarioExpanded = true;
                        _scenarioPath = "probe.json";
                        _scenario = ScenarioSequence.Parse(@"{""FirstBackground"":""#22354A"",""TalkData"":[{""WindowDisplayName"":""Guide"",""Body"":""This way."",""Duration"":3}]}");
                        _scenarioMedia = new ScenarioMedia(_scenarioPath, _freeCamera, gameObject);
                        _scenarioActor = new GameObject("Test actor").AddComponent<Live2DViewer>();
                        _scenarioCamera = (_pivot, _distance, _yaw, _pitch);
                        ApplyScenario(true);
                        break;
                    case "hidden": SetUiHidden(true); break;
                }
                int start = _probeRepaints;
                for (int frame = 0; frame < 120 && _probeRepaints < start + 2; ++frame)
                    yield return null;
                yield return new WaitForEndOfFrame();
                if (_probeRepaints < start + 2 || !_styledSkin || (state == "scenery" && _sceneDisplay == null))
                    throw new InvalidOperationException("Viewer panels were not drawn: " + state);
                if (directory != null)
                {
                    var image = ScreenCapture.CaptureScreenshotAsTexture();
                    try { System.IO.File.WriteAllBytes(System.IO.Path.Combine(directory, state + ".png"), image.EncodeToPNG()); }
                    finally { Destroy(image); }
                }
                Debug.Log($"[ProSek UI] {state} {Screen.width}x{Screen.height}");
            }
            StopScenario();
            _uiHidden = false;
            SwitchMode(Mode.Characters);
            EnterPhotoMode();
            enabled = false;
            if (_photoActive || Time.timeScale != initialScale || _scenario != null || _sceneDisplay != null)
                throw new InvalidOperationException("Disabled viewer retained session state");
        }
    }

    // Standalone regression probe, opt-in only. Uses a local silent test pattern, never a game bundle.
    internal static class ViewerRuntimeCheck
    {
        internal static IEnumerator Run(GameObject host, string movie)
        {
            var checks = Exercise(host, movie);
            while (true)
            {
                try { if (!checks.MoveNext()) break; }
                catch (Exception ex)
                {
                    Debug.LogError("[ProSek runtime] FAIL " + ex);
                    Application.Quit(1);
                    yield break;
                }
                yield return checks.Current;
            }
            Debug.Log("[ProSek runtime] PASS");
            Application.Quit(0);
        }

        internal static void CheckAssemblies()
        {
            if (typeof(UTJ.SpringManager).Assembly.GetName().Name != "ThirdParty.SpringBone" ||
                typeof(UTJ.SpringBone).Assembly != typeof(UTJ.SpringManager).Assembly ||
                typeof(Sekai.SekaiSpringBone).Assembly.GetName().Name != "Assembly-CSharp" ||
                typeof(Sekai.Live.PenlightParameter).Assembly != typeof(Sekai.SekaiSpringBone).Assembly)
                throw new InvalidOperationException("Unexpected Unity component assembly identity");
        }

        static void CheckWardrobe()
        {
            // Resolve names against the local manifest and file presence. Do not open any bundle.
            var master = PjskMaster.Load();
            var loader = new PjskBundleLoader(new PjskStore());
            master.RefreshCacheFlags(loader.Store);
            loader.IndexSetups(master);
            int ready = 0, json = 0, fallback = 0, extras = 0;
            foreach (var song in master.Songs)
            {
                if (!song.MvPlayable) continue;
                ready++;
                if (song.setupJson) json++;
                if (!song.HasSetup) fallback++;
                if (!string.IsNullOrEmpty(song.missingExtras)) extras++;
            }
            Debug.Log($"[ProSek runtime] setup index: ready={ready}, JSON={json}, fallback={fallback}, missing optional={extras}, bundles opened={loader.LoadedCount}");
            loader.ClearSetups();
            int setups = loader.FindCachedBundlesWithPrefix("live_pv/mv_data/").Count;
            int tracks = loader.FindCachedBundlesWithPrefix("live_pv/timeline/").Count;
            Debug.Log($"[ProSek runtime] MV files: setups={setups}, timelines={tracks}, bundles opened={loader.LoadedCount}");
            var wardrobe = new NativeWardrobe(master, loader);
            var bodies = new System.Collections.Generic.HashSet<string>();
            var faces = new System.Collections.Generic.HashSet<string>();
            var heads = new System.Collections.Generic.HashSet<string>();
            foreach (int id in wardrobe.Characters)
            {
                foreach (var item in wardrobe.Options(id, "body")) bodies.Add(item.spec);
                foreach (var item in wardrobe.Options(id, "face")) faces.Add(item.spec);
                foreach (var item in wardrobe.Options(id, "head")) heads.Add(item.spec);
            }
            Debug.Log($"[ProSek runtime] wardrobe: characters={wardrobe.Characters.Count}, unique bodies={bodies.Count}, faces={faces.Count}, heads={heads.Count}, bundles opened={loader.LoadedCount}");
            if (loader.LoadedCount != 0 || bodies.Count == 0 || faces.Count == 0)
                throw new InvalidOperationException("Expected a local wardrobe index with compatible body and face entries");
        }

        static void CheckGlb(string directory)
        {
            // Only the opt-in, synthetic sample from EnsembleChecks.ExportSamples.
            var root = ModelFormatImport.Load(Path.Combine(directory, "ensemble-check.glb"));
            try
            {
                var motion = root.GetComponent<ModelFormatAnimation>();
                if (!motion || motion.Count != 1 || motion.Playing || Math.Abs(motion.Duration - .15625f) > .0001f)
                    throw new InvalidDataException("Synthetic GLB clip or duration mismatch");
                var stage = root.transform.Find("Stage");
                var left = root.transform.Find("Left");
                var right = root.transform.Find("Right");
                if (!stage || !left || !right) throw new InvalidDataException("Synthetic scene missing nodes");
                var joint = left.Find("Joint");
                int skins = 0;
                foreach (var mesh in root.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                    if (mesh.bones.Length == 1 && mesh.bones[0] && mesh.sharedMesh.blendShapeCount == 2) skins++;
                if (!joint || skins != 2) throw new InvalidDataException("Synthetic scene skin or morph mismatch");
                foreach (float f in new[] { 0f, .5f, 1f, .25f })
                {
                    motion.Seek(f * motion.Duration);
                    if (Math.Abs(stage.localPosition.x - (11 + f)) > .001 || Math.Abs(left.localPosition.y - (2 + f)) > .001 ||
                        Math.Abs(right.localScale.x - (1 + f)) > .001 || Quaternion.Angle(joint.localRotation, Quaternion.AngleAxis(40 * f, Vector3.forward)) > .1f)
                        throw new InvalidDataException($"Synthetic scene seek mismatch at {f}: {stage.localPosition} / {left.localPosition} / {right.localScale} / {joint.localEulerAngles}");
                }
                motion.SetPlaying(true);
                motion.Advance(motion.Duration);
                if (!motion.Playing || Mathf.Abs(motion.Seconds - motion.Duration * .25f) > .0001f)
                    throw new InvalidDataException("Synthetic scene loop mismatch");
                Debug.Log("[ProSek runtime] animated GLB reimport passed: 2 skins, morph targets, stage, joint, reverse seek, loop");
            }
            finally { ModelFormatImport.Release(root); }
        }

        static void CheckPhotoAndStory()
        {
            var story = ScenarioSequence.Parse(@"{
                ""FirstLayout"":[{""Character2dId"":1,""Model"":""alpha"",""Position"":[-1,0]},
                    {""Character2dId"":2,""Model"":""beta"",""Position"":[1,0]}],
                ""TalkData"":[{""Character2dId"":1,""Body"":""Start"",""Duration"":1},
                    {""Character2dId"":2,""Body"":""Next"",""Duration"":1}]}");
            story.Play(true);
            story.Advance(1.2);
            if (story.Current.Text != "Next" || story.Current.SpeakerId != 2 || story.Current.Actors.Length != 2)
                throw new InvalidOperationException("Two-actor dialogue advance");
            story.Play(false);
            story.Seek(.25);
            if (story.Current.Text != "Start" || story.Playing || story.Current.SpeakerId != 1 || story.Current.Actors.Length != 2 ||
                story.Current.Actors[1].Placement(.25, 1, 2).x != 1) throw new InvalidOperationException("Paused dialogue seek");
            Debug.Log("[ProSek runtime] two-actor story layout, speaker changes and rewind passed");
            var root = new GameObject("Photo runtime check");
            var camera = root.AddComponent<Camera>();
            var image = new Texture2D(2, 2);
            camera.enabled = false;
            camera.cullingMask = 0;
            camera.clearFlags = CameraClearFlags.SolidColor;
            var scale = Time.timeScale;
            try
            {
                using (var session = new PhotoSession(camera, null, null, null))
                {
                    session.Begin();
                    session.SetBackground(PhotoBackground.Alpha);
                    if (!image.LoadImage(PhotoCapture.Encode(camera, null, 1080, 1920, true)) || image.width != 1080 ||
                        image.height != 1920 || image.GetPixel(500, 900).a > .01f) throw new InvalidOperationException("Portrait transparency");
                    session.Solid = Color.green;
                    session.SetBackground(PhotoBackground.Solid);
                    if (!image.LoadImage(PhotoCapture.Encode(camera, null, 3840, 2160, false)) || image.width != 3840 ||
                        image.height != 2160 || image.GetPixel(1900, 1050).g < .98f) throw new InvalidOperationException("4K colour");
                }
                if (Time.timeScale != scale || camera.targetTexture) throw new InvalidOperationException("Photo restoration");
                Debug.Log("[ProSek runtime] 1080x1920 transparent and 3840x2160 solid PNG decoded; clock restored");
            }
            finally { UnityEngine.Object.Destroy(image); UnityEngine.Object.Destroy(root); }
        }

        static IEnumerator CheckRecording(GameObject host, string path)
        {
            // Opt-in standalone GPU path. Use only our own silent WAV and colour patches;
            // keep the output for independent frame/timestamp checks in a fresh directory.
            string dir = Path.Combine(Path.GetFullPath(path), "recording-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            string silence = Path.Combine(dir, "silence.wav");
            using (var writer = new BinaryWriter(File.Open(silence, FileMode.CreateNew)))
            {
                writer.Write(0x46464952); writer.Write(32036); writer.Write(0x45564157);
                writer.Write(0x20746d66); writer.Write(16); writer.Write((short)1); writer.Write((short)1);
                writer.Write(16000); writer.Write(32000); writer.Write((short)2); writer.Write((short)16);
                writer.Write(0x61746164); writer.Write(32000); writer.Write(new byte[32000]);
            }
            var recorder = host.AddComponent<PjskRecorder>();
            var pattern = new Texture2D(2, 2, TextureFormat.RGBA32, false) { filterMode = FilterMode.Point };
            var colors = new[] { Color.red, Color.green, Color.blue };
            float delta = Time.captureDeltaTime;
            try
            {
                foreach (var format in new[] { RecordingFormat.PNG, RecordingFormat.GIF, RecordingFormat.MP4 })
                {
                    string output = Path.Combine(dir, format == RecordingFormat.PNG ? "frames" : format == RecordingFormat.GIF ? "test.gif" : "test.mp4");
                    if (!recorder.StartRecording("check", format == RecordingFormat.MP4 ? silence : null, .125f,
                        160, 90, 20, output, format: format, frameLimit: 10))
                        throw new IOException(recorder.LastError);
                    for (int i = 0; i < 10 && !recorder.ShouldStop; i++)
                    {
                        var c = colors[i % colors.Length];
                        pattern.SetPixels(new[] { c, c, Color.black, Color.black });
                        pattern.Apply();
                        recorder.CaptureFrame(null, null, pattern);
                        yield return null;
                    }
                    var finish = recorder.StopRecordingAsync();
                    while (!finish.IsCompleted) yield return null;
                    if (finish.GetAwaiter().GetResult() != output || recorder.RecordedFrames != 10 ||
                        !Mathf.Approximately(Time.captureDeltaTime, delta) || recorder.IsFinalizing || recorder.IsRecording)
                        throw new IOException(format + " capture or restoration: " + recorder.LastError);
                }
                Debug.Log($"[ProSek runtime] recording frames=10 fps=20 asyncGPU={SystemInfo.supportsAsyncGPUReadback} path={dir}");
            }
            finally
            {
                if (recorder.IsRecording) recorder.StopRecordingAsync(background: false, cancel: true).GetAwaiter().GetResult();
                UnityEngine.Object.Destroy(pattern);
                UnityEngine.Object.Destroy(recorder);
            }
        }

        static IEnumerator Exercise(GameObject host, string movie)
        {
            void Require(bool ok, string message)
            {
                if (!ok) throw new InvalidOperationException(message);
            }
            CheckAssemblies();
            Debug.Log("[ProSek runtime] spring component assemblies verified");
            if (Array.IndexOf(Environment.GetCommandLineArgs(), "--check-wardrobe") >= 0) CheckWardrobe();
            foreach (string name in new[] { "ProSek/Monitor", "ProSek/Stage", "Hidden/ProSek/StageCues", "Hidden/ProSek/PhotoBackdrop", "Hidden/ProSek/PhotoMatte", ProSek.Generated.PjskGeneratedConfig.Live2DSubstituteShader })
            {
                var shader = Shader.Find(name);
                Require(shader && shader.isSupported, "Missing player shader: " + name);
            }
            CheckPhotoAndStory();
            string[] args = Environment.GetCommandLineArgs();
            if (Array.IndexOf(args, "--check-mmd") >= 0)
            {
                ModelFormatChecks.CheckLibMmdReaders();
                RigFormatChecks.CheckRigFormats();
            }
            for (int i = 0; i < args.Length; ++i)
            {
                if (args[i] != "--check-rig") continue;
                Require(++i < args.Length, "Provide a local skinned GLB or VRM.");
                RigFormatChecks.CheckLocal(args[i]);
                yield return null; // release the previous model's native resources
            }
            int glb = Array.IndexOf(args, "--check-ensemble");
            if (glb >= 0) CheckGlb(args[glb + 1]);
            int record = Array.IndexOf(args, "--check-recording");
            if (record >= 0)
            {
                Require(record + 1 < args.Length && Directory.Exists(args[record + 1]), "Provide a test output folder.");
                var test = CheckRecording(host, args[record + 1]);
                while (test.MoveNext()) yield return test.Current;
            }
            var audio = host.AddComponent<PjskAudio>();
            audio.Muted = true;
            audio.PlaybackRate = 1.5f;
            audio.OnTransportChanged(true, 6f);
            yield return null;
            audio.Sample(6.5f);
            audio.BindClip(AudioClip.Create("Silent test", 16 * 44100, 1, 44100, false), "test", null);
            Require(audio.IsPlaying && Mathf.Abs(audio.Time - 6.5f) < .1f, "late clip started at " + audio.Time);
            audio.OnTransportChanged(false, 6.5f);
            audio.OnTransportChanged(false, 6.5f + 1f / 60f);
            yield return null;
            Require(!audio.IsPlaying && Mathf.Abs(audio.Time - 6.5f - 1f / 60f) < .001f, "paused seek: " + audio.Time);
            var source = host.GetComponent<AudioSource>();
            Require(source && Mathf.Approximately(source.pitch, 1.5f), "audio speed");
            Debug.Log($"[ProSek runtime] late clip, pause, 1/60s seek at {audio.Time:F5}, pitch={source.pitch}");
            var video = host.AddComponent<PjskVideoPlayer>();
            Require(!string.IsNullOrEmpty(movie) && video.Play(movie), "Provide a silent, 30 fps local test movie: " + video.LastError);
            float deadline = Time.realtimeSinceStartup + 20f;
            while (!video.IsReady || !video.IsPlaying || video.Time < .1)
            {
                Require(video.IsOpen && Time.realtimeSinceStartup < deadline, "movie prepare: " + video.LastError);
                yield return null;
            }
            video.SyncAudio(audio);
            Require(video.CanChangeRate && video.CanSeek && audio.IsPlaying, "movie transport unavailable");
            video.SetRate(.5f);
            video.SyncAudio(audio);
            Require(Mathf.Abs(audio.PlaybackRate - .5f) < .001f, "movie speed");
            video.Pause();
            video.SyncAudio(audio);
            video.Seek(2d);
            while (Math.Abs(video.Time - 2d) > .04)
            {
                Require(video.IsOpen && Time.realtimeSinceStartup < deadline, "movie seek: " + video.Time);
                yield return null;
            }
            video.SyncAudio(audio);
            Require(!audio.IsPlaying && !video.IsPlaying && video.Image && Math.Abs(audio.Time - video.Time) < .01, "paused movie sync");
            long before = video.Frame;
            video.StepFrame(1);
            video.StepFrame(1);
            double target = (before + 2) / 30d;
            while (Math.Abs(video.Time - target) > .01)
            {
                Require(video.IsOpen && Time.realtimeSinceStartup < deadline, $"movie step: {video.Frame} at {video.Time}, expected {target}");
                yield return null;
            }
            video.SyncAudio(audio);
            Require(video.Frame == before + 2 && Math.Abs(audio.Time - video.Time) < .01, "stepped movie sync");
            Debug.Log($"[ProSek runtime] movie frame {before} -> {video.Frame}, t={video.Time:F5}, audio={audio.Time:F5}");
            video.StepFrame(-1);
            target = (before + 1) / 30d;
            while (Math.Abs(video.Time - target) > .01)
            {
                Require(video.IsOpen && Time.realtimeSinceStartup < deadline, "movie reverse step");
                yield return null;
            }
            video.SyncAudio(audio);
            Require(video.Frame == before + 1 && Math.Abs(audio.Time - target) < .01 && !video.IsPlaying, "reverse step sync");
            Debug.Log($"[ProSek runtime] reverse to frame {video.Frame}, t={video.Time:F5}, audio={audio.Time:F5}");
            video.Resume();
            while (!video.IsPlaying || video.Time < target + .05)
            {
                Require(video.IsOpen && Time.realtimeSinceStartup < deadline, "movie restart");
                yield return null;
            }
            video.SyncAudio(audio);
            Require(audio.IsPlaying && Math.Abs(audio.Time - video.Time) < .1, "movie resume sync");
            video.Stop();
            Require(!video.IsOpen && !audio.IsPlaying && !video.Image, "stop cleanup");
            audio.Unload();
        }
    }
}
