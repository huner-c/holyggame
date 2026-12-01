using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using UnityEngine;

namespace HandMagicTest
{
    [Serializable]
    public class HandPacket
    {
        public bool detected;
        public int handedness;
        public string gesture;
        public float pinchStrength;
        public float fps;
        public float[] landmarks;
        public float[] worldLandmarks;
    }

    [Serializable]
    public class HandFrame
    {
        public HandPacket[] hands;
        public int handCount;
        public float fps;
        public uint sequence;
        public string sourceName;
    }

    public class HandTrackingServer : MonoBehaviour
    {
        private const string WebSocketGuid = "258EAFA5-E914-47DA-95CA-C5AB0DC85B11";
        private const int MaxWebSocketPayloadBytes = 1048576;

        private const int UdpHeaderBytes = 13;
        private const int UdpHandBytes = 510;
        private const int UdpFloatArrayBytes = 63 * sizeof(float);
        private const int UdpMaxHands = 2;
        private const double UdpPriorityWindowSeconds = 0.5;
        private const double ConnectionTimeoutSeconds = 2.5;

        private const string TransportUdp = "UDP (Laptop)";
        private const string TransportWebSocket = "WebSocket";
        private const string TransportHttp = "HTTP";
        private const string TransportNone = "None";

        private static readonly string[] GestureIdToName = { "NONE", "OPEN", "POINT", "PINCH", "FIST" };

        [SerializeField] private int port = 8765;
        [SerializeField] private int udpPort = 8766;

        private TcpListener _listener;
        private Thread _acceptThread;
        private UdpClient _udpClient;
        private Thread _udpThread;
        private volatile bool _running;
        private string _webHtmlPath;

        private readonly byte[] _udpRecvBuffer = new byte[2048];
        private HandFrame[] _udpFrames;
        private HandFrame[] _legacyFrames;

        private readonly object _packetLock = new object();
        private int _udpReadIndex;
        private DateTime _lastUdpPacketUtc = DateTime.MinValue;
        private uint _lastUdpSequence;
        private bool _hasUdpSequence;

        private int _legacyReadIndex;
        private HandPacket _latestPacket;
        private DateTime _lastPacketUtc = DateTime.MinValue;
        private string _lastLegacyTransport = TransportHttp;

        private readonly object _wsClientsLock = new object();
        private readonly List<TcpClient> _activeWsClients = new List<TcpClient>();

        public int Port => port;
        public int UdpPort => udpPort;

        public bool IsWebSocketActive
        {
            get
            {
                lock (_wsClientsLock)
                {
                    return _activeWsClients.Count > 0;
                }
            }
        }

        public bool IsUdpActive
        {
            get
            {
                lock (_packetLock)
                {
                    if (_lastUdpPacketUtc == DateTime.MinValue) return false;
                    return (DateTime.UtcNow - _lastUdpPacketUtc).TotalSeconds <= UdpPriorityWindowSeconds;
                }
            }
        }

        public bool IsConnected
        {
            get
            {
                DateTime utcNow = DateTime.UtcNow;
                lock (_packetLock)
                {
                    bool udpOk = _lastUdpPacketUtc != DateTime.MinValue &&
                                 (utcNow - _lastUdpPacketUtc).TotalSeconds < ConnectionTimeoutSeconds;
                    bool legacyOk = _lastPacketUtc != DateTime.MinValue &&
                                    (utcNow - _lastPacketUtc).TotalSeconds < ConnectionTimeoutSeconds;
                    return udpOk || legacyOk;
                }
            }
        }

