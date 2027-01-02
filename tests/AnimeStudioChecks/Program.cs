using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using AnimeStudio;
using Org.Brotli.Dec;
using Half = AnimeStudio.Half;

// Offline checks against the actual reader project; never resolve a game installation.
static class AnimeStudioChecks
{
    static int Main()
    {
        Action[] tests = { OfflineAssembly, Endianness, PartialReads, TruncatedReads, BoundedReads,
            RelativeSeek, HalfPrecision, Lz4Block, BrotliStreamRoundTrip, BrotliDictionary, LzmaStream, WebData };
        int failed = 0;
        foreach (var test in tests)
        {
            try { test(); Console.WriteLine("PASS " + test.Method.Name); }
            catch (Exception e) { failed++; Console.Error.WriteLine($"FAIL {test.Method.Name}: {e}"); }
        }
        Console.WriteLine($"AnimeStudio: {tests.Length - failed}/{tests.Length} passed");
        return failed == 0 ? 0 : 1;
    }

    static void Check(bool ok, string field)
    {
        if (!ok) throw new InvalidDataException(field);
    }

    static void Reject<T>(Action read) where T : Exception
    {
        try { read(); }
        catch (T) { return; }
        throw new InvalidDataException("Expected " + typeof(T).Name);
    }

    static void OfflineAssembly()
    {
        var assembly = typeof(EndianBinaryReader).Assembly;
        Check(assembly.GetName().Name == "UmaViewer.AnimeStudio", "unexpected prebuilt reader");
        Check(assembly.GetType("AnimeStudio.AIVersionManager") == null, "online updater compiled");
        Check(!assembly.GetReferencedAssemblies().Any(a => a.Name == "System.Net.Http"), "HTTP dependency");
    }

    static void Endianness()
    {
        using var reader = new EndianBinaryReader(new MemoryStream(new byte[] {
            1, 2, 3, 4, 0x3f, 0x80, 0, 0, 0x40, 0, 0, 0, 0, 0, 0, 0 }));
        Check(reader.ReadInt32() == 0x01020304 && reader.ReadSingle() == 1f && reader.ReadDouble() == 2d,
            "big-endian numbers");
        reader.Position = 0;
        reader.Endian = EndianType.LittleEndian;
        Check(reader.ReadUInt16() == 0x0201 && reader.Remaining == 14, "little-endian header");
    }

    sealed class Fragmented(byte[] bytes) : MemoryStream(bytes)
    {
        public override int Read(byte[] buffer, int offset, int count) => base.Read(buffer, offset, Math.Min(1, count));
        public override int Read(Span<byte> buffer) => base.Read(buffer[..Math.Min(1, buffer.Length)]);
    }

