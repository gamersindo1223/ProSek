using System;
using System.IO;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace ProSek.Viewer
{
    /// <summary>One local backdrop and one independent speech channel. No viewer audio or camera settings are replaced.</summary>
    internal sealed class ScenarioMedia : IDisposable
    {
        readonly string _directory;
        readonly Camera _camera;
        readonly GameObject _owner;
        CommandBuffer _backdrop;
        Texture2D _image;
        float _aspect;
        AudioSource _voice;
        float[] _samples;
        string _background, _speech;
        double _start;
        internal string ImageError { get; private set; }
        internal string VoiceError { get; private set; }

        internal ScenarioMedia(string file, Camera camera, GameObject owner)
        {
            _directory = Path.GetDirectoryName(file);
            _camera = camera;
            _owner = owner;
        }

        // Resolve only descendants of the selected document. Reject drive/UNC/URI paths and links.
        string Local(string relative, string extension)
        {
            if (!relative.EndsWith(extension, StringComparison.OrdinalIgnoreCase) || relative.Contains(":"))
                throw new InvalidDataException("Expected a relative " + extension + " file.");
            string path = _directory;
            foreach (var part in relative.Split('/', '\\'))
            {
                if (part.Length == 0 || part.EndsWith(".", StringComparison.Ordinal) || part.EndsWith(" ", StringComparison.Ordinal))
                    throw new InvalidDataException("Use files inside the scenario folder.");
                path = Path.Combine(path, part);
                if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException("Linked media is not supported.");
            }
            if (new FileInfo(path).Length > 16 * 1024 * 1024) throw new InvalidDataException("Media exceeds 16 MiB.");
            return path;
        }

        internal string ReadTrack(string name, bool expression)
        {
            string path = Local(name, expression ? ".exp3.json" : ".motion3.json");
            if (new FileInfo(path).Length > 8 * 1024 * 1024) throw new InvalidDataException("Track exceeds 8 MiB.");
            return File.ReadAllText(path);
        }

        void ClearImage()
        {
            if (_backdrop != null)
            {
                if (_camera) _camera.RemoveCommandBuffer(CameraEvent.BeforeForwardAlpha, _backdrop);
                _backdrop.Release();
                _backdrop = null;
            }
            if (_image) Object.Destroy(_image);
            _image = null;
        }

        internal void Background(string name)
        {
            if (!_camera) return;
            if (name != _background)
            {
                ClearImage();
                _background = name;
                ImageError = null;
                if (string.IsNullOrEmpty(name)) return;
                try
                {
                    _image = new Texture2D(1, 1, TextureFormat.RGBA32, false);
                    if (name[0] == '#' && ColorUtility.TryParseHtmlString(name, out var color))
                    {
                        _image.SetPixel(0, 0, color);
                        _image.Apply(false, true);
                    }
                    else
                    {
                        var png = File.ReadAllBytes(Local(name, ".png"));
                        // Check the PNG header and cap decoded dimensions before allocating the image.
                        int Dimension(int i) => (png[i] << 24) | (png[i + 1] << 16) | (png[i + 2] << 8) | png[i + 3];
                        if (png.Length < 24 || Dimension(0) != unchecked((int)0x89504E47) || Dimension(12) != 0x49484452 ||
                            Dimension(16) <= 0 || Dimension(16) > 4096 || Dimension(20) <= 0 || Dimension(20) > 4096 ||
                            !_image.LoadImage(png, true)) throw new InvalidDataException("Expected PNG, up to 4096 px per side.");
                    }
                    _image.wrapMode = TextureWrapMode.Clamp;
                    _backdrop = new CommandBuffer { name = "Scenario background" };
                    _camera.AddCommandBuffer(CameraEvent.BeforeForwardAlpha, _backdrop);
                    _aspect = 0;
                }
                catch (Exception ex) { ClearImage(); ImageError = "Background: " + ex.Message; }
            }
            if (_backdrop == null || Mathf.Approximately(_aspect, _camera.aspect)) return;
            _aspect = _camera.aspect;
            float ratio = _aspect * _image.height / _image.width;
            Vector2 scale = ratio < 1 ? new Vector2(ratio, 1) : new Vector2(1, 1 / ratio);
            _backdrop.Clear();
            _backdrop.Blit(_image, BuiltinRenderTextureType.CameraTarget, scale, (Vector2.one - scale) * 0.5f);
        }

        void ClearVoice()
        {
            if (_voice)
            {
                _voice.Stop();
                var clip = _voice.clip;
                _voice.clip = null;
                if (clip) Object.Destroy(clip);
            }
            _samples = null;
        }

        // Null means no mouth override: preserve the actor's own expression when speech is off.
        internal float? Speech(ScenarioSequence.Frame frame, double position, bool playing, bool enabled, bool seek)
        {
            string path = enabled && position < frame.SpeechEnd ? frame.Speech : null;
            if (_speech != path)
            {
                ClearVoice();
                _speech = path;
                VoiceError = null;
                if (string.IsNullOrEmpty(path)) return null;
                try
                {
                    using (var reader = new BinaryReader(File.OpenRead(Local(path, ".wav"))))
                    {
                        _samples = Decode(reader, out int channels, out int rate);
                        if (!_voice)
                        {
                            _voice = _owner.AddComponent<AudioSource>();
                            _voice.playOnAwake = false;
                            _voice.spatialBlend = 0;
                        }
                        _voice.clip = AudioClip.Create("Scenario speech", _samples.Length / channels, channels, rate, false);
                        if (!_voice.clip || !_voice.clip.SetData(_samples, 0)) throw new InvalidDataException("Cannot create speech clip.");
                    }
                    seek = true;
                }
                catch (Exception ex) { ClearVoice(); VoiceError = "Speech: " + ex.Message; }
            }
            if (_samples == null) return null;
            var clip = _voice.clip;
            int sample = (int)Math.Min(clip.samples, Math.Max(0, (position - frame.SpeechStart) * clip.frequency));
            if (!playing || sample >= clip.samples)
            {
                if (_voice.isPlaying) _voice.Stop();
                if (sample >= clip.samples) return null;
                // Scrubbing an opted-in voice samples the envelope without starting the audio device.
            }
            else
            {
                _voice.volume = frame.Volume;
                if (seek || _start != frame.SpeechStart || !_voice.isPlaying || Math.Abs(_voice.timeSamples - sample) > clip.frequency / 6)
                {
                    _start = frame.SpeechStart;
                    _voice.timeSamples = sample;
                    if (!_voice.isPlaying) _voice.Play();
                }
            }
            if (frame.CloseMouth) return 0;
            int start = sample * clip.channels, stop = Math.Min(start + clip.frequency * clip.channels / 50, _samples.Length);
            float sum = 0;
            for (int i = start; i < stop; ++i) sum += _samples[i] * _samples[i];
            return Mathf.Clamp01(Mathf.Sqrt(sum / (stop - start)) * 5f * frame.Volume);
        }

        static float[] Decode(BinaryReader reader, out int channels, out int rate)
        {
            var stream = reader.BaseStream;
            const string message = "Expected PCM16 mono/stereo WAV, 8–96 kHz.";
            if (reader.ReadUInt32() != 0x46464952) throw new InvalidDataException(message); // RIFF
            long end = 8L + reader.ReadUInt32();
            if (end > stream.Length || reader.ReadUInt32() != 0x45564157) throw new InvalidDataException(message); // WAVE
            channels = rate = 0;
            while (stream.Position + 8 <= end)
            {
                uint id = reader.ReadUInt32();
                int length = reader.ReadInt32();
                long next = stream.Position + length;
                if (length < 0 || next > end) throw new InvalidDataException(message);
                if (id == 0x20746D66) // fmt
                {
                    if (length < 16 || reader.ReadUInt16() != 1) throw new InvalidDataException(message);
                    channels = reader.ReadUInt16();
                    rate = reader.ReadInt32();
                    reader.ReadUInt32();
                    if (channels < 1 || channels > 2 || rate < 8000 || rate > 96000 ||
                        reader.ReadUInt16() != channels * 2 || reader.ReadUInt16() != 16) throw new InvalidDataException(message);
                }
                else if (id == 0x61746164 && channels != 0 && length > 0 && length % (channels * 2) == 0) // data
                {
                    var data = reader.ReadBytes(length);
                    if (data.Length != length) throw new InvalidDataException(message);
                    var samples = new float[length / 2];
                    for (int i = 0; i < samples.Length; ++i) samples[i] = BitConverter.ToInt16(data, i * 2) / 32768f;
                    return samples;
                }
                stream.Position = next + (length & 1);
            }
            throw new InvalidDataException(message);
        }

        public void Dispose()
        {
            ClearImage();
            ClearVoice();
            if (_voice) Object.Destroy(_voice);
        }

#if UNITY_EDITOR
        internal static void CheckSpeech()
        {
            // Four synthetic PCM samples, never sent to an output device.
            byte[] bytes = { 82,73,70,70,44,0,0,0,87,65,86,69,102,109,116,32,16,0,0,0,1,0,1,0,
                64,31,0,0,128,62,0,0,2,0,16,0,100,97,116,97,8,0,0,0,0,0,0,64,0,128,0,0 };
            using (var reader = new BinaryReader(new MemoryStream(bytes)))
            {
                float[] pcm = Decode(reader, out int channels, out int rate);
                if (channels != 1 || rate != 8000 || pcm.Length != 4 || pcm[1] != 0.5f || pcm[2] != -1f)
                    throw new InvalidOperationException("Scenario PCM decoding");
                bytes[40] = 12;
                reader.BaseStream.Position = 0;
                try { Decode(reader, out _, out _); }
                catch (InvalidDataException) { return; }
                throw new InvalidOperationException("Truncated WAV accepted");
            }
        }
#endif
    }
}
