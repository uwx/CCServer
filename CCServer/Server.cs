using System.Buffers;
using System.Buffers.Text;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Faster.Map.Concurrent;
using Microsoft.IO;

namespace CCServer;

public class Server
{
    private static readonly RecyclableMemoryStreamManager RecyclableMemoryStreamManager = new();

    private readonly Socket _socket;
    private readonly CMap<int, IClient> _players = new(16384);

    public Level Level;

    public Server(string address = "127.0.0.1", ushort port = 25565)
    {
        _socket = new Socket(AddressFamily.InterNetworkV6, SocketType.Stream, ProtocolType.Tcp);
        _socket.SetSocketOption(SocketOptionLevel.IPv6, SocketOptionName.IPv6Only, false);
        // socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, 1);
        _socket.Bind(new IPEndPoint(IPAddress.Parse(address), port));
    }

    public async Task OperateAsync()
    {
        _socket.Listen((int)SocketOptionName.MaxConnections);

        _ = Task.Run(AutoPingAsync).ContinueWith(t =>
        {
            if (t.IsFaulted) Console.WriteLine("AutoPingAsync failed: {0}", t.Exception);
        });
        
        while (true)
        {
            var client = await _socket.AcceptAsync();
            Console.WriteLine("Accepted connection from {0}", client.RemoteEndPoint);
            _ = Task.Run(async () => await HandleClient(client)).ContinueWith(t =>
            {
                if (t.IsFaulted) Console.WriteLine("HandleClient for {0} failed: {1}", client.RemoteEndPoint, t.Exception);
            });;
        }
    }

    private async Task? AutoPingAsync()
    {
        while (true)
        {
            await Task.Delay(TimeSpan.FromSeconds(30));
            
            foreach (var player in _players.Values)
            {
                player.Ping();
            }
        }
    }

    //
    // var server = new TcpListener(IPAddress.Parse("127.0.0.1"), 25565);
    //
    // server.Start();
    //
    // while (true)
    // {
    //     var client = await server.AcceptTcpClientAsync();
    //     _ = HandleClient(client);
    // }

    async Task HandleClient(Socket socket, CancellationToken token = default)
    {
        // perform WS handshake
        using var recvBuffer = MemoryPool<byte>.Shared.Rent(256);
        
        Console.WriteLine("{0}: Expecting WS HTTP 1.1 GET or Classic handshake (0x00)", socket.RemoteEndPoint);

        {
            var bytesReceived = await socket.ReceiveAsync(recvBuffer.Memory, token);
            var mem = recvBuffer.Memory[..bytesReceived];

            if (mem.Span[0] == 0x00)
            {
                await HandleClassicClient(socket, recvBuffer.Memory, mem, token);
            }
            else if (mem.Span[0] == (byte)'G')
            {
                await HandleWebSocketClient(socket, recvBuffer.Memory, mem, token);
            }
        }
    }
    
    async Task HandleClassicClient(Socket socket, Memory<byte> recvBuffer, Memory<byte> firstMessage, CancellationToken token)
    {
        Console.WriteLine("{0}: Received Classic handshake", socket.RemoteEndPoint);
        
        // receive packets

        var dataHandler = new McDataHandler<SocketWrapper>(this, new SocketWrapper(socket));
        _players.Emplace(dataHandler.PlayerId, dataHandler);
        
        dataHandler.HandleData(firstMessage.Span);
        
        while (true)
        {
            var bytesReceived = await socket.ReceiveAsync(recvBuffer, token);
            var span = recvBuffer.Span[..bytesReceived];

            dataHandler.HandleData(span);
        }
    }

