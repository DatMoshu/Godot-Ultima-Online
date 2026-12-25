// SPDX-License-Identifier: BSD-2-Clause

using System;
using System.Buffers;
using GUO.IO;

namespace GUO.Network
{
    /// <summary>
    ///     PORT DEVIATION (GUO): a packet frame as (array, offset, length) for the shared movement codec
    ///     (Uohd.Movement.ClassicWire): a copy of the reader's packet in pooled scratch, returned by
    ///     Dispose (use it with <c>using</c>, so it is returned in a finally block). Only a UOHD
    ///     connection's handlers (PacketHandlers.Uohd.cs) take one.
    /// </summary>
    internal ref struct ClassicWireFrame
    {
        public readonly byte[] Data;
        public readonly int Offset, Length;
        private byte[] _rented;

        private ClassicWireFrame(byte[] rented, int length)
        {
            Data = rented;
            Offset = 0;
            Length = length;
            _rented = rented;
        }

        /// <summary>The frame's own bytes, writable: the copy belongs to the caller until Dispose.</summary>
        public readonly Span<byte> Span => new Span<byte>(Data, Offset, Length);

        /// <summary><paramref name="length" /> bytes of <paramref name="reader" /> from <paramref name="start" />; empty when out of range.</summary>
        public static ClassicWireFrame Of(in StackDataReader reader, int start, int length)
        {
            if (start < 0 || length < 0 || start > reader.Length - length)
            {
                return default;
            }

            byte[] rented = ArrayPool<byte>.Shared.Rent(Math.Max(1, length));
            reader.Buffer.Slice(start, length).CopyTo(rented);

            return new ClassicWireFrame(rented, length);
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
