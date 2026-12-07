using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using ProSek.Generated;

namespace ProSek.Core
{
    /// <summary>
    /// Container obfuscation codec driven by <see cref="PjskGeneratedConfig"/>.
    /// </summary>
    public static class PjskCrypto
    {
        public static int ObfuscatedPrefix => PjskGeneratedConfig.CryptBufferSize;
        public static int SizePrefix => PjskGeneratedConfig.CryptHeaderSize;
        public static int HeaderValue => PjskGeneratedConfig.CryptInverseBitOn;
        public static int PlainHeaderValue => PjskGeneratedConfig.CryptInverseBitOff;

        private static readonly byte[] Magic = Encoding.ASCII.GetBytes(PjskGeneratedConfig.InnerBundleMagic);

        public static void InvertObfuscation(Span<byte> payload, int offset, int count)
        {
            int limit = Math.Min(count, ObfuscatedPrefix);
            int group = PjskGeneratedConfig.XorGroupSize;
            int active = PjskGeneratedConfig.XorGroupActive;
            byte mask = PjskGeneratedConfig.XorMask;
            for (int i = 0; i < limit; i++)
            {
                if ((i % group) < active)
                {
                    payload[offset + i] ^= mask;
                }
            }
        }

        public static byte[] Decrypt(byte[] stored, string source = "<memory>")
        {
            if (stored == null || stored.Length <= SizePrefix)
            {
                throw new InvalidDataException($"[{source}@0x0] stored bundle too small ({stored?.Length ?? 0} <= {SizePrefix})");
            }

            if (StartsWithMagic(stored, 0))
            {
                var copy = new byte[stored.Length];
                Buffer.BlockCopy(stored, 0, copy, 0, stored.Length);
                return copy;
            }

            int flags = BitConverter.ToInt32(stored, 0);
            if (flags != HeaderValue && flags != PlainHeaderValue)
            {
                throw new InvalidDataException(
                    $"[{source}@0x0] unexpected crypt_flags 0x{flags:X8} (expected 0x{HeaderValue:X8} or 0x{PlainHeaderValue:X8})");
            }

            int available = stored.Length - SizePrefix;
            var payload = new byte[available];
            Buffer.BlockCopy(stored, SizePrefix, payload, 0, available);
            if (flags == HeaderValue)
            {
                InvertObfuscation(payload, 0, payload.Length);
            }

            if (!StartsWithMagic(payload, 0))
            {
                throw new InvalidDataException(
                    $"[{source}@0x{SizePrefix:X}] bundle payload does not start with '{PjskGeneratedConfig.InnerBundleMagic}'");
            }
            return payload;
        }

        public static byte[] DecryptStream(Stream stream, string source = "<stream>")
        {
            long totalLen = stream.Length - stream.Position;
            if (totalLen <= SizePrefix)
            {
                throw new InvalidDataException($"[{source}@0x0] stream too small ({totalLen} <= {SizePrefix})");
            }

            byte[] headerBuf = new byte[SizePrefix];
            ReadExact(stream, headerBuf, 0, SizePrefix);
            int flags = BitConverter.ToInt32(headerBuf, 0);

            if (flags != HeaderValue && flags != PlainHeaderValue)
            {
                throw new InvalidDataException(
                    $"[{source}@0x0] unexpected crypt_flags 0x{flags:X8} (expected 0x{HeaderValue:X8} or 0x{PlainHeaderValue:X8})");
            }

            int payloadLen = checked((int)(totalLen - SizePrefix));
            byte[] payload = new byte[payloadLen];
            int chunk = PjskGeneratedConfig.StreamChunkBytes;
            int offset = 0;
            while (offset < payloadLen)
            {
                int toRead = Math.Min(chunk, payloadLen - offset);
                int got = stream.Read(payload, offset, toRead);
                if (got <= 0)
                {
                    throw new EndOfStreamException($"[{source}@0x{SizePrefix + offset:X}] unexpected EOF");
                }
                offset += got;
            }

            if (flags == HeaderValue)
            {
                InvertObfuscation(payload, 0, payload.Length);
            }
            if (!StartsWithMagic(payload, 0))
            {
                throw new InvalidDataException(
                    $"[{source}@0x{SizePrefix:X}] bundle payload does not start with '{PjskGeneratedConfig.InnerBundleMagic}'");
            }
            return payload;
        }

        public static byte[] Encrypt(byte[] payload)
        {
            var stored = new byte[payload.Length + SizePrefix];
            BitConverter.GetBytes(HeaderValue).CopyTo(stored, 0);
            Buffer.BlockCopy(payload, 0, stored, SizePrefix, payload.Length);
            InvertObfuscation(stored, SizePrefix, payload.Length);
            return stored;
        }

        private static void ReadExact(Stream s, byte[] buf, int offset, int count)
        {
            int read = 0;
            while (read < count)
            {
                int n = s.Read(buf, offset + read, count - read);
                if (n <= 0)
                {
                    throw new EndOfStreamException("unexpected end of stream");
                }
                read += n;
            }
        }

        private static bool StartsWithMagic(byte[] data, int offset)
        {
            if (data.Length - offset < Magic.Length)
            {
                return false;
            }
            for (int i = 0; i < Magic.Length; i++)
            {
                if (data[offset + i] != Magic[i])
                {
                    return false;
                }
            }
            return true;
        }

        public static byte[] Md5(byte[] data)
        {
            using (var md5 = MD5.Create())
            {
                return md5.ComputeHash(data);
            }
        }

        public static string Md5Hex(string text)
        {
            byte[] hash = Md5(Encoding.UTF8.GetBytes(text));
            var sb = new StringBuilder(hash.Length * 2);
            foreach (byte b in hash)
            {
                sb.Append(b.ToString("x2"));
            }
            return sb.ToString();
        }
    }
}
