using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Experimental.Rendering;

namespace ProSek.Viewer
{
    public enum RecordingFormat { MP4, PNG, GIF }

    // One bounded, ordered consumer for camera RGBA readbacks. Only publish complete files/folders.
    internal sealed class FrameSequence
    {
        readonly BlockingCollection<byte[]> _frames;
        readonly ConcurrentBag<byte[]> _pool = new ConcurrentBag<byte[]>();
        readonly int _width, _height, _fps;
        readonly string _pending;
        readonly Process _pipe;
        readonly Task<string> _stderr;
        readonly Task<int> _writer;
        volatile bool _discard;

        internal RecordingFormat Format { get; }
        internal string OutputPath { get; }
        internal string Error => _writer.IsFaulted ? _writer.Exception.GetBaseException().Message : null;

        // Half-open interval: capture t=0 but never the frame at t=duration. Tolerate
        // rounding of authored float times without adding a spurious terminal frame.
        internal static int FrameCount(double seconds, int fps) =>
            Math.Max(1, checked((int)Math.Ceiling(seconds * fps - 0.001)));

        internal static string PipeArguments(RecordingFormat format, int w, int h, int fps, string path)
        {
            string input = FormattableString.Invariant($"-v error -y -f rawvideo -pix_fmt rgba -s {w}x{h} -r {fps} -i - -an ");
            // A per-frame palette keeps memory bounded. With changing palettes the same
            // index can mean a different colour; delta rectangles / transparent differences
            // can incorrectly retain the previous pixels. Write each frame in full.
            // GIF delays are integral centiseconds, including the last frame before the loop.
            string codec = format == RecordingFormat.GIF
                ? "-filter_complex \"vflip,format=rgb24,split[a][b];[a]palettegen=stats_mode=single:reserve_transparent=0[p];[b][p]paletteuse=new=1:dither=bayer\" -gifflags 0 -loop 0 -final_delay " + (100 / fps)
                : "-vf vflip -c:v libx264 -preset superfast -crf 18 -pix_fmt yuv420p -movflags +faststart";
            return input + codec + " \"" + path + "\"";
        }

        internal FrameSequence(string stem, string explicitPath, RecordingFormat format, int width, int height, int fps, bool allowFfmpeg)
        {
            _width = width;
            _height = height;
            _fps = fps;
            Format = format;
            // A 48-entry queue would hold 1.5 GiB of raw pixels at 4K.
            _frames = new BlockingCollection<byte[]>(Math.Max(2, Math.Min(8, (64 << 20) / (4 * width * height))));
            string suffix = "." + Guid.NewGuid().ToString("N") + ".part";
            try
            {
                if (format != RecordingFormat.PNG)
                {
                    string extension = format == RecordingFormat.GIF ? ".gif" : ".mp4";
                    OutputPath = explicitPath ?? stem + extension;
                    _pending = OutputPath + suffix + extension;
                    if (allowFfmpeg)
                    {
                        var info = new ProcessStartInfo("ffmpeg", PipeArguments(format, width, height, fps, _pending))
                        {
                            CreateNoWindow = true,
                            UseShellExecute = false,
                            RedirectStandardInput = true,
                            RedirectStandardError = true
                        };
                        try { _pipe = Process.Start(info); }
                        catch (System.ComponentModel.Win32Exception e)
                        {
                            if (format == RecordingFormat.GIF) throw new IOException("GIF needs ffmpeg. Choose PNG instead. " + e.Message);
                        }
                    }
                    if (_pipe != null) _stderr = _pipe.StandardError.ReadToEndAsync();
                    else if (format == RecordingFormat.GIF) throw new IOException("GIF needs ffmpeg. Choose PNG instead.");
                }
                if (_pipe == null)
                {
                    // Keep the no-ffmpeg fallback, but produce directly usable PNGs.
                    Format = RecordingFormat.PNG;
                    OutputPath = format == RecordingFormat.PNG && explicitPath != null ? explicitPath : stem + $"_{fps}fps_frames";
                    _pending = OutputPath + suffix;
                    Directory.CreateDirectory(_pending);
                }
                _writer = Task.Run(WriteFrames);
            }
            catch
            {
                Abort();
                Dispose();
                throw;
            }
        }