        public string ActiveTransportLabel
        {
            get
            {
                bool wsActive = IsWebSocketActive;
                DateTime utcNow = DateTime.UtcNow;

                lock (_packetLock)
                {
                    bool hasUdp = _lastUdpPacketUtc != DateTime.MinValue;
                    double udpAge = hasUdp ? (utcNow - _lastUdpPacketUtc).TotalSeconds : double.MaxValue;
                    if (hasUdp && udpAge <= UdpPriorityWindowSeconds)
                    {
                        return TransportUdp;
                    }

                    bool hasLegacy = _lastPacketUtc != DateTime.MinValue;
                    double legacyAge = hasLegacy ? (utcNow - _lastPacketUtc).TotalSeconds : double.MaxValue;
                    if (hasLegacy && legacyAge < ConnectionTimeoutSeconds && (!hasUdp || legacyAge <= udpAge))
                    {
                        return _lastLegacyTransport;
                    }

                    if (wsActive)
                    {
                        return TransportWebSocket;
                    }

                    if (hasUdp && udpAge < ConnectionTimeoutSeconds)
                    {
                        return TransportUdp;
                    }

                    return TransportNone;
                }
            }
        }

        public bool TryGetLatestFrame(out HandFrame frame, out float ageSeconds)
        {
            DateTime utcNow = DateTime.UtcNow;
            lock (_packetLock)
            {
                bool hasUdp = _lastUdpPacketUtc != DateTime.MinValue;
                double udpAge = hasUdp ? (utcNow - _lastUdpPacketUtc).TotalSeconds : double.MaxValue;

                bool hasLegacy = _latestPacket != null && _lastPacketUtc != DateTime.MinValue;
                double legacyAge = hasLegacy ? (utcNow - _lastPacketUtc).TotalSeconds : double.MaxValue;

                if (hasUdp && udpAge <= UdpPriorityWindowSeconds)
                {
                    frame = _udpFrames[_udpReadIndex];
                    ageSeconds = (float)udpAge;
                    return true;
                }

                if (hasLegacy && (!hasUdp || legacyAge <= udpAge || udpAge > UdpPriorityWindowSeconds))
                {
                    frame = _legacyFrames[_legacyReadIndex];
                    ageSeconds = (float)legacyAge;
                    return true;
                }

                if (hasUdp)
                {
                    frame = _udpFrames[_udpReadIndex];
                    ageSeconds = (float)udpAge;
                    return true;
                }

                frame = null;
                ageSeconds = float.MaxValue;
                return false;
            }
        }

        public bool TryGetLatest(out HandPacket packet, out float ageSeconds)
        {
            DateTime utcNow = DateTime.UtcNow;
            lock (_packetLock)
            {
                bool hasUdp = _lastUdpPacketUtc != DateTime.MinValue;
                double udpAge = hasUdp ? (utcNow - _lastUdpPacketUtc).TotalSeconds : double.MaxValue;

                bool hasLegacy = _latestPacket != null && _lastPacketUtc != DateTime.MinValue;
                double legacyAge = hasLegacy ? (utcNow - _lastPacketUtc).TotalSeconds : double.MaxValue;

                if (hasUdp && udpAge <= UdpPriorityWindowSeconds)
                {
                    packet = _udpFrames[_udpReadIndex].hands[0];
                    ageSeconds = (float)udpAge;
                    return true;
                }

                if (hasLegacy)
                {
                    packet = _latestPacket;
                    ageSeconds = (float)legacyAge;
                    return true;
                }

                if (hasUdp)
                {
                    packet = _udpFrames[_udpReadIndex].hands[0];
                    ageSeconds = (float)udpAge;
                    return true;
                }

                packet = null;
                ageSeconds = float.MaxValue;
                return false;
            }
        }

        private void Awake()
        {
            _webHtmlPath = Path.Combine(Application.dataPath, "HandMagicTest", "Web", "hand_tracker.html");
            EnsureBuffersInitialized();
            StartServer();
        }

        private void EnsureBuffersInitialized()
        {
            if (_udpFrames == null)
            {
                _udpFrames = new[]
                {
                    CreatePreallocatedFrame(TransportUdp),
                    CreatePreallocatedFrame(TransportUdp)
                };
            }

            if (_legacyFrames == null)
            {
                _legacyFrames = new[]
                {
                    CreatePreallocatedFrame(TransportHttp),
                    CreatePreallocatedFrame(TransportHttp)
                };
            }
        }

