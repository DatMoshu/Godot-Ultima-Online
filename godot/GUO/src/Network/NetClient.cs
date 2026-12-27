// SPDX-License-Identifier: BSD-2-Clause

using GUO.Network.Encryption;
using GUO.Utility;
using GUO.Utility.Logging;
using System;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Threading;
using GUO.Network.Socket;
using Uohd.Movement;

namespace GUO.Network
{
    internal sealed class NetClient
    {
        private const int BUFF_SIZE = 0x10000;

        private readonly byte[] _compressedBuffer = new byte[4096];
        private readonly byte[] _uncompressedBuffer = new byte[BUFF_SIZE];
        private readonly byte[] _sendingBuffer = new byte[4096];
        private readonly Huffman _huffman = new Huffman();
        private bool _isCompressionEnabled;
        private bool _awaitingCharacterList;
        private uint? _localIP;
        private readonly CircularBuffer _sendStream;
        private SocketWrapper _socket = null;
        private SocketWrapperType? _socketType;
        private int _connectionGeneration;

        // PORT DEVIATION (GUO): bounded multi-slice per-frame drain adapted from
        // ModernUO-Client src/ClassicUO.Client/Network/NetClient.cs (c9680088, BSD-2-Clause).
        // GUO_NET_DRAIN=0 restores single 4 KiB read per frame.
        internal static readonly bool DrainEnabled =
            Environment.GetEnvironmentVariable("GUO_NET_DRAIN") != "0";
        public const int DefaultFrameByteCap = 128 * 1024;
        public const int DefaultFramePacketCap = 1500;
        public const double DefaultFrameMs = 2.0;

