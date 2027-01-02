using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using ProSek.Core;
using CharacterInfo = ProSek.Core.CharacterInfo;

namespace ProSek.Viewer
{
    /// <summary>
    /// Main application shell: All 746 Songs (3D MV, 2D MV, Original MV, Audio),
    /// Stages & 3D Areas Browser, 3D Character & Model Viewer with Animation & glTF/FBX Export,
    /// Cards/Texture Inspector, Live2D, Audio Player, and Manifest Asset Browser.
    /// </summary>
    public partial class ViewerBootstrap : MonoBehaviour
    {
        private enum Mode
        {
            Songs,
            Stages,
            Characters,
            Cards,
            Live2D,
            Audio,
            Assets,
        }

        private sealed class StageBrowserItem
        {
            public string Kind;      // "Stage", "Deco", "Area"
            public string Label;
            public string Bundle;
            public int StageId;      // >0 for live_pv/model/stage/{id}
            public bool Cached;
        }

        private static readonly string[] SongFilterLabels = { "All", "3D", "2D", "Orig", "Audio" };
        private static readonly string[] StageFilterLabels = { "All", "Stages", "Decos", "Areas" };

        private PjskMaster _master;
        private PjskStore _store;
        private PjskBundleLoader _loader;
        private LivePvPlayer _player;
        private CharacterPlayer _dancers;
        private readonly ModelCast _cast = new ModelCast();
        private bool _showCast;
        private PjskAudio _audio;
        private CardBrowser _cards;
        private Live2DViewer _live2d;
        private PjskVideoPlayer _video;
        private PjskAssetBrowser _assetBrowser;
        private PjskRecorder _recorder;
        private PreviewCapture _preview;
        private bool _portraitBatch;

        private Mode _mode = Mode.Songs;

        private List<SongInfo> _allSongs = new List<SongInfo>();
        private List<StageBrowserItem> _stageItems = new List<StageBrowserItem>();
        private List<StageInfo> _cachedStages = new List<StageInfo>();
        private List<CardInfo> _cardList = new List<CardInfo>();
        private List<Live2DInfo> _live2dList = new List<Live2DInfo>();
        private readonly HashSet<int> _videos = new HashSet<int>();
        private readonly HashSet<int> _originals = new HashSet<int>();

        private Vector2 _songScroll;
        private Vector2 _stageScroll;
        private Vector2 _characterScroll;
        private Vector2 _cardScroll;
        private Vector2 _live2dScroll;
        private Vector2 _audioScroll;

        private string _filter = string.Empty;
        private int _songFilterMode;
        private string _stageFilter = string.Empty;
        private int _stageFilterMode;
        private string _cardFilter = string.Empty;
        private string _live2dFilter = string.Empty;
        private string _animSongIdInput = "1";
        private string _songNeedle = string.Empty;

        private SongInfo _selected;
        private int _selectedVocalIdx;
        private int _selectedStageOverrideId;
        private Texture2D _selectedJacketTex;
        private int _selectedJacketSongId = -1;

        private StageBrowserItem _selectedStageItem;
        private GameObject _activeStageOrSceneGo;
        private CharacterInfo _selectedCharacter;
        private Live2DInfo _live2dSelected;

        private string _status = "starting";
        private bool _showOnlyCached;
        private bool _showOnlyCachedCards = true;
        private bool _showOnlyCachedLive2D = true;
        private bool _uiHidden;
        private bool _showCreditWhenHidden = true;
        private float _uiHiddenHintUntil;
        private bool _showLightingPanel;
        private bool _showExportPanel;
        private Vector2 _exportScroll;
        private bool _exportIncludeAnim = true;
        private bool _exportShadowOff;
        private string _lastExportSummary = string.Empty;
        private bool _stopVideoRequested;
        private bool _audioOnlyMode;
        private float _fps;
        private Action _deferred;

        private readonly List<SongInfo> _songView = new List<SongInfo>();
        private readonly List<StageBrowserItem> _stageView = new List<StageBrowserItem>();
        private readonly List<CardInfo> _cardView = new List<CardInfo>();
        private readonly List<Live2DInfo> _live2dView = new List<Live2DInfo>();

        private Camera _freeCamera;
        private Light _keyLight;
        private float _yaw = 20f;
        private float _pitch = 10f;
        private float _distance = 18f;
        private Vector3 _pivot = new Vector3(0f, 1.5f, 0f);
        private float _lightYaw = 155f;
        private float _lightPitch = 32f;
        private float _lightIntensity = 1.1f;
        private float _ambientLevel = 1f;
        private Color _bgColor = new Color(0.05f, 0.06f, 0.09f);
        private GUISkin _styledSkin;
        private Texture2D _panelBgTex;
        private Texture2D _btnBgTex;
        private Texture2D _btnHoverTex;
        private Texture2D _fieldBgTex;

        private void RestoreSelection()
        {
            int last = PlayerPrefs.GetInt("ProSek.LastSong", 0);
            if (last <= 0)
            {
                return;
            }
            foreach (SongInfo song in _allSongs)
            {
                if (song.id == last)
                {
                    SelectSong(song);
                    return;
                }
            }
        }

        private void SelectSong(SongInfo song, bool defaultsOnly = false)
        {
            if (_showCast) { _cast.CloseModal(); _showCast = false; }
            if (_selected?.id != song.id) ResetBranches();
            _loader?.RefreshSetup(song);
            _selected = song;
            _cast.SelectSong(song, _cachedStages, out _selectedVocalIdx, out _selectedStageOverrideId, defaultsOnly);
            _mvScroll = Vector2.zero;
            if (!defaultsOnly) LoadSelectedJacket(song);
        }

        private void LoadSelectedJacket(SongInfo song)
        {
            if (song == null || song.id == _selectedJacketSongId)
            {
                return;
            }
            _selectedJacketSongId = song.id;
            _selectedJacketTex = null;
            if (string.IsNullOrEmpty(song.jacketBundle) || _loader == null || !_store.Exists(song.jacketBundle))
            {
                return;
            }
            try
            {
                AssetBundle ab = _loader.LoadWithDependencies(song.jacketBundle);
                Texture2D[] texs = ab.LoadAllAssets<Texture2D>();
                if (texs != null && texs.Length > 0)
                {
                    _selectedJacketTex = texs[0];
                }
            }
            catch (Exception)
            {
                _selectedJacketTex = null;
            }
        }

        private void RememberSelection()
        {
            if (_selected != null)
            {
                PlayerPrefs.SetInt("ProSek.LastSong", _selected.id);
                PlayerPrefs.Save();
            }
        }

        private void BuildStageBrowserItems()
        {
            _stageItems.Clear();
            _cachedStages.Clear();
            if (_master == null)
            {
                return;
            }
            foreach (StageInfo st in _master.Stages)
            {
                if (st == null) continue;
                string bundle = string.IsNullOrEmpty(st.bundle) ? PjskPaths.Stage(st.id) : st.bundle;
                bool cached = _store != null && _store.Exists(bundle);
                st.bundle = bundle;
                st.cached = cached;
                if (cached)
                {
                    _cachedStages.Add(st);
                }
                _stageItems.Add(new StageBrowserItem
                {
                    Kind = "Stage",
                    Label = $"{st.id:0000}  {st.name}",
                    Bundle = bundle,
                    StageId = st.id,
                    Cached = cached,
                });
            }
            foreach (SceneBundleInfo deco in _master.StageDecorations)
            {
                if (deco == null) continue;
                bool cached = _store != null && _store.Exists(deco.bundle);
                _stageItems.Add(new StageBrowserItem
                {
                    Kind = "Deco",
                    Label = deco.name,
                    Bundle = deco.bundle,
                    StageId = 0,
                    Cached = cached,
                });
            }
            foreach (SceneBundleInfo area in _master.Areas)
            {
                if (area == null) continue;
                bool cached = _store != null && _store.Exists(area.bundle);
                _stageItems.Add(new StageBrowserItem
                {
                    Kind = "Area",
                    Label = string.IsNullOrEmpty(area.name) ? area.id : $"{area.id}  {area.name}",
                    Bundle = area.bundle,
                    StageId = 0,
                    Cached = cached,
                });
            }
        }

        public void Awake()
        {
            var args = Environment.GetCommandLineArgs();
            // A single, stationary listener keeps non-spatial audio alive across camera swaps.
            if (!FindObjectOfType<AudioListener>()) gameObject.AddComponent<AudioListener>();
            if (!Application.isEditor && Array.IndexOf(args, "--check-viewer-ui") >= 0)
            {
                StartCoroutine(CheckViewerUi(args));
                return;
            }
            if (Application.isBatchMode && (Array.IndexOf(args, "--check-native-setups") >= 0 || Array.IndexOf(args, "--check-mv") >= 0))
            {
                enabled = false;
                StartCoroutine(CheckLocalMvs(args));
                return;
            }
            int checkArg = Array.IndexOf(args, "--viewer-check");
            if (Application.isBatchMode && checkArg >= 0)
            {
                enabled = false;
                StartCoroutine(ViewerRuntimeCheck.Run(gameObject, checkArg + 1 < args.Length ? args[checkArg + 1] : null));
                return;
            }
            int portraitArg = Array.IndexOf(args, "--cache-portraits");
            if (Application.isBatchMode && portraitArg >= 0 && portraitArg + 1 < args.Length)
            {
                _portraitBatch = true;
                StartCoroutine(_cast.CachePortraits(args[portraitArg + 1], Array.IndexOf(args, "--cached-only") >= 0));
                return;
            }
            try
            {
                _master = PjskMaster.Load();
                _store = new PjskStore();
                _master.RefreshCacheFlags(_store);
                _loader = new PjskBundleLoader(_store);
                _loader.IndexSetups(_master);
                _player = gameObject.AddComponent<LivePvPlayer>();
                _player.Initialize(_loader);
                _recorder = gameObject.AddComponent<PjskRecorder>();

                _assetBrowser = gameObject.AddComponent<PjskAssetBrowser>();
                _assetBrowser.Initialize(_store, _loader);
                _assetBrowser.OnOpenModelBundle = OpenArbitraryModel;
                _assetBrowser.OnOpenTextureBundle = OpenArbitraryTextures;
                _assetBrowser.OnOpenAnimationBundle = OpenArbitraryAnimation;
                _assetBrowser.OnOpenLive2DBundle = OpenArbitraryLive2D;

                _allSongs = _master.AllSongs();
                _cast.InitializeFormation(_master, _loader);
                foreach (var root in new[] { _store.Root, _store.FallbackRoot, PjskStore.ResolveDiskCacheRoot() })
                {
                    _videos.UnionWith(PjskVideoPlayer.Scan(root, "sekai_mv"));
                    _originals.UnionWith(PjskVideoPlayer.Scan(root, "original_mv"));
                }
                BuildStageBrowserItems();
                _cardList = new List<CardInfo>(_master.Cards);
                _live2dList = new List<Live2DInfo>(_master.Live2Ds);
                RestoreSelection();

                int mv3dCount = 0;
                int mv2dCount = 0;
                foreach (SongInfo s in _allSongs)
                {
                    if (s.MvPlayable) mv3dCount++;
                    if (HasVideo(s, false) || HasVideo(s, true)) mv2dCount++;
                }
                _status = $"{_allSongs.Count} songs ({mv3dCount} 3D, {mv2dCount} 2D/Orig), {_cachedStages.Count} stages, {_master.Areas.Length} areas";
            }
            catch (Exception e)
            {
                _status = "load failed: " + e.Message;
                Debug.LogError($"[ProSek] {e}");
            }

            if (PreviewCapture.Requested(out _))
            {
                _preview = gameObject.AddComponent<PreviewCapture>();
                string previewRoot = Application.isMobilePlatform
                    ? Application.persistentDataPath
                    : Path.Combine(Application.dataPath, "..");
                _preview.Begin(_loader, Path.Combine(previewRoot, "preview"));
                return;
            }

            SetUpScene();
        }