    async Task HandleWebSocketClient(Socket socket, Memory<byte> recvBuffer, Memory<byte> firstMessage, CancellationToken token)
    {
        {
            Console.WriteLine("{0}: Received WS handshake with data: {1}", socket.RemoteEndPoint, Encoding.ASCII.GetString(firstMessage.Span));

            var state = new WsState();
            WebSocketUtils.ReadHeaders(ref state, firstMessage.Span);

            Span<byte> base64 = stackalloc byte[28];
            var keyLength = WebSocketUtils.ComputeKey(state.verKey, base64);
            Console.WriteLine("{0}: Got verKey: {1}", socket.RemoteEndPoint, Encoding.ASCII.GetString(state.verKey));

            using var sendBuffer = MemoryPool<byte>.Shared.Rent(4096);
            var sendSpan = sendBuffer.Memory.Span;
                    
            Utf8Strings.ResponseLeftHalf.CopyTo(sendSpan);
            base64[..keyLength].CopyTo(sendSpan);
            Utf8Strings.ResponseRightHalf.CopyTo(sendSpan);
                    
            Console.WriteLine("{0}: Replying with key {1}", socket.RemoteEndPoint, Encoding.ASCII.GetString(base64[..keyLength]));
            await socket.SendAsync(sendBuffer.Memory[..(Utf8Strings.ResponseLeftHalf.Length + keyLength + Utf8Strings.ResponseRightHalf.Length)], token);
        }
        
        Console.WriteLine("{0}: Handshake complete, operating", socket.RemoteEndPoint);

        // receive packets

        var dataHandler = new McDataHandler<WebSocketWrapper>(this, new WebSocketWrapper(socket));
        _players.Emplace(dataHandler.PlayerId, dataHandler);
        while (true)
        {
            var bytesReceived = await socket.ReceiveAsync(recvBuffer, token);
            var span = recvBuffer.Span[..bytesReceived];
            
            Console.WriteLine("{0}: Received WS message with length {1}", socket.RemoteEndPoint, bytesReceived);

            var frameState = new WsFrameState();

            WebSocketUtils<McDataHandler<WebSocketWrapper>>.ProcessData(ref frameState, span, in dataHandler);
        }
    }

    public IMemoryOwner<byte> DeflateLevel()
    {
        using var outputStream = RecyclableMemoryStreamManager.GetStream(Guid.NewGuid(), "Level", Level.Data.Length);
        using (var deflateStream = new DeflateStream(outputStream, CompressionLevel.Fastest, true))
        {
            deflateStream.Write(Level.Data);
            deflateStream.Close();
        }
        
        var memory = MemoryPool<byte>.Shared.Rent((int)outputStream.Length);
        outputStream.GetReadOnlySequence().CopyTo(memory.Memory.Span);
        return memory;
    }

    public IMemoryOwner<byte> GZipLevel()
    {
        using var outputStream = RecyclableMemoryStreamManager.GetStream(Guid.NewGuid(), "Level", Level.Data.Length);
        using (var gzipStream = new GZipStream(outputStream, CompressionLevel.Fastest, true))
        {
            BigEndianInt dataLength = Level.Data.Length;
            gzipStream.Write(MemoryMarshal.Cast<BigEndianInt, byte>(MemoryMarshal.CreateReadOnlySpan(in dataLength, 1)));
            gzipStream.Write(Level.Data);
            gzipStream.Close();
        }

        var memory = MemoryPool<byte>.Shared.Rent((int)outputStream.Length);
        outputStream.GetReadOnlySequence().CopyTo(memory.Memory.Span);
        return memory;
    }

    public void BroadcastPlayerSpawn(IClient client)
    {
        foreach (var player in _players.Values)
        {
            player.SpawnOtherPlayer(client);
        }
    }

    public void BroadcastPlayerDespawn(IClient client)
    {
        foreach (var player in _players.Values)
        {
            player.DespawnOtherPlayer(client);
        }
    }

