using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;
using UnityEngine.Timeline;
using ProSek.Core;

namespace ProSek.EditorTools
{
    /// <summary>
    /// Batch-mode entry points used while building the viewer. Run with:
    /// <c>Unity.exe -batchmode -quit -projectPath &lt;proj&gt; -executeMethod ProSek.EditorTools.ProSekTools.&lt;Method&gt;</c>
    /// </summary>
    public static class ProSekTools
    {
        private static string LogPath =>
            Path.Combine(Directory.GetCurrentDirectory(), "..", "..", "cache", "meta", "unity_dump.txt");

        private static StringBuilder _log = new StringBuilder();

        private static void Line(string text)
        {
            _log.AppendLine(text);
            Debug.Log(text);
        }

        private static void Flush()
        {
            try
            {
                string path = Path.GetFullPath(LogPath);
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllText(path, _log.ToString());
            }
            catch (Exception e)
            {
                Debug.LogError($"[ProSek] could not write dump log: {e.Message}");
            }
        }

        private static PjskBundleLoader MakeLoader()
        {
            var store = new PjskStore();
            var loader = new PjskBundleLoader(store);
            loader.PreloadShaders();
            return loader;
        }

        /// <summary>Dump every AnimationClip binding in a live PV timeline bundle.</summary>
        public static void DumpTimelineBindings()
        {
            _log = new StringBuilder();
            string kind = Environment.GetEnvironmentVariable("PROSEK_KIND") ?? "camera";
            string idText = Environment.GetEnvironmentVariable("PROSEK_MUSIC") ?? "0001";
            string bundle = $"live_pv/timeline/{idText}/{kind}";

            try
            {
                PjskBundleLoader loader = MakeLoader();
                Line($"bundle: {bundle}");
                Line($"store:  {loader.Store.Root}");

                AssetBundle ab = loader.LoadWithDependencies(bundle);
                Line($"loaded, {loader.LoadedCount} bundles resident");

                string[] names = ab.GetAllAssetNames();
                Line($"assets ({names.Length}):");
                foreach (string n in names.Take(40))
                {
                    Line("  " + n);
                }

                AnimationClip[] clips = ab.LoadAllAssets<AnimationClip>();
                Line($"\nAnimationClips: {clips.Length}");
                foreach (AnimationClip clip in clips)
                {
                    Line($"\n--- {clip.name}  length={clip.length:F3}s  legacy={clip.legacy}  humanMotion={clip.humanMotion}");
                    EditorCurveBinding[] bindings = AnimationUtility.GetCurveBindings(clip);
                    Line($"    bindings: {bindings.Length}");
                    foreach (EditorCurveBinding b in bindings)
                    {
                        AnimationCurve curve = AnimationUtility.GetEditorCurve(clip, b);
                        string range = curve != null && curve.length > 0
                            ? $"keys={curve.length} t=[{curve.keys[0].time:F2}..{curve.keys[curve.length - 1].time:F2}] v0={curve.keys[0].value:F3}"
                            : "empty";
                        Line($"      path='{b.path}' type={b.type?.Name} prop='{b.propertyName}' {range}");
                    }

                    EditorCurveBinding[] objBindings = AnimationUtility.GetObjectReferenceCurveBindings(clip);
                    if (objBindings.Length > 0)
                    {
                        Line($"    object-reference bindings: {objBindings.Length}");
                        foreach (EditorCurveBinding b in objBindings)
                        {
                            Line($"      path='{b.path}' prop='{b.propertyName}'");
                        }
                    }
                }
            }
            catch (Exception e)
            {
                Line("ERROR: " + e);
            }
            finally
            {
                Flush();
            }
        }

        /// <summary>Dump the prefab hierarchy of a stage bundle.</summary>
        public static void DumpStage()
        {
            _log = new StringBuilder();
            try
            {
                PjskBundleLoader loader = MakeLoader();
                AssetBundle ab = loader.LoadWithDependencies("live_pv/model/stage/0001");
                foreach (string n in ab.GetAllAssetNames())
                {
                    Line("asset: " + n);
                }

                foreach (GameObject prefab in ab.LoadAllAssets<GameObject>())
                {
                    Line($"\nprefab {prefab.name}");
                    DumpTransform(prefab.transform, 0);
                }

                Line($"\nShaders in store-loaded bundles:");
                foreach (Shader s in Resources.FindObjectsOfTypeAll<Shader>())
                {
                    Line("  " + s.name);
                }
            }
            catch (Exception e)
            {
                Line("ERROR: " + e);
            }
            finally
            {
                Flush();
            }
        }

        /// <summary>Dump the track/clip structure of a live PV timeline asset.</summary>
        public static void DumpTimelineAsset()
        {
            _log = new StringBuilder();
            string kind = Environment.GetEnvironmentVariable("PROSEK_KIND") ?? "camera";
            string idText = Environment.GetEnvironmentVariable("PROSEK_MUSIC") ?? "0001";
            string bundle = $"live_pv/timeline/{idText}/{kind}";

            try
            {
                PjskBundleLoader loader = MakeLoader();
                AssetBundle ab = loader.LoadWithDependencies(bundle);

                PlayableAsset asset = ab.LoadAllAssets<PlayableAsset>()
                    .FirstOrDefault(a => a != null && !(a is AnimationClip));
                if (asset == null)
                {
                    Line("no PlayableAsset in bundle");
                    return;
                }

                Line($"playable asset: {asset.name} ({asset.GetType().FullName})");
                var timeline = asset as UnityEngine.Timeline.TimelineAsset;
                if (timeline != null)
                {
                    Line($"duration={timeline.duration:F3} frameRate={timeline.editorSettings.frameRate} " +
                         $"outputTracks={timeline.outputTrackCount}");
                }

                foreach (PlayableBinding binding in asset.outputs)
                {
                    object src = binding.sourceObject;
                    string srcType = src?.GetType().Name ?? "null";
                    Line($"\nbinding stream='{binding.streamName}' target={binding.outputTargetType?.Name} source={srcType}");
                    if (src == null)
                    {
                        continue;
                    }

                    var track = src as UnityEngine.Timeline.TrackAsset;
                    if (track != null)
                    {
                        Line($"  track name='{track.name}' type={track.GetType().Name} " +
                             $"muted={track.muted}");
                        foreach (UnityEngine.Timeline.TimelineClip c in track.GetClips())
                        {
                            Line($"    clip '{c.displayName}' start={c.start:F2} dur={c.duration:F2} " +
                                 $"asset={c.asset?.GetType().Name}:{c.asset?.name}");
                            if (c.asset is AnimationPlayableAsset apa && apa.clip != null)
                            {
                                Line($"      animClip={apa.clip.name} len={apa.clip.length:F3} " +
                                     $"loop={apa.loop} rot={apa.rotation} removeStart={apa.removeStartOffset:F2}");
                            }
                        }
                    }
                }
            }
            catch (Exception e)
            {
                Line("ERROR: " + e);
            }
            finally
            {
                Flush();
            }
        }

