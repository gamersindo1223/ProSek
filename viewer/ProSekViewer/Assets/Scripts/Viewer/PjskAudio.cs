using System;
using System.Collections;
using System.IO;
using UnityEngine;
using UnityEngine.Networking;
using ProSek.Core;
using ProSek.Generated;

namespace ProSek.Viewer
{
    /// <summary>
    /// Song audio for a Live PV.
    ///
    /// The game stores music as CRI ACB inside a TextAsset, which Unity cannot
    /// decode, so <c>tools/decode_audio.py</c> converts each song to Ogg and drops
    /// it in the asset store. This component streams that file at runtime and
    /// keeps it locked to the MV clock: the clock stays authoritative and the
    /// audio is only nudged when it drifts, so seeking stays instant and playback
    /// never stutters from being re-seeked every frame.
    /// </summary>
    public class PjskAudio : MonoBehaviour, IPvTimeSink, IPvTransportSink
    {
        /// <summary>
        /// The song begins this many seconds before the camera timeline does. The
        /// MV timeline places its camera and motion clips at 6.00 s while the song
        /// starts at 0, so the audio runs that much ahead of the clip clock.
        /// </summary>
        public float AudioOffset { get; set; } = 6f;

        /// <summary>How far the audio may drift before it is pulled back in line.</summary>
        public float DriftTolerance { get; set; } = 0.12f;

        private AudioSource _source;
        private string _loadedFor;
        // The transport usually starts before the async load finishes. Remember
        // the request so the clip plays as soon as it exists instead of staying
        // silent until the user presses pause/play again.
        private bool _wantPlaying;
        private float _wantTime;

        public bool IsReady => _source != null && _source.clip != null;
        public float Length => IsReady ? _source.clip.length : 0f;
        public string LastError { get; private set; }

        private float _volume = 1f;

        /// <summary>Kept even before the AudioSource exists, so the slider works during load.</summary>
        public float Volume
        {
            get => _source != null ? _source.volume : _volume;
            set
            {
                _volume = Mathf.Clamp01(value);
                if (_source != null)
                {
                    _source.volume = _volume;
                }
            }
        }

        public static string PathFor(PjskStore store, string bundleSuffix)
        {
            if (store == null || string.IsNullOrEmpty(bundleSuffix))
            {
                return null;
            }
            string primary = Path.Combine(store.Root, "audio", bundleSuffix + PjskGeneratedConfig.AudioStreamExtension);
            if (File.Exists(primary) || string.IsNullOrEmpty(store.FallbackRoot))
            {
                return primary;
            }
            string fallback = Path.Combine(store.FallbackRoot, "audio", bundleSuffix + PjskGeneratedConfig.AudioStreamExtension);
            return File.Exists(fallback) ? fallback : primary;
        }

        /// <summary>
        /// Stream a decoded song into an AudioSource. Returns null when the song
        /// has not been decoded, which is the normal state for most of the
        /// catalogue until <c>decode_audio.py</c> has run over it.
        /// </summary>
        public IEnumerator LoadCoroutine(PjskStore store, string bundleSuffix)
        {
            Unload();
            string path = PathFor(store, bundleSuffix);
            if (path == null || !File.Exists(path))
            {
                LastError = "no decoded audio at " + path;
                yield break;
            }

            using (UnityWebRequest request = UnityWebRequestMultimedia.GetAudioClip(
                       new Uri(path).AbsoluteUri, AudioType.OGGVORBIS))
            {
                yield return request.SendWebRequest();
                if (request.result != UnityWebRequest.Result.Success)
                {
                    LastError = request.error;
                    yield break;
                }

                AudioClip clip = DownloadHandlerAudioClip.GetContent(request);
                if (clip == null)
                {
                    LastError = "decoded audio was empty";
                    yield break;
                }

                if (_source == null)
                {
                    _source = gameObject.AddComponent<AudioSource>();
                    _source.playOnAwake = false;
                    _source.loop = false;
                    _source.spatialBlend = 0f;
                    _source.volume = _volume;
                }
                _source.clip = clip;
                _loadedFor = bundleSuffix;
                LastError = null;
                if (_wantPlaying)
                {
                    _source.time = Mathf.Clamp(_wantTime + AudioOffset, 0f, clip.length);
                    _source.Play();
                }
            }
        }

        public void Unload()
        {
            if (_source != null)
            {
                _source.Stop();
                _source.clip = null;
            }
            _loadedFor = null;
            _wantPlaying = false;
        }

        public string LoadedFor => _loadedFor;

        /// <summary>
        /// Keep the audio near the clock without fighting it. Small differences are
        /// left alone so playback is smooth; a real jump (a seek, a loop wrap) is
        /// corrected immediately.
        /// </summary>
        public void Sample(float time)
        {
            if (!IsReady || !_source.isPlaying)
            {
                return;
            }
            float want = Mathf.Clamp(time + AudioOffset, 0f, _source.clip.length);
            if (Mathf.Abs(_source.time - want) > DriftTolerance)
            {
                _source.time = want;
            }
        }

        public void OnTransportChanged(bool playing, float time)
        {
            // Record the request even when there is no clip yet: the transport
            // fires before the async audio load completes, and that first request
            // is exactly the one the loader has to honour later.
            _wantTime = time;
            _wantPlaying = playing;
            if (!IsReady)
            {
                return;
            }

            float want = Mathf.Clamp(time + AudioOffset, 0f, _source.clip.length);
            if (playing)
            {
                if (!_source.isPlaying)
                {
                    _source.time = want;
                    _source.Play();
                }
            }
            else if (_source.isPlaying)
            {
                _source.Pause();
            }
        }
    }
}
