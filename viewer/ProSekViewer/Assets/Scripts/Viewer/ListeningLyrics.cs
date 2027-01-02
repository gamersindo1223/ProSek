using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;

namespace ProSek.Viewer
{
    internal sealed class ListeningLyrics
    {
        private static readonly Regex Stamp = new Regex(@"\G\[([0-9]{1,4}):([0-5][0-9])(?:[.:]([0-9]{1,3}))?\]\s*", RegexOptions.CultureInvariant);
        private readonly List<(int ms, string text)> _lines = new List<(int, string)>();
        private int _offset;

        private ListeningLyrics() { }

        internal static ListeningLyrics Read(TextReader reader)
        {
            var result = new ListeningLyrics();
            var times = new List<int>();
            var byTime = new SortedDictionary<int, string>();
            int count = 0;
            string raw;
            while ((raw = reader.ReadLine()) != null)
            {
                string line = raw.Trim();
                if (line.StartsWith("[offset:", StringComparison.OrdinalIgnoreCase) && line.EndsWith("]", StringComparison.Ordinal))
                {
                    if (int.TryParse(line.Substring(8, line.Length - 9), NumberStyles.Integer,
                        CultureInfo.InvariantCulture, out int offset)) result._offset = offset;
                    continue;
                }
                times.Clear();
                int pos = 0;
                for (Match m = Stamp.Match(line); m.Success; m = m.NextMatch())
                {
                    int minutes = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
                    int seconds = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
                    int fraction = int.Parse(m.Groups[3].Value.PadRight(3, '0'), CultureInfo.InvariantCulture);
                    times.Add((minutes * 60 + seconds) * 1000 + fraction);
                    pos += m.Length;
                }
                if (times.Count == 0) continue;
                count += times.Count;
                if (count > 20000) throw new InvalidDataException("Too many LRC cues.");
                string text = line.Substring(pos);
                // A blank timed line clears the previous caption. Let the last line win at
                // identical timestamps rather than depending on an unstable sort order.
                foreach (int ms in times) byTime[ms] = text;
            }
            if (byTime.Count == 0) throw new InvalidDataException("No [mm:ss.xx] timing tags in this LRC.");
            foreach (var pair in byTime) result._lines.Add((pair.Key, pair.Value));
            return result;
        }

        // LRC positive offset means display sooner. Always find the last cue at/before
        // the transport position, including on reverse seeks, rate changes and loop wrap.
        internal int IndexAt(double seconds)
        {
            double ms = Math.Round(seconds * 1000) + _offset;
            int lo = 0, hi = _lines.Count;
            while (lo < hi)
            {
                int mid = lo + (hi - lo) / 2;
                if (_lines[mid].ms <= ms) lo = mid + 1;
                else hi = mid;
            }
            return lo - 1;
        }

        internal string Line(int index) => index >= 0 && index < _lines.Count ? _lines[index].text : string.Empty;
    }
}