        private void SetUpScene()
        {
            RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Flat;
            RenderSettings.ambientLight = new Color(0.35f, 0.37f, 0.42f);
            PjskMaterialRemap.Ambient = _ambientLevel;

            var lightGo = new GameObject("KeyLight");
            _keyLight = lightGo.AddComponent<Light>();
            _keyLight.type = LightType.Directional;
            _keyLight.intensity = _lightIntensity;
            _keyLight.color = new Color(1f, 0.97f, 0.92f);
            lightGo.transform.rotation = Quaternion.Euler(_lightPitch, _lightYaw, 0f);

            var camGo = new GameObject("FreeCamera");
            _freeCamera = camGo.AddComponent<Camera>();
            _freeCamera.nearClipPlane = 0.05f;
            _freeCamera.farClipPlane = 800f;
            _freeCamera.clearFlags = CameraClearFlags.SolidColor;
            _freeCamera.backgroundColor = _bgColor;
            camGo.tag = "MainCamera";
            UpdateFreeCamera();
        }

        private void Update()
        {
            if (Time.unscaledDeltaTime > 0f)
            {
                float instant = 1f / Time.unscaledDeltaTime;
                _fps = _fps <= 0f ? instant : Mathf.Lerp(_fps, instant, 0.1f);
            }
            if (_preview != null || _portraitBatch)
            {
                return;
            }

            if (PhotoHotkeys()) return;
            TickScenario();
            _cast.TickPortraits(_showCast && _mode == Mode.Songs && !_uiHidden && _selected != null &&
                !(_player && _player.IsPlaying) && !(_video && _video.IsPlaying) &&
                !(_recorder && (_recorder.IsRecording || _recorder.IsFinalizing)));
            if (_showCast && _cast.IsModalOpen)
            {
                if (Input.GetKeyDown(KeyCode.Escape)) _cast.CloseModal();
                return;
            }
            if ((Input.GetMouseButtonDown(0) || Input.GetMouseButtonDown(1) || Input.GetMouseButtonDown(2)) && !PointerOverPanel())
                GUIUtility.keyboardControl = 0;
            bool typing = GUIUtility.keyboardControl != 0;
            if (!typing && (Input.GetKeyDown(KeyCode.H) || Input.GetKeyDown(KeyCode.F1)))
            {
                SetUiHidden(!_uiHidden);
            }
            if (!typing && Input.GetKeyDown(KeyCode.Escape))
            {
                if (_uiHidden)
                {
                    SetUiHidden(false);
                }
                else if (_showExportPanel || _showLightingPanel)
                {
                    _showExportPanel = false;
                    _showLightingPanel = false;
                }
            }
            if (!typing && (Input.GetKeyDown(KeyCode.R) || Input.GetKeyDown(KeyCode.F9)))
            {
                ToggleRecording();
            }
            if (!typing && Input.GetKeyDown(KeyCode.F12))
            {
                CaptureCleanScreenshotNow();
            }
            if (!typing && !_showCast && Input.GetKeyDown(KeyCode.E))
            {
                _showExportPanel = !_showExportPanel;
                if (_showExportPanel) _showLightingPanel = false;
            }
            if (_video && _video.IsOpen)
            {
                if (!typing && !Recording && _video.IsReady)
                {
                    if (Input.GetKeyDown(KeyCode.Space)) ToggleVideo();
                    if (Input.GetKeyDown(KeyCode.Comma)) _video.StepFrame(-1);
                    if (Input.GetKeyDown(KeyCode.Period)) _video.StepFrame(1);
                    if (Input.GetKeyDown(KeyCode.LeftArrow)) _video.Seek(_video.Time - 5d);
                    if (Input.GetKeyDown(KeyCode.RightArrow)) _video.Seek(_video.Time + 5d);
                    if (Input.GetKeyDown(KeyCode.LeftBracket)) _video.SetRate(NextRate(_video.Rate, -1));
                    if (Input.GetKeyDown(KeyCode.RightBracket)) _video.SetRate(NextRate(_video.Rate, 1));
                }
                _video.SyncAudio(_audio);
                return;
            }
            if (_player && _player.IsLoaded)
            {
                HandleMvInput(typing);
                return;
            }
            if (!PointerOverPanel() && !(_dancers && _dancers.MotionCameraActive)) HandleFreeCamera();
        }

        private void LateUpdate()
        {
            if (_photoActive) return;
            TickSceneryTools();
            if (_dancers && _dancers.HasDancer && !_dancers.StandalonePlaying && (!_player || !_player.IsPlaying))
            {
                if (_dancers.Studio.Apply() && _player && _player.IsLoaded) _player.UpdatePresentation();
            }
            if (_preview != null || _recorder == null || !_recorder.IsRecording)
            {
                return;
            }
            if (_audio != null && _audio.IsReady && !string.IsNullOrEmpty(_audio.LoadedFilePath))
            {
                _recorder.SetLateAudioSource(_audio.LoadedFilePath);
            }
            Texture vidTex = (_video != null && _video.IsOpen) ? _video.Image : null;
            LivePvPlayer activePv = (_player != null && _player.IsLoaded) ? _player : null;
            _recorder.CaptureFrame(activePv, _freeCamera, vidTex);

            if (_recorder.ShouldStop || (_video && _video.IsOpen && !_video.Loop && _video.Paused) ||
                (activePv != null && !activePv.Loop && !activePv.IsPlaying &&
                 activePv.CameraDuration > 1f && activePv.CameraTime >= activePv.CameraDuration - 0.05))
            {
                StopRecordingNow();
            }
        }

        private void SetUiHidden(bool hidden)
        {
            _uiHidden = hidden;
            if (hidden)
            {
                _uiHiddenHintUntil = Time.unscaledTime + 2.2f;
            }
        }

        private float CurrentAudioCaptureTime()
        {
            if (_player != null && _player.IsLoaded)
            {
                float off = _audio != null ? _audio.AudioOffset : 0f;
                // Play() restarts at the director in-point when the last frame is selected.
                float at = _player.CameraTime >= _player.CameraDuration ? _player.StartTime : (float)_player.CameraTime;
                return Mathf.Max(0f, at + off);
            }
            if (_video && _video.IsOpen) return Mathf.Max(0f, (float)_video.Time);
            if (_audio != null && _audio.IsReady)
            {
                return Mathf.Max(0f, _audio.Time);
            }
            return 0f;
        }

        private string ActiveCaptureTag()
        {
            if (_selected != null && ((_player != null && _player.IsLoaded) || (_video != null && _video.IsOpen)))
            {
                return $"mv_{(_player && _player.IsLoaded ? VisualId : _selected.id):0000}";
            }
            if (_mode == Mode.Stages && _selectedStageItem != null)
            {
                return $"stage_{_selectedStageItem.StageId:0000}";
            }
            if (_mode == Mode.Characters && _selectedCharacter != null)
            {
                return $"chr_{_selectedCharacter.id:00}";
            }
            if (_mode == Mode.Live2D && _live2dSelected != null)
            {
                return _live2dSelected.assetName;
            }
            return _mode.ToString().ToLowerInvariant();
        }

        private void CaptureCleanScreenshotNow()
        {
            if (_recorder == null)
            {
                _recorder = gameObject.GetComponent<PjskRecorder>() ?? gameObject.AddComponent<PjskRecorder>();
            }
            Texture vidTex = (_video != null && _video.IsOpen) ? _video.Image : null;
            LivePvPlayer activePv = (_player != null && _player.IsLoaded) ? _player : null;
            string saved = _recorder.CaptureCleanScreenshot(activePv, _freeCamera, vidTex, ActiveCaptureTag());
            _status = "Captured " + Path.GetFileName(saved);
        }

        private void ToggleRecording()
        {
            if (_recorder == null)
            {
                _recorder = gameObject.GetComponent<PjskRecorder>() ?? gameObject.AddComponent<PjskRecorder>();
            }
            if (_recorder.IsFinalizing)
            {
                return;
            }
            if (_recorder.IsRecording)
            {
                StopRecordingNow();
                return;
            }

            if (_video && _video.IsOpen && (!_video.IsPlaying || !Mathf.Approximately(_video.Rate, 1f)))
            {
                _status = "Play the movie at 1x to record with synchronized audio.";
                return;
            }
            string audioPath = (_audio != null && !string.IsNullOrEmpty(_audio.LoadedFilePath)) ? _audio.LoadedFilePath : null;
            float audioStart = CurrentAudioCaptureTime();
            if (StartConfiguredRecording(ActiveCaptureTag(), audioPath, audioStart)) BeginCaptureTransport();
        }

        private void StartRecordingFromMvStart()
        {
            if (_player == null || !_player.IsLoaded)
            {
                return;
            }
            if (_recorder != null && _recorder.IsRecording)
            {
                StopRecordingNow();
                return;
            }
            float startAt = _player.StartTime;
            if (_recorder == null)
            {
                _recorder = gameObject.GetComponent<PjskRecorder>() ?? gameObject.AddComponent<PjskRecorder>();
            }
            string audioPath = (_audio != null && !string.IsNullOrEmpty(_audio.LoadedFilePath)) ? _audio.LoadedFilePath : null;
            float audioOff = _audio != null ? _audio.AudioOffset : 0f;
            if (StartConfiguredRecording(ActiveCaptureTag(), audioPath, Mathf.Max(0f, startAt + audioOff)))
                BeginCaptureTransport(startAt);
        }

        private async void StopRecordingNow()
        {
            if (_recorder == null || !_recorder.IsRecording)
            {
                return;
            }
            EndCaptureTransport();
            _status = $"Finalizing {_recorder.Format} recording...";
            string savedPath = await _recorder.StopRecordingAsync();
            if (!this || !isActiveAndEnabled) return;
            if (string.IsNullOrEmpty(savedPath))
            {
                _status = "Recording failed: " + _recorder.LastError;
                return;
            }
            _status = "Saved recording: " + Path.GetFileName(savedPath);
            RevealRecording(savedPath);
        }

        internal static void RevealRecording(string path)
        {
#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
            if (Application.isBatchMode || string.IsNullOrEmpty(path)) return;
            try
            {
                string full = Path.GetFullPath(path).Replace('/', '\\');
                // No ffmpeg: open the frames folder instead of selecting a nonexistent MP4.
                bool folder = Directory.Exists(full);
                if (!folder && !File.Exists(full)) return;
                string explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
                string args = folder ? $"\"{full}\"" : $"/select,\"{full}\"";
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(explorer, args)
                {
                    UseShellExecute = false
                })?.Dispose();
                Debug.Log("[ProSek] Revealing recording in Explorer: " + full);
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[ProSek] Could not reveal recording: " + ex.Message);
            }
#endif
        }

