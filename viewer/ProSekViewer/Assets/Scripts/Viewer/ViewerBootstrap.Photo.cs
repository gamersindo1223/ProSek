using System;
using System.IO;
using UnityEngine;

namespace ProSek.Viewer
{
    public partial class ViewerBootstrap
    {
        private PhotoSession _photo;
        private bool _photoActive => _photo != null;
        private bool _photoHideTools, _photoSpeedOpen, _photoLightOpen;
        private PhotoBackground? _photoPicking;
        private string _photoWidth = "1920", _photoHeight = "1080", _photoPath = "", _photoMessage, _photoSaved;
        private Vector2 _photoScroll;
        private Vector3 _photoTarget;
        private float _photoLightYaw, _photoLightPitch, _photoAmbient, _photoRoll;
        private float PhotoMoveSpeed { get; set; } = 1f;
        private float PhotoTurnSpeed { get; set; } = 1f;
        private float PhotoZoomSpeed { get; set; } = 1f;
        private static readonly string[] PhotoModes = { "Scene", "Solid", "Alpha", "Image", "Sky" };
        private Rect PhotoPanel => new Rect(Mathf.Max(0f, Screen.width - 328f), 8f,
            Mathf.Min(320f, Screen.width), Mathf.Max(1f, Screen.height - 16f));

        private bool CanTakePhoto => !Recording && !(_recorder && _recorder.IsFinalizing) &&
            !(_video && _video.IsOpen) && !_audioOnlyMode && !_portraitBatch && _preview == null &&
            _mode != Mode.Cards && _mode != Mode.Audio && _mode != Mode.Live2D &&
            !(_showCast && _cast.IsModalOpen) && DisplayCamera;

        private void EnterPhotoMode()
        {
            if (_photoActive || !CanTakePhoto) return;
            _photo = new PhotoSession(DisplayCamera, _player, _dancers, _keyLight, _characterScenery?.Root);
            try
            {
                _photo.Begin();
                _photoHideTools = false;
                _photoPicking = null;
                _photoMessage = null;
                _photoSaved = null;
                _photoScroll = Vector2.zero;
                _photoLightYaw = _lightYaw;
                _photoLightPitch = _lightPitch;
                _photoAmbient = _ambientLevel;
                _photo.Solid = new Color(_bgColor.r, _bgColor.g, _bgColor.b, 0);
                PhotoAim();
                UpdatePhotoFrame();
                GUIUtility.keyboardControl = 0;
            }
            catch (Exception e)
            {
                ExitPhotoMode();
                _status = "Photo mode: " + e.Message;
            }
        }

        private void ExitPhotoMode()
        {
            if (!_photoActive) return;
            var session = _photo;
            _photo = null;
            _deferred = null;
            session.Dispose();
            GUIUtility.keyboardControl = 0;
        }

