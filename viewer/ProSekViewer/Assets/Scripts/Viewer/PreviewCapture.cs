using System;
using System.Collections;
using System.IO;
using UnityEngine;
using ProSek.Core;

namespace ProSek.Viewer
{
    /// <summary>
    /// Headless self-check: renders the stage through the real camera timeline and
    /// writes PNGs, then exits. Started with <c>ProSekViewer.exe --preview [id]</c>.
    ///
    /// This exists because the game's shaders are shipped precompiled with no
    /// source, so they only work in a built player — the editor cannot compile
    /// them. Rendering a frame from the player is the only honest test of whether
    /// the stage actually draws.
    /// </summary>
    public class PreviewCapture : MonoBehaviour
    {
        private LivePvPlayer _player;
        private PjskBundleLoader _loader;
        private string _outDir;

        public static bool Requested(out int musicId)
        {
            musicId = 1;
            string[] args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] == "--preview" || args[i] == "--record" || args[i] == "--export-models")
                {
                    if (i + 1 < args.Length && int.TryParse(args[i + 1], out int id))
                    {
                        musicId = id;
                    }
                    return true;
                }
            }
            // A device has no command line to edit, so the Live2D marker file is
            // what starts the same self-check there.
            return !string.IsNullOrEmpty(Live2DBundle());
        }

        private static bool HasFlag(string flag)
        {
            string[] args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length; i++)
            {
                if (string.Equals(args[i], flag, StringComparison.Ordinal))
                {
                    return true;
                }
            }
            return false;
        }

        private static string GetArgValue(string flag, string fallback = null)
        {
            string[] args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length - 1; i++)
            {
                if (string.Equals(args[i], flag, StringComparison.Ordinal))
                {
                    return args[i + 1];
                }
            }
            return fallback;
        }

        private static float GetArgFloat(string flag, float fallback)
        {
            string raw = GetArgValue(flag);
            if (!string.IsNullOrEmpty(raw) &&
                float.TryParse(raw, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float v))
            {
                return v;
            }
            return fallback;
        }

        /// <summary>
        /// The bundle named by PROSEK_PREVIEW_LIVE2D, by a <c>--live2d</c> argument,
        /// or by a <c>preview_live2d.txt</c> marker in the writable folder. Desktop
        /// runs use the environment; a player launched from the device's home screen
        /// has neither environment nor arguments, so it uses the marker.
        /// </summary>
        private static string Live2DBundle()
        {
            string bundle = Environment.GetEnvironmentVariable("PROSEK_PREVIEW_LIVE2D");
            if (!string.IsNullOrEmpty(bundle))
            {
                return bundle.Trim();
            }
            string[] args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length - 1; i++)
            {
                if (args[i] == "--live2d")
                {
                    return args[i + 1].Trim();
                }
            }
            try
            {
                string marker = Path.Combine(Application.persistentDataPath, "preview_live2d.txt");
                if (File.Exists(marker))
                {
                    return File.ReadAllText(marker).Trim();
                }
            }
            catch (IOException)
            {
                // An unreadable marker simply means no device preview.
            }
            return null;
        }

        public void Begin(PjskBundleLoader loader, string outDir)
        {
            _loader = loader;
            _outDir = outDir;
            StartCoroutine(Run());
        }

        private IEnumerator Run()
        {
            Directory.CreateDirectory(_outDir);
            int musicId = 1;
            Requested(out musicId);

            // PROSEK_PREVIEW_LIVE2D=<bundle> exercises the Live2D path headlessly:
            // it loads one live2d/model bundle, renders the model with its idle
            // animation from an orthographic camera, and dumps frames.
            string live2dBundle = Live2DBundle();
            if (!string.IsNullOrEmpty(live2dBundle))
            {
                yield return RunLive2D(live2dBundle);
                yield break;
            }

            // PROSEK_PREVIEW_VIDEO=<id> exercises the 2D MV path headlessly, which
            // is the only way to check the desktop VideoPlayer without GUI focus.
            string videoId = Environment.GetEnvironmentVariable("PROSEK_PREVIEW_VIDEO");
            int parsed;
            if (!string.IsNullOrEmpty(videoId) && int.TryParse(videoId, out parsed))
            {
                yield return RunVideo(parsed);
                yield break;
            }

            _player = gameObject.AddComponent<LivePvPlayer>();
            _player.Initialize(_loader);

            PjskMaster master = null;
            try
            {
                master = PjskMaster.Load();
            }
            catch (Exception e)
            {
                Debug.LogWarning("[ProSek] master load warning: " + e.Message);
            }

            SongInfo song = master != null ? master.Song(musicId) : FindSong(musicId);
            _loader.RefreshSetup(song);
            int stageHint = song?.DefaultStageChoice ?? 1;
            GameObject stage = _player.LoadSongStage(musicId, stageHint);
            int accCount = _player.LoadStageAccessories(musicId);
            _player.PlayStageClips(musicId);
            _player.LoadEffectTimeline(musicId);
            _player.LoadLightTimeline(musicId);
            Debug.Log($"[ProSek] stage loaded: {(stage != null ? stage.name : "null")} accessories={accCount}");

            // The bootstrap picks its own song, so without this the preview would
            // render whichever dancers that selection loaded, not this song's.
            var dancers = gameObject.AddComponent<CharacterPlayer>();
            dancers.Initialize(_loader, master);
            if (HasFlag("--cast-model"))
            {
                dancers.Cast = new ModelCast { Flat = HasFlag("--cast-unlit"), Physics = !HasFlag("--cast-static"), LipSync = !HasFlag("--cast-mute") };
                var paths = GetArgValue("--cast-model", "").Split(';');
                try
                {
                    for (int i = 0; i < paths.Length; i++)
                        if (!string.IsNullOrWhiteSpace(paths[i])) dancers.Cast.AssignFile(i, paths[i].Trim());
                    if (dancers.Cast.AssignedCount == 0) throw new ArgumentException("Expected at least one model in --cast-model.");
                }
                catch (Exception ex)
                {
                    Debug.LogError("[ProSek] Cast: " + ex.Message);
                    Application.Quit(1);
                    yield break;
                }
            }
            string umaConfig = GetArgValue("--uma-config");
            if (!string.IsNullOrEmpty(umaConfig))
            {
                try { UmaInstall.LoadSessionKeysFromConfig(umaConfig); }
                catch (Exception)
                {
                    Debug.LogError("[ProSek] Unable to read Uma configuration.");
                    Application.Quit(1);
                    yield break;
                }
            }
            string uma = GetArgValue("--uma-data");
            if (!string.IsNullOrEmpty(uma))
            {
                try
                {
                    dancers.Cast ??= new ModelCast { Flat = HasFlag("--cast-unlit"), Physics = !HasFlag("--cast-static"), LipSync = !HasFlag("--cast-mute") };
                    dancers.Cast.AssignUma(uma, GetArgValue("--uma-dress"));
                }
                catch (Exception ex)
                {
                    Debug.LogError("[ProSek] Uma: " + ex.Message);
                    Application.Quit(1);
                    yield break;
                }
            }
            string cgssDir = GetArgValue("--cgss-data");
            if (!string.IsNullOrEmpty(cgssDir))
            {
                try
                {
                    dancers.Cast ??= new ModelCast { Flat = HasFlag("--cast-unlit"), Physics = !HasFlag("--cast-static"), LipSync = !HasFlag("--cast-mute") };
                    dancers.Cast.AssignCgssDirect(cgssDir, GetArgValue("--cgss-id"));
                }
                catch (Exception ex)
                {
                    Debug.LogError("[ProSek] CGSS: " + ex.Message);
                    Application.Quit(1);
                    yield break;
                }
            }
            int loaded = dancers.LoadDancers(
                musicId, song != null ? song.mvCharacters : null);
            _player.AddSink(dancers);
            Debug.Log($"[ProSek] dancers loaded: {loaded} ({dancers.Describe()})");

            int stageBroken = PjskMaterialRemap.CountBrokenShaders(stage, out int stageMats);
            int dancerMats = 0;
            int dancerBroken = 0;
            foreach (GameObject d in dancers.Dancers)
            {
                dancerBroken += PjskMaterialRemap.CountBrokenShaders(d, out int dm);
                dancerMats += dm;
            }
            Debug.Log(
                $"[ProSek] stage materials={stageMats} unsupported={stageBroken} | " +
                $"dancer materials={dancerMats} unsupported={dancerBroken}");

            _player.BuildRig();
            if (!_player.PlayCamera(musicId))
            {
                Debug.LogError("[ProSek] camera failed: " + _player.LastError);
                Application.Quit(1);
                yield break;
            }
            _player.AttachCameraToBinding();

            Camera cam = _player.ActiveCamera;
            cam.fieldOfView = 50f;
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = new Color(0.04f, 0.05f, 0.08f, 0f);

            if (FindObjectsOfType<Light>().Length == 0)
            {
                var lightGo = new GameObject("KeyLight");
                var light = lightGo.AddComponent<Light>();
                light.type = LightType.Directional;
                light.intensity = 1.0f;
                light.color = Color.white;
                lightGo.transform.rotation = Quaternion.Euler(20f, 175f, 0f);
            }
            RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Flat;
            RenderSettings.ambientLight = new Color(0.5f, 0.5f, 0.5f);

            yield return null;

            var rt = new RenderTexture(1280, 720, 24, RenderTextureFormat.ARGBHalf);
            rt.Create();
            var tex = new Texture2D(1280, 720, TextureFormat.RGB24, false);

            if (HasFlag("--preview") || (!HasFlag("--record") && !HasFlag("--export-models")))
            {
                if (HasFlag("--check-cast"))
                {
                    var actors = new System.Collections.Generic.List<ImportedDancer>();
                    foreach (var dancer in dancers.Dancers)
                    {
                        if (dancer && dancer.name.IndexOf("_ins", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                        actors.AddRange(dancer.GetComponentsInChildren<ImportedDancer>(true));
                    }
                    // Interactive playback can keep the native dancer. A cast check must not pass that fallback.
                    if (dancers.Cast != null && (dancers.Cast.Error != null || actors.Count != dancers.Cast.AssignedCount))
                    {
                        Debug.LogError($"[ProSek] Cast check failed: {actors.Count}/{dancers.Cast.AssignedCount} replacements bound. {dancers.Cast.Error}");
                        Application.Quit(1);
                        yield break;
                    }
                    float start = GetArgFloat("--check-time", 24f);
                    foreach (var actor in actors)
                    {
                        Debug.Log("[ProSek] checking " + actor.transform.parent.name);
                        actor.CheckBindings();
                    }
                    bool full = HasFlag("--check-full");
                    int frames = full ? Mathf.CeilToInt(_player.CameraDuration * 30f) : 90;
                    if (full)
                    {
                        _player.Seek(0f);
                        _player.Play();
                    }
                    double furthest = 0;
                    for (int frame = 0; frame <= frames; frame++)
                    {
                        if (!full) _player.SampleCamera(start + frame / 30f);
                        else if (frame > 0)
                        {
                            _player.Tick(1f / 30f);
                            furthest = Math.Max(furthest, _player.CameraTime);
                        }
                        if (frame % (full ? 15 : 3) == 0)
                            foreach (var actor in actors)
                                if (actor.isActiveAndEnabled) Debug.Log("[ProSek] sample " + actor.Measurement());
                    }
                    if (full)
                    {
                        _player.Tick(0.1f);
                        bool wrapped = _player.IsPlaying && furthest >= _player.CameraDuration - 0.1f && _player.CameraTime < furthest;
                        _player.Pause();
                        double paused = _player.CameraTime;
                        _player.Tick(0.5f);
                        if (!wrapped || paused != _player.CameraTime)
                        {
                            Debug.LogError("[ProSek] Cast check failed: loop or pause did not preserve the playback clock.");
                            Application.Quit(1);
                            yield break;
                        }
                        Debug.Log($"[ProSek] full cast check: frames={frames} loop=True pause=True");
                    }
                }
                float[] previewTimes = ResolvePreviewTimes(musicId, song);
                foreach (float t in previewTimes)
                {
                    _player.SampleCamera(t);
                    yield return null;
                    _player.RenderFrameToTexture(rt);

                    RenderTexture.active = rt;
                    tex.ReadPixels(new Rect(0, 0, 1280, 720), 0, 0);
                    tex.Apply();
                    RenderTexture.active = null;

                    string tag = Mathf.Approximately(t, Mathf.Round(t))
                        ? $"{Mathf.RoundToInt(t):000}"
                        : t.ToString("000.00", System.Globalization.CultureInfo.InvariantCulture).Replace('.', 'p');
                    string file = Path.Combine(_outDir, $"player_{musicId:0000}_{tag}.png");
                    File.WriteAllBytes(file, tex.EncodeToPNG());
                    Debug.Log($"[ProSek] wrote {file} cam={cam.transform.position} fov={cam.fieldOfView:F1}");
                }
            }

            if (HasFlag("--record"))
            {
                float recStart = GetArgFloat("--record-start", LivePvPlayer.DefaultMvStartTime);
                float recDur = Mathf.Clamp(GetArgFloat("--record-duration", 3.0f), 0.25f, 300f);
                int recFps = Mathf.Clamp(Mathf.RoundToInt(GetArgFloat("--record-fps", 60f)), 15, 120);
                string recOut = GetArgValue("--record-out");

                string audioFile = ResolveSongAudioFile(song);
                var recorder = gameObject.AddComponent<PjskRecorder>();
                if (!recorder.StartRecording(
                    $"mv_{musicId:0000}",
                    audioFile,
                    recStart,
                    1280,
                    720,
                    recFps,
                    recOut,
                    lockFramerate: false))
                {
                    Debug.LogError("[ProSek] Cannot start recording: " + recorder.LastError);
                    Application.Quit(1);
                    yield break;
                }

                int totalFrames = Mathf.Max(2, Mathf.RoundToInt(recDur * recFps));
                for (int f = 0; f < totalFrames && !recorder.ShouldStop; f++)
                {
                    float simT = recStart + (f / (float)recFps);
                    _player.SampleCamera(simT);
                    yield return null;
                    recorder.CaptureFrame(_player, null, null);
                }
                var finish = recorder.StopRecordingAsync();
                yield return new WaitUntil(() => finish.IsCompleted);
                string savedMp4 = finish.GetAwaiter().GetResult();
                if (string.IsNullOrEmpty(savedMp4))
                {
                    Debug.LogError("[ProSek] Recording failed: " + recorder.LastError);
                    Application.Quit(1);
                    yield break;
                }
                ViewerBootstrap.RevealRecording(savedMp4);
                long mp4Bytes = (!string.IsNullOrEmpty(savedMp4) && File.Exists(savedMp4)) ? new FileInfo(savedMp4).Length : 0L;
                Debug.Log($"[ProSek] recorded {savedMp4} frames={recorder.RecordedFrames} fps={recFps} audio={!string.IsNullOrEmpty(audioFile)} bytes={mp4Bytes}");
            }

            if (HasFlag("--export-models"))
            {
                float poseTime = GetArgFloat("--export-time", 36.33f);
                _player.SampleCamera(poseTime);
                yield return null;

                string expDir = GetArgValue("--export-dir", PjskExporter.DefaultExportDirectory());
                bool exportShadowOff = HasFlag("--export-shadow-off");
                Directory.CreateDirectory(expDir);

                var stageRoots = new System.Collections.Generic.List<GameObject>();
                if (_player.StageRoot != null) stageRoots.Add(_player.StageRoot);
                foreach (GameObject deco in _player.StageDecorations)
                {
                    if (deco != null) stageRoots.Add(deco);
                }

                if (stageRoots.Count > 0)
                {
                    string stGlb = Path.Combine(expDir, $"stage_{musicId:0000}.glb");
                    string stFbx = Path.Combine(expDir, $"stage_{musicId:0000}.fbx");
                    PjskExporter.ExportGlb(stageRoots, $"stage_{musicId:0000}", stGlb, null, true, exportShadowOff, out PjskExporter.ExportReport repStGlb);
                    PjskExporter.ExportFbx(stageRoots, $"stage_{musicId:0000}", stFbx, null, true, exportShadowOff, out PjskExporter.ExportReport repStFbx);
                    Debug.Log($"[ProSek] exported stage GLB: {repStGlb.Path} meshes={repStGlb.MeshCount} verts={repStGlb.VertexCount} tris={repStGlb.TriangleCount} nodes={repStGlb.NodeCount} tex={repStGlb.TextureCount} bytes={repStGlb.ByteLength}");
                    Debug.Log($"[ProSek] exported stage FBX: {repStFbx.Path} meshes={repStFbx.MeshCount} verts={repStFbx.VertexCount} tris={repStFbx.TriangleCount} nodes={repStFbx.NodeCount} tex={repStFbx.TextureCount} bytes={repStFbx.ByteLength}");
                }

                GameObject activeDancer = null;
                foreach (GameObject d in dancers.Dancers)
                {
                    if (d != null && d.activeInHierarchy)
                    {
                        foreach (Renderer r in d.GetComponentsInChildren<Renderer>(false))
                        {
                            if (r.enabled)
                            {
                                activeDancer = d;
                                break;
                            }
                        }
                        if (activeDancer != null) break;
                    }
                }

                if (activeDancer != null)
                {
                    dancers.LoadAnimationBundle(PjskPaths.Timeline(musicId, "character"));
                    AnimationClip danceClip = dancers.ActiveClip;
                    string chGlb = Path.Combine(expDir, $"dancer_{musicId:0000}.glb");
                    string chFbx = Path.Combine(expDir, $"dancer_{musicId:0000}.fbx");
                    PjskExporter.ExportGlb(new[] { activeDancer }, activeDancer.name, chGlb, danceClip, false, exportShadowOff, out PjskExporter.ExportReport repChGlb);
                    PjskExporter.ExportFbx(new[] { activeDancer }, activeDancer.name, chFbx, danceClip, false, exportShadowOff, out PjskExporter.ExportReport repChFbx);
                    Debug.Log($"[ProSek] exported dancer GLB: {repChGlb.Path} meshes={repChGlb.MeshCount} verts={repChGlb.VertexCount} tris={repChGlb.TriangleCount} nodes={repChGlb.NodeCount} skins={repChGlb.SkinCount} shapes={repChGlb.BlendShapeCount} lightmaps={repChGlb.LightmapCount} tex={repChGlb.TextureCount} anim={repChGlb.HasAnimation} bytes={repChGlb.ByteLength}");
                    Debug.Log($"[ProSek] exported dancer FBX: {repChFbx.Path} meshes={repChFbx.MeshCount} verts={repChFbx.VertexCount} tris={repChFbx.TriangleCount} nodes={repChFbx.NodeCount} skins={repChFbx.SkinCount} shapes={repChFbx.BlendShapeCount} lightmaps={repChFbx.LightmapCount} tex={repChFbx.TextureCount} anim={repChFbx.HasAnimation} bytes={repChFbx.ByteLength}");
                }

                var ensembleRoots = new System.Collections.Generic.List<GameObject>(stageRoots);
                foreach (GameObject d in dancers.Dancers)
                {
                    if (d != null && d.activeInHierarchy)
                    {
                        ensembleRoots.Add(d);
                    }
                }
                if (ensembleRoots.Count > 0)
                {
                    string mvGlb = Path.Combine(expDir, $"mv_scene_{musicId:0000}.glb");
                    PjskExporter.ExportGlb(ensembleRoots, $"mv_scene_{musicId:0000}", mvGlb, null, true, out PjskExporter.ExportReport repMvGlb);
                    Debug.Log($"[ProSek] exported ensemble GLB: {repMvGlb.Path} meshes={repMvGlb.MeshCount} verts={repMvGlb.VertexCount} tris={repMvGlb.TriangleCount} nodes={repMvGlb.NodeCount} skins={repMvGlb.SkinCount} tex={repMvGlb.TextureCount} bytes={repMvGlb.ByteLength}");
                }
            }

            string perfEnv = Environment.GetEnvironmentVariable("PROSEK_PERF_FRAMES");
            if (!string.IsNullOrEmpty(perfEnv) && int.TryParse(perfEnv, out int perfFrames) && perfFrames > 0)
            {
                QualitySettings.vSyncCount = 0;
                Application.targetFrameRate = -1;
                yield return null;
                yield return null;

                var swTotal = System.Diagnostics.Stopwatch.StartNew();
                var swFrame = new System.Diagnostics.Stopwatch();
                double worstFrameMs = 0.0;
                for (int f = 0; f < perfFrames; f++)
                {
                    swFrame.Restart();
                    float simTime = 15f + (f / 60f);
                    _player.SampleCamera(simTime);
                    _player.RenderFrameToTexture(rt);
                    yield return null;
                    swFrame.Stop();
                    if (swFrame.Elapsed.TotalMilliseconds > worstFrameMs)
                    {
                        worstFrameMs = swFrame.Elapsed.TotalMilliseconds;
                    }
                }
                swTotal.Stop();
                double elapsedMs = Math.Max(0.001, swTotal.Elapsed.TotalMilliseconds);
                double avgFps = perfFrames * 1000.0 / elapsedMs;
                double minFps = worstFrameMs > 0.0 ? (1000.0 / worstFrameMs) : avgFps;
                double allocMb = UnityEngine.Profiling.Profiler.GetTotalAllocatedMemoryLong() / (1024.0 * 1024.0);
                Debug.Log(
                    $"[ProSekPerf] frames={perfFrames} elapsed_ms={elapsedMs:F2} avg_fps={avgFps:F2} " +
                    $"min_fps={minFps:F2} unity_alloc_mb={allocMb:F2} " +
                    $"disk_hits={_loader.Store.DiskCacheHits} disk_misses={_loader.Store.DiskCacheMisses}");
            }

            Debug.Log("[ProSek] preview complete");
            Application.Quit(0);
        }

        private string ResolveSongAudioFile(SongInfo song)
        {
            if (song == null || song.vocals == null || song.vocals.Length == 0 || _loader?.Store == null)
            {
                return null;
            }
            string suffix = song.vocals[0].assetbundleName;
            string ogg = PjskAudio.PathFor(_loader.Store, suffix);
            if (!string.IsNullOrEmpty(ogg) && File.Exists(ogg))
            {
                return ogg;
            }
            string wav = PjskAudio.CachedWavPathFor(suffix);
            if (File.Exists(wav) && new FileInfo(wav).Length > 1024)
            {
                return wav;
            }
            string repo = PjskStore.FindRepoRoot();
            if (!string.IsNullOrEmpty(repo) &&
                PjskAudio.DecodeToWavBlocking(repo, "--bundle-suffix", suffix, wav, out _))
            {
                return wav;
            }
            return null;
        }

        private static float[] ResolvePreviewTimes(int musicId, SongInfo song)
        {
            string envTimes = Environment.GetEnvironmentVariable("PROSEK_PREVIEW_TIMES");
            string[] args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length - 1; i++)
            {
                if (args[i] == "--preview-times")
                {
                    envTimes = args[i + 1];
                    break;
                }
            }
            if (!string.IsNullOrEmpty(envTimes))
            {
                var list = new System.Collections.Generic.List<float>();
                foreach (string part in envTimes.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    if (float.TryParse(part.Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float v))
                    {
                        list.Add(v);
                    }
                }
                if (list.Count > 0) return list.ToArray();
            }

            // Every 3D MV timeline has a 6.0s pre-roll before video frame 0 (`t_timeline = 6.0 + t_video`).
            return new[] { 6f, 12f, 26f, 51f, 67.83f, 98.75f };
        }

        /// <summary>Load one Live2D model and dump frames of its idle animation.</summary>
        private IEnumerator RunLive2D(string bundleName)
        {
            var camGo = new GameObject("Live2DCamera");
            var cam = camGo.AddComponent<Camera>();
            cam.orthographic = true;
            cam.orthographicSize = 1.35f;
            cam.nearClipPlane = 0.01f;
            cam.farClipPlane = 50f;
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = new Color(0.08f, 0.09f, 0.12f);
            camGo.transform.position = new Vector3(0f, 0f, -5f);
            camGo.transform.rotation = Quaternion.identity;

            var viewer = gameObject.AddComponent<Live2DViewer>();
            viewer.DebugFlat = !string.IsNullOrEmpty(
                Environment.GetEnvironmentVariable("PROSEK_PREVIEW_LIVE2D_FLAT"));
            if (!viewer.Load(_loader, bundleName))
            {
                Debug.LogError("[ProSek] live2d failed: " + viewer.LastError);
                Application.Quit(1);
                yield break;
            }
            Debug.Log($"[ProSek] live2d: {viewer.DrawableCount} drawables, " +
                      $"{viewer.MaskedDrawableCount} masked, {viewer.TextureCount} textures, " +
                      $"moc v{viewer.MocVersion}, {viewer.ParameterCount} parameters");

            var rt = new RenderTexture(1280, 720, 24, RenderTextureFormat.ARGBHalf);
            rt.Create();
            cam.targetTexture = rt;
            var tex = new Texture2D(1280, 720, TextureFormat.RGB24, false);

            foreach (float t in new[] { 0f, 0.7f, 1.6f })
            {
                // Let LateUpdate advance the idle animation before sampling.
                yield return new WaitForSeconds(t == 0f ? 0.1f : 0.7f);
                cam.Render();

                RenderTexture.active = rt;
                tex.ReadPixels(new Rect(0, 0, 1280, 720), 0, 0);
                tex.Apply();
                RenderTexture.active = null;

                // Bundle names carry slashes (live2d/model/...), which would turn the
                // file name into a directory path.
                string safeName = bundleName.Replace('/', '_');
                string suffix = viewer.DebugFlat ? "_flat" : string.Empty;
                string file = Path.Combine(_outDir, $"live2d_{safeName}{suffix}_{t:0.0}.png");
                File.WriteAllBytes(file, tex.EncodeToPNG());
                Debug.Log($"[ProSek] wrote {file}");
            }

            Debug.Log("[ProSek] live2d preview complete");
            Application.Quit(0);
        }

        /// <summary>The master row for one song, or null when the table has no such id.</summary>
        private static SongInfo FindSong(int musicId)
        {
            try
            {
                foreach (SongInfo song in PjskMaster.Load().Songs)
                {
                    if (song.id == musicId)
                    {
                        return song;
                    }
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning("[ProSek] song table unavailable: " + e.Message);
            }
            return null;
        }

        /// <summary>Play a converted 2D MV and dump frames from its RenderTexture.</summary>
        private IEnumerator RunVideo(int musicId)
        {
            var store = new PjskStore();
            string path = PjskVideoPlayer.Find(store.Root, musicId);
            if (path == null)
            {
                Debug.LogError($"[ProSek] no converted 2D MV for {musicId} under {store.Root}");
                Application.Quit(1);
                yield break;
            }

            var video = gameObject.AddComponent<PjskVideoPlayer>();
            if (!video.Play(path))
            {
                Debug.LogError("[ProSek] video failed: " + video.LastError);
                Application.Quit(1);
                yield break;
            }
            Debug.Log($"[ProSek] playing {path}");

            // Prepare() completes asynchronously; the RenderTexture stays blank
            // until the first frame arrives, so wait for a non-zero duration.
            for (int i = 0; i < 600 && video.Length <= 0d; i++)
            {
                yield return null;
            }
            Debug.Log($"[ProSek] video length {video.Length:F1}s");

            RenderTexture rt = video.Image as RenderTexture;
            if (rt == null)
            {
                Debug.LogError("[ProSek] video has no RenderTexture");
                Application.Quit(1);
                yield break;
            }

            var tex = new Texture2D(rt.width, rt.height, TextureFormat.RGB24, false);
            for (int i = 0; i < 3; i++)
            {
                yield return new WaitForSeconds(4f);
                RenderTexture.active = rt;
                tex.ReadPixels(new Rect(0, 0, rt.width, rt.height), 0, 0);
                tex.Apply();
                RenderTexture.active = null;

                string file = Path.Combine(_outDir, $"video_{musicId:0000}_{i:000}.png");
                File.WriteAllBytes(file, tex.EncodeToPNG());
                Debug.Log($"[ProSek] wrote {file} at {video.Time:F1}s");
            }

            video.Stop();
            Debug.Log("[ProSek] video preview complete");
            Application.Quit(0);
        }
    }
}
