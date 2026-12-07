using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace ProSek.Core
{
    /// <summary>
    /// The container obfuscation Project Sekai applies to every asset bundle.
    ///
    /// A stored file is a 4-byte little-endian header (always 16 in the 7.1.0
    /// store) followed by the UnityFS payload. The first 128 bytes of that
    /// payload are XORed with 0xFF on the 5 of every 8 bytes (indices where
    /// <c>i % 8 &lt; 5</c>). The game implements this as <c>CP.InvertedBytesAB</c>
    /// (RVA 0x5DC6EE0), called from <c>CP.AssetBundleStream.Read</c>.
    /// </summary>
    public static class PjskCrypto
    {
        /// <summary>Number of leading payload bytes that are obfuscated.</summary>
        public const int ObfuscatedPrefix = 128;

        /// <summary>Length of the header that precedes the payload.</summary>
        public const int SizePrefix = 4;

        /// <summary>The header value observed on every bundle in the store.</summary>
        public const int HeaderValue = 16;

        private static readonly byte[] Magic = { (byte)'U', (byte)'n', (byte)'i', (byte)'t', (byte)'y', (byte)'F', (byte)'S' };

        /// <summary>Apply the XOR mask in place. The transform is its own inverse.</summary>
        public static void InvertObfuscation(Span<byte> payload, int offset, int count)
        {
            int limit = Math.Min(count, ObfuscatedPrefix);
            for (int i = 0; i < limit; i++)
            {
                if (i % 8 < 5)
                {
                    payload[offset + i] ^= 0xFF;
                }
            }
        }

        /// <summary>
        /// Strip the header and de-obfuscate a stored bundle, returning a
        /// UnityFS payload ready for <c>AssetBundle.LoadFromMemory</c>.
        /// </summary>
        public static byte[] Decrypt(byte[] stored)
        {
            if (stored == null || stored.Length <= SizePrefix)
            {
                throw new InvalidDataException("stored bundle is too small to contain a payload");
            }

            int available = stored.Length - SizePrefix;
            var payload = new byte[available];
            Buffer.BlockCopy(stored, SizePrefix, payload, 0, available);
            InvertObfuscation(payload, 0, payload.Length);

            // The header value is not a length (it is a constant 16 on every
            // bundle in the store), so the payload magic is the real check that
            // this file is what the caller thinks it is.
            for (int i = 0; i < Magic.Length; i++)
            {
                if (payload[i] != Magic[i])
                {
                    throw new InvalidDataException(
                        $"stored bundle does not decode to a UnityFS payload (header 0x{BitConverter.ToInt32(stored, 0):x8})");
                }
            }
            return payload;
        }

        /// <summary>Reverse of <see cref="Decrypt"/>, for round-trip tests and patching.</summary>
        public static byte[] Encrypt(byte[] payload)
        {
            var stored = new byte[payload.Length + SizePrefix];
            BitConverter.GetBytes(HeaderValue).CopyTo(stored, 0);
            Buffer.BlockCopy(payload, 0, stored, SizePrefix, payload.Length);
            InvertObfuscation(stored, SizePrefix, payload.Length);
            return stored;
        }

        public static byte[] Md5(byte[] data)
        {
            using (var md5 = MD5.Create())
            {
                return md5.ComputeHash(data);
            }
        }

        /// <summary>Lower-case hex MD5, the form used throughout the store layout.</summary>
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
