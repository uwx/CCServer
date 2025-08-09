// using System.Net;
// using System.Net.Sockets;
// using System;
// using System.Buffers.Text;
// using System.Runtime.CompilerServices;
// using System.Security.Cryptography;
// using System.Text;
//
// namespace CCServer
// {
//     internal ref struct WsState
//     {
//         public bool conn, upgrade;
//         public bool readingHeaders = true;
//
//         public WsState()
//         {
//         }
//     }
//     
//     internal ref struct WsFrameState
//     {
//         public int state, opcode, frameLen, maskRead, frameRead;
//         public unsafe fixed byte mask[4];
//         public Span<byte> frame;
//     }
//     
//     /// <summary> Abstracts WebSocket handling </summary>
//     /// <remarks> See RFC 6455 for websocket specification </remarks>
//     public abstract class BaseWebSocket : INetSocket, INetProtocol<WsFrameState>
//     {
//         /// <summary> Computes a base64-encoded handshake verification key </summary>
//         /// <param name="rawKey">The raw key to compute</param>
//         /// <param name="base64">The buffer to write the computed key to (must be 28 bytes in length)</param>
//         /// <returns>The number of bytes written to the buffer</returns>
//         protected static int ComputeKey(ReadOnlySpan<byte> rawKey, Span<byte> base64)
//         {
//             // RFC 6455, section 1.3 - Opening Handshake
//             //   For this header field, the server has to take the value (as present
//             //    in the header field... and concatenate this with the GUID
//             //    "258EAFA5-E914-47DA-95CA-C5AB0DC85B11" in string form
//             //   A SHA-1 hash, base64-encoded, of this concatenation is 
//             //    then returned in the server's handshake.
//             Span<byte> key = stackalloc byte[rawKey.Length + 32];
//             rawKey.CopyTo(key);
//             "258EAFA5-E914-47DA-95CA-C5AB0DC85B11"u8.CopyTo(key[rawKey.Length..]);
//             SHA1.HashData(key, base64);
//
//             Base64.EncodeToUtf8InPlace(base64, 20, out var bytesWritten);
//             return bytesWritten;
//         }
//
//         protected abstract void OnGotAllHeaders();
//         protected abstract void OnGotHeader(ReadOnlySpan<byte> name, ReadOnlySpan<byte> value);
//
//         void ProcessHeader(ref WsState state, ReadOnlySpan<byte> raw)
//         {
//             // end of all headers
//             if (raw.Length == 0) OnGotAllHeaders();
//
//             // check that got a proper header
//             int sep = raw.IndexOf((byte)':');
//             if (sep == -1) return;
//
//             var name = raw[..sep];
//             var value = Trim(raw[(sep + 1)..]));
//
//             // RFC 6455, section 1.3 - Opening Handshake
//             //   To this end, the WebSocket client's handshake is an HTTP Upgrade request
//             if (Ascii.EqualsIgnoreCase(name, "Connection"u8))
//             {
//                 state.conn = value.IndexOf("Upgrade"u8, CompareBytesIgnoreCase.Instance) != -1;
//             }
//             else if (Ascii.EqualsIgnoreCase(name, "Upgrade"u8))
//             {
//                 upgrade = Ascii.EqualsIgnoreCase(value, "websocket"u8);
//             }
//             else
//             {
//                 OnGotHeader(name, value);
//             }
//         }
//
//         private class CompareBytesIgnoreCase : IEqualityComparer<byte>
//         {
//             public static CompareBytesIgnoreCase Instance { get; } = new();
//             
//             public bool Equals(byte x, byte y)
//             {
//                 if (x == y) return true;
//
//                 var num = x | 32U;
//                 if (num - 97U > 25U || (int) num != (y | 32))
//                     return false;
//
//                 return true;
//             }
//
//             public int GetHashCode(byte obj)
//             {
//                 throw new NotSupportedException();
//             }
//         }
//         
//         [MethodImpl(MethodImplOptions.AggressiveInlining)]
//         private static ReadOnlySpan<byte> Trim(ReadOnlySpan<byte> span)
//         {
//             if (span.Length != 0)
//             {
//                 if (!char.IsWhiteSpace((char)span[0]))
//                 {
//                     ref var local = ref span;
//                     if (!char.IsWhiteSpace((char)local[^1]))
//                         return span;
//                 }
//                 return TrimFallback(span);
//             }
//             return span;
//
//             [MethodImpl(MethodImplOptions.NoInlining)]
//             static ReadOnlySpan<byte> TrimFallback(ReadOnlySpan<byte> span)
//             {
//                 var num = 0;
//                 while (num < span.Length && char.IsWhiteSpace((char)span[num]))
//                     ++num;
//                 var index = span.Length - 1;
//                 while (index > num && char.IsWhiteSpace((char)span[index]))
//                     --index;
//                 return span.Slice(num, index - num + 1);
//             }
//         }
//
//         int ReadHeaders(byte[] buffer, int bufferLen)
//         {
//             int i;
//             for (i = 0; i < bufferLen - 1;)
//             {
//                 int end = -1;
//
//                 // find end of header
//                 for (int j = i; j < bufferLen - 1; j++)
//                 {
//                     if (buffer[j] != '\r' || buffer[j + 1] != '\n') continue;
//                     end = j;
//                     break;
//                 }
//
//                 if (end == -1) break;
//                 ProcessHeader(buffer.AsSpan(i, end - i));
//                 i = end + 2;
//             }
//
//             return i;
//         }
//
//         const int state_header1 = 0;
//         const int state_header2 = 1;
//         const int state_extLen1 = 2;
//         const int state_extLen2 = 3;
//         const int state_mask = 4;
//         const int state_data = 5;
//
//         protected const int OPCODE_CONTINUED = 0;
//         protected const int OPCODE_TEXT = 1;
//         protected const int OPCODE_BINARY = 2;
//         protected const int OPCODE_DISCONNECT = 8;
//         protected const int FIN = 0x80;
//
//         protected const int REASON_NORMAL = 1000;
//         protected const int REASON_INVALID_DATA = 1003;
//         protected const int REASON_EXCESSIVE_SIZE = 1009;
//
//         int GetDisconnectReason(ref WsFrameState state)
//         {
//             if (state.frameLen < 2) return REASON_NORMAL;
//
//             // RFC 6455, section 5.5.1 - Close
//             //   If there is a body, the first two bytes of the body MUST 
//             //    be a 2-byte unsigned integer (in network byte order)...
//             return (state.frame[0] << 8) | state.frame[1];
//         }
//
//         unsafe void DecodeFrame(ref WsFrameState state)
//         {
//             for (int i = 0; i < state.frameLen; i++)
//             {
//                 state.frame[i] ^= state.mask[i & 3];
//             }
//
//             switch (state.opcode)
//             {
//                 // TODO: reply to ping frames
//                 case OPCODE_CONTINUED:
//                 case OPCODE_BINARY:
//                 case OPCODE_TEXT:
//                     if (state.frameLen == 0) return;
//                     HandleData(state.frame, state.frameLen);
//                     break;
//                 case OPCODE_DISCONNECT:
//                     // Connection is getting closed
//                     Disconnect(GetDisconnectReason(ref state)); break;
//                 default:
//                     Disconnect(REASON_INVALID_DATA); break;
//             }
//         }
//
//         unsafe int ProcessData(ref WsFrameState state, byte[] data, int offset, int len)
//         {
//             switch (state.state)
//             {
//                 case state_header1:
//                     if (offset >= len) break;
//                     state.opcode = data[offset++] & 0x0F;
//                     state.state = state_header2;
//                     goto case state_header2;
//
//                 case state_header2:
//                     if (offset >= len) break;
//                     int flags = data[offset] & 0x7F;
//                     // if mask bit is     zero: maskRead is set to 0x80 (therefore skipping reading the 4 bytes)
//                     // if mask bit is non-zero: maskRead is set to 0x00 (therefore actually reading the data)
//                     state.maskRead = 0x80 - (data[offset] & 0x80);
//                     offset++;
//
//                     if (flags == 127)
//                     {
//                         // unsupported 8 byte extended length
//                         Disconnect(REASON_EXCESSIVE_SIZE);
//                         return len;
//                     }
//                     else if (flags == 126)
//                     {
//                         // two byte extended length
//                         state.state = state_extLen1;
//                         goto case state_extLen1;
//                     }
//                     else
//                     {
//                         // length is inline
//                         state.frameLen = flags;
//                         state.state = state_mask;
//                         goto case state_mask;
//                     }
//
//                 case state_extLen1:
//                     if (offset >= len) break;
//                     state.frameLen = data[offset++] << 8;
//                     state.state = state_extLen2;
//                     goto case state_extLen2;
//
//                 case state_extLen2:
//                     if (offset >= len) break;
//                     state.frameLen |= data[offset++];
//                     state.state = state_mask;
//                     goto case state_mask;
//
//                 case state_mask:
//                     for (; state.maskRead < 4; state.maskRead++)
//                     {
//                         if (offset >= len) return offset;
//                         state.mask[state.maskRead] = data[offset++];
//                     }
//
//                     state.maskRead = 0;
//                     state.state = state_data;
//                     goto case state_data;
//
//                 case state_data:
//                     if (state.frame.IsEmpty || state.frameLen > state.frame.Length) state.frame = new byte[state.frameLen];
//                     int copy = Math.Min(len - offset, state.frameLen - state.frameRead);
//
//                     Buffer.BlockCopy(data, offset, state.frame, state.frameRead, copy);
//                     offset += copy;
//                     state.frameRead += copy;
//
//                     if (state.frameRead == state.frameLen)
//                     {
//                         DecodeFrame();
//                         state.frameRead = 0;
//                         state.state = state_header1;
//                     }
//
//                     break;
//             }
//
//             return offset;
//         }
//
//         int INetProtocol<WsFrameState>.ProcessReceived(ref WsFrameState state, byte[] buffer, int bufferLen)
//         {
//             int offset = 0;
//             if (readingHeaders)
//             {
//                 offset = ReadHeaders(buffer, bufferLen);
//                 if (readingHeaders) return offset;
//             }
//
//             while (offset < bufferLen)
//             {
//                 offset = ProcessData(ref state, buffer, offset, bufferLen);
//             }
//
//             return offset;
//         }
//
//         protected static byte[] WrapDisconnect(int reason)
//         {
//             byte[] packet = new byte[4];
//             packet[0] = OPCODE_DISCONNECT | FIN;
//             packet[1] = 2;
//             packet[2] = (byte)(reason >> 8);
//             packet[3] = (byte)reason;
//             return packet;
//         }
//
//         public void Disconnect()
//         {
//             Disconnect(REASON_NORMAL);
//         }
//
//         protected void Disconnect(int reason)
//         {
//             try
//             {
//                 SendRaw(WrapDisconnect(reason), SendFlags.Synchronous);
//             }
//             catch
//             {
//                 // try to cleanly close connection if possible
//             }
//
//             OnDisconnected(reason);
//         }
//
//         /// <summary> Called when either side ends the connection for the given reason </summary>
//         protected abstract void OnDisconnected(int reason);
//
//         protected abstract void HandleData(Span<byte> data, int len);
//
//         /// <summary> Sends data to the underlying socket without wrapping the data in a websocket frame </summary>
//         protected abstract void SendRaw(Span<byte> data, SendFlags flags);
//     }
//
//     /// <summary> Abstracts a server side WebSocket </summary>
//     public abstract class ServerWebSocket : BaseWebSocket
//     {
//         bool version;
//         byte[]? verKey;
//
//         void AcceptConnection()
//         {
//             Span<byte> base64 = stackalloc byte[28];
//             ComputeKey(verKey, base64);
//             ReadOnlySpan<byte> headers = "HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Accept: "u8 + "\r\nSec-WebSocket-Protocol: ClassiCube\r\n\r\n"u8;
//             SendRaw(Encoding.ASCII.GetBytes(headers), SendFlags.None);
//             readingHeaders = false;
//         }
//
//         protected override void OnGotAllHeaders()
//         {
//             if (conn && upgrade && version && verKey != null)
//             {
//                 AcceptConnection();
//             }
//             else
//             {
//                 // don't pretend to be a http server (so IP:port isn't marked as one by bots)
//                 Close();
//             }
//         }
//
//         protected override void OnGotHeader(string name, string value)
//         {
//             if (name.Equals("Sec-WebSocket-Version", StringComparison.OrdinalIgnoreCase))
//             {
//                 version = value.CaselessEq("13");
//             }
//             else if (name.Equals("Sec-WebSocket-Key", StringComparison.OrdinalIgnoreCase))
//             {
//                 verKey = Encoding.UTF8.GetBytes(value);
//             }
//         }
//
//         /// <summary> Wraps the given data in a websocket frame </summary>
//         protected static byte[] WrapData(byte[] data)
//         {
//             int headerLen = data.Length >= 126 ? 4 : 2;
//             byte[] packet = new byte[headerLen + data.Length];
//             packet[0] = OPCODE_BINARY | FIN;
//
//             if (headerLen > 2)
//             {
//                 packet[1] = 126;
//                 packet[2] = (byte)(data.Length >> 8);
//                 packet[3] = (byte)data.Length;
//             }
//             else
//             {
//                 packet[1] = (byte)data.Length;
//             }
//
//             Buffer.BlockCopy(data, 0, packet, headerLen, data.Length);
//             return packet;
//         }
//     }
//
//     public enum SendFlags
//     {
//         None = 0x00,
//         Synchronous = 0x01,
//         LowPriority = 0x02,
//     }
//
//     public delegate INetProtocol ProtocolConstructor(INetSocket socket);
//
//     /// <summary> Abstracts sending to/receiving from a network socket </summary>
//     public abstract class INetSocket
//     {
//         public INetProtocol protocol;
//
//         /// <summary> Whether the socket has been closed/disconnected </summary>
//         public bool Disconnected;
//
//         byte[] leftData;
//         int leftLen;
//
//         /// <summary> Gets the IP address of the remote end (i.e. client) of the socket </summary>
//         public abstract IPAddress IP { get; }
//
//         /// <summary> Sets whether this socket operates in low-latency mode (e.g. for TCP, disabes nagle's algorithm) </summary>
//         public abstract bool LowLatency { set; }
//
//         /// <summary> Initialises state to begin asynchronously sending and receiving data </summary>
//         public abstract void Init();
//
//         /// <summary> Sends a block of data </summary>
//         public abstract void Send(byte[] buffer, SendFlags flags);
//
//         /// <summary> Closes this network socket </summary>
//         public abstract void Close();
//
//         protected void HandleReceived(byte[] data, int len)
//         {
//             // Identify the protocol user is connecting with
//             // It could be ClassiCube, Minecraft Modern, WebSocket, etc
//             if (protocol == null)
//             {
//                 IdentifyProtocol(data[0]);
//                 if (protocol == null) return;
//             }
//
//             byte[] src;
//
//             // Is there any data leftover from last Receive call?
//             if (leftLen == 0)
//             {
//                 src = data;
//                 leftLen = len;
//             }
//             else
//             {
//                 // Yes, combine it with new data
//                 int totalLen = leftLen + len;
//                 if (totalLen > leftData.Length) Array.Resize(ref leftData, totalLen);
//
//                 Buffer.BlockCopy(data, 0, leftData, leftLen, len);
//                 src = leftData;
//                 leftLen = totalLen;
//             }
//
//             // Packets may not always be fully received
//             // Hence may need to retain partial packet data after processing
//             int processedLen = protocol.ProcessReceived(src, leftLen);
//             leftLen -= processedLen;
//             if (leftLen == 0) return;
//
//             if (leftData == null || leftLen > leftData.Length) leftData = new byte[leftLen];
//             // move remaining partial packet data back to start of leftover/remaining buffer
//             for (int i = 0; i < leftLen; i++)
//             {
//                 leftData[i] = src[processedLen + i];
//             }
//         }
//
//
//         internal static VolatileArray<INetSocket> pending = new VolatileArray<INetSocket>();
//         public static ProtocolConstructor[] Protocols = new ProtocolConstructor[256];
//
//         void IdentifyProtocol(byte opcode)
//         {
//             ProtocolConstructor cons = Protocols[opcode];
//             if (cons != null) protocol = cons(this);
//             if (protocol != null) return;
//
//             Logger.Log(LogType.UserActivity, "Disconnected {0} (unknown opcode {1})", IP, opcode);
//             Close();
//         }
//
//         static INetSocket()
//         {
//             Protocols[Opcode.Handshake] = ConstructClassic;
//             Protocols['G'] = ConstructWebsocket;
//         }
//
//         static INetProtocol ConstructClassic(INetSocket socket)
//         {
//             return new ClassicProtocol(socket);
//         }
//
//         static INetProtocol ConstructWebsocket(INetSocket socket)
//         {
//             if (!Server.Config.WebClient) return null;
//             return new WebSocket(socket);
//         }
//     }
//
//     /// <summary> Interface for a class that inteprets the data received from an INetSocket </summary>
//     public interface INetProtocol<T> where T : allows ref struct
//     {
//         int ProcessReceived(T state, byte[] buffer, int length);
//         void Disconnect(T state);
//     }
//
//     /// <summary> Abstracts sending to/receiving from a TCP socket </summary>
//     public sealed class TcpSocket : INetSocket
//     {
//         readonly Socket socket;
//         byte[] recvBuffer = new byte[256];
//         readonly SocketAsyncEventArgs recvArgs = new SocketAsyncEventArgs();
//
//         byte[] sendBuffer = new byte[4096];
//         readonly object sendLock = new object();
//         readonly Queue<byte[]> sendQueue = new Queue<byte[]>(64);
//         volatile bool sendInProgress;
//         readonly SocketAsyncEventArgs sendArgs = new SocketAsyncEventArgs();
//
//         public TcpSocket(Socket s)
//         {
//             socket = s;
//             recvArgs.UserToken = this;
//             recvArgs.SetBuffer(recvBuffer, 0, recvBuffer.Length);
//             sendArgs.UserToken = this;
//             sendArgs.SetBuffer(sendBuffer, 0, sendBuffer.Length);
//         }
//
//         public override void Init()
//         {
//             recvArgs.Completed += recvCallback;
//             sendArgs.Completed += sendCallback;
//             ReceiveNextAsync();
//         }
//
//         public override IPAddress IP
//         {
//             get { return SocketUtil.GetIP(socket); }
//         }
//
//         public override bool LowLatency
//         {
//             set { socket.NoDelay = value; }
//         }
//
//
//         static EventHandler<SocketAsyncEventArgs> recvCallback = RecvCallback;
//
//         void ReceiveNextAsync()
//         {
//             // ReceiveAsync returns false if completed sync
//             if (!socket.ReceiveAsync(recvArgs)) RecvCallback(null, recvArgs);
//         }
//
//         static void RecvCallback(object sender, SocketAsyncEventArgs e)
//         {
//             TcpSocket s = (TcpSocket)e.UserToken;
//             if (s.Disconnected) return;
//
//             try
//             {
//                 // If received 0, means socket was closed
//                 int recvLen = e.BytesTransferred;
//                 if (recvLen == 0)
//                 {
//                     s.Disconnect();
//                     return;
//                 }
//
//                 s.HandleReceived(s.recvBuffer, recvLen);
//                 if (!s.Disconnected) s.ReceiveNextAsync();
//             }
//             catch (SocketException)
//             {
//                 s.Disconnect();
//             }
//             catch (ObjectDisposedException)
//             {
//                 // Socket was closed by another thread, mark as disconnected
//             }
//             catch (Exception ex)
//             {
//                 Logger.LogError(ex);
//                 s.Disconnect();
//             }
//         }
//
//
//         static EventHandler<SocketAsyncEventArgs> sendCallback = SendCallback;
//
//         public override void Send(byte[] buffer, SendFlags flags)
//         {
//             if (Disconnected || !socket.Connected) return;
//
//             // TODO: Low priority sending support
//             try
//             {
//                 if ((flags & SendFlags.Synchronous) != 0)
//                 {
//                     socket.Send(buffer, 0, buffer.Length, SocketFlags.None);
//                     return;
//                 }
//
//                 lock (sendLock)
//                 {
//                     if (sendInProgress)
//                     {
//                         sendQueue.Enqueue(buffer);
//                     }
//                     else
//                     {
//                         sendInProgress = TrySendAsync(buffer);
//                     }
//                 }
//             }
//             catch (SocketException)
//             {
//                 Disconnect();
//             }
//             catch (ObjectDisposedException)
//             {
//                 // Socket was already closed by another thread
//             }
//         }
//
//         bool TrySendAsync(byte[] buffer)
//         {
//             // BlockCopy has some overhead, not worth it for very small data
//             if (buffer.Length <= 16)
//             {
//                 for (int i = 0; i < buffer.Length; i++)
//                 {
//                     sendBuffer[i] = buffer[i];
//                 }
//             }
//             else
//             {
//                 Buffer.BlockCopy(buffer, 0, sendBuffer, 0, buffer.Length);
//             }
//
//             sendArgs.SetBuffer(0, buffer.Length);
//             // SendAsync returns false if completed sync
//             return socket.SendAsync(sendArgs);
//         }
//
//         static void SendCallback(object sender, SocketAsyncEventArgs e)
//         {
//             TcpSocket s = (TcpSocket)e.UserToken;
//             try
//             {
//                 lock (s.sendLock)
//                 {
//                     // check if last packet was only partially sent
//                     for (;;)
//                     {
//                         int sent = e.BytesTransferred;
//                         int count = e.Count;
//                         if (sent >= count || sent <= 0) break;
//
//                         // last packet was only partially sent - resend rest of packet
//                         s.sendArgs.SetBuffer(e.Offset + sent, e.Count - sent);
//                         s.sendInProgress = s.socket.SendAsync(s.sendArgs);
//                         if (s.sendInProgress) return;
//                     }
//
//                     s.sendInProgress = false;
//                     while (s.sendQueue.Count > 0)
//                     {
//                         // DoSendAsync returns false if SendAsync completed sync
//                         // If that happens, SendCallback isn't called so we need to send data here instead
//                         s.sendInProgress = s.TrySendAsync(s.sendQueue.Dequeue());
//
//                         if (s.sendInProgress) return;
//                         if (s.Disconnected) s.sendQueue.Clear();
//                     }
//                 }
//             }
//             catch (SocketException)
//             {
//                 s.Disconnect();
//             }
//             catch (ObjectDisposedException)
//             {
//                 // Socket was already closed by another thread
//             }
//             catch (Exception ex)
//             {
//                 Logger.LogError(ex);
//             }
//         }
//
//         // Close while also notifying higher level (i.e. show 'X disconnected' in chat)
//         void Disconnect()
//         {
//             if (protocol != null) protocol.Disconnect();
//             Close();
//         }
//
//         public override void Close()
//         {
//             Disconnected = true;
//             pending.Remove(this);
//
//             // swallow errors as connection is being closed anyways
//             try
//             {
//                 socket.Shutdown(SocketShutdown.Both);
//             }
//             catch
//             {
//             }
//
//             try
//             {
//                 socket.Close();
//             }
//             catch
//             {
//             }
//
//             lock (sendLock)
//             {
//                 sendQueue.Clear();
//             }
//
//             try
//             {
//                 recvArgs.Dispose();
//             }
//             catch
//             {
//             }
//
//             try
//             {
//                 sendArgs.Dispose();
//             }
//             catch
//             {
//             }
//         }
//     }
//
//     /// <summary> Abstracts a WebSocket on top of a socket </summary>
//     public sealed class WebSocket : ServerWebSocket
//     {
//         readonly INetSocket s;
//
//         // websocket connection may be a proxied connection
//         IPAddress clientIP;
//
//         public WebSocket(INetSocket socket)
//         {
//             s = socket;
//         }
//
//         // Init taken care by underlying socket
//         public override void Init()
//         {
//         }
//
//         public override IPAddress IP
//         {
//             get { return clientIP ?? s.IP; }
//         }
//
//         public override bool LowLatency
//         {
//             set { s.LowLatency = value; }
//         }
//
//         protected override void SendRaw(byte[] data, SendFlags flags)
//         {
//             s.Send(data, flags);
//         }
//
//         public override void Send(byte[] buffer, SendFlags flags)
//         {
//             s.Send(WrapData(buffer), flags);
//         }
//
//         protected override void HandleData(byte[] data, int len)
//         {
//             HandleReceived(data, len);
//         }
//
//         protected override void OnDisconnected(int reason)
//         {
//             if (protocol != null) protocol.Disconnect();
//             s.Close();
//         }
//
//         public override void Close()
//         {
//             s.Close();
//         }
//
//
//         // Websocket proxying support
//         protected override void OnGotHeader(string name, string value)
//         {
//             base.OnGotHeader(name, value);
//
//             if (name == "X-Real-IP" && Server.Config.AllowIPForwarding && IsTrustedForwarderIP())
//             {
//                 Logger.Log(LogType.SystemActivity, "{0} is forwarding a connection from {1}", IP, value);
//                 IPAddress.TryParse(value, out clientIP);
//             }
//         }
//
//         // by default the following IPs are trusted for proxying/forwarding connections
//         //  1) loopback (assumed to be a reverse proxy running on the same machine as the server)
//         //  2) classicube.net's websocket proxy IP (used as a fallback for https only connections)
//         static IPAddress ccnetIP = new IPAddress(0xFA05DF22); // 34.223.5.250
//
//         bool IsTrustedForwarderIP()
//         {
//             IPAddress ip = IP;
//             return IPAddress.IsLoopback(ip) || ip.Equals(ccnetIP);
//         }
//     }
// }