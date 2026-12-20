// SPDX-License-Identifier: BSD-2-Clause

using System;
using System.Buffers;
using GUO.IO;

namespace GUO.Network
{
    /// <summary>
    ///     PORT DEVIATION (GUO): a packet frame as (array, offset, length) for the shared movement
    ///     codec (Uohd.Movement.ClassicWire). A reader over the network parser's buffer is read in
    ///     place; a reader over a bare span (a plugin or test frame) is copied into pooled scratch,
    ///     returned by Dispose (use it with <c>using</c>, so it is returned in a finally block).
    /// </summary>
    internal ref struct ClassicWireFrame
    {
        public readonly byte[] Data;
        public readonly int Offset, Length;
        private byte[] _rented;

        private ClassicWireFrame(byte[] data, int offset, int length, byte[] rented)
        {
            Data = data;
            Offset = offset;
            Length = length;
            _rented = rented;
        }

        /// <summary><paramref name="length" /> bytes of <paramref name="reader" /> from <paramref name="start" />; empty when out of range.</summary>
        public static ClassicWireFrame Of(in StackDataReader reader, int start, int length)
        {
            if (start < 0 || length < 0 || start > reader.Length - length)
            {
                return default;
            }

            if (reader.TryGetArray(start, out byte[] array, out int offset))
            {
                return new ClassicWireFrame(array, offset, length, null);
            }

            byte[] rented = ArrayPool<byte>.Shared.Rent(Math.Max(1, length));
            reader.Buffer.Slice(start, length).CopyTo(rented);

            return new ClassicWireFrame(rented, 0, length, rented);
        }

        /// <summary>The whole packet.</summary>
        public static ClassicWireFrame Of(in StackDataReader reader) => Of(reader, 0, (int) reader.Length);

        public void Dispose()
        {
            if (_rented != null)
            {
                ArrayPool<byte>.Shared.Return(_rented);
                _rented = null;
            }
        }
    }
}
