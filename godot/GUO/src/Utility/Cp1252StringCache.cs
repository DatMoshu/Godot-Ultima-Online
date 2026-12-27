// SPDX-License-Identifier: BSD-2-Clause
// Copyright (c) 2025, andreakarasho
// Adapted from ModernUO-Client src/ClassicUO.Utility/Cp1252StringCache.cs
// (commit c9680088169f68d082dbd5b43c9c631e7ea2aa98); see docs/upstream/LICENSE-ModernUO-Client-BSD-2.

using System;
using System.Buffers.Binary;
using System.Numerics;
using System.Text;

namespace GUO.Utility
{
    /// <summary>
    /// Bounded two-way set-associative cache of decoded CP1252 strings (names, labels, and repeated
    /// system lines), keyed by raw byte span so hits allocate nothing. Single-threaded owner check:
    /// lookups from any other thread decode without touching the cache.
    /// </summary>
    public sealed class Cp1252StringCache
    {
        private readonly int _owner;
        private readonly int _setMask;
        private readonly int _maxLength;
        private readonly string[] _strings;
        private readonly int[] _hashes;
        private readonly byte[] _lru;

        public long Hits, Misses, Bypassed, CharsSaved;

        public Cp1252StringCache(int sets = 1024, int maxLength = 64)
        {
            sets = (int)BitOperations.RoundUpToPowerOf2((uint)Math.Max(1, sets));
            _owner = Environment.CurrentManagedThreadId;
            _setMask = sets - 1;
            _maxLength = maxLength;
            _strings = new string[sets * 2];
            _hashes = new int[sets * 2];
            _lru = new byte[sets];
        }

        public int Capacity => _strings.Length;

        public string GetString(ReadOnlySpan<byte> bytes)
        {
            if (bytes.IsEmpty)
            {
                return string.Empty;
            }

            if (bytes.Length > _maxLength || Environment.CurrentManagedThreadId != _owner)
            {
                Bypassed++;
                return StringHelper.DecodeCp1252Uncached(bytes);
            }

            int hash = Hash(bytes);
            int set = hash & _setMask;
            int way0 = set << 1;

            if (_hashes[way0] == hash && Matches(_strings[way0], bytes))
            {
                _lru[set] = 1;
                Hits++;
                CharsSaved += bytes.Length;
                return _strings[way0];
            }

            if (_hashes[way0 + 1] == hash && Matches(_strings[way0 + 1], bytes))
            {
                _lru[set] = 0;
                Hits++;
                CharsSaved += bytes.Length;
                return _strings[way0 + 1];
            }

            Misses++;
            string s = StringHelper.DecodeCp1252Uncached(bytes);
            int victim = way0 + _lru[set];
            _strings[victim] = s;
            _hashes[victim] = hash;
            _lru[set] ^= 1;

            return s;
        }

        public void Clear()
        {
            Array.Clear(_strings);
            Array.Clear(_hashes);
            Array.Clear(_lru);
        }

        private static int Hash(ReadOnlySpan<byte> bytes)
        {
            const ulong K = 0x9E3779B97F4A7C15;
            ulong h = (ulong)bytes.Length * K;
            int i = 0;

            for (; i + 8 <= bytes.Length; i += 8)
            {
                h = BitOperations.RotateLeft((h ^ BinaryPrimitives.ReadUInt64LittleEndian(bytes.Slice(i))) * K, 29);
            }

            if (i < bytes.Length)
            {
                ulong tail = 0;

                for (int j = bytes.Length - 1; j >= i; j--)
                {
                    tail = (tail << 8) | bytes[j];
                }

                h = BitOperations.RotateLeft((h ^ tail) * K, 29);
            }

            h ^= h >> 32;

            return (int)(h * K >> 32);
        }

        private static bool Matches(string s, ReadOnlySpan<byte> bytes)
        {
            if (s == null || s.Length != bytes.Length)
            {
                return false;
            }

            if (Ascii.Equals(bytes, s))
            {
                return true;
            }

            for (int i = 0; i < bytes.Length; i++)
            {
                if (s[i] != StringHelper.Cp1252ToChar(bytes[i]))
                {
                    return false;
                }
            }

            return true;
        }
    }
}
