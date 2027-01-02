using System;
using System.IO;
using System.Text;

namespace ProSek.Viewer
{
    // No catalog, cache or decoder dependencies. All inputs come from the local picker.
    internal static class ListeningFiles
    {
        private static string LocalPath(string input)
        {
            if (string.IsNullOrWhiteSpace(input) || !Path.IsPathRooted(input) ||
                input.StartsWith(@"\\", StringComparison.Ordinal) || input.StartsWith("//", StringComparison.Ordinal))
                throw new IOException("Choose a local path, not a URL or network share.");
            string path = Path.GetFullPath(input);
            if (Path.DirectorySeparatorChar == '\\')
            {
                if (path.StartsWith(@"\\", StringComparison.Ordinal) || path.IndexOf(':', 2) >= 0 ||
                    new DriveInfo(Path.GetPathRoot(path)).DriveType == DriveType.Network)
                    throw new IOException("Choose a file on a local drive.");
            }
            return path;
        }

        internal static string Audio(string input)
        {
            string file = LocalPath(input);
            string ext = Path.GetExtension(file).ToLowerInvariant();
            if (ext != ".wav" && ext != ".ogg") throw new IOException("Choose WAV or Ogg Vorbis audio.");
            using (var stream = File.OpenRead(file))
            using (var reader = new BinaryReader(stream))
            {
                // Reject renamed non-audio files without decoding any samples.
                if (ext == ".wav" && stream.Length >= 44 && reader.ReadUInt32() == 0x46464952) // RIFF
                {
                    stream.Position = 8;
                    if (reader.ReadUInt32() == 0x45564157) return file; // WAVE
                }
                if (ext == ".ogg" && stream.Length >= 35 && reader.ReadUInt32() == 0x5367674f) // OggS
                {
                    stream.Position = 26;
                    int segments = reader.ReadByte();
                    stream.Position += segments;
                    if (segments > 0 && stream.Length - stream.Position >= 7 && reader.ReadByte() == 1 &&
                        Encoding.ASCII.GetString(reader.ReadBytes(6)) == "vorbis") return file;
                }
            }
            throw new InvalidDataException("Not a WAV or Ogg Vorbis file.");
        }

        internal static string SaveCopy(string selectedFile, string folder, bool hasRights)
        {
            if (!hasRights) throw new InvalidOperationException("Confirm permission to copy this audio.");
            string source = Audio(selectedFile);
            string destination = Path.Combine(LocalPath(folder), Path.GetFileName(source));
            if (File.Exists(destination)) throw new IOException("File already exists. Choose another folder.");
            File.Copy(source, destination, false);
            return destination;
        }

        internal static ListeningLyrics Lyrics(string input)
        {
            string file = LocalPath(input);
            if (!Path.GetExtension(file).Equals(".lrc", StringComparison.OrdinalIgnoreCase))
                throw new IOException("Choose a timed .lrc text file.");
            using (var stream = File.OpenRead(file))
            using (var reader = new StreamReader(stream, new UTF8Encoding(false, true), true))
            {
                if (stream.Length > 1024 * 1024) throw new InvalidDataException("LRC exceeds 1 MB.");
                return ListeningLyrics.Read(reader);
            }
        }

        internal static float SwitchTime(float at, float length) => at >= 0 && at < length - .05f ? at : 0f;
    }

    // One set per song/vocal, with independent cues for differently edited cuts.
    internal sealed class ListeningTrack
    {
        internal enum Cut { Default, Long, Short }
        private readonly string[] _files = new string[3];
        private readonly ListeningLyrics[] _lyrics = new ListeningLyrics[3];
        internal Cut Selected { get; private set; }
        internal string FileFor(Cut cut) => _files[(int)cut];
        internal ListeningLyrics LyricsFor(Cut cut) => _lyrics[(int)cut];
        internal void SetLyrics(Cut cut, ListeningLyrics lyrics) => _lyrics[(int)cut] = lyrics;

        internal void Select(Cut cut)
        {
            if (cut != Cut.Default && FileFor(cut) == null) throw new InvalidOperationException("Assign this cut first.");
            Selected = cut;
        }

        internal void Assign(Cut cut, string path)
        {
            if (cut == Cut.Default) throw new ArgumentException(nameof(cut));
            string file = ListeningFiles.Audio(path);
            Cut other = cut == Cut.Long ? Cut.Short : Cut.Long;
            if (string.Equals(file, FileFor(other), StringComparison.OrdinalIgnoreCase))
                throw new IOException("Choose a different file for each cut.");
            if (file != FileFor(cut)) SetLyrics(cut, null);
            _files[(int)cut] = file;
            Selected = cut;
        }
    }
}