        internal static readonly int FrameByteCap =
            int.TryParse(Environment.GetEnvironmentVariable("GUO_NET_CAP_BYTES"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int bc) && bc > 0
                ? bc : DefaultFrameByteCap;
        internal static readonly int FramePacketCap =
            int.TryParse(Environment.GetEnvironmentVariable("GUO_NET_CAP_PACKETS"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int pc) && pc > 0
                ? pc : DefaultFramePacketCap;
        internal static readonly double FrameMsCap =
            double.TryParse(Environment.GetEnvironmentVariable("GUO_NET_CAP_MS"), NumberStyles.Float, CultureInfo.InvariantCulture, out double mc) && mc >= 0
                ? mc : DefaultFrameMs;

        public int ConnectionGeneration => Volatile.Read(ref _connectionGeneration);
        public int LastDrainBytes { get; private set; }
        public int LastDrainSlices { get; private set; }


        public NetClient()
        {
            Statistics = new NetStatistics(this);
            _sendStream = new CircularBuffer();
        }

        public static NetClient Socket { get; private set; } = new();

        public EncryptionType Load(ClientVersion clientVersion, EncryptionType encryption)
        {
            PacketsTable = new PacketsTable(clientVersion);

            if (encryption != 0)
            {
                Encryption = new EncryptionHelper(clientVersion);
                Log.Trace("Calculating encryption by client version...");
                Log.Trace($"encryption: {Encryption.EncryptionType}");

                if (Encryption.EncryptionType != encryption)
                {
                    Log.Warn($"Encryption found: {Encryption.EncryptionType}");
                    encryption = Encryption.EncryptionType;
                }
            }

            return encryption;
        }


        public bool IsConnected => _socket != null && _socket.IsConnected;
        public NetStatistics Statistics { get; }
        public EncryptionHelper? Encryption { get; private set; }
        public PacketsTable PacketsTable { get; private set; }

        public uint LocalIP
        {
            get
            {
                if (!_localIP.HasValue)
                {
                    try
                    {
                        byte[] addressBytes = (_socket?.LocalEndPoint as IPEndPoint)?.Address.MapToIPv4().GetAddressBytes();

                        if (addressBytes != null && addressBytes.Length != 0)
                        {
                            _localIP = (uint)(addressBytes[0] | (addressBytes[1] << 8) | (addressBytes[2] << 16) | (addressBytes[3] << 24));
                        }

                        if (!_localIP.HasValue || _localIP == 0)
                        {
                            _localIP = 0x100007f;
                        }
                    }
                    catch (Exception ex)
                    {
                        Log.Error($"error while retriving local endpoint address: \n{ex}");

                        _localIP = 0x100007f;
                    }
                }

                return _localIP.Value;
            }
        }


        public event EventHandler Connected;
        public event EventHandler<SocketError> Disconnected;
        internal bool HasMovementPolicy { get; private set; }
        internal bool ServerAllowsSubTileMovement { get; private set; } = true;
        internal bool ServerAllowsBackpedal { get; private set; }

        internal bool UseSubTileMovement(bool playerPreference) =>
            playerPreference && PacketsTable?.UsesUohdProtocol == true && ServerAllowsSubTileMovement;

        private void SetupSocket(SocketWrapperType wrapperType)
        {
            _socket?.Dispose();

            _socket = wrapperType switch
            {
                SocketWrapperType.TcpSocket => new TcpSocketWrapper(),
                // PORT DEVIATION (GUO): in a browser the WebSocket is Godot's
                // (the page's own), polled; upstream's wrapper needs a raw TCP
                // socket and a blocking connect. See GodotWebSocketWrapper.
                SocketWrapperType.WebSocket when OperatingSystem.IsBrowser() => new GodotWebSocketWrapper(),
                // END PORT DEVIATION (GUO)
                SocketWrapperType.WebSocket => new WebSocketWrapper(),
                _ => throw new ArgumentOutOfRangeException(nameof(wrapperType), wrapperType, null)
            };

            _socket.OnConnected += (o, e) =>
            {
                Statistics.Reset();
                Connected?.Invoke(this, EventArgs.Empty);
            };

            _socket.OnDisconnected += (_, _) => Disconnected?.Invoke(this, SocketError.Success);
            _socket.OnError += (_, e) => Disconnected?.Invoke(this, e);
        }

        public void Connect(string ip, ushort port)
        {
            Interlocked.Increment(ref _connectionGeneration);
            _awaitingCharacterList = false;
            HasMovementPolicy = false;
            ServerAllowsSubTileMovement = true;
            ServerAllowsBackpedal = false;
            _sendStream.Clear();
            _huffman.Reset();
            Statistics.Reset();

            if (string.IsNullOrEmpty(ip))
                throw new ArgumentNullException(nameof(ip));

            // PORT DEVIATION (GUO): select the UOHD framing only for the configured endpoint.
            PacketsTable.UsesUohdProtocol = string.Equals(
                Environment.GetEnvironmentVariable("GUO_UOHD_ENDPOINT"), $"{ip}:{port}", StringComparison.OrdinalIgnoreCase
            );

            var isWebsocketAddress = ip.ToLowerInvariant().Substring(0, 2) is "ws" or "wss";
            var addr = $"{(isWebsocketAddress ? "" : "tcp://")}{ip}:{port}";

            if (!Uri.TryCreate(addr, UriKind.RelativeOrAbsolute, out var uri))
                throw new UriFormatException($"NetClient::Connect() invalid Uri {addr}");

            Log.Trace($"Connecting to {uri}");

            // First connected socket sets the type for any future sockets.
            // This prevents the client from swapping from WS -> TCP on game server login
            SetupSocket(_socketType ??= isWebsocketAddress ? SocketWrapperType.WebSocket : SocketWrapperType.TcpSocket);
            _socket.Connect(uri);
        }

        public void Disconnect()
        {
            Interlocked.Increment(ref _connectionGeneration);
            _isCompressionEnabled = false;
            _awaitingCharacterList = false;
            HasMovementPolicy = false;
            ServerAllowsSubTileMovement = true;
            ServerAllowsBackpedal = false;
            Statistics.Reset();
            _socket?.Disconnect(); // PORT DEVIATION (GUO): offline world fixtures have no socket.
        }

        public void EnableCompression()
        {
            Interlocked.Increment(ref _connectionGeneration);
            _isCompressionEnabled = true;
            _awaitingCharacterList = true;
            ServerAllowsBackpedal = false;
            _huffman.Reset();
            _sendStream.Clear();
        }

        internal enum UohdOfferResult { OtherPacket, Accepted, Unsupported }

        internal UohdOfferResult ReadUohdOffer(ReadOnlySpan<byte> packet)
        {
            if (!_awaitingCharacterList || packet.IsEmpty)
                return UohdOfferResult.OtherPacket;

            if (packet[0] == 0xA9)
                _awaitingCharacterList = false;

            // PORT DEVIATION (GUO): the game server can advertise UOHD framing
            // using a standard extended-command header before character selection.
            if (packet.Length < 5 || packet[0] != MovementPolicyWire.PacketId || packet[3] != 0)
                return UohdOfferResult.OtherPacket;

            if (packet[4] == MovementPolicyWire.PolicyCommand &&
                packet.Length == MovementPolicyWire.PacketLength && PacketsTable.UsesUohdProtocol)
            {
                HasMovementPolicy = true;
                ServerAllowsSubTileMovement = MovementPolicyWire.AllowsSubTileMovement(packet[5]);
                ServerAllowsBackpedal = MovementPolicyWire.AllowsBackpedal(packet[5]);
                return UohdOfferResult.Accepted;
            }

            if (packet[4] != MovementPolicyWire.FramingCommand)
                return UohdOfferResult.OtherPacket;

            if (packet.Length != MovementPolicyWire.PacketLength || packet[5] != MovementPolicyWire.FramingVersion)
            {
                Log.Warn("Unsupported UOHD movement protocol announcement.");
                Disconnect();
                Disconnected?.Invoke(this, SocketError.ProtocolNotSupported);
                return UohdOfferResult.Unsupported;
            }

            PacketsTable.UsesUohdProtocol = true;
            Log.Info("Server advertised UOHD movement protocol v1.");
            return UohdOfferResult.Accepted;
        }


        public ArraySegment<byte> CollectAvailableData() => CollectAvailableData(out _);

        private ArraySegment<byte> CollectAvailableData(out int rawBytes)
        {
            rawBytes = 0;
            if (_socket == null)
            {
                return ArraySegment<byte>.Empty;
            }

            try
            {
                var size = _socket.Read(_compressedBuffer);

                if (size <= 0)
                {
                    return ArraySegment<byte>.Empty;
                }

                rawBytes = size;
                Statistics.TotalBytesReceived += (uint)size;

                var segment = new ArraySegment<byte>(_compressedBuffer, 0, size);
                var span = _compressedBuffer.AsSpan(0, size);

                ProcessEncryption(span);

                return DecompressBuffer(segment);
            }
            catch (SocketException ex)
            {
                Log.Error("socket error when receving:\n" + ex);

                Disconnect();
                Disconnected?.Invoke(this, ex.SocketErrorCode);
            }
            catch (Exception ex)
            {
                if (ex.InnerException is SocketException socketEx)
                {
                    Log.Error("main exception:\n" + ex);
                    Log.Error("socket error when receving:\n" + socketEx);

                    Disconnect();
                    Disconnected?.Invoke(this, socketEx.SocketErrorCode);
                }
                else
                {
                    Log.Error("fatal error when receving:\n" + ex);

                    Disconnect();
                    Disconnected?.Invoke(this, SocketError.SocketError);

                    throw;
                }
            }

            return ArraySegment<byte>.Empty;
        }

        /// <summary>
        /// Reads and parses available socket slices up to the frame's byte, packet and time budgets,
        /// stopping immediately if a packet handler swaps the connection or compression state (0x8C relay).
        /// Browser WebSocket keeps single-read-per-frame behavior.
        /// </summary>
        public int Drain(GUO.Game.World world)
        {
            LastDrainBytes = 0;
            LastDrainSlices = 0;

            if (!DrainEnabled || OperatingSystem.IsBrowser() || _socket is GodotWebSocketWrapper)
            {
                long recvAt = GUO.Renderer.PerfStages.Now();
                var single = CollectAvailableData(out int rawSingle);
                LastDrainBytes = rawSingle;
                LastDrainSlices = rawSingle > 0 ? 1 : 0;
                recvAt = GUO.Renderer.PerfStages.Add(GUO.Renderer.PerfStages.Stage.NetworkReceive, recvAt);
                int count = PacketHandlers.Handler.ParsePackets(this, world, single);
                GUO.Renderer.PerfStages.Add(GUO.Renderer.PerfStages.Stage.NetworkParse, recvAt);
                return count;
            }

            int startGen = ConnectionGeneration;
            long drainStart = FrameMsCap > 0 ? Stopwatch.GetTimestamp() : 0;
            int totalPackets = 0;
            bool parsedOnce = false;

            while (_socket != null && ConnectionGeneration == startGen && LastDrainBytes < FrameByteCap && totalPackets < FramePacketCap)
            {
                if (LastDrainSlices > 0 && FrameMsCap > 0 && Stopwatch.GetElapsedTime(drainStart).TotalMilliseconds >= FrameMsCap)
                {
                    break;
                }

                long recvAt = GUO.Renderer.PerfStages.Now();
                var slice = CollectAvailableData(out int rawRead);
                GUO.Renderer.PerfStages.Add(GUO.Renderer.PerfStages.Stage.NetworkReceive, recvAt);

                if (rawRead <= 0)
                {
                    break;
                }

                LastDrainBytes += rawRead;
                LastDrainSlices++;

                if (slice.Count > 0)
                {
                    long parseAt = GUO.Renderer.PerfStages.Now();
                    totalPackets += PacketHandlers.Handler.ParsePackets(this, world, slice);
                    GUO.Renderer.PerfStages.Add(GUO.Renderer.PerfStages.Stage.NetworkParse, parseAt);
                    parsedOnce = true;

                    if (ConnectionGeneration != startGen)
                    {
                        break;
                    }
                }
            }

            if (!parsedOnce)
            {
                long parseAt = GUO.Renderer.PerfStages.Now();
                totalPackets += PacketHandlers.Handler.ParsePackets(this, world, ArraySegment<byte>.Empty);
                GUO.Renderer.PerfStages.Add(GUO.Renderer.PerfStages.Stage.NetworkParse, parseAt);
            }

            return totalPackets;
        }

        public void Flush()
        {
            ProcessSend();
            Statistics.Update();
        }

        /// <summary>PORT DEVIATION (GUO): lets a probe read what is about to be sent, before encryption.</summary>
        internal static Action<byte[]> Tap;

        public void Send(Span<byte> message, bool ignorePlugin = false, bool skipEncryption = false)
        {
            Tap?.Invoke(message.ToArray());

#if DEBUG
            if (!IsConnected && Host.UohdShot.CheckingInput && !message.IsEmpty && message[0] is 0xBF or 0x02 or 0x12)
                Host.UohdShot.LastRequest = message.ToArray();
#endif
            if (!IsConnected || message.IsEmpty)
            {
                return;
            }

            if (!ignorePlugin && !Plugin.ProcessSendPacket(ref message))
            {
                return;
            }

            if (message.IsEmpty)
                return;

            PacketLogger.Default?.Log(message, true);

            if (!skipEncryption)
            {
                Encryption?.Encrypt(!_isCompressionEnabled, message, message, message.Length);
            }

            lock (_sendStream)
            {
                //_socket.Send(data, 0, length);
                _sendStream.Enqueue(message);
            }

            Statistics.TotalBytesSent += (uint)message.Length;
            Statistics.TotalPacketsSent++;
        }

        private void ProcessEncryption(Span<byte> buffer)
        {
            if (!_isCompressionEnabled)
                return;

            Encryption?.Decrypt(buffer, buffer, buffer.Length);
        }

        private void ProcessSend()
        {
            if (!IsConnected)
                return;

            try
            {
                lock (_sendStream)
                {
                    while (_sendStream.Length > 0)
                    {
                        var read = _sendStream.Dequeue(_sendingBuffer, 0, _sendingBuffer.Length);

                        if (read <= 0)
                        {
                            break;
                        }

                        _socket.Send(_sendingBuffer, 0, read);
                    }
                }
            }
            catch (SocketException ex)
            {
                Log.Error("socket error when sending:\n" + ex);

                Disconnect();
                Disconnected?.Invoke(this, ex.SocketErrorCode);
            }
            catch (Exception ex)
            {
                if (ex.InnerException is SocketException socketEx)
                {
                    Log.Error("main exception:\n" + ex);
                    Log.Error("socket error when sending:\n" + socketEx);

                    Disconnect();
                    Disconnected?.Invoke(this, socketEx.SocketErrorCode);
                }
                else
                {
                    Log.Error("fatal error when sending:\n" + ex);

                    Disconnect();
                    Disconnected?.Invoke(this, SocketError.SocketError);

                    throw;
                }
            }
        }

        private ArraySegment<byte> DecompressBuffer(ArraySegment<byte> buffer)
        {
            if (!_isCompressionEnabled)
                return buffer;

            var size = 65536;
            bool decompressed;
            // PORT DEVIATION (GUO): time only Huffman decode, not failure callbacks.
            // Nested inside receive; the buffers and disconnect order are unchanged.
            using (var timing = new GUO.Renderer.PerfStages.Scope(GUO.Renderer.PerfStages.Stage.NetworkDecompress))
            {
                decompressed = _huffman.Decompress(buffer, _uncompressedBuffer, ref size);
            }

            if (!decompressed)
            {
                Disconnect();
                Disconnected?.Invoke(this, SocketError.SocketError);

                return ArraySegment<byte>.Empty;
            }

            return new ArraySegment<byte>(_uncompressedBuffer, 0, size);
        }
    }
}