        /// <summary>Probe Animator.StringToHash against the clip's binding path hashes.</summary>
        public static void ProbePathHashes()
        {
            _log = new StringBuilder();
            try
            {
                var candidates = new[]
                {
                    "", "main_camera", "camera", "Main Camera", "main_camera_0001",
                    "camera_root", "CameraRoot", "root", "Root", "main", "camera_adjustment",
                    "camera_adjustment_0001", "look_target", "LookTarget", "target", "Target",
                    "camera_parent", "CameraParent", "rig", "Rig", "stage", "Stage",
                    "post_effect", "PostEffect", "depth_of_field", "flare", "lut",
                };
                foreach (string c in candidates)
                {
                    Line($"hash('{c}') = {Animator.StringToHash(c)}");
                }
            }
            catch (Exception e)
            {
                Line("ERROR: " + e);
            }
            finally
            {
                Flush();
            }
        }

        /// <summary>
        /// Load a camera clip, play it on a minimal rig that contains the `mainCam`
        /// node discovered in the metadata, and print the sampled transform. This
        /// is the experiment that tells us whether the clip binds and what the
        /// camera path looks like.
        /// </summary>
        public static void TestCameraClip()
        {
            _log = new StringBuilder();
            string idText = Environment.GetEnvironmentVariable("PROSEK_MUSIC") ?? "0001";
            try
            {
                PjskBundleLoader loader = MakeLoader();
                AssetBundle ab = loader.LoadWithDependencies($"live_pv/timeline/{idText}/camera");
                AnimationClip clip = ab.LoadAllAssets<AnimationClip>()
                    .FirstOrDefault(c => c.name == $"main_camera_{idText}");
                if (clip == null)
                {
                    Line("clip not found");
                    return;
                }
                Line($"clip={clip.name} length={clip.length:F3} frameRate={clip.frameRate}");

                var root = new GameObject("RigRoot");
                var animator = root.AddComponent<Animator>();
                animator.applyRootMotion = false;
                animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;

                var names = new[] { "mainCam", "mainCamParent", "Camera", "MainCamera", "root", "Root" };
                var nodes = new System.Collections.Generic.Dictionary<string, Transform>();
                foreach (string n in names)
                {
                    var go = new GameObject(n);
                    go.transform.SetParent(root.transform, false);
                    nodes[n] = go.transform;
                }
                // a second level, in case the second binding is a child
                foreach (string n in names)
                {
                    var go = new GameObject(n);
                    go.transform.SetParent(nodes["mainCam"], false);
                    nodes["mainCam/" + n] = go.transform;
                }

                PlayableGraph graph = PlayableGraph.Create("test");
                graph.SetTimeUpdateMode(DirectorUpdateMode.Manual);
                AnimationClipPlayable playable = AnimationClipPlayable.Create(graph, clip);
                AnimationPlayableOutput output = AnimationPlayableOutput.Create(graph, "rig", animator);
                output.SetSourcePlayable(playable);
                graph.Play();

                foreach (float t in new[] { 0f, 6f, 10f, 30f, 60f, 90f, 120f })
                {
                    playable.SetTime(t);
                    graph.Evaluate(0f);
                    var parts = new System.Collections.Generic.List<string>();
                    foreach (var kv in nodes)
                    {
                        Transform tr = kv.Value;
                        if (tr.localPosition != Vector3.zero || tr.localRotation != Quaternion.identity)
                        {
                            parts.Add($"{kv.Key} p={tr.localPosition} e={tr.localEulerAngles}");
                        }
                    }
                    Line($"t={t,6:F1}  moved: {(parts.Count == 0 ? "(none)" : string.Join(" | ", parts))}");
                }

                Line("\nAnimator state: isInitialized=" + animator.isInitialized);
                graph.Destroy();
            }
            catch (Exception e)
            {
                Line("ERROR: " + e);
            }
            finally
            {
                Flush();
            }
        }