    static void PartialReads()
    {
        using var reader = new EndianBinaryReader(new Fragmented(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 }));
        Check(reader.ReadUInt64() == 0x0102030405060708UL && reader.Remaining == 0, "short read must retry");
    }

    static void TruncatedReads()
    {
        using var reader = new EndianBinaryReader(new MemoryStream(new byte[] { 1 }));
        foreach (Action read in new Action[] { () => reader.ReadInt16(), () => reader.ReadInt32(),
            () => reader.ReadInt64(), () => reader.ReadUInt16(), () => reader.ReadUInt32(),
            () => reader.ReadUInt64(), () => reader.ReadSingle(), () => reader.ReadDouble() })
        {
            reader.Position = 0;
            Reject<EndOfStreamException>(read);
        }
    }

    static void BoundedReads()
    {
        using var bytes = new MemoryStream(new byte[] { 0, 1, 2, 3, 4, 5 });
        using (var window = new BoundedStream(bytes, 2, 3, leaveOpen: true))
        {
            byte[] dest = new byte[4];
            Check(window.Read(dest, 0, dest.Length) == 3 && dest.SequenceEqual(new byte[] { 2, 3, 4, 0 }) &&
                window.ReadByte() == -1, "window end");
            Reject<IOException>(() => window.Seek(1, SeekOrigin.End));
        }
        Check(bytes.ReadByte() == 5, "leave open");
    }

    static void RelativeSeek()
    {
        using var bytes = new MemoryStream(new byte[] { 0, 1, 2, 3, 4, 5 });
        using var offset = new OffsetStream(bytes, 2);
        Check(offset.ReadByte() == 2 && offset.Seek(1, SeekOrigin.Current) == 2 && offset.ReadByte() == 4,
            "relative seek must retain the view origin");
        Check(offset.Seek(-1, SeekOrigin.End) == 3 && offset.ReadByte() == 5, "seek from end");
        Reject<IOException>(() => offset.Seek(-1, SeekOrigin.Begin));
    }

    static void HalfPrecision()
    {
        Check(Half.GetBits((Half)1.5f) == 0x3e00 && (float)Half.ToHalf(0xc000) == -2f &&
            Half.IsPositiveInfinity(Half.ToHalf(0x7c00)), "binary16");
    }

    static void Lz4Block()
    {
        // Three literals, nine bytes of overlapping back-reference, then five literals.
        byte[] block = { 0x35, 97, 98, 99, 3, 0, 0x50, 49, 50, 51, 52, 53 };
        byte[] result = new byte[17];
        Check(LZ4.Instance.Decompress(block, result) == result.Length &&
            Encoding.ASCII.GetString(result) == "abcabcabcabc12345", "LZ4 match");
    }

    static void BrotliStreamRoundTrip()
    {
        byte[] original = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("local dictionary, information and text. ", 80)));
        using var compressed = new MemoryStream();
        using (var writer = new BrotliStream(compressed, CompressionLevel.SmallestSize, leaveOpen: true))
            writer.Write(original);
        compressed.Position = 0;
        using var decoder = new BrotliInputStream(compressed);
        using var decoded = new MemoryStream();
        decoder.CopyTo(decoded, 73);
        Check(decoded.ToArray().SequenceEqual(original), "Brotli bytes");
    }

    static void BrotliDictionary()
    {
        // Independent Brotli quality-11 vector for a static dictionary prefix.
        // No host, connection, or call to the vendored encoder is involved.
        using var source = new MemoryStream(Convert.FromHexString("1b0b00f825002298f00501"));
        using var decoder = new BrotliInputStream(source);
        using var output = new MemoryStream();
        decoder.CopyTo(output);
        Check(Encoding.ASCII.GetString(output.ToArray()) == Uri.UriSchemeHttps + Uri.SchemeDelimiter + "www.",
            "Brotli static dictionary prefix");
    }

    static void LzmaStream()
    {
        // Python lzma.compress(b'local fixture', format=lzma.FORMAT_ALONE, preset=0).
        using var source = new MemoryStream(Convert.FromHexString("5d00000400ffffffffffffffff00361bc88cef3b64a45e6a90ca4a61cf80fcffffbd200000"));
        using var output = SevenZipHelper.StreamDecompress(source);
        Check(output.Position == 0 && Encoding.ASCII.GetString(output.ToArray()) == "local fixture", "LZMA bytes");
    }

    static void WebData()
    {
        using var bytes = new MemoryStream();
        using var writer = new BinaryWriter(bytes, Encoding.UTF8, true);
        writer.Write("UnityWebData1.0\0"u8);
        var path = "folder/local.txt"u8;
        int headerSize = (int)bytes.Position + 4 * sizeof(int) + path.Length;
        writer.Write(headerSize); writer.Write(headerSize); writer.Write(3);
        writer.Write(path.Length); writer.Write(path); writer.Write("abc"u8);
        bytes.Position = 0;
        using var reader = new FileReader("fixture.data", bytes, leaveOpen: true);
        Check(reader.FileType == FileType.WebFile && reader.Position == 0, "UnityWebData classification");
        var entry = new WebFile(reader).fileList.Single();
        using var payload = entry.stream;
        Check(entry.path == "folder/local.txt" && entry.fileName == "local.txt" && payload.Length == 3 &&
              payload.ReadByte() == 'a' && payload.ReadByte() == 'b' && payload.ReadByte() == 'c', "UnityWebData entry");
        bytes.SetLength(bytes.Length - 1); reader.Position = 0;
        Reject<InvalidDataException>(() => new WebFile(reader));
    }
}