        // A modal input path: do not allow playback, pose picks or scene changes to race a still.
        private bool PhotoHotkeys()
        {
            bool typing = GUIUtility.keyboardControl != 0;
            if (!_photoActive)
            {
                if (typing || GUIUtility.hotControl != 0 || !Input.GetKeyDown(KeyCode.F8) || !CanTakePhoto || _deferred != null) return false;
                EnterPhotoMode();
                return true;
            }
            if (!_photo.Camera || (!typing && GUIUtility.hotControl == 0 &&
                (Input.GetKeyDown(KeyCode.Escape) || Input.GetKeyDown(KeyCode.F8))))
            {
                ExitPhotoMode();
                return true;
            }
            if (typing && Input.GetKeyDown(KeyCode.Escape)) { GUIUtility.keyboardControl = 0; return true; }
            if (!typing && GUIUtility.hotControl == 0)
            {
                if (Input.GetKeyDown(KeyCode.H) || Input.GetKeyDown(KeyCode.F1)) _photoHideTools = !_photoHideTools;
                if (Input.GetKeyDown(KeyCode.F10))
                {
                    if (!PhotoSize(out _, out _)) _photoHideTools = false;
                    else _deferred = SavePhoto;
                }
                if (Input.GetKeyDown(KeyCode.F12)) _deferred = CaptureCleanScreenshotNow;
            }
            UpdatePhotoFrame();
            var mouse = new Vector2(Input.mousePosition.x, Screen.height - Input.mousePosition.y);
            bool pointer = GUIUtility.hotControl == 0 && (_photoHideTools || !PhotoPanel.Contains(mouse));
            if (pointer && (Input.GetMouseButtonDown(0) || Input.GetMouseButtonDown(1) || Input.GetMouseButtonDown(2)))
                GUIUtility.keyboardControl = 0;
            if (typing || GUIUtility.hotControl != 0) return true;

            Transform tr = _photo.Camera.transform;
            bool boost = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);
            float Key(KeyCode k) => Input.GetKey(k) ? 1 : 0;
            var fly = new Vector3(Key(KeyCode.D) - Key(KeyCode.A), Key(KeyCode.X) - Key(KeyCode.Z), Key(KeyCode.W) - Key(KeyCode.S));
            Vector3 move = Vector3.ClampMagnitude(fly, 1) * ((boost ? 9f : 2.5f) * Mathf.Min(.1f, Time.unscaledDeltaTime) * PhotoMoveSpeed);
            Vector3 position = tr.position;
            Quaternion rotation = tr.rotation;
            float distance = Vector3.Distance(position, _photoTarget);
            if (pointer)
            {
                move.z += Input.mouseScrollDelta.y * (boost ? 1 : .25f) * PhotoZoomSpeed;
                float x = Input.GetAxis("Mouse X"), y = Input.GetAxis("Mouse Y");
                if (Input.GetMouseButton(2) || (boost && Input.GetMouseButton(1)))
                    move += new Vector3(-x, -y, 0) * (.055f * PhotoMoveSpeed);
                else if (Input.GetMouseButton(1) && (x != 0 || y != 0))
                {
                    var angles = rotation.eulerAngles;
                    float pitch = Mathf.Clamp(Mathf.DeltaAngle(0, angles.x) - y * 2.4f * PhotoTurnSpeed, -89.9f, 89.9f);
                    rotation = Quaternion.Euler(pitch, angles.y + x * 2.4f * PhotoTurnSpeed, _photoRoll);
                    if (!_player || !_player.IsLoaded) position = _photoTarget - rotation * Vector3.forward * distance;
                }
            }
            if (move.sqrMagnitude > 0 || !rotation.Equals(tr.rotation))
            {
                position += rotation * move;
                _photoTarget = position + rotation * Vector3.forward * Mathf.Max(.05f, distance - move.z);
                _photo.SetShot(new Pose(position, rotation), _photo.Camera.fieldOfView);
            }
            return true;
        }

        private void PhotoAim()
        {
            var tr = _photo.Camera.transform;
            _photoRoll = Mathf.DeltaAngle(0, tr.eulerAngles.z);
            float d = _player && _player.IsLoaded ? 3f : Mathf.Max(.2f, _distance);
            _photoTarget = tr.position + tr.forward * d;
        }

        private void PhotoPreset(int preset)
        {
            if (!_photoActive) return;
            if (preset == 0) { _photo.ResetShot(); PhotoAim(); return; }
            Vector3 origin = _pivot - Vector3.up * _pivot.y;
            if (_photo.HasCast)
            {
                foreach (var dancer in _dancers.Dancers)
                    if (dancer && dancer.activeInHierarchy) { origin = dancer.transform.position; break; }
            }
            bool face = preset == 1, wide = preset == 3;
            _photoTarget = wide ? Vector3.up * 1.7f : origin + Vector3.up * (face ? 1.45f : .98f);
            _photoRoll = 0f;
            var rotation = Quaternion.Euler(wide ? 12 : 3, 180, 0);
            float distance = wide ? 17f : face ? 1f : 2.9f;
            _photo.SetShot(new Pose(_photoTarget - rotation * Vector3.forward * distance, rotation), face ? 31f : 43f);
        }