        private static HandFrame CreatePreallocatedFrame(string sourceName)
        {
            var frame = new HandFrame
            {
                hands = new HandPacket[UdpMaxHands],
                handCount = 0,
                fps = 0f,
                sequence = 0u,
                sourceName = sourceName
            };

            for (int i = 0; i < UdpMaxHands; i++)
            {
                frame.hands[i] = new HandPacket
                {
                    detected = false,
                    handedness = 0,
                    gesture = "NONE",
                    pinchStrength = 0f,
                    fps = 0f,
                    landmarks = new float[63],
                    worldLandmarks = new float[63]
                };
            }

            return frame;
        }

        private void OnDestroy()
        {
            StopServer();
        }

        private void OnApplicationQuit()
        {
            StopServer();
        }

        private void StartServer()
        {
            if (_running) return;

            EnsureBuffersInitialized();
            _running = true;
            StartTcpListener();
            StartUdpListener();
        }

        private void StartTcpListener()
        {
            try
            {
                try
                {
                    _listener = TcpListener.Create(port);
                }
                catch
                {
                    _listener = new TcpListener(IPAddress.Any, port);
                }
                _listener.Server.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                _listener.Start();

                _acceptThread = new Thread(AcceptLoop)
                {
                    IsBackground = true,
                    Name = "HandTrackingServerAccept"
                };
                _acceptThread.Start();

                Debug.Log($"[HandMagic] Sunucu dinlemede (HTTP + WS): http://localhost:{port}/");
            }
            catch (Exception ex)
            {
                Debug.LogError($"[HandMagic] TCP sunucu baslatilamadi (port {port}): {ex.Message}");
            }
        }

        private void StartUdpListener()
        {
            try
            {
                _udpClient = new UdpClient(AddressFamily.InterNetwork)
                {
                    ExclusiveAddressUse = false
                };
                _udpClient.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                _udpClient.Client.ReceiveBufferSize = 65536;
                _udpClient.Client.Bind(new IPEndPoint(IPAddress.Any, udpPort));

                _udpThread = new Thread(UdpReceiveLoop)
                {
                    IsBackground = true,
                    Name = "HandTrackingServerUdp"
                };
                _udpThread.Start();

                Debug.Log($"[HandMagic] UDP binary dinlemede: udp://127.0.0.1:{udpPort} (HM02)");
            }
            catch (Exception ex)
            {
                Debug.LogError($"[HandMagic] UDP dinleyici baslatilamadi (port {udpPort}): {ex.Message}");
            }
        }

        private void StopServer()
        {
            _running = false;
            try
            {
                _listener?.Stop();
            }
            catch
            {
                // Ignore socket close exceptions during shutdown.
            }
            _listener = null;

            try
            {
                _udpClient?.Close();
                _udpClient?.Dispose();
            }
            catch
            {
                // Ignore UDP close exceptions during shutdown.
            }
            _udpClient = null;

            lock (_wsClientsLock)
            {
                for (int i = 0; i < _activeWsClients.Count; i++)
                {
                    try
                    {
                        _activeWsClients[i]?.Close();
                    }
                    catch
                    {
                        // Ignore close errors.
                    }
                }
                _activeWsClients.Clear();
            }
        }

        private void UdpReceiveLoop()
        {
            while (_running)
            {
                UdpClient udp = _udpClient;
                if (udp == null) break;

                try
                {
                    int bytesRead = udp.Client.Receive(_udpRecvBuffer);
                    if (bytesRead > 0)
                    {
                        TryParseAndStoreUdpPacket(_udpRecvBuffer, bytesRead);
                    }
                }
                catch (SocketException ex)
                {
                    if (!_running) break;
                    if (ex.SocketErrorCode == SocketError.ConnectionReset ||
                        ex.SocketErrorCode == SocketError.Interrupted)
                    {
                        continue;
                    }
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    if (_running)
                    {
                        Debug.LogWarning($"[HandMagic] UDP okuma hatasi: {ex.Message}");
                    }
                }
            }
        }