        internal byte[] Rent() => _pool.TryTake(out var buffer) ? buffer : new byte[_width * _height * 4];

        internal void Submit(byte[] pixels)
        {
            // Never wait indefinitely on the main thread if ffmpeg exits or a disk fills.
            if (_writer.IsCompleted || !_frames.TryAdd(pixels, 2000))
                throw new IOException(Error ?? "Encoder stalled. Try a smaller output size.");
        }

        static string FrameName(int n) => "frame_" + n.ToString("D6", CultureInfo.InvariantCulture) + ".png";

        int WriteFrames()
        {
            int count = 0;
            using (Stream input = _pipe?.StandardInput.BaseStream)
            {
                foreach (byte[] frame in _frames.GetConsumingEnumerable())
                {
                    if (_discard) break;
                    ++count;
                    if (input != null) input.Write(frame, 0, frame.Length);
                    else WritePng(frame, count);
                    _pool.Add(frame);
                }
            }
            return count;
        }

        void WritePng(byte[] frame, int index)
        {
            // Camera RT alpha may be zero after post-processing. Like MP4, this
            // export is opaque. Unity's thread-safe PNG encoder takes bottom-up rows.
            for (int i = 3; i < frame.Length; i += 4) frame[i] = 255;
            byte[] png = ImageConversion.EncodeArrayToPNG(frame, GraphicsFormat.R8G8B8A8_UNorm,
                (uint)_width, (uint)_height);
            if (png == null || png.Length == 0) throw new IOException("PNG encoding failed.");
            File.WriteAllBytes(Path.Combine(_pending, FrameName(index)), png);
        }

        internal void Finish(int submitted, string audioPath, float audioStart, bool discard)
        {
            try
            {
                if (discard) Abort();
                _frames.CompleteAdding();
                if (!_writer.Wait(30000) || (_pipe != null && !_pipe.WaitForExit(30000)))
                    throw new TimeoutException("Timed out finishing recording.");
                if (discard) return;
                if (submitted == 0 || _writer.Result != submitted) throw new IOException("Incomplete recording. No output saved.");
                if (_pipe == null)
                {
                    File.WriteAllText(Path.Combine(_pending, "sequence.json"), FormattableString.Invariant(
                        $"{{\"width\":{_width},\"height\":{_height},\"fps\":{_fps},\"frames\":{submitted},\"firstFrame\":1}}"));
                    Directory.Move(_pending, OutputPath);
                    return;
                }
                if (_pipe.ExitCode != 0)
                    throw new IOException($"ffmpeg exited with {_pipe.ExitCode}: {_stderr.GetAwaiter().GetResult().Trim()}");
                if (new FileInfo(_pending).Length == 0) throw new IOException("The recording is empty.");
                if (Format == RecordingFormat.MP4)
                    PjskRecorder.FinalizeMp4Mux(_pending, OutputPath, audioPath, audioStart, (float)submitted / _fps);
                else File.Move(_pending, OutputPath);
            }
            catch
            {
                Abort();
                if (!discard) throw;
            }
            finally
            {
                if (!_writer.IsCompleted) _ = _writer.ContinueWith(_ => Dispose(), TaskScheduler.Default);
                else Dispose();
            }
        }