        private bool PhotoSize(out int w, out int h)
        {
            int.TryParse(_photoWidth, out w);
            int.TryParse(_photoHeight, out h);
            return PhotoCapture.ValidSize(w, h) && Mathf.Max(w, h) <= SystemInfo.maxTextureSize;
        }

        private void UpdatePhotoFrame()
        {
            if (!PhotoSize(out int w, out int h)) return;
            float aspect = (float)w / h;
            float width = Mathf.Max(1, Screen.width - (_photoHideTools ? 0 : PhotoPanel.width + 16));
            float height = Mathf.Max(1, Screen.height);
            float x = Mathf.Min(width, height * aspect), y = x / aspect;
            _photo.Frame(new Rect((width - x) * .5f / Mathf.Max(Screen.width, 1), (height - y) * .5f / height,
                x / Mathf.Max(Screen.width, 1), y / height), aspect);
        }

        private void SavePhoto()
        {
            if (!_photoActive || !PhotoSize(out int w, out int h)) return;
            try
            {
                UpdatePhotoFrame();
                _photoSaved = PhotoCapture.Save(_photo.Camera, _photo.Prop, w, h,
                    _photo.Background == PhotoBackground.Alpha, ActiveCaptureTag());
                _status = _photoMessage = "Saved " + Path.GetFileName(_photoSaved);
            }
            catch (Exception ex)
            {
                _photoHideTools = false;
                _photoMessage = "Photo not saved: " + ex.Message;
            }
        }

        private void DrawPhotoTools()
        {
            if (!_photoActive)
            {
                bool enabled = GUI.enabled;
                GUI.enabled = enabled && CanTakePhoto;
                if (GUILayout.Button("Photo mode   /   F8")) _deferred = EnterPhotoMode;
                GUI.enabled = enabled;
                return;
            }
            if (!_photo.Camera) return;
            // Only mask the unused viewport. Never draw this matte or any overlay into the PNG.
            Rect r = _photo.Camera.pixelRect;
            Color color = GUI.color;
            GUI.color = Color.black;
            GUI.DrawTexture(new Rect(0, 0, Screen.width, Screen.height - r.yMax), Texture2D.whiteTexture);
            GUI.DrawTexture(new Rect(0, Screen.height - r.yMin, Screen.width, r.yMin), Texture2D.whiteTexture);
            GUI.DrawTexture(new Rect(0, 0, r.xMin, Screen.height), Texture2D.whiteTexture);
            GUI.DrawTexture(new Rect(r.xMax, 0, Screen.width - r.xMax, Screen.height), Texture2D.whiteTexture);
            GUI.color = color;
            if (_photoHideTools) return;
            GUILayout.BeginArea(PhotoPanel, GUI.skin.box);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Hide  H")) _deferred = () => { GUIUtility.keyboardControl = 0; _photoHideTools = true; };
            if (GUILayout.Button("Exit  Esc")) _deferred = ExitPhotoMode;
            bool enabledBefore = GUI.enabled;
            GUI.enabled = enabledBefore && PhotoSize(out _, out _);
            GUI.color = Color.cyan;
            if (GUILayout.Button("Save PNG  F10")) _deferred = SavePhoto;
            GUI.enabled = enabledBefore;
            GUI.color = color;
            GUILayout.EndHorizontal();
            _photoScroll = GUILayout.BeginScrollView(_photoScroll);
            if (!string.IsNullOrEmpty(_photoMessage)) GUILayout.Label(_photoMessage);
            if (_photoSaved != null && GUILayout.Button("Show last photo in folder")) _deferred = () => RevealRecording(_photoSaved);
            DrawPhotoSize();
            DrawPhotoBackground();
            DrawPhotoComposition();
            if (GUILayout.Button((_photoLightOpen ? "−" : "+") + "  Lighting")) _deferred = () => _photoLightOpen = !_photoLightOpen;
            if (_photoLightOpen) DrawPhotoLight();
            if (GUILayout.Button((_photoSpeedOpen ? "−" : "+") + "  Camera sensitivity")) _deferred = () => _photoSpeedOpen = !_photoSpeedOpen;
            if (_photoSpeedOpen)
            {
                PhotoMoveSpeed = PhotoSlider("Move", PhotoMoveSpeed, .05f, 4);
                PhotoTurnSpeed = PhotoSlider("Turn", PhotoTurnSpeed, .05f, 4);
                PhotoZoomSpeed = PhotoSlider("Zoom", PhotoZoomSpeed, .05f, 4);
                if (GUILayout.Button("Reset sensitivity")) PhotoMoveSpeed = PhotoTurnSpeed = PhotoZoomSpeed = 1;
            }
            GUILayout.Label("RMB turn   /   MMB pan   /   Wheel dolly\nWASD move   /   Z X down, up   /   Shift boost");
            GUILayout.EndScrollView();
            GUILayout.EndArea();
        }

