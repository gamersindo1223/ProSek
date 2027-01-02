#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Text;
using static ProSek.Viewer.ViewerFeatureChecks;
using Cut = ProSek.Viewer.ListeningTrack.Cut;

namespace ProSek.Viewer
{
    internal static class ListeningChecks
    {
        internal static void CheckListening()
        {
            string dir = Path.Combine(Path.GetTempPath(), "ProSek-listening-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                var track = new ListeningTrack();
                string a = Silence("long.wav", 16000);
                string b = Silence("short.wav", 8000);
                string lrc = Path.Combine(dir, "fixture.lrc");
                File.WriteAllText(lrc, "[ar:test]\n[00:01.600]\n[00:00.25][00:01.5]A\n[00:00.850]B\n[00:60]X\n[offset:+50]");
                var cues = ListeningFiles.Lyrics(lrc);
                var shifted = ListeningLyrics.Read(new StringReader("[offset:-75]\n[01:00]X\n[01:00.0]Y"));
                Require(shifted.IndexAt(60) == -1 && shifted.Line(shifted.IndexAt(60.075)) == "Y", "negative offset and duplicates");
                Require(cues.IndexAt(.199) == -1 && cues.Line(cues.IndexAt(.2)) == "A" &&
                    cues.Line(cues.IndexAt(.80)) == "B" && cues.Line(cues.IndexAt(1.45)) == "A" &&
                    cues.Line(cues.IndexAt(1.55)) == "" && cues.Line(cues.IndexAt(.9)) == "B", "LRC seeks and offset");
                track.Assign(Cut.Long, a);
                track.SetLyrics(Cut.Long, cues);
                Reject(() => track.Assign(Cut.Short, a));
                Require(track.Selected == Cut.Long && track.FileFor(Cut.Short) == null, "distinct versions only");
                track.Assign(Cut.Short, b);
                Require(track.LyricsFor(track.Selected) == null && ListeningFiles.SwitchTime(1.4f, 1) == 0 &&
                    ListeningFiles.SwitchTime(.5f, 1) == .5f, "shorter cut switch");
                track.Select(Cut.Long);
                Require(track.LyricsFor(track.Selected) == cues && track.FileFor(Cut.Default) == null, "cut-specific cues");
                string dst = Directory.CreateDirectory(Path.Combine(dir, "copies")).FullName;
                Reject(() => ListeningFiles.SaveCopy(a, dst, false));
                Reject(() => ListeningFiles.SaveCopy(lrc, dst, true));
                string bad = Path.Combine(dir, "invalid.wav");
                File.WriteAllBytes(bad, new byte[48]);
                Reject(() => ListeningFiles.SaveCopy(bad, dst, true));
                Reject(() => ListeningFiles.Audio("//invalid/unavailable.wav"));
                Require(!Directory.EnumerateFiles(dst).Any(), "unapproved export rejected");
                string copy = ListeningFiles.SaveCopy(a, dst, true);
                Require(File.ReadAllBytes(copy).SequenceEqual(File.ReadAllBytes(a)), "byte-identical silence");
                Reject(() => ListeningFiles.SaveCopy(a, dst, true));
                File.WriteAllText(lrc, "[invalid]");
                Reject(() => ListeningFiles.Lyrics(lrc));
                Require(track.LyricsFor(Cut.Long) == cues, "bad import leaves prior cues intact");
            }
            finally { Directory.Delete(dir, true); }

            string Silence(string name, int frames)
            {
                string path = Path.Combine(dir, name);
                using (var writer = new BinaryWriter(File.Create(path)))
                {
                    writer.Write(Encoding.ASCII.GetBytes("RIFF")); writer.Write(36 + frames * 2);
                    writer.Write(Encoding.ASCII.GetBytes("WAVEfmt ")); writer.Write(16);
                    writer.Write((short)1); writer.Write((short)1); writer.Write(8000); writer.Write(16000);
                    writer.Write((short)2); writer.Write((short)16);
                    writer.Write(Encoding.ASCII.GetBytes("data")); writer.Write(frames * 2);
                    writer.Write(new byte[frames * 2]);
                }
                return path;
            }

            void Reject(Action action)
            {
                try { action(); }
                catch (Exception e) when (e is IOException || e is InvalidOperationException || e is InvalidDataException) { return; }
                throw new InvalidOperationException("Listening check accepted invalid input");
            }
        }
    }
}
#endif