        void Abort()
        {
            _discard = true;
            if (_pipe == null) return;
            try
            {
                if (!_pipe.HasExited) _pipe.Kill();
                _pipe.WaitForExit(2000);
            }
            catch (InvalidOperationException) { /* Already exited. */ }
            catch (System.ComponentModel.Win32Exception) { }
        }

#if UNITY_EDITOR
        internal static void CheckRecording()
        {
            void Require(bool ok, string message)
            {
                if (!ok) throw new InvalidOperationException("Recording: " + message);
            }

            Require(FrameCount(3, 60) == 180 && FrameCount(0.101, 20) == 3 &&
                FrameCount(6.1f - 6d, 60) == 6, "half-open interval");
            string gif = PipeArguments(RecordingFormat.GIF, 3840, 2160, 20, "probe.gif");
            Require(gif.Contains("-s 3840x2160 -r 20 -i - -an") && gif.Contains("-final_delay 5 ") &&
                gif.Contains("stats_mode=single") && gif.Contains("-gifflags 0 "), "silent GIF rate, size and independent frame palettes");

            // Exercise the actual recorder and writer without a scene, media or external codecs.
            string dir = Path.Combine(Application.temporaryCachePath, "ProSekRecording_" + Guid.NewGuid().ToString("N"));
            var root = new GameObject("Synthetic recorder");
            var recorder = root.AddComponent<PjskRecorder>();
            var pattern = new Texture2D(2, 2, TextureFormat.RGBA32, false) { filterMode = FilterMode.Point };
            var decoded = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            RenderTexture previous = RenderTexture.active;
            float delta = Time.captureDeltaTime;
            try
            {
                string output = Path.Combine(dir, "frames");
                Require(recorder.StartRecording("fixture", width: 160, height: 90, fps: 20, explicitOutPath: output,
                    format: RecordingFormat.PNG, frameLimit: 3), recorder.LastError);
                Color[] colors = { Color.red, Color.green, Color.blue };
                foreach (Color color in colors)
                {
                    pattern.SetPixels(new[] { color, color, Color.black, Color.black });
                    pattern.Apply();
                    recorder.CaptureFrame(null, null, pattern);
                }
                recorder.CaptureFrame(null, null, pattern);
                Require(recorder.ShouldStop && recorder.RecordedFrames == 3 && Mathf.Approximately(recorder.RecordedSeconds, .15f),
                    recorder.LastError ?? "sequence cap");
                Require(recorder.StopRecordingBlocking() == output, recorder.LastError ?? "PNG publication");
                Require(Directory.GetFiles(output, "*.png").Length == 3 &&
                    File.ReadAllText(Path.Combine(output, "sequence.json")).Contains("\"fps\":20"), "PNG count and cadence");
                for (int n = 0; n < colors.Length; n++)
                {
                    Require(decoded.LoadImage(File.ReadAllBytes(Path.Combine(output, FrameName(n + 1)))) &&
                        decoded.width == 160 && decoded.height == 90 && decoded.GetPixel(30, 15)[n] > .99f &&
                        decoded.GetPixel(30, 75).maxColorComponent < .01f, "PNG size, orientation and order");
                }
                Require(recorder.StartRecording("cancel", width: 160, height: 90, explicitOutPath: Path.Combine(dir, "discard"),
                    format: RecordingFormat.PNG), recorder.LastError);
                recorder.CaptureFrame(null, null, pattern);
                recorder.StopRecordingAsync(background: false, cancel: true).GetAwaiter().GetResult();
                Require(!recorder.IsRecording && !recorder.IsFinalizing && Directory.GetFileSystemEntries(dir).Length == 1 &&
                    RenderTexture.active == previous && Time.captureDeltaTime == delta, "discard and restore");
                string protectedPath = Path.Combine(dir, "existing.mp4");
                string staged = Path.Combine(dir, "test.part.mp4");
                File.WriteAllText(protectedPath, "existing");
                File.WriteAllText(staged, "new");
                Require(!recorder.StartRecording("collision", explicitOutPath: protectedPath), "reject existing destination");
                bool blocked = false;
                try { PjskRecorder.FinalizeMp4Mux(staged, protectedPath, null, 0f, 1f); }
                catch (IOException) { blocked = true; }
                Require(blocked && File.ReadAllText(protectedPath) == "existing", "preserve late output collision");
            }
            finally
            {
                if (recorder && recorder.IsRecording)
                    recorder.StopRecordingAsync(background: false, cancel: true).GetAwaiter().GetResult();
                UnityEngine.Object.DestroyImmediate(root);
                UnityEngine.Object.DestroyImmediate(pattern);
                UnityEngine.Object.DestroyImmediate(decoded);
                RenderTexture.active = previous;
                Time.captureDeltaTime = delta;
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
            }
        }
#endif

        void Dispose()
        {
            _pipe?.Dispose();
            _frames.Dispose();
            // Only the private staging path belongs to this recording, never a user's output.
            try
            {
                if (Format == RecordingFormat.PNG && Directory.Exists(_pending)) Directory.Delete(_pending, true);
                else if (File.Exists(_pending)) File.Delete(_pending);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