        /// <summary>
        /// Render the stage through the real camera timeline and write PNGs, so the
        /// result can be checked without opening the editor.
        /// </summary>
        public static void RenderPreview()
        {
            _log = new StringBuilder();
            string idText = Environment.GetEnvironmentVariable("PROSEK_MUSIC") ?? "0001";
            string outDir = Path.GetFullPath(Path.Combine(Directory.GetCurrentDirectory(), "..", "..", "cache", "preview"));
            try
            {
                Directory.CreateDirectory(outDir);
                PjskBundleLoader loader = MakeLoader();

                UnityEngine.SceneManagement.Scene scene =
                    UnityEditor.SceneManagement.EditorSceneManager.NewScene(
                        UnityEditor.SceneManagement.NewSceneSetup.EmptyScene,
                        UnityEditor.SceneManagement.NewSceneMode.Single);

                // --- stage ---
                AssetBundle stageBundle = loader.LoadWithDependencies("live_pv/model/stage/0001");
                GameObject stagePrefab = stageBundle.LoadAllAssets<GameObject>()
                    .FirstOrDefault(g => g.name == "stage");
                Line($"stage prefab: {stagePrefab?.name}");
                GameObject stage = UnityEngine.Object.Instantiate(stagePrefab);
                stage.name = "Stage";

                var shaderNames = new System.Collections.Generic.HashSet<string>();
                foreach (Renderer r in stage.GetComponentsInChildren<Renderer>(true))
                {
                    foreach (Material m in r.sharedMaterials)
                    {
                        if (m != null && m.shader != null)
                        {
                            shaderNames.Add($"{m.shader.name}({m.shader.isSupported})");
                        }
                    }
                }
                Line("stage shaders: " + string.Join(", ", shaderNames.OrderBy(s => s)));
                int remapped = ProSek.Viewer.PjskMaterialRemap.Apply(stage);
                Line($"remapped {remapped} material(s) to substitute shaders");
                ProSek.Viewer.PjskMaterialRemap.Ambient =
                    float.Parse(Environment.GetEnvironmentVariable("PROSEK_AMBIENT") ?? "1.0",
                        System.Globalization.CultureInfo.InvariantCulture);

                // --- light ---
                var lightGo = new GameObject("KeyLight");
                var light = lightGo.AddComponent<Light>();
                light.type = LightType.Directional;
                light.intensity = 1.2f;
                lightGo.transform.rotation = Quaternion.Euler(45f, -30f, 0f);
                RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Flat;
                RenderSettings.ambientLight = new Color(0.3f, 0.32f, 0.38f);

                // --- camera rig ---
                var rig = new GameObject("RigRoot");
                var animator = rig.AddComponent<Animator>();
                animator.applyRootMotion = false;
                animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
                var mainCam = new GameObject("mainCam");
                mainCam.transform.SetParent(rig.transform, false);

                var camGo = new GameObject("Camera");
                camGo.transform.SetParent(mainCam.transform, false);
                var cam = camGo.AddComponent<Camera>();
                cam.fieldOfView = 60f;
                cam.nearClipPlane = 0.05f;
                cam.farClipPlane = 1000f;
                cam.clearFlags = CameraClearFlags.SolidColor;
                cam.backgroundColor = new Color(0.04f, 0.05f, 0.08f);

                // --- dancers ---
                string chars = Environment.GetEnvironmentVariable("PROSEK_CHARS") ?? "21";
                var characterIds = chars.Split(',')
                    .Select(s => int.TryParse(s.Trim(), out int v) ? v : 0)
                    .Where(v => v > 0).ToList();
                var dancerHost = new GameObject("Dancers");
                var dancers = dancerHost.AddComponent<ProSek.Viewer.CharacterPlayer>();
                dancers.Initialize(loader);
                int loadedDancers = dancers.LoadDancers(int.Parse(idText), characterIds);
                Line($"dancers loaded: {loadedDancers} of {characterIds.Count} (motion {dancers.MotionDuration:F2}s)");

                // --- clip ---
                AssetBundle camBundle = loader.LoadWithDependencies($"live_pv/timeline/{idText}/camera");
                AnimationClip clip = camBundle.LoadAllAssets<AnimationClip>()
                    .FirstOrDefault(c => c.name == $"main_camera_{idText}");

                PlayableGraph graph = PlayableGraph.Create("preview");
                graph.SetTimeUpdateMode(DirectorUpdateMode.Manual);
                AnimationClipPlayable playable = AnimationClipPlayable.Create(graph, clip);
                AnimationPlayableOutput output = AnimationPlayableOutput.Create(graph, "rig", animator);
                output.SetSourcePlayable(playable);
                graph.Play();

                var rt = new RenderTexture(1280, 720, 24, RenderTextureFormat.ARGB32);
                rt.Create();
                cam.targetTexture = rt;
                var tex = new Texture2D(1280, 720, TextureFormat.RGB24, false);

                foreach (float t in new[] { 0f, 6f, 20f, 45f, 75f, 105f })
                {
                    playable.SetTime(t);
                    graph.Evaluate(0f);
                    dancers.Sample(t);
                    cam.Render();
                    RenderTexture.active = rt;
                    tex.ReadPixels(new Rect(0, 0, 1280, 720), 0, 0);
                    tex.Apply();
                    RenderTexture.active = null;

                    string file = Path.Combine(outDir, $"cam_{idText}_{t:000}.png");
                    File.WriteAllBytes(file, tex.EncodeToPNG());
                    Line($"wrote {file}  cam pos={cam.transform.position} rot={cam.transform.eulerAngles}");
                }

                // Close-up pass: park a separate camera in front of the dancer so the
                // model can be judged independently of wherever the MV camera looks.
                if (Environment.GetEnvironmentVariable("PROSEK_CLOSEUP") == "1")
                {
                    var closeGo = new GameObject("CloseupCamera");
                    var closeCam = closeGo.AddComponent<Camera>();
                    closeCam.CopyFrom(cam);
                    closeCam.targetTexture = rt;
                    closeCam.fieldOfView = 35f;

                    foreach (float t in new[] { 0f, 20f, 45f, 75f })
                    {
                        playable.SetTime(t);
                        graph.Evaluate(0f);
                        dancers.Sample(t);
                        closeGo.transform.position = new Vector3(0f, 1.15f, 3.2f);
                        closeGo.transform.LookAt(new Vector3(0f, 1.0f, 0f));
                        closeCam.Render();

                        RenderTexture.active = rt;
                        tex.ReadPixels(new Rect(0, 0, 1280, 720), 0, 0);
                        tex.Apply();
                        RenderTexture.active = null;

                        string closeFile = Path.Combine(outDir, $"close_{idText}_{t:000}.png");
                        File.WriteAllBytes(closeFile, tex.EncodeToPNG());
                        Line($"wrote {closeFile}");
                    }
                }

                graph.Destroy();
            }
            catch (Exception e)
            {
                Line("ERROR: " + e);
            }
            finally
            {
                Flush();
            }
        }

