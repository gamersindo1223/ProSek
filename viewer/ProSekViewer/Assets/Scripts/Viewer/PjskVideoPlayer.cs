using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.Video;
using ProSek.Generated;

namespace ProSek.Viewer
{
    /// <summary>
    /// Plays the game's 2D MVs after `tools/extract_usm.py` has converted the
    /// CRI USM TextAsset inside a `live/2dmode/*` bundle into an H.264 MP4.
    ///
    /// The frame is rendered into a RenderTexture and drawn by ViewerBootstrap
    /// as a full-screen texture, which needs no scene camera and keeps the
    /// viewer's IMGUI shell untouched.
    /// </summary>
    public class PjskVideoPlayer : MonoBehaviour
    {
        private VideoPlayer _player;
        private RenderTexture _texture;
        private string _path;

        public bool IsPlaying => _player != null && _player.isPlaying;
        public Texture Image => _texture;
        public string LastError { get; private set; }
        public string Path => _path;

        public double Time => _player != null ? _player.time : 0d;

        /// <summary>
        /// A Url-source VideoPlayer has no `clip`, so the duration has to come
        /// from the frame count instead or the transport would always read 0.0s.
        /// </summary>
        public double Length
        {
            get
            {
                if (_player == null)
                {
                    return 0d;
                }
                if (_player.clip != null)
                {
                    return _player.clip.length;
                }
                return _player.frameRate > 0f ? _player.frameCount / _player.frameRate : 0d;
            }
        }

        /// <summary>
        /// Music ids that already have a converted MP4 in the store. Scanning once
        /// at startup keeps the song list from calling File.Exists per song per frame.
        /// </summary>
        public static HashSet<int> Scan(string root)
        {
            var ids = new HashSet<int>();
            if (string.IsNullOrEmpty(root))
            {
                return ids;
            }
            string dir = System.IO.Path.Combine(root, "video");
            if (!Directory.Exists(dir))
            {
                return ids;
            }
            foreach (string file in Directory.GetFiles(dir, "*" + PjskGeneratedConfig.VideoOutputExtension))
            {
                string name = System.IO.Path.GetFileNameWithoutExtension(file);
                int cut = name.IndexOf('_');
                int id;
                if (cut > 0 && int.TryParse(name.Substring(0, cut), out id))
                {
                    ids.Add(id);
                }
            }
            return ids;
        }

        /// <summary>True when a converted MP4 exists for this song and variant.</summary>
        public static string Find(string root, int musicId)
        {
            if (string.IsNullOrEmpty(root))
            {
                return null;
            }
            foreach (string variant in new[] { "original_mv", "sekai_mv" })
            {
                string path = System.IO.Path.Combine(root, "video", $"{musicId:0000}_{variant}{PjskGeneratedConfig.VideoOutputExtension}");
                if (File.Exists(path))
                {
                    return path;
                }
            }
            return null;
        }

        public bool Play(string path)
        {
            Stop();
            LastError = null;
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
            {
                LastError = "no converted 2D MV at " + path;
                return false;
            }

            try
            {
                _path = path;
                _texture = new RenderTexture(1280, 720, 24, RenderTextureFormat.ARGB32);
                _texture.Create();
                _player = gameObject.AddComponent<VideoPlayer>();
                _player.playOnAwake = false;
                _player.isLooping = true;
                _player.renderMode = VideoRenderMode.RenderTexture;
                _player.targetTexture = _texture;
                // The 2D MVs are 576x328, not 16:9; letterbox rather than stretch.
                _player.aspectRatio = VideoAspectRatio.FitInside;
                _player.source = VideoSource.Url;
                _player.url = new Uri(path).AbsoluteUri;
                _player.audioOutputMode = VideoAudioOutputMode.AudioSource;
                _player.SetTargetAudioSource(0, gameObject.AddComponent<AudioSource>());
                _player.Play();
                return true;
            }
            catch (Exception e)
            {
                LastError = e.Message;
                Stop();
                return false;
            }
        }

        public void Pause()
        {
            if (_player != null && _player.isPlaying)
            {
                _player.Pause();
            }
        }

        public void Resume()
        {
            if (_player != null && !_player.isPlaying)
            {
                _player.Play();
            }
        }

        public void Stop()
        {
            if (_player != null)
            {
                _player.Stop();
                Destroy(_player);
                _player = null;
            }
            if (_texture != null)
            {
                _texture.Release();
                Destroy(_texture);
                _texture = null;
            }
            _path = null;
        }

        private void OnDestroy()
        {
            Stop();
        }
    }
}