    public void BroadcastSetBlock(short x, short y, short z, byte blockType)
    {
        // TODO: custom block support
        byte blockTypeFallback = blockType switch
        {
            0x32 => 0x2c,
            0x33 => 0x27,
            0x34 => 0xc,
            0x35 => 0x0,
            0x36 => 0xa,
            0x37 => 0x21,
            0x38 => 0x19,
            0x39 => 0x3,
            0x3a => 0x1d,
            0x3b => 0x1c,
            0x3c => 0x14,
            0x3d => 0x2a,
            0x3e => 0x31,
            0x3f => 0x24,
            0x40 => 0x5,
            0x41 => 0x1,
            _ => blockType
        };

        var index = x + Level.xSize * (z + Level.zSize * y);
        Level.Data[index] = blockType;
        
        foreach (var player in _players.Values)
        {
            player.SetBlock(x, y, z, blockTypeFallback);
        }
    }

    public void BroadcastPlayerMove(IClient client)
    {
        foreach (var player in _players.Values)
        {
            player.MoveOtherPlayer(client);
        }
    }
}

file class CompareBytesIgnoreCase : IEqualityComparer<byte>
{
    public static CompareBytesIgnoreCase Instance { get; } = new();
                
    public bool Equals(byte x, byte y)
    {
        if (x == y) return true;

        var num = x | 32U;
        if (num - 97U > 25U || (int) num != (y | 32))
            return false;

        return true;
    }

    public int GetHashCode(byte obj)
    {
        throw new NotSupportedException();
    }
}

file ref struct WsFrameState
{
    public int state, opcode, frameLen, maskRead, frameRead;
    public unsafe fixed byte mask[4];
    public Span<byte> frame;
}