        private void HandleFreeCamera()
        {
            if (_freeCamera == null)
            {
                return;
            }

            bool shift = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);
            if (Input.GetMouseButton(2) || (Input.GetMouseButton(1) && shift))
            {
                float panScale = Mathf.Max(0.002f, _distance * 0.0025f) * PhotoMoveSpeed;
                Vector3 right = _freeCamera.transform.right;
                Vector3 up = _freeCamera.transform.up;
                _pivot -= right * (Input.GetAxis("Mouse X") * panScale * 12f);
                _pivot -= up * (Input.GetAxis("Mouse Y") * panScale * 12f);
            }
            else if (Input.GetMouseButton(1))
            {
                _yaw += Input.GetAxis("Mouse X") * 3f * PhotoTurnSpeed;
                _pitch = Mathf.Clamp(_pitch - Input.GetAxis("Mouse Y") * 3f * PhotoTurnSpeed, -85f, 85f);
            }
            _distance = Mathf.Clamp(_distance - Input.mouseScrollDelta.y * 1.5f * PhotoZoomSpeed, 0.4f, 250f);
            UpdateFreeCamera();
        }

        private void ResetFreeCamera()
        {
            if (_mode == Mode.Live2D)
            {
                FocusOnLive2D();
            }
            else if (_mode == Mode.Characters)
            {
                FocusOnDancer();
            }
            else
            {
                _pivot = new Vector3(0f, 1.5f, 0f);
                _distance = 18f;
                _yaw = 20f;
                _pitch = 10f;
                UpdateFreeCamera();
            }
        }

        private void ApplyCameraPreset(string preset)
        {
            switch (preset)
            {
                case "front":
                    _pivot = new Vector3(0f, 1.0f, 0f);
                    _distance = 3.2f;
                    _yaw = 180f;
                    _pitch = 4f;
                    break;
                case "face":
                    _pivot = new Vector3(0f, 1.45f, 0f);
                    _distance = 1.15f;
                    _yaw = 180f;
                    _pitch = 2f;
                    break;
                case "side":
                    _pivot = new Vector3(0f, 1.0f, 0f);
                    _distance = 3.2f;
                    _yaw = 90f;
                    _pitch = 6f;
                    break;
                case "stage":
                    _pivot = new Vector3(0f, 2.0f, 0f);
                    _distance = 18f;
                    _yaw = 180f;
                    _pitch = 14f;
                    break;
            }
            UpdateFreeCamera();
            if (_player && _player.IsLoaded && _freeCamera)
            {
                _player.SetFreeView(true);
                _player.SetViewPose(_freeCamera.transform.position, _freeCamera.transform.rotation, 50f);
            }
        }

        private void UpdateFreeCamera()
        {
            if (_freeCamera == null)
            {
                return;
            }
            Quaternion rot = Quaternion.Euler(_pitch, _yaw, 0f);
            _freeCamera.transform.position = _pivot - rot * Vector3.forward * _distance;
            _freeCamera.transform.rotation = rot;
        }

        private void OnGUI()
        {
            if (_preview != null || _portraitBatch)
            {
                return;
            }
            if (_stopVideoRequested)
            {
                _stopVideoRequested = false;
                StopVideo();
            }
            if (_video != null && _video.IsOpen)
            {
                if (_video.Image != null)
                {
                    GUI.DrawTexture(new Rect(0f, 0f, Screen.width, Screen.height), _video.Image, ScaleMode.ScaleToFit);
                }
                if (_uiHidden)
                {
                    DrawHiddenUiOverlay(true);
                    return;
                }
                if (GUI.Button(new Rect(Screen.width - 220f, 12f, 82f, 30f), "Hide UI"))
                {
                    SetUiHidden(true);
                }
                if (GUI.Button(new Rect(Screen.width - 130f, 12f, 110f, 30f), "Stop MV"))
                {
                    _stopVideoRequested = true;
                }
                DrawListeningVideoCue();
                DrawVideoControls();
                return;
            }

            if (_deferred != null && Event.current.type == EventType.Layout)
            {
                Action action = _deferred;
                _deferred = null;
                action();
            }
            if (Event.current.type == EventType.Layout)
            {
                RefreshViews();
            }
            if (_uiProbe && Event.current.type == EventType.Repaint) _probeRepaints++;
            GUI.depth = 0;
            EnsureStyledSkin();
            GUISkin prevSkin = GUI.skin;
            if (_styledSkin != null)
            {
                GUI.skin = _styledSkin;
            }
            if (_dancers)
            {
                bool editable = !_uiHidden && !_photoActive && !_showCast && !Recording &&
                    (_mode == Mode.Characters || (_mode == Mode.Songs && _player && _player.IsLoaded));
                float x = _showLightingPanel ? StudioPanel.xMax : _showExportPanel ? ExportPanel.xMax : 332f;
                var viewport = editable ? new Rect(x, 44f, Screen.width - x - 372f, Screen.height - 56f) : Rect.zero;
                // Even a closed viewport must release a drag and track the current gaze camera.
                _dancers.Studio.DrawViewport(DisplayCamera, viewport);
            }
            if (_photoActive)
            {
                try { DrawPhotoTools(); }
                finally { GUI.skin = prevSkin; }
                return;
            }
            DrawScenarioOverlay();
            if (_uiHidden)
            {
                if (_showCreditWhenHidden)
                {
                    DrawCredit(true);
                }
                DrawHiddenUiOverlay(false);
                GUI.skin = prevSkin;
                return;
            }

            bool modal = _showCast && _cast.IsModalOpen;
            bool enabledBefore = GUI.enabled;
            if (modal) GUI.enabled = false;
            DrawTopBar();
            GUI.enabled = enabledBefore && !modal && !Recording;
            if (!ToolsReplaceSidebar) DrawSidebar();
            GUI.enabled = enabledBefore && !modal;
            DrawCredit(false);

            if (_showLightingPanel)
            {
                DrawCameraAndLightingPanel();
            }
            if (_showExportPanel)
            {
                GUI.enabled = enabledBefore && !modal && !Recording;
                DrawExportModelsPanel();
                GUI.enabled = enabledBefore && !modal;
            }

            if ((_assetBrowser != null && _assetBrowser.IsBusy) ||
                (_video != null && _video.IsExtracting) ||
                (_audio != null && _audio.IsDecoding))
            {
                DrawBusyBanner();
            }

            // On narrow windows a tool panel takes the details column's place. Drawing
            // both in the same pixels makes the covered controls intercept clicks.
            bool tools = _showLightingPanel || _showExportPanel;
            bool coverDetails = tools && (_mode == Mode.Cards || _mode == Mode.Assets);
            if (!coverDetails) switch (_mode)
            {
                case Mode.Songs:
                    DrawDetails();
                    break;
                case Mode.Stages:
                    DrawStageDetails();
                    break;
                case Mode.Characters:
                    DrawCharacterDetails();
                    break;
                case Mode.Live2D:
                    DrawLive2DDetails();
                    break;
                case Mode.Cards:
                    DrawCardDetails();
                    break;
                case Mode.Audio:
                    DrawListeningTools();
                    break;
                case Mode.Assets:
                    _assetBrowser?.DrawDetailsPanel(false);
                    break;
            }
            GUI.enabled = enabledBefore;
            if (modal) _cast.DrawModal();
            GUI.skin = prevSkin;
        }

        private static Texture2D MakeSolidTex(Color col)
        {
            var t = new Texture2D(2, 2, TextureFormat.RGBA32, false)
            {
                hideFlags = HideFlags.HideAndDontSave,
                wrapMode = TextureWrapMode.Clamp
            };
            t.SetPixels(new[] { col, col, col, col });
            t.Apply();
            return t;
        }

        private void EnsureStyledSkin()
        {
            if (_styledSkin != null) return;
            _panelBgTex = MakeSolidTex(new Color(0.07f, 0.09f, 0.14f, 0.88f));
            _btnBgTex = MakeSolidTex(new Color(0.16f, 0.20f, 0.29f, 0.94f));
            _btnHoverTex = MakeSolidTex(new Color(0.24f, 0.33f, 0.48f, 0.98f));
            _fieldBgTex = MakeSolidTex(new Color(0.10f, 0.13f, 0.19f, 0.95f));

            _styledSkin = Instantiate(GUI.skin);
            _styledSkin.hideFlags = HideFlags.HideAndDontSave;

            _styledSkin.box.normal.background = _panelBgTex;
            _styledSkin.box.normal.textColor = new Color(0.92f, 0.95f, 0.99f, 1f);
            _styledSkin.box.padding = new RectOffset(10, 10, 8, 8);
            _styledSkin.box.fontSize = 12;

            _styledSkin.label.normal.textColor = new Color(0.92f, 0.95f, 0.99f, 1f);
            _styledSkin.label.fontSize = 12;

            _styledSkin.button.normal.background = _btnBgTex;
            _styledSkin.button.normal.textColor = new Color(0.94f, 0.97f, 1f, 1f);
            _styledSkin.button.hover.background = _btnHoverTex;
            _styledSkin.button.hover.textColor = Color.white;
            _styledSkin.button.active.background = _btnHoverTex;
            _styledSkin.button.active.textColor = new Color(0.45f, 0.92f, 1f, 1f);
            _styledSkin.button.border = new RectOffset(2, 2, 2, 2);
            _styledSkin.button.margin = new RectOffset(3, 3, 2, 2);
            _styledSkin.button.padding = new RectOffset(8, 8, 4, 4);
            _styledSkin.button.fontSize = 12;

            _styledSkin.textField.normal.background = _fieldBgTex;
            _styledSkin.textField.focused.background = _btnBgTex;
            _styledSkin.textField.normal.textColor = Color.white;
            _styledSkin.textField.focused.textColor = Color.white;
            _styledSkin.textField.padding = new RectOffset(6, 6, 4, 4);
        }

        private void DrawCredit(bool fullScreen)
        {
            if (_selected == null || _player == null || !_player.IsLoaded) return;
            string text = "\u266a " + _selected.title + (string.IsNullOrEmpty(_selected.artist) ? "" : "/" + _selected.artist);
            var style = new GUIStyle(GUI.skin.label)
            {
                fontSize = 19,
                fontStyle = FontStyle.Normal,
                alignment = TextAnchor.LowerLeft,
            };
            float x = fullScreen ? 28f : 344f;
            var r = new Rect(x, Screen.height - 52f, 760f, 34f);
            style.normal.textColor = new Color(0f, 0f, 0f, 0.72f);
            GUI.Label(new Rect(r.x + 1.5f, r.y + 1.5f, r.width, r.height), text, style);
            GUI.Label(new Rect(r.x - 1f, r.y + 1f, r.width, r.height), text, style);
            style.normal.textColor = new Color(0.98f, 0.99f, 1f, 0.96f);
            GUI.Label(r, text, style);
        }

        private void DrawBusyBanner()
        {
            string msg = (_video != null && _video.IsExtracting)
                ? "Extracting 2D/Original MV video..."
                : (_audio != null && _audio.IsDecoding)
                    ? "Decoding song audio..."
                    : _assetBrowser.BusyMessage;
            GUILayout.BeginArea(new Rect(336f, Screen.height - 42f, 480f, 34f), GUI.skin.box);
            GUILayout.BeginHorizontal();
            GUILayout.Label(msg, GUILayout.Width(370f));
            if (GUILayout.Button("Cancel", GUILayout.Width(80f)))
            {
                _assetBrowser?.CancelCurrentOperation();
                _video?.Stop();
                _audio?.Unload();
            }
            GUILayout.EndHorizontal();
            GUILayout.EndArea();
        }

        private void DrawHiddenUiOverlay(bool is2dVideo)
        {
            Vector2 mp = Event.current != null ? Event.current.mousePosition : new Vector2(999f, 999f);
            bool hoverTop = mp.y >= 0f && mp.y <= 40f;
            if (hoverTop)
            {
                Color prev = GUI.color;
                GUI.color = new Color(1f, 1f, 1f, 0.88f);
                GUILayout.BeginArea(new Rect(10f, 8f, 540f, 30f));
                GUILayout.BeginHorizontal(GUI.skin.box);
                if (GUILayout.Button("Show UI (H)", GUILayout.Width(96f)))
                {
                    SetUiHidden(false);
                }
                if (GUILayout.Button("Capture (F12)", GUILayout.Width(102f)))
                {
                    CaptureCleanScreenshotNow();
                }
                bool isRec = _recorder != null && _recorder.IsRecording;
                Color prevBtn = GUI.color;
                if (isRec) GUI.color = new Color(1f, 0.42f, 0.42f, 0.96f);
                string recLabel = isRec ? $"Stop Rec ({_recorder.RecordedSeconds:F1}s)" : "Record (R)";
                if (GUILayout.Button(recLabel, GUILayout.Width(132f)))
                {
                    ToggleRecording();
                }
                GUI.color = prevBtn;
                if (!is2dVideo)
                {
                    _showCreditWhenHidden = GUILayout.Toggle(_showCreditWhenHidden, "Credit", GUILayout.Width(66f));
                }
                else if (GUILayout.Button("Stop MV", GUILayout.Width(76f)))
                {
                    _stopVideoRequested = true;
                }
                GUILayout.EndHorizontal();
                GUILayout.EndArea();
                GUI.color = prev;
            }
            else if (Time.unscaledTime < _uiHiddenHintUntil)
            {
                float alpha = Mathf.Clamp01((_uiHiddenHintUntil - Time.unscaledTime) / 0.8f);
                Color prev = GUI.color;
                GUI.color = new Color(1f, 1f, 1f, alpha * 0.85f);
                GUI.Box(new Rect(Screen.width * 0.5f - 210f, 14f, 420f, 28f),
                    "UI hidden — press H or Esc (or move cursor to top edge) to restore");
                GUI.color = prev;
            }
        }

        private bool WideBar => Screen.width < 1240;
        // Keep the centre of the camera usable when the library and tools can't
        // sit side-by-side. Closing the tool restores the list and its scroll offset.
        private bool ToolsReplaceSidebar => Screen.width < 1600 && (_showLightingPanel || _showExportPanel);

        private void DrawTopBar()
        {
            float left = WideBar ? 8f : 336f;
            var bar = new Rect(left, 8, Screen.width - left - 8, 30);
            GUI.Box(bar, GUIContent.none);
            GUILayout.BeginArea(new Rect(bar.x + 4, bar.y + 1, bar.width - 8, bar.height - 1));
            GUILayout.BeginHorizontal();
            bool enableNavigation = GUI.enabled;
            GUI.enabled = enableNavigation && !Recording;
            if (GUILayout.Button("Songs", GUILayout.Width(56))) _deferred = () => SwitchMode(Mode.Songs);
            if (GUILayout.Button("Stages", GUILayout.Width(58))) _deferred = () => SwitchMode(Mode.Stages);
            if (GUILayout.Button("Characters", GUILayout.Width(80))) _deferred = () => SwitchMode(Mode.Characters);
            if (GUILayout.Button("Cards", GUILayout.Width(52))) _deferred = () => SwitchMode(Mode.Cards);
            if (GUILayout.Button("Live2D", GUILayout.Width(58))) _deferred = () => SwitchMode(Mode.Live2D);
            if (GUILayout.Button("Audio", GUILayout.Width(52)))
            {
                _deferred = () =>
                {
                    SwitchMode(Mode.Audio);
                    _assetBrowser?.SetFilterPreset("audio");
                };
            }
            if (GUILayout.Button("Assets", GUILayout.Width(56)))
            {
                _deferred = () =>
                {
                    SwitchMode(Mode.Assets);
                    _assetBrowser?.EnsureIndexLoaded();
                };
            }
            GUI.enabled = enableNavigation && !_showCast;
            if (GUILayout.Button("Camera / Photo", GUILayout.Width(108)))
            {
                _deferred = () =>
                {
                    _showLightingPanel = !_showLightingPanel;
                    if (_showLightingPanel) _showExportPanel = false;
                };
            }
            Color prevExp = GUI.color;
            if (_showExportPanel) GUI.color = Color.cyan;
            if (GUILayout.Button("Export Models", GUILayout.Width(98)))
            {
                _deferred = () =>
                {
                    _showExportPanel = !_showExportPanel;
                    if (_showExportPanel) _showLightingPanel = false;
                };
            }
            GUI.color = prevExp;
            GUI.enabled = enableNavigation;
            if (GUILayout.Button("Hide UI", GUILayout.Width(62))) _deferred = () => SetUiHidden(true);
            if (GUILayout.Button("Capture", GUILayout.Width(62)))
            {
                _deferred = CaptureCleanScreenshotNow;
            }
            bool isRec = _recorder != null && _recorder.IsRecording;
            bool isFin = _recorder != null && _recorder.IsFinalizing;
            Color prevRec = GUI.color;
            if (isRec) GUI.color = new Color(1f, 0.36f, 0.36f, 1f);
            else if (isFin) GUI.color = new Color(1f, 0.82f, 0.35f, 1f);
            string recText = isFin
                ? "Saving..."
                : (isRec ? $"Stop {_recorder.RecordedSeconds:F1}s" : "Record");
            if (GUILayout.Button(recText, GUILayout.Width(isRec ? 86 : 64)))
            {
                _deferred = ToggleRecording;
            }
            GUI.color = prevRec;
            GUILayout.FlexibleSpace();
            if (bar.width >= 937f) GUILayout.Label($"{_fps:F0} fps");
            if (Screen.width >= 1520) GUILayout.Label(Shorten(_status, 40));
            GUILayout.EndHorizontal();
            GUILayout.EndArea();
        }

        private Vector2 _studioScroll, _liveDetailsScroll;
        private Rect StudioPanel => new Rect(ToolsReplaceSidebar ? 8f : 336f, 44f, 360f, Screen.height - 60f);
        private Rect ExportPanel => new Rect(ToolsReplaceSidebar ? 8f : 336f, 44f, 410f, Screen.height - 60f);

        private void DrawCameraAndLightingPanel()
        {
            GUILayout.BeginArea(StudioPanel, GUI.skin.box);
            _studioScroll = GUILayout.BeginScrollView(_studioScroll, false, false);
            DrawPhotoTools();
            DrawRecordingOptions();
            if (ToolsReplaceSidebar && !string.IsNullOrEmpty(_status))
                GUILayout.Label(new GUIContent(Shorten(_status, 88), _status), GUILayout.MaxWidth(310));
            GUILayout.Space(6f);
            bool mv = _player && _player.IsLoaded;
            GUILayout.Label(mv ? "MV camera presets  /  Lighting" : "Camera & Lighting (Right=Orbit, Mid=Pan)");
            GUILayout.BeginHorizontal();
            if (GUILayout.Button(mv ? "Director" : "Reset"))
            {
                if (mv) _player.SetFreeView(false); else ResetFreeCamera();
            }
            if (GUILayout.Button("Front")) ApplyCameraPreset("front");
            if (GUILayout.Button("Face")) ApplyCameraPreset("face");
            if (GUILayout.Button("Side")) ApplyCameraPreset("side");
            if (GUILayout.Button("Stage")) ApplyCameraPreset("stage");
            GUILayout.EndHorizontal();

            GUILayout.Label($"Key Light Intensity: {_lightIntensity:F2}");
            float nextInt = GUILayout.HorizontalSlider(_lightIntensity, 0f, 3f);
            if (Mathf.Abs(nextInt - _lightIntensity) > 0.001f)
            {
                _lightIntensity = nextInt;
                if (_keyLight != null) _keyLight.intensity = _lightIntensity;
            }

            GUILayout.Label($"Light Angle: {_lightYaw:F0} deg");
            float nextYaw = GUILayout.HorizontalSlider(_lightYaw, -180f, 180f);
            if (Mathf.Abs(nextYaw - _lightYaw) > 0.1f)
            {
                _lightYaw = nextYaw;
                if (_keyLight != null) _keyLight.transform.rotation = Quaternion.Euler(_lightPitch, _lightYaw, 0f);
            }

            GUILayout.Label($"Ambient Brightness: {_ambientLevel:F2}");
            float nextAmb = GUILayout.HorizontalSlider(_ambientLevel, 0f, 2f);
            if (Mathf.Abs(nextAmb - _ambientLevel) > 0.001f)
            {
                _ambientLevel = nextAmb;
                PjskMaterialRemap.Ambient = _ambientLevel;
            }

            GUILayout.Label("Background Color:");
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Dark")) SetBg(new Color(0.05f, 0.06f, 0.09f));
            if (GUILayout.Button("Grey")) SetBg(new Color(0.22f, 0.24f, 0.27f));
            if (GUILayout.Button("Light")) SetBg(new Color(0.78f, 0.80f, 0.84f));
            if (GUILayout.Button("Green")) SetBg(new Color(0.0f, 0.65f, 0.15f));
            GUILayout.EndHorizontal();

            GUILayout.BeginHorizontal();
            float r = GUILayout.HorizontalSlider(_bgColor.r, 0f, 1f, GUILayout.Width(95));
            float g = GUILayout.HorizontalSlider(_bgColor.g, 0f, 1f, GUILayout.Width(95));
            float b = GUILayout.HorizontalSlider(_bgColor.b, 0f, 1f, GUILayout.Width(95));
            if (r != _bgColor.r || g != _bgColor.g || b != _bgColor.b)
            {
                SetBg(new Color(r, g, b, 1f));
            }
            GUILayout.EndHorizontal();
            GUILayout.EndScrollView();
            GUILayout.EndArea();
        }

        private void SetBg(Color c)
        {
            _bgColor = c;
            if (_freeCamera != null)
            {
                _freeCamera.backgroundColor = _bgColor;
            }
        }

        private static string Shorten(string text, int max)
        {
            if (string.IsNullOrEmpty(text) || text.Length <= max)
            {
                return text;
            }
            return text.Substring(0, max - 1) + "...";
        }

        private void SwitchMode(Mode mode)
        {
            if (_mode == mode)
            {
                return;
            }
            if (_showCast) { _cast.CloseModal(); _showCast = false; }
            ResetSceneryTools();
            _mode = mode;
            if (_player != null)
            {
                StopPlayback();
            }
            if (mode != Mode.Live2D) ClearLive2D();
            else
            {
                // A story can open without loading a costume first. Don't leave
                // standalone 3D geometry or its motion playing behind the dialogue.
                if (_dancers && _dancers.HasDancer) _dancers.Clear();
                if (_player && _player.StageRoot) _player.UnloadStage();
                _activeStageOrSceneGo = null;
            }
            if (_freeCamera != null)
            {
                _freeCamera.enabled = mode != Mode.Cards;
            }
        }

        private void DrawSidebar()
        {
            float top = WideBar ? 44f : 8f;
            GUILayout.BeginArea(new Rect(8, top, 320, Screen.height - top - 8), GUI.skin.box);
            GUILayout.Label("Project Sekai Viewer");

            switch (_mode)
            {
                case Mode.Songs:
                    DrawSongList();
                    break;
                case Mode.Stages:
                    DrawStageList();
                    break;
                case Mode.Characters:
                    DrawCharacterList();
                    break;
                case Mode.Live2D:
                    DrawLive2DList();
                    break;
                case Mode.Cards:
                    DrawCardList();
                    break;
                case Mode.Audio:
                    DrawAudioSongList();
                    break;
                case Mode.Assets:
                    _assetBrowser?.DrawSidebarList();
                    break;
            }

            if (Screen.width < 1520 && !string.IsNullOrEmpty(_status))
                GUILayout.Label(new GUIContent(Shorten(_status, 86), _status), GUILayout.MaxWidth(298f));
            GUILayout.Label($"bundles in RAM: {(_loader != null ? _loader.LoadedCount : 0)} (evicted: {(_loader != null ? _loader.EvictionCount : 0)})");
            GUILayout.EndArea();
        }

        private void DrawAudioSongList()
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label("Filter", GUILayout.Width(40));
            _filter = GUILayout.TextField(_filter ?? string.Empty, GUILayout.Width(250));
            GUILayout.EndHorizontal();

            _audioScroll = GUILayout.BeginScrollView(_audioScroll, GUILayout.ExpandHeight(true));
            if (_master != null)
            {
                string needle = (_filter ?? string.Empty).Trim();
                foreach (SongInfo song in _master.Songs)
                {
                    if (song.vocals == null || song.vocals.Length == 0) continue;
                    if (needle.Length > 0 &&
                        song.title.IndexOf(needle, StringComparison.OrdinalIgnoreCase) < 0 &&
                        song.id.ToString().IndexOf(needle, StringComparison.Ordinal) < 0)
                    {
                        continue;
                    }
                    string suffix = song.vocals[0].assetbundleName;
                    if (GUILayout.Button($"{song.id,4}  {song.title} [{suffix}]"))
                    {
                        SongInfo picked = song;
                        _deferred = () => PlayListeningSong(picked);
                    }
                }
            }
            GUILayout.EndScrollView();
        }

        private bool MatchesSongFilterMode(SongInfo song)
        {
            switch (_songFilterMode)
            {
                case 1: return song.hasMv || song.cameraCached;
                case 2: return song.has2dMv || HasVideo(song, false);
                case 3: return song.hasOriginalMv || HasVideo(song, true);
                case 4: return song.audioCached;
                default: return true;
            }
        }

        private void RefreshViews()
        {
            _songView.Clear();
            string songNeedle = (_filter ?? string.Empty).Trim();
            int.TryParse(songNeedle, out int exactId);
            if (_allSongs != null)
            {
                foreach (SongInfo song in _allSongs)
                {
                    if (!MatchesSongFilterMode(song)) continue;
                    bool playable = ReadyInMode(song);
                    if (_showOnlyCached && !playable && exactId != song.id) continue;
                    if (_songFilterMode == 1 && _setupFilter != 0 && song.HasSetup != (_setupFilter == 1)) continue;
                    if (!MatchesSong(song, songNeedle, exactId)) continue;
                    _songView.Add(song);
                }
            }
            _songView.Sort((a, b) =>
            {
                bool exactA = a.id == exactId;
                bool exactB = b.id == exactId;
                if (exactA != exactB) return exactA ? -1 : 1;
                return a.id.CompareTo(b.id);
            });
            if (songNeedle != _songNeedle)
            {
                _songNeedle = songNeedle;
                _songScroll = Vector2.zero;
            }

            _stageView.Clear();
            string stageNeedle = (_stageFilter ?? string.Empty).Trim();
            foreach (StageBrowserItem item in _stageItems)
            {
                if (_stageFilterMode == 1 && item.Kind != "Stage") continue;
                if (_stageFilterMode == 2 && item.Kind != "Deco") continue;
                if (_stageFilterMode == 3 && item.Kind != "Area") continue;
                if (stageNeedle.Length > 0 &&
                    item.Label.IndexOf(stageNeedle, StringComparison.OrdinalIgnoreCase) < 0 &&
                    item.Bundle.IndexOf(stageNeedle, StringComparison.OrdinalIgnoreCase) < 0)
                {
                    continue;
                }
                _stageView.Add(item);
            }

            _cardView.Clear();
            string cardNeedle = (_cardFilter ?? string.Empty).Trim();
            if (_cardList != null)
            {
                foreach (CardInfo card in _cardList)
                {
                    if (_showOnlyCachedCards && !card.cached) continue;
                    if (cardNeedle.Length > 0 &&
                        card.prefix.IndexOf(cardNeedle, StringComparison.OrdinalIgnoreCase) < 0 &&
                        card.id.ToString().IndexOf(cardNeedle, StringComparison.Ordinal) < 0)
                    {
                        continue;
                    }
                    _cardView.Add(card);
                }
            }

            _live2dView.Clear();
            string live2dNeedle = (_live2dFilter ?? string.Empty).Trim();
            if (_live2dList != null)
            {
                foreach (Live2DInfo model in _live2dList)
                {
                    if (_showOnlyCachedLive2D && !model.cached) continue;
                    if (live2dNeedle.Length > 0)
                    {
                        string character = CharacterName(model.characterId);
                        if (model.assetName.IndexOf(live2dNeedle, StringComparison.OrdinalIgnoreCase) < 0 &&
                            character.IndexOf(live2dNeedle, StringComparison.OrdinalIgnoreCase) < 0 &&
                            model.characterId.ToString().IndexOf(live2dNeedle, StringComparison.Ordinal) < 0)
                        {
                            continue;
                        }
                    }
                    _live2dView.Add(model);
                }
            }
        }

        private string CharacterName(int characterId)
        {
            CharacterInfo character = _master != null ? _master.Character(characterId) : null;
            return character != null ? character.FullName : $"#{characterId}";
        }

        private string SongBadges(SongInfo song)
        {
            var tags = new List<string>(3);
            if (song.MvPlayable) tags.Add("3D");
            else if (song.NeedsSetup) tags.Add("Setup needed");
            else if (!string.IsNullOrEmpty(song.missingScenery)) tags.Add("Scene needed");
            if (HasVideo(song, false)) tags.Add("2D");
            if (HasVideo(song, true)) tags.Add("Orig");
            if (tags.Count == 0 && song.audioCached) tags.Add("Aud");
            return tags.Count > 0 ? "[" + string.Join("/", tags) + "]" : string.Empty;
        }

        private void DrawSongList()
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label("Filter", GUILayout.Width(38));
            _filter = GUILayout.TextField(_filter ?? string.Empty, GUILayout.Width(174));
            _showOnlyCached = GUILayout.Toggle(_showOnlyCached, "ready", GUILayout.Width(60));
            GUILayout.EndHorizontal();

            GUILayout.BeginHorizontal();
            for (int i = 0; i < SongFilterLabels.Length; i++)
            {
                Color prev = GUI.color;
                if (_songFilterMode == i) GUI.color = Color.cyan;
                if (GUILayout.Button(SongFilterLabels[i]))
                {
                    _songFilterMode = i;
                    _songScroll = Vector2.zero;
                }
                GUI.color = prev;
            }
            GUILayout.EndHorizontal();

            if (_songFilterMode == 1)
            {
                int next = GUILayout.Toolbar(_setupFilter, SetupFilters);
                if (next != _setupFilter) { _setupFilter = next; _songScroll = Vector2.zero; }
            }
            GUILayout.Label($"showing {_songView.Count} / {_allSongs.Count} songs");

            // Virtualize only the row contents. Let layout reserve the actual space
            // for the header, status text and cache counters, including after resize.
            const float rowHeight = 23f;
            float viewHeight = Screen.height;
            _songScroll = GUILayout.BeginScrollView(_songScroll, GUILayout.ExpandHeight(true));
            int total = _songView.Count;
            int first = Mathf.Clamp(Mathf.FloorToInt(_songScroll.y / rowHeight), 0, Mathf.Max(0, total - 1));
            int visibleCount = Mathf.CeilToInt(viewHeight / rowHeight) + 3;
            int last = Mathf.Min(total, first + visibleCount);

            if (first > 0) GUILayout.Space(first * rowHeight);
            for (int i = first; i < last; i++)
            {
                SongInfo song = _songView[i];
                bool playable = ReadyInMode(song);
                string badge = SongBadges(song);
                string label = $"{song.id:0000} {badge} {song.title}";
                Color prev = GUI.color;
                if (_selected != null && _selected.id == song.id)
                {
                    GUI.color = Color.cyan;
                }
                else
                {
                    GUI.color = playable ? Color.white : new Color(1f, 1f, 1f, 0.45f);
                }
                if (GUILayout.Button(label, GUILayout.Height(rowHeight - 2f)))
                {
                    SongInfo picked = song;
                    _deferred = () =>
                    {
                        if ((_player && _player.IsLoaded) || _audioOnlyMode || (_video && _video.IsExtracting)) StopPlayback();
                        SelectSong(picked);
                    };
                }
                GUI.color = prev;
            }
            if (last < total) GUILayout.Space((total - last) * rowHeight);
            if (total == 0) GUILayout.Label("(nothing matches)");
            GUILayout.EndScrollView();
        }

        private void DrawStageList()
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label("Filter", GUILayout.Width(38));
            _stageFilter = GUILayout.TextField(_stageFilter ?? string.Empty, GUILayout.Width(240));
            GUILayout.EndHorizontal();

            GUILayout.BeginHorizontal();
            for (int i = 0; i < StageFilterLabels.Length; i++)
            {
                Color prev = GUI.color;
                if (_stageFilterMode == i) GUI.color = Color.cyan;
                if (GUILayout.Button(StageFilterLabels[i]))
                {
                    _stageFilterMode = i;
                    _stageScroll = Vector2.zero;
                }
                GUI.color = prev;
            }
            GUILayout.EndHorizontal();

            GUILayout.Label($"showing {_stageView.Count} / {_stageItems.Count} scenes");

            _stageScroll = GUILayout.BeginScrollView(_stageScroll, GUILayout.ExpandHeight(true));
            foreach (StageBrowserItem item in _stageView)
            {
                Color prev = GUI.color;
                if (_selectedStageItem == item) GUI.color = Color.cyan;
                else GUI.color = item.Cached ? Color.white : new Color(1f, 1f, 1f, 0.45f);
                if (GUILayout.Button($"[{item.Kind}] {item.Label}"))
                {
                    StageBrowserItem picked = item;
                    _deferred = () => LoadStageBrowserItem(picked);
                }
                GUI.color = prev;
            }
            if (_stageView.Count == 0) GUILayout.Label("(nothing matches)");
            GUILayout.EndScrollView();
        }

        private void LoadStageBrowserItem(StageBrowserItem item)
        {
            StopPlayback();
            ClearLive2D();
            _mode = Mode.Stages;
            _selectedStageItem = item;
            if (_dancers != null) _dancers.Clear();
            if (_player != null) _player.UnloadStage();
            if (_freeCamera != null) _freeCamera.enabled = true;
            _activeStageOrSceneGo = null;

            if (item.Kind == "Stage" && item.StageId > 0)
            {
                GameObject stage = _player.LoadStage(item.StageId);
                _activeStageOrSceneGo = stage;
                if (stage != null)
                {
                    int broken = PjskMaterialRemap.CountBrokenShaders(stage, out int totalMats);
                    _status = $"Loaded {item.Label} ({_player.StageRendererCount} renderers, {totalMats} mats, {broken} broken)";
                    FocusOnSceneBounds(stage);
                }
                else
                {
                    _status = "Stage load failed: " + _player.LastError;
                }
            }
            else
            {
                _dancers = gameObject.GetComponent<CharacterPlayer>() ?? gameObject.AddComponent<CharacterPlayer>();
                _dancers.Initialize(_loader, _master);
                bool ok = _dancers.LoadArbitraryModelBundle(item.Bundle);
                if (ok && _dancers.DancerCount > 0)
                {
                    _activeStageOrSceneGo = _dancers.Dancers[0];
                    int broken = PjskMaterialRemap.CountBrokenShaders(_activeStageOrSceneGo, out int totalMats);
                    int rcnt = _activeStageOrSceneGo.GetComponentsInChildren<Renderer>(true).Length;
                    _status = $"Loaded {item.Label} ({rcnt} renderers, {totalMats} mats, {broken} broken)";
                    FocusOnSceneBounds(_activeStageOrSceneGo);
                }
                else
                {
                    _status = "Scene load failed: " + _dancers.LastError;
                }
            }
        }

        private void FocusOnSceneBounds(GameObject root)
        {
            if (root == null) return;
            Renderer[] renderers = root.GetComponentsInChildren<Renderer>(true);
            if (renderers.Length == 0)
            {
                ApplyCameraPreset("stage");
                return;
            }
            Bounds b = renderers[0].bounds;
            for (int i = 1; i < renderers.Length; i++)
            {
                if (renderers[i].enabled) b.Encapsulate(renderers[i].bounds);
            }
            _pivot = b.center;
            float radius = Mathf.Clamp(b.extents.magnitude, 2f, 45f);
            _distance = Mathf.Clamp(radius * 1.4f, 4f, 60f);
            _yaw = 180f;
            _pitch = 16f;
            UpdateFreeCamera();
        }

        private void DrawStageDetails()
        {
            float w = 360f;
            GUILayout.BeginArea(new Rect(Screen.width - w - 8, 44, w, 250), GUI.skin.box);
            GUILayout.Label("Stages, Decorations & 3D Sekai Areas");
            GUILayout.Label("Right-drag: Orbit | Mid/Shift+Right: Pan | Scroll: Zoom");

            if (_selectedStageItem != null)
            {
                GUILayout.Label($"[{_selectedStageItem.Kind}] {_selectedStageItem.Label}");
                GUILayout.Label($"Bundle: {_selectedStageItem.Bundle}");
                if (_activeStageOrSceneGo != null)
                {
                    int rcnt = _activeStageOrSceneGo.GetComponentsInChildren<Renderer>(true).Length;
                    int broken = PjskMaterialRemap.CountBrokenShaders(_activeStageOrSceneGo, out int totalMats);
                    GUILayout.Label($"Renderers: {rcnt}   Materials: {totalMats}   Broken: {broken}");

                    GUILayout.BeginHorizontal();
                    if (GUILayout.Button("Reframe")) FocusOnSceneBounds(_activeStageOrSceneGo);
                    if (GUILayout.Button("Export glTF")) ExportLoadedModel(_activeStageOrSceneGo, null, true);
                    if (GUILayout.Button("Export FBX")) ExportLoadedModel(_activeStageOrSceneGo, null, false);
                    GUILayout.EndHorizontal();
                }
            }
            else
            {
                GUILayout.Label($"Pick any of the {_stageItems.Count} Stages, Decorations, or 3D Areas on the left.");
            }
            GUILayout.EndArea();
        }

        private void DrawCharacterList()
        {
            _characterScroll = GUILayout.BeginScrollView(_characterScroll, GUILayout.ExpandHeight(true));
            if (_master != null)
            {
                foreach (CharacterInfo character in _master.Characters)
                {
                    string label = $"{character.id,4}  {character.FullName}";
                    if (GUILayout.Button(label))
                    {
                        CharacterInfo picked = character;
                        _deferred = () => LoadCharacter(picked);
                    }
                }
            }
            GUILayout.EndScrollView();
        }

        private void DrawDetails()
        {
            if (_selected == null) return;

            float w = 360f;
            if (_showCast)
            {
                w = Mathf.Min(420f, Screen.width - 16);
                GUILayout.BeginArea(new Rect(Screen.width - w - 8, 44, w, Screen.height - 64f), GUI.skin.box);
                GUILayout.BeginHorizontal();
                if (GUILayout.Button("← Back", GUILayout.Width(68))) _deferred = () => { _cast.CloseModal(); _showCast = false; };
                GUILayout.Label($"  {_selected.title}  —  Cast");
                GUILayout.EndHorizontal();
                GUILayout.Space(2);
                int slots = Mathf.Max(1, _selected.dancerCount, _selected.mvCharacters?.Length ?? 0);
                string[] slotNames = new string[slots];
                for (int si = 0; si < slots; si++)
                {
                    if (_selected.mvCharacters != null && si < _selected.mvCharacters.Length)
                        slotNames[si] = CharacterName(_selected.mvCharacters[si]);
                }
                _cast.Draw(slots, () => _deferred = ApplyFormation, slotNames);
                GUILayout.EndArea();
                return;
            }
            float h = Mathf.Max(130f, Screen.height - 60f);
            GUILayout.BeginArea(new Rect(Screen.width - w - 8, 44, w, h), GUI.skin.box);
            _mvScroll = GUILayout.BeginScrollView(_mvScroll, false, false);
            string artistSuffix = string.IsNullOrEmpty(_selected.artist) ? string.Empty : $"  —  {_selected.artist}";
            GUILayout.Label($"{_selected.id}: {_selected.title}{artistSuffix}");

            if (_selectedJacketTex != null && !_player.IsLoaded)
            {
                GUILayout.BeginHorizontal();
                GUILayout.FlexibleSpace();
                GUILayout.Label(_selectedJacketTex, GUILayout.Width(110), GUILayout.Height(110));
                GUILayout.FlexibleSpace();
                GUILayout.EndHorizontal();
            }

            GUILayout.Label(DescribeSetup(_selected));
            if (_branchId == 0 && !string.IsNullOrEmpty(_selected.setupIssue)) GUILayout.Label("Setup: " + _selected.setupIssue);
            if (_branchId == 0 && !string.IsNullOrEmpty(_selected.missingExtras)) GUILayout.Label("Missing optional: " + _selected.missingExtras);
            if (!_player.IsLoaded)
                GUILayout.Label($"2D: {Mark(HasVideo(_selected, false))}    Original: {Mark(HasVideo(_selected, true))}    Audio: {Mark(_selected.audioCached)}");
            bool canInteract = GUI.enabled;
            GUI.enabled = canInteract && !Recording;
            if (CanPreview(_selected) && _selected.characterCached)
            {
                DrawBranches();
                if (_branchId == 0)
                {
                    string castBtn = _cast.AssignedCount > 0
                        ? $"Cast & Game Data ({_cast.AssignedCount} custom)"
                        : "Cast & Custom Game Data";
                    if (GUILayout.Button(castBtn)) _deferred = OpenCast;
                    _cast.DrawFormation(_selected, () => _deferred = ApplyFormation, () => _deferred = OpenCast);
                }
                else GUILayout.Label("Alternate cast · switch to Main to edit formation.");
            }

            // Vocal selector
            if (_selected.vocals != null && _selected.vocals.Length > 0)
            {
                _selectedVocalIdx = Mathf.Clamp(_selectedVocalIdx, 0, _selected.vocals.Length - 1);
                VocalInfo v = _selected.vocals[_selectedVocalIdx];
                bool vocalChanged = false;
                GUILayout.BeginHorizontal();
                if (GUILayout.Button("<", GUILayout.Width(26)))
                {
                    _selectedVocalIdx = (_selectedVocalIdx - 1 + _selected.vocals.Length) % _selected.vocals.Length;
                    vocalChanged = true;
                }
                GUILayout.Label(new GUIContent($"Vocal {_selectedVocalIdx + 1}/{_selected.vocals.Length}: {v.type}", v.assetbundleName), GUILayout.MaxWidth(246f));
                if (GUILayout.Button(">", GUILayout.Width(26)))
                {
                    _selectedVocalIdx = (_selectedVocalIdx + 1) % _selected.vocals.Length;
                    vocalChanged = true;
                }
                GUILayout.EndHorizontal();

                if (vocalChanged)
                {
                    RememberSetup();
                    SongInfo activeSong = _selected;
                    if (_player != null && _player.IsLoaded)
                    {
                        _deferred = () => LoadAudioFor(activeSong, 0f, _player.IsPlaying, true, (float)_player.CameraTime);
                    }
                    else if (_video != null && _video.IsPlaying)
                    {
                        float t = (float)_video.Time;
                        _deferred = () => LoadAudioFor(activeSong, 0f, true, false, t);
                    }
                    else if (_audioOnlyMode)
                    {
                        _deferred = SwitchListeningVocal;
                    }
                }
            }

            if (_branchId > 0) GUILayout.Label($"Alternate {_branchId}  /  " + StageLabel(_branchStage));
            else if (_selected.hasMv && !_selected.NeedsSetup && _selected.cameraCached && _cachedStages.Count > 0) DrawStagePicker();

            GUI.enabled = canInteract;
            if (_player != null && _player.IsLoaded)
            {
                DrawTransport();
                DrawPerformanceControls();
                DrawSceneryTools();
                if (_dancers && _dancers.HasDancer) _dancers.Studio.Draw(_dancers);
            }
            else
            {
                GUI.enabled = canInteract && !Recording;
                GUILayout.BeginHorizontal();
                if (CanPreview(_selected) && GUILayout.Button(_selected.characterCached ? "Play 3D MV" : "Stage preview"))
                {
                    _deferred = PlaySelected;
                }
                if (HasVideo(_selected, false) && GUILayout.Button("Play 2D MV"))
                {
                    _deferred = () => Play2DMV("sekai_mv");
                }
                if (HasVideo(_selected, true) && GUILayout.Button("Play Orig MV"))
                {
                    _deferred = () => Play2DMV("original_mv");
                }
                GUILayout.EndHorizontal();
                GUI.enabled = canInteract;
            }
            DrawListeningTools();

            if (_player != null && !string.IsNullOrEmpty(_player.LastError))
            {
                GUILayout.Label("error: " + _player.LastError);
            }
            if (_video != null && !string.IsNullOrEmpty(_video.LastError))
            {
                GUILayout.Label("video error: " + _video.LastError);
            }
            GUILayout.EndScrollView();
            GUILayout.EndArea();
        }

        private void DrawTransport()
        {
            bool enabled = GUI.enabled;
            GUI.enabled = enabled && !Recording;
            GUILayout.BeginHorizontal();
            if (GUILayout.Button(_player.IsPlaying ? "Pause" : "Play", GUILayout.Width(70))) _player.TogglePlay();
            if (GUILayout.Button("Restart", GUILayout.Width(70))) _player.Seek(_player.StartTime);
            if (GUILayout.Button("Stop", GUILayout.Width(60))) _deferred = StopPlayback;
            GUILayout.EndHorizontal();

            float duration = Mathf.Max(_player.CameraDuration, 0.01f);
            GUILayout.Label($"{_player.CameraTime:F3} / {duration:F2} s     Frame {_player.Frame}   ({_player.FrameRate:0.##} fps)");
            float seek = GUILayout.HorizontalSlider((float)_player.CameraTime, 0f, duration);
            if (Mathf.Abs(seek - (float)_player.CameraTime) > 0.001f) _player.Seek(seek);

            DrawPrecisionTransport();
            GUILayout.BeginHorizontal();
            _player.Loop = GUILayout.Toggle(_player.Loop, "Loop", GUILayout.Width(60));
            GUILayout.Label("Volume", GUILayout.Width(54));
            if (_audio != null)
            {
                _audio.Volume = GUILayout.HorizontalSlider(_audio.Volume, 0f, 1f, GUILayout.Width(120));
            }
            GUILayout.EndHorizontal();

            string audioState = _audio == null
                ? "no audio"
                : (_audio.IsDecoding
                    ? "decoding audio..."
                    : (_audio.IsReady ? $"audio {_audio.Length:F1}s" : (_audio.LastError ?? "loading audio")));
            GUI.enabled = enabled;
            GUILayout.Label(Recording ? "Recording at 1x  /  Transport locked" : audioState);
            DrawMvCameraControls();

            GUILayout.Space(4f);
            GUILayout.BeginHorizontal();
            bool isRec = _recorder != null && _recorder.IsRecording;
            Color prevCol = GUI.color;
            if (isRec) GUI.color = new Color(1f, 0.36f, 0.36f, 1f);
            if (GUILayout.Button(isRec ? $"Stop Rec ({_recorder.RecordedSeconds:F1}s)" : "Record Clip"))
            {
                _deferred = ToggleRecording;
            }
            GUI.color = prevCol;
            if (!isRec && GUILayout.Button(RecordLimit > 0 ? "From MV start" : "Rec Full MV"))
            {
                _deferred = StartRecordingFromMvStart;
            }
            GUILayout.EndHorizontal();
            if (!_showLightingPanel) DrawRecordingOptions();
            if (GUILayout.Button("Export Models"))
                _deferred = () => { _showExportPanel = true; _showLightingPanel = false; };
        }

        private void DrawCharacterDetails()
        {
            float w = 360f;
            GUILayout.BeginArea(new Rect(Screen.width - w - 8, 44, w, Screen.height - 60f), GUI.skin.box);
            _modelScroll = GUILayout.BeginScrollView(_modelScroll, false, false);
            GUILayout.Label("3D Model, Animation & Export");
            GUILayout.Label("Right-drag: Orbit | Mid/Shift+Right: Pan | Scroll: Zoom");

            if (_selectedCharacter != null)
            {
                bool enabled = GUI.enabled;
                GUI.enabled = enabled && !Recording;
                _cast.DrawWardrobe(_selectedCharacter, () => _deferred = RefreshWardrobe);
                GUI.enabled = enabled;
            }
            if (_dancers != null && _dancers.DancerCount > 0)
            {
                _dancers.Studio.Draw(_dancers);
                DrawSceneryTools();
                DrawSpringToggle();
                GameObject modelGo = _dancers.Dancers[0];
                GUILayout.Label($"Model: {modelGo.name}");

                GUILayout.BeginHorizontal();
                if (GUILayout.Button("Export glTF (.glb)"))
                {
                    ExportLoadedModel(modelGo, _dancers.ActiveClip, true);
                }
                if (GUILayout.Button("Export FBX (.fbx)"))
                {
                    ExportLoadedModel(modelGo, _dancers.ActiveClip, false);
                }
                GUILayout.EndHorizontal();

                GUILayout.Space(6f);
                DrawMotionSetControls();
            }
            else
            {
                GUILayout.Label("Pick a character on the left (or open a model in Assets).");
            }

            if (_dancers != null && !string.IsNullOrEmpty(_dancers.LastError))
            {
                GUILayout.Label("error: " + _dancers.LastError);
            }
            GUILayout.EndScrollView();
            GUILayout.EndArea();
        }

        private void DrawExportModelsPanel()
        {
            GUILayout.BeginArea(ExportPanel, GUI.skin.box);
            GUILayout.BeginHorizontal();
            GUILayout.Label("Model import & export");
            GUILayout.FlexibleSpace();
            if (GUILayout.Button("X", GUILayout.Width(26f)))
                _deferred = () => _showExportPanel = false;
            GUILayout.EndHorizontal();

            string expDir = PjskExporter.DefaultExportDirectory();
            GUILayout.BeginHorizontal();
            GUILayout.Label("Folder: " + Shorten(expDir, 40));
            if (GUILayout.Button("Open Folder", GUILayout.Width(94f)))
            {
                try
                {
                    Directory.CreateDirectory(expDir);
                    if (Application.platform == RuntimePlatform.WindowsPlayer || Application.platform == RuntimePlatform.WindowsEditor)
                    {
                        System.Diagnostics.Process.Start("explorer.exe", "\"" + expDir.Replace('/', '\\') + "\"");
                    }
                }
                catch (Exception)
                {
                }
            }
            GUILayout.EndHorizontal();

            _exportIncludeAnim = GUILayout.Toggle(_exportIncludeAnim, "Include animation when available");
            _exportShadowOff = GUILayout.Toggle(_exportShadowOff, "Shadow-Off materials (imports only, unlit)");
            GUILayout.Space(4f);

            var stageRoots = new List<GameObject>();
            if (_player != null && _player.StageRoot != null)
            {
                stageRoots.Add(_player.StageRoot);
                foreach (GameObject deco in _player.StageDecorations)
                {
                    if (deco != null) stageRoots.Add(deco);
                }
            }
            else if (_activeStageOrSceneGo != null)
            {
                stageRoots.Add(_activeStageOrSceneGo);
            }

            var activeDancers = new List<GameObject>();
            if (_dancers != null)
            {
                foreach (GameObject d in _dancers.Dancers)
                {
                    if (d != null && d.activeInHierarchy)
                    {
                        activeDancers.Add(d);
                    }
                }
            }

            _exportScroll = GUILayout.BeginScrollView(_exportScroll, GUILayout.ExpandHeight(true));
            DrawFormatTools();
            DrawEnsembleTools();
            GUILayout.Space(6f);

            if (activeDancers.Count > 0)
            {
                GUILayout.Label($"Characters / Dancers ({activeDancers.Count} active):");
                AnimationClip clip = _exportIncludeAnim && _dancers != null ? _dancers.ActiveClip : null;
                for (int i = 0; i < activeDancers.Count; i++)
                {
                    GameObject d = activeDancers[i];
                    GUILayout.BeginHorizontal();
                    GUILayout.Label(Shorten($"{i + 1}. {d.name}", 22), GUILayout.Width(160f));
                    if (GUILayout.Button("glTF (.glb)"))
                    {
                        ExportLoadedModel(d, clip, true);
                    }
                    if (GUILayout.Button("FBX (.fbx)"))
                    {
                        ExportLoadedModel(d, clip, false);
                    }
                    GUILayout.EndHorizontal();
                }
            }

            if (stageRoots.Count == 0 && activeDancers.Count == 0)
            {
                GUILayout.Label("Load a 3D MV (Songs), Stage/Area (Stages), or Character (Characters) first to export its 3D meshes, rig, and textures.");
            }

            GUILayout.EndScrollView();

            if (!string.IsNullOrEmpty(_lastExportSummary))
            {
                GUILayout.Space(4f);
                GUILayout.Label(_lastExportSummary);
            }
            GUILayout.EndArea();
        }

        private void ExportLoadedModel(GameObject modelGo, AnimationClip clip, bool glb)
        {
            if (modelGo == null) return;
            ExportEnsembleModels(new[] { modelGo }, modelGo.name, clip, glb, false);
        }

        private void ExportEnsembleModels(
            IReadOnlyList<GameObject> roots,
            string baseName,
            AnimationClip clip,
            bool glb,
            bool preserveRootTransforms)
        {
            try
            {
                string dir = PjskExporter.DefaultExportDirectory();
                string ext = glb ? ".glb" : ".fbx";
                string safeName = string.IsNullOrEmpty(baseName) ? "model" : baseName;
                foreach (char c in Path.GetInvalidFileNameChars())
                {
                    safeName = safeName.Replace(c, '_');
                }
                string outPath = Path.Combine(dir, $"{safeName}_{DateTime.Now:HHmmss}{ext}");
                PjskExporter.ExportReport rep;
                if (glb)
                {
                    PjskExporter.ExportGlb(roots, safeName, outPath, clip, preserveRootTransforms, _exportShadowOff, out rep);
                }
                else
                {
                    PjskExporter.ExportFbx(roots, safeName, outPath, clip, preserveRootTransforms, _exportShadowOff, out rep);
                }
                double mb = rep.ByteLength / (1024.0 * 1024.0);
                _lastExportSummary =
                    $"Saved {Path.GetFileName(rep.Path)} ({mb:F2} MB): {rep.MeshCount} meshes, " +
                    $"{rep.VertexCount:N0} verts, {rep.TriangleCount:N0} tris, {rep.TextureCount} tex" +
                    (rep.LightmapCount > 0 ? $" ({rep.LightmapCount} lightmaps)" : string.Empty) +
                    (rep.BlendShapeCount > 0 ? $", {rep.BlendShapeCount} blendshapes" : string.Empty) +
                    (rep.SkinCount > 0 ? $", {rep.SkinCount} skin(s)" : string.Empty) +
                    (rep.HasAnimation ? ", +anim" : string.Empty) +
                    (rep.ShadowOff ? ", shadow-off" : string.Empty);
                _status = _lastExportSummary;
            }
            catch (Exception e)
            {
                _lastExportSummary = "Export failed: " + e.Message;
                _status = _lastExportSummary;
                Debug.LogError($"[ProSek] export failed: {e}");
            }
        }

        private static string Mark(bool ok) => ok ? "yes" : "no";

        private void DrawCardList()
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label("Filter", GUILayout.Width(40));
            _cardFilter = GUILayout.TextField(_cardFilter ?? string.Empty, GUILayout.Width(180));
            _showOnlyCachedCards = GUILayout.Toggle(_showOnlyCachedCards, "cached", GUILayout.Width(64));
            GUILayout.EndHorizontal();

            _cardScroll = GUILayout.BeginScrollView(_cardScroll, GUILayout.ExpandHeight(true));
            foreach (CardInfo card in _cardView)
            {
                Color prev = GUI.color;
                GUI.color = card.cached ? Color.white : new Color(1f, 1f, 1f, 0.45f);
                if (GUILayout.Button($"{card.id,5}  {card.prefix}"))
                {
                    CardInfo picked = card;
                    _deferred = () => ShowCard(picked);
                }
                GUI.color = prev;
            }
            if (_cardView.Count == 0) GUILayout.Label("(nothing matches)");
            GUILayout.EndScrollView();
        }

        private void ShowCard(CardInfo card)
        {
            StopPlayback();
            ClearLive2D();
            _mode = Mode.Cards;
            if (_freeCamera != null) _freeCamera.enabled = false;

            if (_cards == null)
            {
                _cards = gameObject.GetComponent<CardBrowser>() ?? gameObject.AddComponent<CardBrowser>();
                _cards.Initialize(_loader);
            }
            _cards.Show(card);
            _status = _cards.HasCard ? $"{card.prefix} ({card.rarity}, {card.attr})" : "card failed: " + _cards.LastError;
        }

        private void DrawCardDetails()
        {
            if (_cards == null || !_cards.HasCard) return;
            var area = new Rect(336f, 44f, Screen.width - 344f, Screen.height - 52f);
            _cards.Draw(area);
        }

        private void DrawLive2DList()
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label("Filter", GUILayout.Width(40));
            _live2dFilter = GUILayout.TextField(_live2dFilter ?? string.Empty, GUILayout.Width(180));
            _showOnlyCachedLive2D = GUILayout.Toggle(_showOnlyCachedLive2D, "cached", GUILayout.Width(64));
            GUILayout.EndHorizontal();

            _live2dScroll = GUILayout.BeginScrollView(_live2dScroll, GUILayout.ExpandHeight(true));
            foreach (Live2DInfo model in _live2dView)
            {
                Color prev = GUI.color;
                GUI.color = model.cached ? Color.white : new Color(1f, 1f, 1f, 0.45f);
                if (GUILayout.Button($"{CharacterName(model.characterId),-12} {model.assetName}"))
                {
                    Live2DInfo picked = model;
                    _deferred = () =>
                    {
                        _live2dSelected = picked;
                        LoadLive2D(picked);
                    };
                }
                GUI.color = prev;
            }
            if (_live2dView.Count == 0) GUILayout.Label("(nothing matches)");
            GUILayout.EndScrollView();
        }

        private void DrawLive2DDetails()
        {
            float w = 340f;
            GUILayout.BeginArea(new Rect(Screen.width - w - 8, 44, w, Screen.height - 60f), GUI.skin.box);
            _liveDetailsScroll = GUILayout.BeginScrollView(_liveDetailsScroll, false, false);
            GUILayout.Label("Live2D viewer");
            if (_live2dSelected == null)
            {
                GUILayout.Label("Pick a costume. Right-drag orbits, scroll zooms.");
            }
            else
            {
                GUILayout.Label($"{CharacterName(_live2dSelected.characterId)}  {_live2dSelected.assetName}");
                GUILayout.Label($"cached: {Mark(_live2dSelected.cached)}   bundle: {_live2dSelected.bundle}");
                if (_live2d != null && _live2d.IsLoaded)
                {
                    GUILayout.Label($"drawables: {_live2d.DrawableCount}   textures: {_live2d.TextureCount}");
                    GUILayout.Label($"parameters: {_live2d.ParameterCount}   masked: {_live2d.MaskedDrawableCount}");
                }
                if (GUILayout.Button(_live2d != null && _live2d.IsLoaded ? "Reload" : "Load"))
                {
                    Live2DInfo picked = _live2dSelected;
                    _deferred = () => LoadLive2D(picked);
                }
                if (_live2d != null && !string.IsNullOrEmpty(_live2d.LastError))
                {
                    GUILayout.Label("error: " + _live2d.LastError);
                }
            }
            DrawScenarioTools();
            if (_scenario == null) DrawCubismTools();
            GUILayout.EndScrollView();
            GUILayout.EndArea();
        }

        private void LoadLive2D(Live2DInfo info)
        {
            if (_loader == null || info == null) return;
            OpenArbitraryLive2D(info.bundle);
        }

        private void OpenArbitraryLive2D(string bundleName)
        {
            StopPlayback();
            _mode = Mode.Live2D;
            if (_player != null) _player.UnloadStage();
            if (_dancers != null && _dancers.DancerCount > 0) _dancers.Clear();
            if (_freeCamera != null) _freeCamera.enabled = true;

            _live2d = gameObject.GetComponent<Live2DViewer>() ?? gameObject.AddComponent<Live2DViewer>();
            bool ok = _live2d.Load(_loader, bundleName);
            _status = ok ? $"Live2D {bundleName}: {_live2d.DrawableCount} drawables" : "Live2D failed: " + _live2d.LastError;
            if (ok) FocusOnLive2D();
        }

        private void OpenArbitraryModel(string bundleName)
        {
            StopPlayback();
            ClearLive2D();
            _mode = Mode.Characters;
            _selectedCharacter = null;
            if (_player != null) _player.UnloadStage();
            if (_freeCamera != null) _freeCamera.enabled = true;

            _dancers = gameObject.GetComponent<CharacterPlayer>() ?? gameObject.AddComponent<CharacterPlayer>();
            _dancers.Initialize(_loader, _master);
            bool ok = _dancers.LoadArbitraryModelBundle(bundleName);
            _status = ok ? $"Loaded model {bundleName}" : $"Model load failed: {_dancers.LastError}";
            FocusOnDancer();
        }

        private void OpenArbitraryTextures(string bundleName)
        {
            StopPlayback();
            ClearLive2D();
            _mode = Mode.Cards;
            if (_freeCamera != null) _freeCamera.enabled = false;

            _cards = gameObject.GetComponent<CardBrowser>() ?? gameObject.AddComponent<CardBrowser>();
            _cards.Initialize(_loader);
            _cards.ShowBundle(bundleName, bundleName);
            _status = _cards.HasCard ? $"Textures: {bundleName}" : $"Texture load failed: {_cards.LastError}";
        }

        private void OpenArbitraryAnimation(string bundleName)
        {
            _mode = Mode.Characters;
            if (_dancers == null || _dancers.DancerCount == 0)
            {
                _dancers = gameObject.GetComponent<CharacterPlayer>() ?? gameObject.AddComponent<CharacterPlayer>();
                _dancers.Initialize(_loader, _master);
                _dancers.LoadDancers(0, new[] { 21 }, false);
                FocusOnDancer();
            }
            int n = _dancers.LoadAnimationBundle(bundleName);
            _motionExpanded = true;
            _motionTab = _dancers.MotionSets.Count > 0 ? 1 : 2;
            _motionPage = 0;
            _motionQuery = "";
            _status = n > 0 ? $"Loaded {n} clip(s) from {bundleName}" : $"Animation failed: {_dancers.LastError}";
        }

        private void ClearLive2D()
        {
            StopScenario();
            if (_live2d != null && _live2d.IsLoaded) _live2d.Clear();
        }

        private void FocusOnLive2D()
        {
            _pivot = Vector3.zero;
            _distance = 3.0f;
            _yaw = 0f;
            _pitch = 0f;
            UpdateFreeCamera();
        }

        private void LoadCharacter(CharacterInfo character)
        {
            StopPlayback();
            ClearLive2D();
            _mode = Mode.Characters;
            _selectedCharacter = character;

            // The standalone scenery picker owns its root independently of the model.
            if (_freeCamera != null) _freeCamera.enabled = true;

            _dancers = gameObject.GetComponent<CharacterPlayer>() ?? gameObject.AddComponent<CharacterPlayer>();
            _dancers.Initialize(_loader, _master);
            int loaded = _dancers.LoadDancers(0, new[] { character.id }, false, _cast);
            _status = loaded > 0 ? $"loaded {character.FullName}" : $"no 3D model on disk for {character.FullName}";
            FocusOnDancer();
        }

        private void FocusOnDancer()
        {
            _pivot = new Vector3(0f, 1.0f, 0f);
            _distance = 3.4f;
            _yaw = 180f;
            _pitch = 4f;
            UpdateFreeCamera();
        }

        private string SelectedVocalSuffix(SongInfo song)
        {
            if (song == null || song.vocals == null || song.vocals.Length == 0)
            {
                return null;
            }
            int idx = Mathf.Clamp(_selectedVocalIdx, 0, song.vocals.Length - 1);
            return song.vocals[idx].assetbundleName;
        }

        private void PlaySelected()
        {
            if (_player == null || _selected == null || !CanPreview(_selected)) return;

            if (_video && _video.IsExtracting) StopVideo();
            ClearFormatPreview();
            _audioOnlyMode = false;
            RememberSelection();
            ClearLive2D();
            _assetBrowser?.StopAudio();
            if (!LoadVisuals())
            {
                AbortVisualLoad();
                return;
            }
            float startAt = _player.StartTime;
            LoadAudioFor(_selected, 0f, false, true, startAt);
            _player.Seek(startAt);
            _player.Play();
        }

        private void AbortVisualLoad()
        {
            bool hadCamera = _player.IsLoaded;
            StopPlayback();
            if (!hadCamera)
            {
                // The stage can be partially constructed even when PlayCamera failed.
                _player.UnloadStage();
                if (_dancers) _dancers.Clear();
            }
        }

        private bool LoadVisuals()
        {
            try { return LoadVisualSet(); }
            catch (Exception ex)
            {
                _status = $"MV {VisualId:0000} unavailable: {ex.Message}";
                Debug.LogWarning("[ProSek] " + _status);
                return false;
            }
        }

        private bool LoadVisualSet()
        {
            ResetSceneryTools();
            int id = VisualId;
            bool userOverrodeStage = _branchId == 0 && IsCustomStage(_selected);
            int stageToUse = _branchId > 0 ? _branchStage : _selectedStageOverrideId;
            if (!_player.LoadSongStage(id, stageToUse, userOverrodeStage))
            {
                _status = "Stage load failed: " + _player.LastError;
                return false;
            }
            _player.LoadStageAccessories(id);
            _player.PlayStageClips(id);
            _player.LoadEffectTimeline(id);
            _player.LoadLightTimeline(id);
            if (!_player.PlayCamera(id))
            {
                _status = "Camera load failed: " + _player.LastError;
                return false;
            }

            _player.AttachCameraToBinding();

            if (_dancers == null)
            {
                _dancers = gameObject.GetComponent<CharacterPlayer>() ?? gameObject.AddComponent<CharacterPlayer>();
                _dancers.Initialize(_loader, _master);
            }
            // A child has its own slot order. Never apply the parent's saved looks to it.
            _dancers.Cast = _branchId == 0 ? _cast : null;
            int dancers = 0;
            if (_branchId > 0 || _selected.characterCached) dancers = _dancers.LoadDancers(id, VisualCast);
            else _dancers.Clear();
            if (_branchId > 0 && dancers == 0) { _status = "Alternate cast unavailable"; return false; }
            _player.AddSink(_dancers);
            if (_freeCamera) _freeCamera.enabled = false;
            _status = _dancers.Cast?.Error ?? $"{_selected.title}: MV {id:0000}, {StageLabel(stageToUse)}, {dancers} dancer(s)";
            return true;
        }

        private void PlayAudioOnly()
        {
            if (_selected == null) return;
            StopPlayback();
            _audioOnlyMode = true;
            LoadListening(true, 0f);
            _status = "Playing audio: " + _selected.title;
        }

        private void LoadAudioFor(
            SongInfo song,
            float offset,
            bool playImmediately,
            bool attachToPlayer,
            float startTime = 0f)
        {
            if (_audio == null)
            {
                _audio = gameObject.GetComponent<PjskAudio>() ?? gameObject.AddComponent<PjskAudio>();
            }
            _audio.AudioOffset = offset;
            _audio.PlaybackRate = attachToPlayer ? _player.PlaybackRate : 1f;
            if (attachToPlayer)
            {
                _player.AddSink(_audio);
            }
            else
            {
                _player?.RemoveSink(_audio);
            }
            string suffix = SelectedVocalSuffix(song);
            if (string.IsNullOrEmpty(suffix))
            {
                _audio.Unload();
                _status = song.title + ": no vocal bundle for this song";
                return;
            }
            StartCoroutine(_audio.LoadCoroutine(_store, _loader, suffix, playImmediately, startTime));
        }

        private void Play2DMV(string variant)
        {
            if (_selected == null || _store == null) return;
            StopPlayback();
            _mode = Mode.Songs;
            string bundle = variant == "original_mv" ? _selected.originalMvBundle : _selected.sekaiMvBundle;
            _video = gameObject.GetComponent<PjskVideoPlayer>() ?? gameObject.AddComponent<PjskVideoPlayer>();
            _video.PlaybackFailed -= VideoFailed;
            _video.PlaybackFailed += VideoFailed;
            SongInfo targetSong = _selected;
            StartCoroutine(_video.EnsureAndPlayCoroutine(
                _store,
                bundle,
                targetSong.id,
                variant,
                msg => _status = msg,
                ok =>
                {
                    if (ok)
                    {
                        (variant == "original_mv" ? _originals : _videos).Add(targetSong.id);
                        _status = $"Playing {variant}: {targetSong.title}";
                        LoadAudioFor(targetSong, 0f, false, false);
                    }
                    else
                    {
                        _status = "2D MV failed: " + _video.LastError;
                    }
                }));
        }

        private void VideoFailed(string message)
        {
            if (Recording) StopRecordingNow();
            if (_audio) _audio.Unload();
            _status = "Movie playback failed: " + message;
        }

        private void StopVideo()
        {
            if (_video != null && _video.IsOpen && Recording) StopRecordingNow();
            if (_video != null) _video.Stop();
            if (_audio != null && !_player.IsLoaded) _audio.Unload();
        }

        private void StopPlayback()
        {
            ExitPhotoMode();
            StopScenario();
            if (_dancers && _dancers.MotionCameraActive) _dancers.SetMotionCamera(null);
            if (_mode != Mode.Characters || (_player && _player.IsLoaded)) ResetSceneryTools();
            ClearFormatPreview();
            if (_recorder != null && _recorder.IsRecording)
            {
                StopRecordingNow();
            }
            _audioOnlyMode = false;
            StopVideo();
            if (_player != null)
            {
                bool wasMv = _player.IsLoaded;
                if (_dancers != null) _player.RemoveSink(_dancers);
                if (_audio != null)
                {
                    _player.RemoveSink(_audio);
                    _audio.Unload();
                }
                _player.StopCamera();
                if (wasMv)
                {
                    _player.UnloadStage();
                    if (_dancers) _dancers.Clear();
                }
            }
            if (_freeCamera != null) _freeCamera.enabled = true;
        }

        private void OnDisable()
        {
            _deferred = null;
            if (Recording)
            {
                try { EndCaptureTransport(); }
                finally { _recorder.StopRecordingBlocking(); }
            }
            ExitPhotoMode();
            StopScenario();
            ResetSceneryTools();
            ClearFormatPreview();
        }

        private void OnDestroy()
        {
            _cast?.CancelAll();
            _loader?.ClearSetups();
        }
    }
}
