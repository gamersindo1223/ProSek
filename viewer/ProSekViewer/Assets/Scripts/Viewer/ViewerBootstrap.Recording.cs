using UnityEngine;
using UnityEngine.Video;

namespace ProSek.Viewer
{
    public partial class ViewerBootstrap
    {
        private static readonly string[] CaptureSizes = { "360p", "720p", "1080p", "4K" };
        private static readonly int[] CaptureHeights = { 360, 720, 1080, 2160 };
        private static readonly string[] CaptureTypes = { "MP4", "PNG", "GIF" };
        private static readonly int[] CaptureRates = { 15, 24, 30, 60, 120 };
        private static readonly int[] GifRates = { 5, 10, 20, 25, 50 };
        private static readonly int[] SequenceSeconds = { 1, 3, 5, 10, 30 };
        private static readonly string[] CaptureRateLabels = System.Array.ConvertAll(CaptureRates, n => n.ToString());
        private static readonly string[] GifRateLabels = System.Array.ConvertAll(GifRates, n => n.ToString());
        private static readonly string[] SequenceLabels = System.Array.ConvertAll(SequenceSeconds, n => n.ToString());
        private bool _showRecordingOptions;
        private RecordingFormat _recordFormat;
        private int _recordSize = 1, _recordRate = 3, _gifRate = 2, _sequenceLength = 1;
        private int RecordFps => _recordFormat == RecordingFormat.GIF ? GifRates[_gifRate] : CaptureRates[_recordRate];
        private int RecordLimit => _recordFormat == RecordingFormat.MP4 ? 0 : SequenceSeconds[_sequenceLength] * RecordFps;

        private bool StartConfiguredRecording(string tag, string audioPath, float audioStart)
        {
            if (!_recorder || _recorder.IsRecording || _recorder.IsFinalizing) return false;
            int height = CaptureHeights[_recordSize];
            VideoPlayer movie = _video && _video.IsOpen ? _video.GetComponent<VideoPlayer>() : null;
            int limit = RecordLimit;
            if (movie && _video.Length > _video.Time)
            {
                int remaining = FrameSequence.FrameCount(_video.Length - _video.Time, RecordFps);
                if (limit == 0 || remaining < limit) limit = remaining;
            }
            if (!_recorder.StartRecording(tag, audioPath, audioStart, height * 16 / 9, height, RecordFps,
                format: _recordFormat, frameLimit: limit, player: _player, movie: movie))
            {
                _status = "Cannot record: " + _recorder.LastError;
                return false;
            }
            _recorder.Interrupted = EndCaptureTransport;
            _status = $"Recording {_recorder.Format}  /  {_recorder.Width}×{height}  /  {RecordFps} fps  •  R to stop";
            if (_recorder.Format != _recordFormat) _status = "ffmpeg unavailable. Recording silent PNG frames instead. R to stop.";
            return true;
        }

        private void DrawRecordingOptions()
        {
            if (_recorder && _recorder.IsFinalizing)
            {
                GUILayout.Label($"Finishing {_recorder.Format}  /  {_recorder.RecordedFrames} frames");
                return;
            }
            if (Recording)
            {
                string progress = _recorder.FrameLimit > 0 ? $"{_recorder.RecordedFrames} / {_recorder.FrameLimit}" : _recorder.RecordedFrames.ToString();
                GUILayout.BeginHorizontal();
                GUILayout.Label($"{_recorder.Format}  •  {_recorder.Fps} fps  •  {progress} frames");
                if (GUILayout.Button("Discard", GUILayout.Width(72f))) _deferred = DiscardRecording;
                GUILayout.EndHorizontal();
                if (_recorder.Format != _recordFormat) GUILayout.Label("No ffmpeg: saving silent PNG frames instead.");
                return;
            }
            if (_recorder && !string.IsNullOrEmpty(_recorder.LastError))
                GUILayout.Label("Recording failed: " + _recorder.LastError);
            string duration = RecordLimit > 0 ? $"  /  {SequenceSeconds[_sequenceLength]} s" : "";
            string title = $"{(_showRecordingOptions ? "−" : "+")} Output   {_recordFormat}  /  {CaptureSizes[_recordSize]}  /  {RecordFps} fps{duration}";
            if (GUILayout.Button(title)) _deferred = () => _showRecordingOptions = !_showRecordingOptions;
            if (!_showRecordingOptions) return;

            int format = CaptureRow("Type", (int)_recordFormat, CaptureTypes);
            if (format != (int)_recordFormat) _deferred = () => _recordFormat = (RecordingFormat)format;
            _recordSize = CaptureRow("Size", _recordSize, CaptureSizes);
            if (_recordFormat == RecordingFormat.GIF) _gifRate = CaptureRow("FPS", _gifRate, GifRateLabels);
            else _recordRate = CaptureRow("FPS", _recordRate, CaptureRateLabels);
            if (_recordFormat == RecordingFormat.MP4) return;
            _sequenceLength = CaptureRow("Sec", _sequenceLength, SequenceLabels);
            GUILayout.Label($"Silent  •  up to {RecordLimit} frames or end of playback");
        }

        private static int CaptureRow(string label, int selected, string[] values)
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label(label, GUILayout.Width(33f));
            Color previous = GUI.contentColor;
            var width = GUILayout.Width(270f / values.Length - 5f);
            for (int i = 0; i < values.Length; ++i)
            {
                bool active = i == selected;
                GUI.contentColor = active ? GUI.skin.button.active.textColor : previous;
                if (GUILayout.Button(active ? "[" + values[i] + "]" : values[i], width)) selected = i;
            }
            GUI.contentColor = previous;
            GUILayout.EndHorizontal();
            return selected;
        }

        private async void DiscardRecording()
        {
            if (!Recording) return;
            EndCaptureTransport();
            _status = "Discarding recording…";
            await _recorder.StopRecordingAsync(cancel: true);
            if (this) _status = "Recording discarded.";
        }
    }
}