        private void DrawPhotoSize()
        {
            void Size(int w, int h) { _photoWidth = w.ToString(); _photoHeight = h.ToString(); GUIUtility.keyboardControl = 0; }
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("16:9")) Size(1920, 1080);
            if (GUILayout.Button("9:16")) Size(1080, 1920);
            if (GUILayout.Button("1:1")) Size(2048, 2048);
            if (GUILayout.Button("4:5")) Size(1600, 2000);
            if (GUILayout.Button("4K")) Size(3840, 2160);
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            GUILayout.Label("Pixels", GUILayout.Width(41));
            _photoWidth = GUILayout.TextField(_photoWidth, 5, GUILayout.Width(64));
            GUILayout.Label("×", GUILayout.Width(13));
            _photoHeight = GUILayout.TextField(_photoHeight, 5, GUILayout.Width(64));
            if (GUILayout.Button("Swap"))
            {
                (_photoWidth, _photoHeight) = (_photoHeight, _photoWidth);
                GUIUtility.keyboardControl = 0;
            }
            GUILayout.EndHorizontal();
            if (!PhotoSize(out _, out _)) GUILayout.Label("Use 16–8192 px per side, up to 16 MP.");
        }

        private void DrawPhotoBackground()
        {
            var session = _photo;
            var selected = (PhotoBackground)GUILayout.Toolbar((int)session.Background, PhotoModes);
            if (selected != session.Background) _deferred = () => SelectPhotoBackground(selected);
            if (_photoPicking.HasValue)
            {
                GUILayout.Label(_photoPicking == PhotoBackground.Image ? "Local JPG or PNG" : "Local 360° panorama (2:1)");
                _photoPath = GUILayout.TextField(_photoPath);
                GUILayout.BeginHorizontal();
#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
                if (GUILayout.Button("Browse…")) _deferred = PickPhotoImage;
#endif
                if (GUILayout.Button("Load")) _deferred = () => SelectPhotoBackground(_photoPicking.Value, true);
                if (GUILayout.Button("Cancel")) _deferred = () => { _photoPicking = null; GUIUtility.keyboardControl = 0; };
                GUILayout.EndHorizontal();
            }
            if (session.Background == PhotoBackground.Alpha) GUILayout.Label("Transparent PNG · no post effects");
            if (session.Background == PhotoBackground.Solid)
            {
                Color c = session.Solid;
                c.r = PhotoSlider("Red", c.r, 0, 1);
                c.g = PhotoSlider("Green", c.g, 0, 1);
                c.b = PhotoSlider("Blue", c.b, 0, 1);
                if (c != session.Solid) { session.Solid = c; session.SetBackground(PhotoBackground.Solid); }
            }
            if (session.Background == PhotoBackground.Image || session.Background == PhotoBackground.Skybox)
            {
                if (session.Background == PhotoBackground.Skybox && session.Panorama)
                {
                    float angle = PhotoSlider("Sky yaw", session.SkyRotation, -180, 180);
                    if (angle != session.SkyRotation) { session.SkyRotation = angle; session.SetBackground(session.Background); }
                }
                if (GUILayout.Button(session.Background == PhotoBackground.Image ? "Change image…" : "Load 360° panorama…"))
                    _deferred = () => _photoPicking = session.Background;
                if (session.Background == PhotoBackground.Skybox && session.Panorama && GUILayout.Button("Use gradient sky"))
                    _deferred = () => { session.Panorama = false; session.SetBackground(PhotoBackground.Skybox); };
            }
            if (session.HasStage)
            {
                bool hide = GUILayout.Toggle(session.HideStage, "Hide stage, effects and camera props");
                if (hide != session.HideStage) _deferred = () => session.SetStageHidden(hide);
            }
        }