        private void TryParseAndStoreUdpPacket(byte[] buffer, int bytesRead)
        {
            if (bytesRead < UdpHeaderBytes) return;

            if (buffer[0] != (byte)'H' ||
                buffer[1] != (byte)'M' ||
                buffer[2] != (byte)'0' ||
                buffer[3] != (byte)'2')
            {
                return;
            }

            uint sequence = BitConverter.ToUInt32(buffer, 4);
            float fps = BitConverter.ToSingle(buffer, 8);
            int handCount = buffer[12];
            if (handCount > UdpMaxHands) return;
            if (bytesRead < UdpHeaderBytes + handCount * UdpHandBytes) return;

            int currentReadIndex;
            DateTime utcNow = DateTime.UtcNow;

            lock (_packetLock)
            {
                if (_hasUdpSequence &&
                    (utcNow - _lastUdpPacketUtc).TotalSeconds < UdpPriorityWindowSeconds &&
                    sequence != _lastUdpSequence &&
                    unchecked((int)(sequence - _lastUdpSequence)) < 0 &&
                    unchecked(_lastUdpSequence - sequence) < 1000u)
                {
                    return;
                }
                currentReadIndex = _udpReadIndex;
            }

            int writeIndex = 1 - currentReadIndex;
            HandFrame targetFrame = _udpFrames[writeIndex];
            targetFrame.handCount = handCount;
            targetFrame.fps = fps;
            targetFrame.sequence = sequence;
            targetFrame.sourceName = TransportUdp;

            for (int i = 0; i < UdpMaxHands; i++)
            {
                HandPacket slot = targetFrame.hands[i];
                if (i < handCount)
                {
                    int offset = UdpHeaderBytes + i * UdpHandBytes;
                    byte handedness = buffer[offset];
                    byte gestureId = buffer[offset + 1];
                    float pinchStrength = BitConverter.ToSingle(buffer, offset + 2);

                    slot.detected = true;
                    slot.handedness = handedness == 1 ? 1 : 0;
                    slot.gesture = gestureId < GestureIdToName.Length ? GestureIdToName[gestureId] : "NONE";
                    slot.pinchStrength = pinchStrength;
                    slot.fps = fps;

                    Buffer.BlockCopy(buffer, offset + 6, slot.landmarks, 0, UdpFloatArrayBytes);
                    Buffer.BlockCopy(buffer, offset + 6 + UdpFloatArrayBytes, slot.worldLandmarks, 0, UdpFloatArrayBytes);
                }
                else
                {
                    slot.detected = false;
                    slot.handedness = 0;
                    slot.gesture = "NONE";
                    slot.pinchStrength = 0f;
                    slot.fps = fps;
                }
            }

            lock (_packetLock)
            {
                _udpReadIndex = writeIndex;
                _lastUdpPacketUtc = DateTime.UtcNow;
                _lastUdpSequence = sequence;
                _hasUdpSequence = true;
            }
        }

        private void AcceptLoop()
        {
            while (_running && _listener != null)
            {
                try
                {
                    TcpClient client = _listener.AcceptTcpClient();
                    ThreadPool.QueueUserWorkItem(_ => HandleClient(client));
                }
                catch (SocketException)
                {
                    if (!_running) break;
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    if (_running)
                    {
                        Debug.LogWarning($"[HandMagic] Accept hatasi: {ex.Message}");
                    }
                }
            }
        }