        /// <summary>Create the viewer scene and register it for the build.</summary>
        public static void BuildScene()
        {
            _log = new StringBuilder();
            try
            {
                const string scenePath = "Assets/Scenes/Main.unity";
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(scenePath)));

                UnityEngine.SceneManagement.Scene scene =
                    UnityEditor.SceneManagement.EditorSceneManager.NewScene(
                        UnityEditor.SceneManagement.NewSceneSetup.EmptyScene,
                        UnityEditor.SceneManagement.NewSceneMode.Single);

                var go = new GameObject("ProSek");
                go.AddComponent<ProSek.Viewer.ViewerBootstrap>();
                UnityEditor.SceneManagement.EditorSceneManager.SaveScene(scene, scenePath);

                EditorBuildSettings.scenes = new[] { new EditorBuildSettingsScene(scenePath, true) };
                Line("scene written: " + scenePath);
                Line("build scenes: " + string.Join(", ", EditorBuildSettings.scenes.Select(s => s.path)));
            }
            catch (Exception e)
            {
                Line("ERROR: " + e);
            }
            finally
            {
                Flush();
            }
        }

        /// <summary>Build the standalone viewer player.</summary>
        public static void BuildPlayer()
        {
            _log = new StringBuilder();
            try
            {
                PlayerSettings.companyName = "ProSek";
                PlayerSettings.productName = "ProSekViewer";
                PlayerSettings.colorSpace = ColorSpace.Gamma;
                PlayerSettings.fullScreenMode = FullScreenMode.Windowed;
                PlayerSettings.defaultScreenWidth = 1600;
                PlayerSettings.defaultScreenHeight = 900;
                PlayerSettings.resizableWindow = true;
                PlayerSettings.runInBackground = true;
                PinShaders();
                PlayerSettings.SetScriptingBackend(NullTargetGroup(), ScriptingImplementation.Mono2x);
                PlayerSettings.stripEngineCode = false;
                PlayerSettings.SetManagedStrippingLevel(BuildTargetGroup.Standalone, ManagedStrippingLevel.Disabled);
                PinShaders();

                string outDir = Path.GetFullPath(Path.Combine(Directory.GetCurrentDirectory(), "..", "Build"));
                Directory.CreateDirectory(outDir);
                var options = new BuildPlayerOptions
                {
                    scenes = EditorBuildSettings.scenes.Where(s => s.enabled).Select(s => s.path).ToArray(),
                    locationPathName = Path.Combine(outDir, "ProSekViewer.exe"),
                    target = BuildTarget.StandaloneWindows64,
                    options = BuildOptions.None,
                };
                Line("scenes: " + string.Join(", ", options.scenes));

                UnityEditor.Build.Reporting.BuildReport report = BuildPipeline.BuildPlayer(options);
                Line($"result: {report.summary.result}  size={report.summary.totalSize}  " +
                     $"errors={report.summary.totalErrors}  time={report.summary.totalTime}");
                foreach (var step in report.steps)
                {
                    foreach (var msg in step.messages.Where(m => m.type == LogType.Error || m.type == LogType.Exception))
                    {
                        Line($"  [{step.name}] {msg.content}");
                    }
                }
            }
            catch (Exception e)
            {
                Line("ERROR: " + e);
            }
            finally
            {
                Flush();
            }
        }

        private static BuildTargetGroup NullTargetGroup() => BuildTargetGroup.Standalone;

        /// <summary>
        /// Shaders the viewer looks up by name at runtime. A player build strips any
        /// shader that no scene or material references, and <see cref="Shader.Find"/>
        /// then returns null on the device, so they are pinned into the build here.
        /// </summary>
        private static readonly string[] PinnedShaders =
        {
            "Assets/Shaders/ProSekStage.shader",
            "Assets/Shaders/ProSekStageTransparent.shader",
            "Assets/Shaders/ProSekStageAdd.shader",
            "Assets/Shaders/ProSekCharacterToon.shader",
            "Assets/Shaders/ProSekPostProcess.shader",
            "Assets/Shaders/ProSekMeshFlarePara.shader",
            "Assets/Shaders/ProSekCameraProp.shader",
            "Assets/Shaders/ProSekLive2D.shader",
            "Assets/Shaders/ProSekMonitor.shader",
            "Assets/Shaders/ProSekStageFX.shader",
            "Assets/Shaders/ProSekCharacterShadow.shader",
        };

        /// <summary>
        /// Add the substitute shaders (and Standard, which the remap falls back to)
        /// to the always-included list so the device build can find them.
        /// </summary>
        private static void PinShaders()
        {
            var settings = AssetDatabase.LoadAssetAtPath<UnityEngine.Object>(
                "ProjectSettings/GraphicsSettings.asset");
            if (settings == null)
            {
                Line("ERROR: could not open GraphicsSettings.asset");
                return;
            }

            var serialized = new SerializedObject(settings);
            SerializedProperty list = serialized.FindProperty("m_AlwaysIncludedShaders");
            if (list == null)
            {
                Line("ERROR: GraphicsSettings has no m_AlwaysIncludedShaders");
                return;
            }

            var wanted = new List<Shader>();
            foreach (string path in PinnedShaders)
            {
                Shader shader = AssetDatabase.LoadAssetAtPath<Shader>(path);
                if (shader == null)
                {
                    Line("pin: shader missing at " + path);
                    continue;
                }
                wanted.Add(shader);
            }
            // Standard is deliberately not pinned: it carries tens of thousands of
            // keyword variants and would add half an hour to every Android build,
            // while the viewer never needs it once the substitutes are present.

            int added = 0;
            foreach (Shader shader in wanted)
            {
                bool present = false;
                for (int i = 0; i < list.arraySize; i++)
                {
                    if (list.GetArrayElementAtIndex(i).objectReferenceValue == shader)
                    {
                        present = true;
                        break;
                    }
                }
                if (present)
                {
                    continue;
                }
                list.InsertArrayElementAtIndex(list.arraySize);
                list.GetArrayElementAtIndex(list.arraySize - 1).objectReferenceValue = shader;
                added++;
            }

            serialized.ApplyModifiedProperties();
            AssetDatabase.SaveAssets();
            Line($"pinned {added} shader(s) for the build (list now {list.arraySize})");
        }

        /// <summary>
        /// Build the viewer as an Android APK. Android is the only platform whose
        /// player can load the game's own bundles: they are built for Android, and
        /// a Windows player rejects every one of them.
        /// </summary>
        public static void BuildAndroid()
        {
            _log = new StringBuilder();
            try
            {
                PlayerSettings.companyName = "ProSek";
                PlayerSettings.productName = "ProSekViewer";
                PlayerSettings.colorSpace = ColorSpace.Gamma;
                PlayerSettings.SetScriptingBackend(BuildTargetGroup.Android, ScriptingImplementation.IL2CPP);
                // The emulator is x86_64 but the game ships arm64, so build both:
                // x86_64 runs natively there and arm64 covers real devices.
                string arch = (Environment.GetEnvironmentVariable("PROSEK_ARCH") ?? "both").ToLowerInvariant();
                PlayerSettings.Android.targetArchitectures =
                    arch == "arm64" ? AndroidArchitecture.ARM64
                    : arch == "x86_64" ? AndroidArchitecture.X86_64
                    : AndroidArchitecture.ARM64 | AndroidArchitecture.X86_64;
                Line("architectures: " + PlayerSettings.Android.targetArchitectures);

                // The game's bundles reference engine classes that nothing in this
                // project mentions - Avatar for the dance clips, ParticleSystem for
                // the effect timelines - and engine-code stripping deletes them, so
                // loading a bundle then fails with "could not produce class with ID
                // 90". Keeping the engine intact is what lets runtime bundles work.
                PlayerSettings.stripEngineCode = false;
                PlayerSettings.SetManagedStrippingLevel(BuildTargetGroup.Standalone, ManagedStrippingLevel.Disabled);
                Line("stripEngineCode: " + PlayerSettings.stripEngineCode);

                PinShaders();
                PlayerSettings.Android.minSdkVersion = AndroidSdkVersions.AndroidApiLevel26;
                PlayerSettings.Android.forceInternetPermission = false;
                PlayerSettings.Android.forceSDCardPermission = true;
                PlayerSettings.SetApiCompatibilityLevel(BuildTargetGroup.Android, ApiCompatibilityLevel.NET_Standard_2_0);
                PlayerSettings.defaultScreenWidth = 1600;
                PlayerSettings.defaultScreenHeight = 900;
                PlayerSettings.fullScreenMode = FullScreenMode.FullScreenWindow;
                PlayerSettings.runInBackground = true;

                if (EditorUserBuildSettings.activeBuildTarget != BuildTarget.Android)
                {
                    Line("switching build target to Android (this reimports assets)");
                    bool switched = EditorUserBuildSettings.SwitchActiveBuildTarget(
                        BuildTargetGroup.Android, BuildTarget.Android);
                    Line("switch result: " + switched);
                    if (!switched)
                    {
                        Line("ERROR: could not switch to Android");
                        return;
                    }
                }

                string outDir = Path.GetFullPath(Path.Combine(Directory.GetCurrentDirectory(), "..", "Build"));
                Directory.CreateDirectory(outDir);
                var options = new BuildPlayerOptions
                {
                    scenes = EditorBuildSettings.scenes.Where(s => s.enabled).Select(s => s.path).ToArray(),
                    locationPathName = Path.Combine(outDir, "ProSekViewer.apk"),
                    target = BuildTarget.Android,
                    options = BuildOptions.None,
                };
                Line("scenes: " + string.Join(", ", options.scenes));

                UnityEditor.Build.Reporting.BuildReport report = BuildPipeline.BuildPlayer(options);
                Line($"result: {report.summary.result}  size={report.summary.totalSize}  " +
                     $"errors={report.summary.totalErrors}  time={report.summary.totalTime}");
                foreach (var step in report.steps)
                {
                    foreach (var msg in step.messages.Where(m => m.type == LogType.Error || m.type == LogType.Exception))
                    {
                        Line($"  [{step.name}] {msg.content}");
                    }
                }
            }
            catch (Exception e)
            {
                Line("ERROR: " + e);
            }
            finally
            {
                Flush();
            }
        }

        // Mono resolves CP932 by name. With managed stripping disabled the Windows
        // player skips the linker, so link.xml cannot add these runtime dependencies.
        [UnityEditor.Callbacks.PostProcessBuild]
        static void IncludeMmdCodePages(BuildTarget target, string playerPath)
        {
            if ((target != BuildTarget.StandaloneWindows64 && target != BuildTarget.StandaloneWindows) ||
                PlayerSettings.GetScriptingBackend(UnityEditor.Build.NamedBuildTarget.Standalone) != ScriptingImplementation.Mono2x)
                return;

            string managed = Path.Combine(Path.GetDirectoryName(playerPath),
                Path.GetFileNameWithoutExtension(playerPath) + "_Data", "Managed");
            string profile = Path.Combine(EditorApplication.applicationContentsPath,
                "MonoBleedingEdge", "lib", "mono", "unityjit-win32");
            foreach (string name in new[] { "I18N.dll", "I18N.CJK.dll" })
            {
                string source = Path.Combine(profile, name);
                if (!File.Exists(source))
                    throw new UnityEditor.Build.BuildFailedException("Missing Unity Mono CP932 dependency: " + source);
                File.Copy(source, Path.Combine(managed, name), true);
            }
            Debug.Log("[ProSek MMD] Included Mono CP932 assemblies for PMD and VMD");
        }

        /// <summary>
        /// Build the same viewer as a Windows standalone. The bundles are the
        /// Android ones and the substitute shaders compile for D3D11 as well as
        /// GLES, so only the player settings and the output path differ.
        /// </summary>
        public static void BuildWindows()
        {
            _log = new StringBuilder();
            try
            {
                PlayerSettings.companyName = "ProSek";
                PlayerSettings.productName = "ProSekViewer";
                PlayerSettings.colorSpace = ColorSpace.Gamma;
                // Same reason as Android: the bundles reference engine classes
                // nothing here mentions, and stripping removes them.
                PlayerSettings.stripEngineCode = false;
                PlayerSettings.SetManagedStrippingLevel(BuildTargetGroup.Standalone, ManagedStrippingLevel.Disabled);
                Line("stripEngineCode: " + PlayerSettings.stripEngineCode);

                PinShaders();
                PlayerSettings.SetApiCompatibilityLevel(
                    BuildTargetGroup.Standalone, ApiCompatibilityLevel.NET_Standard_2_0);
                PlayerSettings.defaultScreenWidth = 1600;
                PlayerSettings.defaultScreenHeight = 900;
                PlayerSettings.fullScreenMode = FullScreenMode.Windowed;
                PlayerSettings.runInBackground = true;

                if (EditorUserBuildSettings.activeBuildTarget != BuildTarget.StandaloneWindows64)
                {
                    Line("switching build target to Windows (this reimports assets)");
                    bool switched = EditorUserBuildSettings.SwitchActiveBuildTarget(
                        BuildTargetGroup.Standalone, BuildTarget.StandaloneWindows64);
                    Line("switch result: " + switched);
                    if (!switched)
                    {
                        Line("ERROR: could not switch to Windows");
                        return;
                    }
                }

                string outDir = Path.GetFullPath(Path.Combine(Directory.GetCurrentDirectory(), "..", "Build", "Windows"));
                Directory.CreateDirectory(outDir);
                var options = new BuildPlayerOptions
                {
                    scenes = EditorBuildSettings.scenes.Where(s => s.enabled).Select(s => s.path).ToArray(),
                    locationPathName = Path.Combine(outDir, "ProSekViewer.exe"),
                    target = BuildTarget.StandaloneWindows64,
                    options = Environment.GetCommandLineArgs().Contains("-prosekDev")
                        ? BuildOptions.Development : BuildOptions.None,
                };
                Line($"options: {options.options}  scenes: " + string.Join(", ", options.scenes));

                UnityEditor.Build.Reporting.BuildReport report = BuildPipeline.BuildPlayer(options);
                Line($"result: {report.summary.result}  size={report.summary.totalSize}  " +
                     $"errors={report.summary.totalErrors}  time={report.summary.totalTime}");
                foreach (var step in report.steps)
                {
                    foreach (var msg in step.messages.Where(m => m.type == LogType.Error || m.type == LogType.Exception))
                    {
                        Line($"  [{step.name}] {msg.content}");
                    }
                }
            }
            catch (Exception e)
            {
                Line("ERROR: " + e);
            }
            finally
            {
                Flush();
            }
        }

        /// <summary>
        /// Print every stage material's textures and colours, so the substitute
        /// shader can be tuned against what the assets actually contain.
        /// </summary>
        public static void DumpStageMaterials()
        {
            _log = new StringBuilder();
            string idText = Environment.GetEnvironmentVariable("PROSEK_STAGE") ?? "0001";
            try
            {
                PjskBundleLoader loader = MakeLoader();
                AssetBundle bundle = loader.LoadWithDependencies($"live_pv/model/stage/{idText}");
                GameObject prefab = bundle.LoadAllAssets<GameObject>().FirstOrDefault(g => g.name == "stage");
                GameObject stage = UnityEngine.Object.Instantiate(prefab);

                foreach (Material m in stage.GetComponentsInChildren<Renderer>(true)
                             .SelectMany(r => r.sharedMaterials).Where(m => m != null).Distinct())
                {
                    string Tex(string prop)
                    {
                        try
                        {
                            var t = m.GetTexture(prop);
                            return t == null ? "null" : $"{t.name}[{t.width}x{t.height} {((Texture2D)t).format}]";
                        }
                        catch (Exception e) { return "err:" + e.GetType().Name; }
                    }
                    string Col(string prop)
                    {
                        try { return m.GetColor(prop).ToString(); }
                        catch (Exception) { return "err"; }
                    }
                    float Flt(string prop)
                    {
                        try { return m.GetFloat(prop); }
                        catch (Exception) { return -999f; }
                    }

                    Line($"{m.name}  [{m.shader.name}]");
                    Line($"    main={Tex("_MainTex")}  light={Tex("_LightMapTex")}  emisTex={Tex("_EmissionTex")}  bump={Tex("_BumpMap")}");
                    Line($"    color={Col("_Color")}  emission={Col("_EmissionColor")}  intensity={Flt("_Intensity"):F3}  metallic={Flt("_Metallic"):F3}  gloss={Flt("_Glossiness"):F3}");

                    // GetColor/GetFloat fail on these shaders, but CopyPropertiesFromMaterial
                    // reads the material's own property sheet, so check whether it survives.
                    var probe = new Material(Shader.Find("ProSek/Stage"));
                    probe.CopyPropertiesFromMaterial(m);
                    Line($"    copied: color={probe.GetColor("_Color")} emission={probe.GetColor("_EmissionColor")} " +
                         $"intensity={probe.GetFloat("_Intensity"):F3} main={(probe.mainTexture != null ? probe.mainTexture.name : "null")} " +
                         $"light={(probe.GetTexture("_LightMapTex") != null ? probe.GetTexture("_LightMapTex").name : "null")}");
                }
            }
            catch (Exception e)
            {
                Line("ERROR: " + e);
            }
            finally
            {
                Flush();
            }
        }

        /// <summary>
        /// Save every texture in a stage bundle as PNG. The bundles store ASTC,
        /// which offline decoders handle poorly, so the GPU path is used: blit to a
        /// render texture and read it back.
        /// </summary>
        public static void DumpStageTextures()
        {
            _log = new StringBuilder();
            string idText = Environment.GetEnvironmentVariable("PROSEK_STAGE") ?? "0001";
            string outDir = Path.GetFullPath(Path.Combine(Directory.GetCurrentDirectory(), "..", "..", "cache", "tex"));
            try
            {
                Directory.CreateDirectory(outDir);
                PjskBundleLoader loader = MakeLoader();
                string bundleName = Environment.GetEnvironmentVariable("PROSEK_BUNDLE");
                AssetBundle bundle = loader.LoadWithDependencies(
                    string.IsNullOrEmpty(bundleName) ? $"live_pv/model/stage/{idText}" : bundleName);

                foreach (Texture2D texture in bundle.LoadAllAssets<Texture2D>())
                {
                    var rt = new RenderTexture(texture.width, texture.height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
                    rt.Create();
                    Graphics.Blit(texture, rt);

                    RenderTexture previous = RenderTexture.active;
                    RenderTexture.active = rt;
                    var readable = new Texture2D(texture.width, texture.height, TextureFormat.RGBA32, false);
                    readable.ReadPixels(new Rect(0, 0, texture.width, texture.height), 0, 0);
                    readable.Apply();
                    RenderTexture.active = previous;

                    string file = Path.Combine(outDir, texture.name + ".png");
                    File.WriteAllBytes(file, readable.EncodeToPNG());

                    // Report the average colour, which says at a glance whether the
                    // texture carries hue or is a grey mask.
                    Color32[] pixels = readable.GetPixels32();
                    long r = 0, g = 0, b = 0;
                    foreach (Color32 p in pixels) { r += p.r; g += p.g; b += p.b; }
                    int n = Math.Max(1, pixels.Length);
                    Line($"{texture.name,-28} {texture.width,4}x{texture.height,-4} {texture.format,-18} " +
                         $"mean=({r / n,3},{g / n,3},{b / n,3})");

                    UnityEngine.Object.DestroyImmediate(readable);
                    rt.Release();
                    UnityEngine.Object.DestroyImmediate(rt);
                }
                Line("textures written to " + outDir);
            }
            catch (Exception e)
            {
                Line("ERROR: " + e);
            }
            finally
            {
                Flush();
            }
        }

        /// <summary>
        /// Dump every material in an arbitrary bundle, addressed by its logical
        /// name, so unfamiliar shader families can be inspected without new code.
        /// </summary>
        public static void DumpBundleMaterials()
        {
            _log = new StringBuilder();
            string bundleName = Environment.GetEnvironmentVariable("PROSEK_BUNDLE");
            try
            {
                if (string.IsNullOrEmpty(bundleName))
                {
                    Line("set PROSEK_BUNDLE to a bundle name");
                    return;
                }
                PjskBundleLoader loader = MakeLoader();
                AssetBundle bundle = loader.LoadWithDependencies(bundleName);

                foreach (Material m in bundle.LoadAllAssets<Material>())
                {
                    string Tex(string prop)
                    {
                        try
                        {
                            var t = m.GetTexture(prop);
                            return t == null ? "-" : $"{t.name}[{t.width}x{t.height} {((Texture2D)t).format}]";
                        }
                        catch (Exception) { return "err"; }
                    }

                    Line($"{m.name}  [{m.shader.name}]");
                    Line($"    _MainTex={Tex("_MainTex")}  _BaseMap={Tex("_BaseMap")}  _LightMapTex={Tex("_LightMapTex")}");
                    Line($"    _FaceMap={Tex("_FaceMap")}  _BodyMap={Tex("_BodyMap")}  _MaskTex={Tex("_MaskTex")}  _ColorTex={Tex("_ColorTex")}");
                    Line($"    _NormalMap={Tex("_NormalMap")}  _BumpMap={Tex("_BumpMap")}  _ShadeTex={Tex("_ShadeTex")}  _OutlineTex={Tex("_OutlineTex")}");

                    // Enumerate what the material actually stores, which reveals the
                    // real property names when the shader has no property table.
                    var names = new List<string>();
                    foreach (string candidate in new[]
                             {
                                 "_Color", "_EmissionColor", "_BaseColor", "_ShadowColor", "_OutlineColor",
                                 "_Intensity", "_Cutoff", "_Metallic", "_Glossiness", "_Smoothness",
                                 "_OutlineWidth", "_Shade", "_RimColor",
                             })
                    {
                        try
                        {
                            Color c = m.GetColor(candidate);
                            if (c != default) { names.Add($"{candidate}={c}"); }
                        }
                        catch (Exception) { }
                    }
                    if (names.Count > 0)
                    {
                        Line("    colors: " + string.Join("  ", names));
                    }
                }

                // Which renderer wears which material: a bundle can hold one material
                // while several meshes (face, hair, body) reference it or reference
                // assets that live in a dependency bundle.
                foreach (GameObject prefab in bundle.LoadAllAssets<GameObject>())
                {
                    Line($"prefab {prefab.name}");
                    foreach (Renderer r in prefab.GetComponentsInChildren<Renderer>(true))
                    {
                        var matNames = r.sharedMaterials
                            .Select(m => m == null ? "<null>" : $"{m.name}[{m.shader.name}]");
                        string meshName = "-";
                        int subMeshes = 0;
                        if (r is SkinnedMeshRenderer smr && smr.sharedMesh != null)
                        {
                            meshName = smr.sharedMesh.name;
                            subMeshes = smr.sharedMesh.subMeshCount;
                        }
                        else if (r.GetComponent<MeshFilter>() is MeshFilter mf && mf.sharedMesh != null)
                        {
                            meshName = mf.sharedMesh.name;
                            subMeshes = mf.sharedMesh.subMeshCount;
                        }
                        Line($"    {r.name}: mesh={meshName} sub={subMeshes} mats={string.Join(", ", matNames)}");
                    }
                }
            }
            catch (Exception e)
            {
                Line("ERROR: " + e);
            }
            finally
            {
                Flush();
            }
        }

        /// <summary>
        /// Drive the real playback components through a simulated 60 fps run and
        /// render frames along the way. This exercises the same code the app uses
        /// (LivePvPlayer.Tick feeding CharacterPlayer.Sample) rather than a
        /// parallel path, so a pass means the viewer's transport works.
        /// </summary>
        public static void TestPlayback()
        {
            _log = new StringBuilder();
            string idText = Environment.GetEnvironmentVariable("PROSEK_MUSIC") ?? "0001";
            int musicId = int.Parse(idText);
            string outDir = Path.GetFullPath(Path.Combine(Directory.GetCurrentDirectory(), "..", "..", "cache", "preview", "playback"));
            try
            {
                Directory.CreateDirectory(outDir);
                PjskBundleLoader loader = MakeLoader();

                UnityEditor.SceneManagement.EditorSceneManager.NewScene(
                    UnityEditor.SceneManagement.NewSceneSetup.EmptyScene,
                    UnityEditor.SceneManagement.NewSceneMode.Single);

                ProSek.Viewer.PjskMaterialRemap.Ambient =
                    float.Parse(Environment.GetEnvironmentVariable("PROSEK_AMBIENT") ?? "1.0",
                        System.Globalization.CultureInfo.InvariantCulture);

                var host = new GameObject("PlaybackHost");
                var player = host.AddComponent<ProSek.Viewer.LivePvPlayer>();
                player.Initialize(loader);
                if (player.LoadStage(1) == null)
                {
                    Line("stage failed: " + player.LastError);
                    return;
                }
                if (!player.PlayCamera(musicId))
                {
                    Line("camera failed: " + player.LastError);
                    return;
                }

                int bindings = player.DiscoverBindings().Count;
                player.AttachCameraToBinding();
                Line($"camera duration {player.CameraDuration:F2}s, {bindings} binding(s)");

                var dancers = host.AddComponent<ProSek.Viewer.CharacterPlayer>();
                dancers.Initialize(loader);
                int loaded = dancers.LoadDancers(musicId, new[] { 21 });
                player.AddSink(dancers);
                Line($"dancers {loaded}, motion {dancers.MotionDuration:F2}s");

                Camera cam = player.ActiveCamera;
                const int width = 960;
                const int height = 540;
                var rt = new RenderTexture(width, height, 24, RenderTextureFormat.ARGB32);
                cam.targetTexture = rt;
                var tex = new Texture2D(width, height, TextureFormat.RGB24, false);

                Transform head = null;
                if (dancers.Dancers.Count > 0)
                {
                    foreach (Transform t in dancers.Dancers[0].GetComponentsInChildren<Transform>(true))
                    {
                        if (t.name == "Head")
                        {
                            head = t;
                            break;
                        }
                    }
                }

                Transform mainCamNode = player.RigRoot != null ? player.RigRoot.Find("mainCam") : null;
                Line($"mainCam after PlayCamera: {(mainCamNode == null ? "MISSING" : mainCamNode.localPosition.ToString())}");

                foreach (float probe in new[] { 0f, 10f, 20f, 45f, 63f, 90f, 0f })
                {
                    player.Seek(probe);
                    Line($"  seek {probe,6:F1} -> mainCam={mainCamNode?.localPosition}");
                }

                player.AttachCameraToBinding();
                Line($"mainCam after attach: {mainCamNode?.localPosition}  cam parent={cam.transform.parent?.name}");
                player.Seek(0f);
                Line($"mainCam after attach+seek0: {mainCamNode?.localPosition}");

                player.Seek(0f);
                player.Play();
                Line($"after Play(): IsPlaying={player.IsPlaying} t={player.CameraTime:F3}");

                const float step = 1f / 60f;
                int steps = Mathf.CeilToInt(player.CameraDuration / step);
                Vector3 headAtStart = head != null ? head.position : Vector3.zero;
                Vector3 headMid = Vector3.zero;
                int frames = 0;

                for (int i = 1; i <= steps; i++)
                {
                    player.Tick(step);
                    if (i == steps / 2 && head != null)
                    {
                        headMid = head.position;
                    }
                    if (i <= 300 && i % 30 == 0)
                    {
                        Line($"  probe t={player.CameraTime,6:F2} mainCam={mainCamNode?.localPosition} cam={cam.transform.position}");
                    }
                    if (i % 900 == 0)
                    {
                        cam.Render();
                        RenderTexture.active = rt;
                        tex.ReadPixels(new Rect(0, 0, width, height), 0, 0);
                        tex.Apply();
                        RenderTexture.active = null;
                        string file = Path.Combine(outDir, $"play_{musicId:0000}_{player.CameraTime:000}.png");
                        File.WriteAllBytes(file, tex.EncodeToPNG());
                        frames++;
                        Line($"t={player.CameraTime,7:F2}s  cam={cam.transform.position}  head={head?.position}");
                    }
                }

                Line($"final t={player.CameraTime:F2}s playing={player.IsPlaying} frames={frames}");
                if (head != null)
                {
                    float moved = Vector3.Distance(headAtStart, headMid);
                    Line($"head travelled {moved:F3}m between t=0 and mid-song (dance is driving it: {moved > 0.01f})");
                }

                // Loop behaviour: run past the end and confirm it wraps rather than stops.
                player.Seek(player.CameraDuration - 0.1f);
                player.Tick(0.2f);
                Line($"after wrap: t={player.CameraTime:F2}s playing={player.IsPlaying}");

                player.Pause();
                player.Tick(0.5f);
                Line($"after pause: t={player.CameraTime:F2}s playing={player.IsPlaying}");

                cam.targetTexture = null;
                UnityEngine.Object.DestroyImmediate(rt);
            }
            catch (Exception e)
            {
                Line("ERROR: " + e);
            }
            finally
            {
                Flush();
            }
        }

        private static void DumpTransform(Transform t, int depth)
        {
            if (depth > 6)
            {
                return;
            }
            var comps = t.GetComponents<Component>()
                .Where(c => c != null)
                .Select(c => c.GetType().Name);
            Line($"{new string(' ', depth * 2)}{t.name} [{string.Join(",", comps)}]");
            for (int i = 0; i < t.childCount; i++)
            {
                DumpTransform(t.GetChild(i), depth + 1);
            }
        }
    }
}