#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
        private void PickPhotoImage()
        {
            try
            {
                string path = WinFolderPicker.PickFile("Photo background", "Images\0*.jpg;*.jpeg;*.png\0\0");
                if (string.IsNullOrEmpty(path)) return;
                _photoPath = path;
                SelectPhotoBackground(_photoPicking.Value, true);
            }
            catch (Exception ex) { _photoMessage = ex.Message; }
        }
#endif

        private void SelectPhotoBackground(PhotoBackground mode, bool load = false)
        {
            if (!_photoActive) return;
            try
            {
                if (load)
                {
                    _photo.LoadImage(_photoPath);
                    _photo.Panorama = mode == PhotoBackground.Skybox;
                }
                else if (mode == PhotoBackground.Image && !_photo.HasImage)
                {
                    _photoPicking = mode;
                    return;
                }
                _photoPicking = null;
                bool changed = _photo.Background != mode;
                _photo.SetBackground(mode);
                if (changed) _photo.SetStageHidden(_photo.HasCast && mode != PhotoBackground.Scene);
                GUIUtility.keyboardControl = 0;
                _photoMessage = null;
            }
            catch (Exception ex) { _photoMessage = ex.Message; }
        }

        private static float PhotoSlider(string title, float value, float low, float high)
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label($"{title}  {value:0.00}", GUILayout.Width(116));
            float next = GUILayout.HorizontalSlider(value, Mathf.Min(value, low), Mathf.Max(value, high));
            GUILayout.EndHorizontal();
            return next;
        }

        private void DrawPhotoComposition()
        {
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Original")) _deferred = () => PhotoPreset(0);
            if (GUILayout.Button("Face")) _deferred = () => PhotoPreset(1);
            if (GUILayout.Button("Full")) _deferred = () => PhotoPreset(2);
            if (GUILayout.Button("Wide")) _deferred = () => PhotoPreset(3);
            GUILayout.EndHorizontal();
            Camera camera = _photo.Camera;
            Vector3 position = camera.transform.position;
            float lens = PhotoSlider("FOV", camera.fieldOfView, 4, 125);
            float roll = PhotoSlider("Roll", _photoRoll, -180, 180);
            float eye = PhotoSlider("Camera Y", position.y, -2, 8);
            float aim = PhotoSlider("Target Y", _photoTarget.y, -2, 8);
            if (eye == position.y && aim == _photoTarget.y && roll == _photoRoll && lens == camera.fieldOfView) return;
            position.y = eye;
            _photoTarget.y = aim;
            _photoRoll = roll;
            var direction = _photoTarget - position;
            var rotation = direction.sqrMagnitude < .000001f ? camera.transform.rotation :
                Quaternion.LookRotation(direction) * Quaternion.AngleAxis(roll, Vector3.forward);
            _photo.SetShot(new Pose(position, rotation), lens);
        }

        private void DrawPhotoLight()
        {
            if (_keyLight)
            {
                _keyLight.intensity = PhotoSlider("Intensity", _keyLight.intensity, 0, 3);
                float yaw = PhotoSlider("Yaw", _photoLightYaw, -180, 180);
                float pitch = PhotoSlider("Pitch", _photoLightPitch, -90, 90);
                if (yaw != _photoLightYaw || pitch != _photoLightPitch)
                {
                    _photoLightPitch = pitch;
                    _photoLightYaw = yaw;
                    _keyLight.transform.rotation = Quaternion.Euler(pitch, yaw, 0);
                }
            }
            float ambient = PhotoSlider("Ambient", _photoAmbient, 0, 2);
            if (ambient != _photoAmbient) PjskMaterialRemap.Ambient = _photoAmbient = ambient;
        }
    }
}