        private void HandleClient(TcpClient client)
        {
            using (client)
            {
                try
                {
                    client.NoDelay = true;
                    client.ReceiveTimeout = 3000;
                    client.SendTimeout = 3000;

                    using NetworkStream stream = client.GetStream();
                    if (!TryReadHttpRequest(stream, out string method, out string path, out Dictionary<string, string> headers, out string body))
                    {
                        return;
                    }

                    if (method == "GET" && path == "/ws")
                    {
                        if (headers.TryGetValue("Upgrade", out string upgrade) &&
                            string.Equals(upgrade, "websocket", StringComparison.OrdinalIgnoreCase) &&
                            headers.TryGetValue("Sec-WebSocket-Key", out string wsKey) &&
                            !string.IsNullOrWhiteSpace(wsKey))
                        {
                            HandleWebSocket(client, stream, wsKey);
                        }
                        else
                        {
                            SendResponse(stream, 400, "Bad Request", "text/plain; charset=utf-8", Encoding.UTF8.GetBytes("Expected WebSocket upgrade"));
                        }
                        return;
                    }

                    if (method == "OPTIONS")
                    {
                        SendResponse(stream, 204, "No Content", "text/plain; charset=utf-8", Array.Empty<byte>());
                        return;
                    }

                    if (method == "GET" && (path == "/" || path == "/index.html"))
                    {
                        if (File.Exists(_webHtmlPath))
                        {
                            byte[] htmlBytes = File.ReadAllBytes(_webHtmlPath);
                            SendResponse(stream, 200, "OK", "text/html; charset=utf-8", htmlBytes);
                        }
                        else
                        {
                            byte[] err = Encoding.UTF8.GetBytes("hand_tracker.html bulunamadi: " + _webHtmlPath);
                            SendResponse(stream, 404, "Not Found", "text/plain; charset=utf-8", err);
                        }
                        return;
                    }

                    if (method == "GET" && path == "/ping")
                    {
                        SendResponse(stream, 200, "OK", "text/plain; charset=utf-8", Encoding.UTF8.GetBytes("ok"));
                        return;
                    }

                    if (method == "POST" && path == "/hand")
                    {
                        StorePacketJson(body, TransportHttp);
                        SendResponse(stream, 200, "OK", "application/json; charset=utf-8", Encoding.UTF8.GetBytes("{\"ok\":true}"));
                        return;
                    }

                    SendResponse(stream, 404, "Not Found", "text/plain; charset=utf-8", Encoding.UTF8.GetBytes("Not Found"));
                }
                catch
                {
                    // Ignore transient client disconnects on mobile networks.
                }
            }
        }