file class WebSocketUtils
{
    public static int ReadHeaders(ref WsState state, ReadOnlySpan<byte> buffer)
    {
        int i;
        for (i = 0; i < buffer.Length - 1;)
        {
            int end = -1;

            // find end of header
            for (int j = i; j < buffer.Length - 1; j++)
            {
                if (buffer[j] != '\r' || buffer[j + 1] != '\n') continue;
                end = j;
                break;
            }

            if (end == -1) break;
            ProcessHeader(ref state, buffer[i..end]);
            i = end + 2;
        }

        return i;
    }

    public static void ProcessHeader(ref WsState state, ReadOnlySpan<byte> raw)
    {
        // end of all headers
        if (raw.Length == 0) return;

        // check that got a proper header
        int sep = raw.IndexOf((byte)':');
        if (sep == -1) return;

        var name = raw[..sep];
        var value = Trim(raw[(sep + 1)..]);

        // RFC 6455, section 1.3 - Opening Handshake
        //   To this end, the WebSocket client's handshake is an HTTP Upgrade request
        if (Ascii.EqualsIgnoreCase(name, "Connection"u8))
        {
            state.conn = value.IndexOf("Upgrade"u8, CompareBytesIgnoreCase.Instance) != -1;
        }
        else if (Ascii.EqualsIgnoreCase(name, "Upgrade"u8))
        {
            state.upgrade = Ascii.EqualsIgnoreCase(value, "websocket"u8);
        }
        else if (Ascii.EqualsIgnoreCase(name, "Sec-WebSocket-Version"u8))
        {
            state.version = Ascii.EqualsIgnoreCase(value, "13"u8);
        }
        else if (Ascii.EqualsIgnoreCase(name, "Sec-WebSocket-Key"u8))
        {
            state.verKey = value;
        }
        else if (Ascii.EqualsIgnoreCase(name, "X-Real-IP"u8))
        {
            state.remoteIp = value;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ReadOnlySpan<byte> Trim(ReadOnlySpan<byte> span)
    {
        if (span.Length != 0)
        {
            if (!char.IsWhiteSpace((char)span[0]))
            {
                ref var local = ref span;
                if (!char.IsWhiteSpace((char)local[^1]))
                    return span;
            }
            return TrimFallback(span);
        }
        return span;

        [MethodImpl(MethodImplOptions.NoInlining)]
        static ReadOnlySpan<byte> TrimFallback(ReadOnlySpan<byte> span)
        {
            var num = 0;
            while (num < span.Length && char.IsWhiteSpace((char)span[num]))
                ++num;
            var index = span.Length - 1;
            while (index > num && char.IsWhiteSpace((char)span[index]))
                --index;
            return span.Slice(num, index - num + 1);
        }
    }

    public static int ComputeKey(ReadOnlySpan<byte> rawKey, Span<byte> base64)
    {
        // RFC 6455, section 1.3 - Opening Handshake
        //   For this header field, the server has to take the value (as present
        //    in the header field... and concatenate this with the GUID
        //    "258EAFA5-E914-47DA-95CA-C5AB0DC85B11" in string form
        //   A SHA-1 hash, base64-encoded, of this concatenation is 
        //    then returned in the server's handshake.
        Span<byte> key = stackalloc byte[rawKey.Length + 32];
        rawKey.CopyTo(key);
        "258EAFA5-E914-47DA-95CA-C5AB0DC85B11"u8.CopyTo(key[rawKey.Length..]);
        SHA1.HashData(key, base64);

        Base64.EncodeToUtf8InPlace(base64, 20, out var bytesWritten);
        return bytesWritten;
    }
}

file ref struct WsState
{
    public bool conn;
    public bool upgrade;
    public bool version;
    public ReadOnlySpan<byte> verKey;
    public ReadOnlySpan<byte> remoteIp;
}

file class WebSocketUtils<TDataHandler> where TDataHandler : IDataHandler, allows ref struct
{
    private const int state_header1 = 0;
    private const int state_header2 = 1;
    private const int state_extLen1 = 2;
    private const int state_extLen2 = 3;
    private const int state_mask = 4;
    private const int state_data = 5;

    private const int OPCODE_CONTINUED = 0;
    private const int OPCODE_TEXT = 1;
    private const int OPCODE_BINARY = 2;
    private const int OPCODE_DISCONNECT = 8;
    private const int FIN = 0x80;

    public const int REASON_NORMAL = 1000;
    public const int REASON_INVALID_DATA = 1003;
    public const int REASON_EXCESSIVE_SIZE = 1009;

    static int GetDisconnectReason(ref WsFrameState state)
    {
        if (state.frameLen < 2) return REASON_NORMAL;

        // RFC 6455, section 5.5.1 - Close
        //   If there is a body, the first two bytes of the body MUST 
        //    be a 2-byte unsigned integer (in network byte order)...
        return (state.frame[0] << 8) | state.frame[1];
    }

    static unsafe void DecodeFrame(ref WsFrameState state, in TDataHandler dataHandler)
    {
        for (int i = 0; i < state.frameLen; i++)
        {
            state.frame[i] ^= state.mask[i & 3];
        }

        switch (state.opcode)
        {
            // TODO: reply to ping frames
            case OPCODE_CONTINUED:
            case OPCODE_BINARY:
            case OPCODE_TEXT:
                if (state.frameLen == 0) return;
                dataHandler.HandleData(state.frame[..state.frameLen]);
                break;
            case OPCODE_DISCONNECT:
                // Connection is getting closed
                dataHandler.Disconnect(GetDisconnectReason(ref state)); break;
            default:
                dataHandler.Disconnect(REASON_INVALID_DATA); break;
        }
    }
        
    public static unsafe int ProcessData(ref WsFrameState state, ReadOnlySpan<byte> data, in TDataHandler dataHandler)
    {
        var offset = 0;
        switch (state.state)
        {
            case state_header1:
                if (offset >= data.Length) break;
                state.opcode = data[offset++] & 0x0F;
                state.state = state_header2;
                goto case state_header2;

            case state_header2:
                if (offset >= data.Length) break;
                int flags = data[offset] & 0x7F;
                // if mask bit is     zero: maskRead is set to 0x80 (therefore skipping reading the 4 bytes)
                // if mask bit is non-zero: maskRead is set to 0x00 (therefore actually reading the data)
                state.maskRead = 0x80 - (data[offset] & 0x80);
                offset++;

                if (flags == 127)
                {
                    // unsupported 8 byte extended length
                    dataHandler.Disconnect(REASON_EXCESSIVE_SIZE);
                    return data.Length;
                }

                if (flags == 126)
                {
                    // two byte extended length
                    state.state = state_extLen1;
                    goto case state_extLen1;
                }

                // length is inline
                state.frameLen = flags;
                state.state = state_mask;
                goto case state_mask;

            case state_extLen1:
                if (offset >= data.Length) break;
                state.frameLen = data[offset++] << 8;
                state.state = state_extLen2;
                goto case state_extLen2;

            case state_extLen2:
                if (offset >= data.Length) break;
                state.frameLen |= data[offset++];
                state.state = state_mask;
                goto case state_mask;

            case state_mask:
                for (; state.maskRead < 4; state.maskRead++)
                {
                    if (offset >= data.Length) return offset;
                    state.mask[state.maskRead] = data[offset++];
                }

                state.maskRead = 0;
                state.state = state_data;
                goto case state_data;

            case state_data:
                // TODO don't allocate new buffer if we can guarantee that the whole frame is sent in one data operation
                if (state.frame.IsEmpty || state.frameLen > state.frame.Length) state.frame = new byte[state.frameLen];
                int copy = Math.Min(data.Length - offset, state.frameLen - state.frameRead);
                    
                data.Slice(offset, copy).CopyTo(state.frame[state.frameRead..]);
                offset += copy;
                state.frameRead += copy;

                if (state.frameRead == state.frameLen)
                {
                    DecodeFrame(ref state, in dataHandler);
                    state.frameRead = 0;
                    state.state = state_header1;
                }

                break;
        }

        return offset;
    }
}

file static class Utf8Strings
{
    public static ReadOnlySpan<byte> ResponseLeftHalf => 
        "HTTP/1.1 101 Switching Protocols"u8 + "\r\n"u8
                                             + "Connection: Upgrade"u8 + "\r\n"u8
                                             + "Upgrade: websocket"u8 + "\r\n"u8
                                             + "Sec-WebSocket-Accept: "u8;

    public static ReadOnlySpan<byte> ResponseRightHalf => "\r\n"u8
                                                          + "\r\n"u8;
}

public interface ISocketWrapper
{
    EndPoint? RemoteEndPoint { get; }
    ValueTask<int> SendAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken);
}

public class SocketWrapper(Socket socket) : ISocketWrapper
{
    public EndPoint? RemoteEndPoint => socket.RemoteEndPoint;

    public ValueTask<int> SendAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken)
    {
        return socket.SendAsync(buffer, SocketFlags.None, cancellationToken);
    }
}

public class WebSocketWrapper(Socket socket) : ISocketWrapper
{
    private const int OPCODE_BINARY = 2;
    private const int FIN = 0x80;
    
    public EndPoint? RemoteEndPoint => socket.RemoteEndPoint;

    public async ValueTask<int> SendAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken)
    {
        var headerLen = buffer.Length >= 126 ? 4 : 2;
        using var mem = MemoryPool<byte>.Shared.Rent(buffer.Length + headerLen);
        
        var headerOut = mem.Memory.Span;
        headerOut[0] = OPCODE_BINARY | FIN;

        if (headerLen > 2)
        {
            headerOut[1] = 126;
            headerOut[2] = (byte)(buffer.Length >> 8);
            headerOut[3] = (byte)buffer.Length;
            buffer.Span.CopyTo(headerOut[4..]);
        }
        else
        {
            headerOut[1] = (byte)buffer.Length;
            buffer.Span.CopyTo(headerOut[2..]);
        }
        
        return await socket.SendAsync(mem.Memory, SocketFlags.None, cancellationToken);
    }
}