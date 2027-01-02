using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace ProSek.Viewer
{
    public partial class LivePvPlayer
    {
        internal Camera PhotoPropCamera => _propCamera;
        internal IEnumerable<GameObject> PhotoScenery()
        {
            yield return _stageRoot;
            foreach (var root in _stageAccessories) yield return root;
            yield return _effectsRoot;
            foreach (var effect in _effectClips) yield return effect.Instance;
        }
    }

    internal enum PhotoBackground { Scene, Solid, Alpha, Image, Skybox }

    /// <summary>All temporary viewer overrides belong to a single, cancelable session.</summary>
    internal sealed class PhotoSession : IDisposable
    {
        private readonly struct View
        {
            private readonly Camera _camera;
            private readonly Rect _rect;
            private readonly float _aspect;
            private readonly bool _autoAspect;
            internal readonly Pose Pose;
            internal readonly float Lens;
            internal readonly Color Background;
            internal readonly CameraClearFlags Clear;

            internal View(Camera camera)
            {
                _camera = camera;
                _rect = camera.rect;
                _aspect = camera.aspect;
                camera.ResetAspect();
                _autoAspect = Mathf.Approximately(camera.aspect, _aspect);
                if (!_autoAspect) camera.aspect = _aspect;
                Pose = new Pose(camera.transform.position, camera.transform.rotation);
                Lens = camera.fieldOfView;
                Background = camera.backgroundColor;
                Clear = camera.clearFlags;
            }

            internal void Restore()
            {
                if (!_camera) return;
                _camera.rect = _rect;
                if (_autoAspect) _camera.ResetAspect();
                else _camera.aspect = _aspect;
                _camera.backgroundColor = Background;
                _camera.clearFlags = Clear;
                _camera.transform.SetPositionAndRotation(Pose.position, Pose.rotation);
                _camera.fieldOfView = Lens;
            }
        }

        internal readonly Camera Camera, Prop;
        internal readonly Light Key;
        internal readonly LivePvPlayer Player;
        private readonly CharacterPlayer _actors;
        private readonly GameObject _scenery;
        private readonly View _view, _propView;
        private readonly bool _playing, _manual, _standalone;
        private readonly double _time;
        private readonly float _clipTime, _timeScale, _intensity;
        private readonly Quaternion _orientation;
        private readonly Color _ambient;
        private readonly Skybox _previousSky;
        private readonly Material _skyMaterial;
        private readonly bool _skyEnabled;
        private readonly List<Renderer> _hidden = new List<Renderer>();
        private Skybox _sky;
        private Material _backdrop;
        private Texture2D _image;
        private bool _disposed;
        internal bool HasImage => _image;
        internal bool HasCast => _actors && _actors.HasDancer;
        internal bool HasStage => _scenery || (Player && (Player.StageRoot || Player.IsLoaded));
        internal bool HideStage { get; private set; }
        internal float SkyRotation;
        internal bool Panorama;
        internal PhotoBackground Background;
        internal Color Solid;

        internal PhotoSession(Camera camera, LivePvPlayer player, CharacterPlayer actors, Light key, GameObject scenery = null)
        {
            Camera = camera;
            Player = player;
            Prop = player && player.IsLoaded ? player.PhotoPropCamera : null;
            Key = key;
            _actors = actors;
            _scenery = scenery;
            _view = new View(camera);
            if (Prop) _propView = new View(Prop);
            _sky = _previousSky = camera.GetComponent<Skybox>();
            _skyMaterial = _sky ? _sky.material : null;
            _skyEnabled = _sky && _sky.enabled;
            _manual = player && player.FreeView;
            _playing = player && player.IsPlaying;
            _time = player ? player.CameraTime : 0;
            _standalone = actors && actors.StandalonePlaying;
            _clipTime = actors ? actors.StandaloneTime : 0;
            _timeScale = Time.timeScale;
            _ambient = PjskMaterialRemap.AmbientColor;
            Solid = _view.Background;
            Solid.a = 0;
            if (key)
            {
                _orientation = key.transform.rotation;
                _intensity = key.intensity;
            }
        }

        internal void Begin()
        {
            if (Player && Player.IsLoaded)
            {
                if (_playing) Player.Pause();
                Player.SetFreeView(true);
            }
            if (_actors) _actors.StandalonePlaying = false;
            if (Application.isPlaying) Time.timeScale = 0f; // freeze particle and shader clocks too
        }

        internal void ResetShot() => SetShot(_view.Pose, _view.Lens);

        internal void SetShot(Pose pose, float lens)
        {
            if (Player && Player.IsLoaded) Player.SetViewPose(pose.position, pose.rotation, lens);
            else
            {
                Camera.transform.SetPositionAndRotation(pose.position, pose.rotation);
                Camera.fieldOfView = lens;
            }
        }

        internal void Frame(Rect viewport, float aspect)
        {
            if (Camera.rect == viewport && Mathf.Approximately(Camera.aspect, aspect) &&
                (!Prop || (Prop.rect == viewport && Mathf.Approximately(Prop.aspect, aspect)))) return;
            Camera.rect = viewport;
            Camera.aspect = aspect;
            if (Prop) { Prop.rect = viewport; Prop.aspect = aspect; }
            if (_backdrop) UpdateBackdrop();
            if (Player && Player.IsLoaded) Player.UpdatePresentation();
        }

        internal void SetStageHidden(bool hidden)
        {
            if (hidden == HideStage || (_disposed && hidden)) return;
            HideStage = hidden;
            if (!hidden)
            {
                foreach (var r in _hidden) if (r) r.forceRenderingOff = false;
                _hidden.Clear();
                return;
            }
            Hide(_scenery);
            if (Player) foreach (var root in Player.PhotoScenery()) Hide(root);

            void Hide(GameObject root)
            {
                if (!root) return;
                foreach (var renderer in root.GetComponentsInChildren<Renderer>(true))
                {
                    // Never swap material arrays, activate objects or change existing exclusions.
                    if (renderer.forceRenderingOff) continue;
                    renderer.forceRenderingOff = true;
                    _hidden.Add(renderer);
                }
            }
        }

        internal void LoadImage(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("Select a local JPG or PNG.");
            var file = new FileInfo(path.Trim().Trim('"'));
            if (file.FullName.StartsWith(@"\\", StringComparison.Ordinal) || !file.Exists || file.Length > 32L * 1024 * 1024)
                throw new IOException("Use a local image up to 32 MB.");
            var image = new Texture2D(2, 2, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp };
            try
            {
                if (!image.LoadImage(File.ReadAllBytes(file.FullName), true)) throw new IOException("Expected PNG or JPEG.");
                PhotoCapture.Release(_image);
                _image = image;
            }
            catch { PhotoCapture.Release(image); throw; }
        }

        internal void SetBackground(PhotoBackground mode)
        {
            if (mode == PhotoBackground.Image && !_image) throw new InvalidOperationException("Load a PNG or JPG first.");
            bool custom = mode == PhotoBackground.Skybox || mode == PhotoBackground.Image;
            if (custom && !_backdrop) _backdrop = PhotoCapture.MaterialFor("PhotoBackdrop");
            if (custom && !_sky) _sky = Camera.gameObject.AddComponent<Skybox>();
            Background = mode;
            if (_sky)
            {
                _sky.material = custom ? _backdrop : _skyMaterial;
                _sky.enabled = custom || _skyEnabled;
            }
            Camera.clearFlags = mode == PhotoBackground.Scene ? _view.Clear :
                custom ? CameraClearFlags.Skybox : CameraClearFlags.SolidColor;
            Camera.backgroundColor = mode == PhotoBackground.Scene ? _view.Background :
                mode == PhotoBackground.Alpha ? Color.clear : Solid;
            if (custom) UpdateBackdrop();
        }

        private void UpdateBackdrop()
        {
            bool panorama = Background == PhotoBackground.Skybox;
            float factor = _image ? Camera.aspect * _image.height / _image.width : 1f;
            _backdrop.SetVector("_Cover", new Vector4(Mathf.Min(factor, 1), Mathf.Min(1 / factor, 1), 0, 0));
            _backdrop.SetColor("_Tint", Solid);
            _backdrop.SetFloat("_Rotation", SkyRotation / 360f);
            _backdrop.SetFloat("_Mode", panorama ? (Panorama && _image ? 2 : 1) : 0);
            _backdrop.mainTexture = _image;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            if (Application.isPlaying) Time.timeScale = _timeScale;
            SetStageHidden(false);
            if (_sky)
            {
                _sky.enabled = _skyEnabled;
                _sky.material = _skyMaterial;
                if (!_previousSky) PhotoCapture.Release(_sky);
            }
            PhotoCapture.Release(_backdrop);
            PhotoCapture.Release(_image);
            _view.Restore();
            _propView.Restore();
            if (Key)
            {
                Key.transform.rotation = _orientation;
                Key.intensity = _intensity;
            }
            PjskMaterialRemap.AmbientColor = _ambient;
            if (_actors)
            {
                if (_actors.StandaloneTime != _clipTime) _actors.SeekStandalone(_clipTime);
                _actors.StandalonePlaying = _standalone;
            }
            if (!Player || !Player.IsLoaded || Player.ActiveCamera != Camera) return;
            if (Player.CameraTime != _time) Player.Seek((float)_time);
            Player.SetFreeView(_manual);
            if (_manual) ResetShot();
            if (Player.IsPlaying != _playing) Player.TogglePlay();
        }
    }
}