        private void HandleWebSocket(TcpClient client, NetworkStream stream, string wsKey)
        {
            client.ReceiveTimeout = 0;
            client.SendTimeout = 5000;

            lock (_wsClientsLock)
            {
                _activeWsClients.Add(client);
            }

            Debug.Log("[HandMagic] WS istemcisi baglandi.");
            bool loggedFirstFrame = false;

            try
            {
                string accept;
                using (SHA1 sha1 = SHA1.Create())
                {
                    byte[] hash = sha1.ComputeHash(Encoding.ASCII.GetBytes(wsKey.Trim() + WebSocketGuid));
                    accept = Convert.ToBase64String(hash);
                }

                string handshake =
                    "HTTP/1.1 101 Switching Protocols\r\n" +
                    "Upgrade: websocket\r\n" +
                    "Connection: Upgrade\r\n" +
                    $"Sec-WebSocket-Accept: {accept}\r\n\r\n";

                byte[] handshakeBytes = Encoding.ASCII.GetBytes(handshake);
                stream.Write(handshakeBytes, 0, handshakeBytes.Length);
                stream.Flush();

                byte[] header = new byte[2];
                byte[] extLen2 = new byte[2];
                byte[] extLen8 = new byte[8];
                byte[] maskKey = new byte[4];
                using var fragmentStream = new MemoryStream();

                while (_running)
                {
                    if (!ReadExact(stream, header, 2)) break;

                    bool fin = (header[0] & 0x80) != 0;
                    int opcode = header[0] & 0x0F;
                    bool masked = (header[1] & 0x80) != 0;
                    long payloadLen = header[1] & 0x7F;

                    if (payloadLen == 126)
                    {
                        if (!ReadExact(stream, extLen2, 2)) break;
                        payloadLen = (extLen2[0] << 8) | extLen2[1];
                    }
                    else if (payloadLen == 127)
                    {
                        if (!ReadExact(stream, extLen8, 8)) break;
                        ulong len64 = 0;
                        for (int i = 0; i < 8; i++)
                        {
                            len64 = (len64 << 8) | extLen8[i];
                        }
                        if (len64 > MaxWebSocketPayloadBytes) break;
                        payloadLen = (long)len64;
                    }

                    if (payloadLen < 0 || payloadLen > MaxWebSocketPayloadBytes) break;

                    if (masked)
                    {
                        if (!ReadExact(stream, maskKey, 4)) break;
                    }

                    byte[] payload = payloadLen > 0 ? new byte[payloadLen] : Array.Empty<byte>();
                    if (payloadLen > 0 && !ReadExact(stream, payload, (int)payloadLen)) break;

                    if (masked && payloadLen > 0)
                    {
                        for (int i = 0; i < payload.Length; i++)
                        {
                            payload[i] ^= maskKey[i & 3];
                        }
                    }

                    if (opcode == 0x8) // Close
                    {
                        try
                        {
                            byte[] closeFrame = { 0x88, 0x00 };
                            stream.Write(closeFrame, 0, closeFrame.Length);
                            stream.Flush();
                        }
                        catch
                        {
                            // Ignore errors sending close frame.
                        }
                        break;
                    }

                    if (opcode == 0x9) // Ping
                    {
                        if (payload.Length <= 125)
                        {
                            byte[] pongFrame = new byte[2 + payload.Length];
                            pongFrame[0] = 0x8A;
                            pongFrame[1] = (byte)payload.Length;
                            if (payload.Length > 0)
                            {
                                Buffer.BlockCopy(payload, 0, pongFrame, 2, payload.Length);
                            }
                            stream.Write(pongFrame, 0, pongFrame.Length);
                            stream.Flush();
                        }
                        continue;
                    }

                    if (opcode == 0xA) // Pong
                    {
                        continue;
                    }

                    if (opcode == 0x1 || opcode == 0x0) // Text or Continuation
                    {
                        if (opcode == 0x1)
                        {
                            fragmentStream.SetLength(0);
                        }

                        if (payload.Length > 0)
                        {
                            if (fragmentStream.Length + payload.Length > MaxWebSocketPayloadBytes)
                            {
                                fragmentStream.SetLength(0);
                                break;
                            }
                            fragmentStream.Write(payload, 0, payload.Length);
                        }

                        if (fin)
                        {
                            string json = Encoding.UTF8.GetString(fragmentStream.GetBuffer(), 0, (int)fragmentStream.Length);
                            fragmentStream.SetLength(0);
                            if (!loggedFirstFrame)
                            {
                                loggedFirstFrame = true;
                                Debug.Log($"[HandMagic] WS ilk paket alindi (len={json.Length}).");
                            }
                            StorePacketJson(json, TransportWebSocket);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                if (_running)
                {
                    Debug.LogWarning($"[HandMagic] WS okuma hatasi: {ex.Message}");
                }
            }
            finally
            {
                lock (_wsClientsLock)
                {
                    _activeWsClients.Remove(client);
                }
                Debug.Log("[HandMagic] WS istemcisi ayrildi.");
            }
        }

        private void StorePacketJson(string json, string transportName)
        {
            if (string.IsNullOrEmpty(json)) return;

            try
            {
                HandPacket parsed = JsonUtility.FromJson<HandPacket>(json);
                if (parsed != null)
                {
                    lock (_packetLock)
                    {
                        _latestPacket = parsed;
                        _lastPacketUtc = DateTime.UtcNow;
                        _lastLegacyTransport = transportName;

                        if (_legacyFrames != null)
                        {
                            int writeIndex = 1 - _legacyReadIndex;
                            HandFrame legacyFrame = _legacyFrames[writeIndex];
                            legacyFrame.hands[0] = parsed;
                            legacyFrame.hands[1].detected = false;
                            legacyFrame.hands[1].gesture = "NONE";
                            legacyFrame.hands[1].pinchStrength = 0f;
                            legacyFrame.handCount = parsed.detected ? 1 : 0;
                            legacyFrame.fps = parsed.fps;
                            legacyFrame.sequence++;
                            legacyFrame.sourceName = transportName;
                            _legacyReadIndex = writeIndex;
                        }
                    }
                }
            }
            catch
            {
                // Ignore malformed JSON frames.
            }
        }

        private static bool ReadExact(NetworkStream stream, byte[] buffer, int count)
        {
            int offset = 0;
            while (offset < count)
            {
                int read = stream.Read(buffer, offset, count - offset);
                if (read <= 0) return false;
                offset += read;
            }
            return true;
        }

        private static bool TryReadHttpRequest(
            NetworkStream stream,
            out string method,
            out string path,
            out Dictionary<string, string> headers,
            out string body)
        {
            method = string.Empty;
            path = string.Empty;
            headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            body = string.Empty;

            using var bufferStream = new MemoryStream();
            byte[] chunk = new byte[4096];
            int headerEnd = -1;

            while (headerEnd < 0)
            {
                int read = stream.Read(chunk, 0, chunk.Length);
                if (read <= 0) return false;
                bufferStream.Write(chunk, 0, read);

                byte[] current = bufferStream.GetBuffer();
                int len = (int)bufferStream.Length;
                headerEnd = FindHeaderEnd(current, len);
                if (len > 262144) return false;
            }

            byte[] allBytes = bufferStream.GetBuffer();
            int totalBytes = (int)bufferStream.Length;
            string headerText = Encoding.ASCII.GetString(allBytes, 0, headerEnd);
            string[] lines = headerText.Split(new[] { "\r\n" }, StringSplitOptions.None);
            if (lines.Length == 0) return false;

            string[] requestLine = lines[0].Split(' ');
            if (requestLine.Length < 2) return false;
            method = requestLine[0].ToUpperInvariant();
            path = requestLine[1];
            int queryIndex = path.IndexOf('?');
            if (queryIndex >= 0) path = path.Substring(0, queryIndex);

            int contentLength = 0;
            for (int i = 1; i < lines.Length; i++)
            {
                int colon = lines[i].IndexOf(':');
                if (colon <= 0) continue;
                string key = lines[i].Substring(0, colon).Trim();
                string value = lines[i].Substring(colon + 1).Trim();
                headers[key] = value;

                if (string.Equals(key, "Content-Length", StringComparison.OrdinalIgnoreCase))
                {
                    int.TryParse(value, out contentLength);
                }
            }

            int bodyStart = headerEnd + 4;
            int bodyBytesAlreadyRead = totalBytes - bodyStart;

            if (contentLength > 0)
            {
                byte[] bodyBuffer = new byte[contentLength];
                int copied = Math.Min(bodyBytesAlreadyRead, contentLength);
                if (copied > 0)
                {
                    Buffer.BlockCopy(allBytes, bodyStart, bodyBuffer, 0, copied);
                }

                int offset = copied;
                while (offset < contentLength)
                {
                    int read = stream.Read(bodyBuffer, offset, contentLength - offset);
                    if (read <= 0) break;
                    offset += read;
                }

                body = Encoding.UTF8.GetString(bodyBuffer, 0, offset);
            }

            return true;
        }

        private static int FindHeaderEnd(byte[] buffer, int length)
        {
            for (int i = 0; i <= length - 4; i++)
            {
                if (buffer[i] == 13 && buffer[i + 1] == 10 && buffer[i + 2] == 13 && buffer[i + 3] == 10)
                {
                    return i;
                }
            }
            return -1;
        }

        private static void SendResponse(NetworkStream stream, int statusCode, string reason, string contentType, byte[] payload)
        {
            string headers =
                $"HTTP/1.1 {statusCode} {reason}\r\n" +
                $"Content-Type: {contentType}\r\n" +
                $"Content-Length: {payload.Length}\r\n" +
                "Access-Control-Allow-Origin: *\r\n" +
                "Access-Control-Allow-Methods: GET, POST, OPTIONS\r\n" +
                "Access-Control-Allow-Headers: Content-Type\r\n" +
                "Cache-Control: no-store\r\n" +
                "Connection: close\r\n\r\n";

            byte[] headerBytes = Encoding.ASCII.GetBytes(headers);
            stream.Write(headerBytes, 0, headerBytes.Length);
            if (payload.Length > 0)
            {
                stream.Write(payload, 0, payload.Length);
            }
            stream.Flush();
        }
    }
}
