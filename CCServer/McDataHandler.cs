using System.Buffers;
using System.Runtime.InteropServices;
using System.Text;

namespace CCServer;

public interface IDataHandler
{
    void Disconnect(int reason);
    void HandleData(Span<byte> data);
}

public interface IClient
{
    int PlayerId { get; }

    byte[] Username { get; set; }
    Vector3FInt Position { get; set; }
    Orientation Orientation { get; set; }
    
    byte[] ClientAppName { get; set; }
    int ClientExtensionCount { get; set; }
    bool SupportsCPE { get; set; }
    bool SupportsExtEntityPositions { get; set; }
    bool SupportsFastMap { get; set; }

    void SpawnOtherPlayer(IClient client);
    void DespawnOtherPlayer(IClient client);
    void Ping();
    void SetBlock(BigEndianShort x, BigEndianShort y, BigEndianShort z, byte blockType);
    void MoveOtherPlayer(IClient client);
}

public class McDataHandler<TSocketWrapper>(Server server, TSocketWrapper socketWrapper) : IDataHandler, IClient where TSocketWrapper : ISocketWrapper
{
    private TSocketWrapper _socketWrapper = socketWrapper;

    private static int PlayerIdMax = 0;

    public int PlayerId { get; } = Interlocked.Increment(ref PlayerIdMax);
    
    public byte[] Username { get; set; } = [];
    public Vector3FInt Position { get; set; }
    public Orientation Orientation { get; set; }
    
    public byte[] ClientAppName { get; set; } = [];
    public int ClientExtensionCount { get; set; }
    public bool SupportsCPE { get; set; }
    public bool SupportsExtEntityPositions { get; set; }
    public bool SupportsFastMap { get; set; }

    private int _receivedExtensionCount;
    
    private IClient?[] _visibleNpcs = new IClient?[255];

    private bool _completedConnection;
    
    public void Disconnect(int reason)
    {
        Console.WriteLine("Disconnected {0}[{1}] for {2}", Encoding.UTF8.GetString(Username), PlayerId, reason);
        
        // tell server to despawn this client for other players
        server.BroadcastPlayerDespawn(this);

        _completedConnection = false;
    }

    public void HandleData(Span<byte> data)
    {
        Console.WriteLine("{0}: Received packet with OP {1}", socketWrapper.RemoteEndPoint, (Opcode)data[0]);
        var packetId = (Opcode)data[0];
        switch (packetId)
        {
            case Opcode.Handshake:
            {
                var packet = MemoryMarshal.Read<Op00PlayerIdentification>(data);
                Console.WriteLine("{0}: Player identification: {1}", socketWrapper.RemoteEndPoint, packet.unused == 0x42 ? "CPE" : "Classic");
                if (packet.unused == 0x42)
                {
                    SupportsCPE = true;
                    _ = SendPacketAsync(new Op10ExtInfo
                    {
                        appName = "CCServer"u8,
                        extensionCount = 2
                    });
                    _ = SendPacketAsync(new Op11ExtEntry
                    {
                        extName = "FastMap"u8,
                        version = 1
                    });
                    _ = SendPacketAsync(new Op11ExtEntry
                    {
                        extName = "ExtEntityPositions"u8,
                        version = 1
                    });
                }
                else
                {
                    StartLogin();
                }
                break;
            }
            case Opcode.CpeExtInfo:
            {
                var packet = MemoryMarshal.Read<Op10ExtInfo>(data);
                ClientAppName = packet.appName.Span.ToArray();
                ClientExtensionCount = packet.extensionCount;
                break;
            }
            case Opcode.CpeExtEntry:
            {
                _receivedExtensionCount++;
                var packet = MemoryMarshal.Read<Op11ExtEntry>(data);
                if (packet.extName == "FastMap"u8 && packet.version == 1)
                {
                    Console.WriteLine("{0}: FastMap extension detected", socketWrapper.RemoteEndPoint);
                    SupportsFastMap = true;
                }
                else if (packet.extName == "ExtEntityPositions"u8 && packet.version == 1)
                {
                    Console.WriteLine("{0}: ExtEntityPositions extension detected", socketWrapper.RemoteEndPoint);
                    SupportsExtEntityPositions = true;
                }
                
                if (_receivedExtensionCount >= ClientExtensionCount)
                {
                    StartLogin();
                }
                break;
            }
            case Opcode.SetBlock:
            {
                var packet = MemoryMarshal.Read<Op05SetBlock>(data);
                server.BroadcastSetBlock(packet.x, packet.y, packet.z, packet.mode == 1 ? packet.blockType : (byte)0);
                break;
            }
            case Opcode.EntityTeleport:
            {
                if (SupportsExtEntityPositions)
                {
                    var packet = MemoryMarshal.Read<Op08PositionAndOrientationExt>(data);
                    Position = new(packet.x, packet.y, packet.z);
                    Orientation = new(packet.yaw, packet.pitch);
                }
                else
                {
                    var packet = MemoryMarshal.Read<Op08PositionAndOrientation>(data);
                    // upcast
                    Position = new((FInt)(int)(short)packet.x, (FInt)(int)(short)packet.y, (FInt)(int)(short)packet.z);
                    Orientation = new(packet.yaw, packet.pitch);
                }

                server.BroadcastPlayerMove(this);

                break;
            }
        }
    }

    private void StartLogin()
    {
        Console.WriteLine("{0}: Sending server identification (Logging in)", socketWrapper.RemoteEndPoint);
        _ = SendPacketAsync(new Op00ServerIdentification
        {
            protocolVersion = 0x07,
            serverName = "CCServer"u8,
            serverMotd = "Welcome to CCServer"u8,
            userType = 0x00
        });
        
        SendLevel();
        SpawnSelf();

        _completedConnection = true;
    }

    private void SendLevel()
    {
        Console.WriteLine("{0}: Sending level", socketWrapper.RemoteEndPoint);
        if (SupportsFastMap)
        {
            using var level = server.DeflateLevel();
            
            _ = SendPacketAsync(new Op02LevelInitializeExt
            {
                mapSize = server.Level.Data.Length
            });
            
            var span = level.Memory.Span;
            for (var i = 0; i < span.Length; i += 1024)
            {
                var chunk = span.Slice(i, Math.Min(1024, span.Length - i));
                _ = SendPacketAsync(new Op03LevelDataChunkExt
                {
                    chunkLength = (short)chunk.Length,
                    chunkData = chunk
                });
            }
        }
        else
        {
            using var level = server.GZipLevel();
            
            _ = SendPacketAsync(new Op02LevelInitialize());
            
            var span = level.Memory.Span;
            for (var i = 0; i < span.Length; i += 1024)
            {
                var chunk = span.Slice(i, Math.Min(1024, span.Length - i));
                _ = SendPacketAsync(new Op03LevelDataChunkExt
                {
                    chunkLength = (short)chunk.Length,
                    chunkData = chunk
                });
            }
        }

        _ = SendPacketAsync(new Op04LevelFinalize
        {
            xSize = server.Level.xSize,
            ySize = server.Level.ySize,
            zSize = server.Level.zSize
        });
    }

    // spawn self and tell server to spawn this client for other players
    private void SpawnSelf()
    {
        Console.WriteLine("{0}: Spawning self", socketWrapper.RemoteEndPoint);
        Position = new(server.Level.spawnX, server.Level.spawnY, server.Level.spawnZ);
        Orientation = new(0, 0);
        
        if (SupportsExtEntityPositions)
        {
            _ = SendPacketAsync(new Op07SpawnPlayerExt
            {
                playerId = -1,
                playerName = Username,
                x = Position.X,
                y = Position.Y,
                z = Position.Z,
                yaw = Orientation.Yaw,
                pitch = Orientation.Pitch
            });
        }
        else
        {
            throw new NotSupportedException();
        }

        server.BroadcastPlayerSpawn(this);
    }

    // spawn a player visible to this client
    private void SpawnOtherLocalPlayer(IClient client, sbyte playerId)
    {
        if (client == this) return;

        if (SupportsExtEntityPositions)
        {
            _ = SendPacketAsync(new Op07SpawnPlayerExt
            {
                playerId = playerId,
                playerName = client.Username,
                x = client.Position.X,
                y = client.Position.Y,
                z = client.Position.Z,
                yaw = client.Orientation.Yaw,
                pitch = client.Orientation.Pitch
            });
        }
        else
        {
            throw new NotSupportedException();
        }
    }

    public void SpawnOtherPlayer(IClient client)
    {
        if (client == this) return;
        
        var cachedDistSqr = Vector3FInt.DistanceSquared(client.Position, Position);

        for (sbyte i = 0; i < _visibleNpcs.Length; i++)
        {
            ref var visibleNpc = ref _visibleNpcs[i];
            
            // if there is no npc visible, spawn it
            if (visibleNpc == null)
            {
                visibleNpc = client;
                SpawnOtherLocalPlayer(client, i);
                return;
            }

            // if the client is closer than the visible npc, replace it
            if (Vector3FInt.DistanceSquared(visibleNpc.Position, Position) >
                cachedDistSqr)
            {
                DespawnOtherLocalPlayer(i);
                visibleNpc = client;
                SpawnOtherLocalPlayer(client, i);
            }
        }
    }

    private void MoveOtherLocalPlayer(IClient client, sbyte playerId)
    {
        if (SupportsExtEntityPositions)
        {
            _ = SendPacketAsync(new Op08SetPositionAndOrientationExt
            {
                playerId = playerId,
                x = client.Position.X,
                y = client.Position.Y,
                z = client.Position.Z,
                yaw = client.Orientation.Yaw,
                pitch = client.Orientation.Pitch
            });
        }
        else
        {
            throw new NotSupportedException();
        }
    }

    public void MoveOtherPlayer(IClient client)
    {
        if (client == this) return;
        
        // check if npc is visible to this client, if so move it and return early
        for (sbyte i = 0; i < _visibleNpcs.Length; i++)
        {
            if (_visibleNpcs[i] == client)
            {
                MoveOtherLocalPlayer(client, i);
                return;
            }
        }
        
        // second pass to check if we can add this client to the visible npcs list, or replace an existing npc
        SpawnOtherPlayer(client);
    }

    // despawn a player visible to this client
    private void DespawnOtherLocalPlayer(sbyte playerId)
    {
        _visibleNpcs[playerId] = null;
        _ = SendPacketAsync(new Op0CPlayerDespawn
        {
            playerId = playerId
        });
    }

    public void DespawnOtherPlayer(IClient client)
    {
        if (client == this) return;

        for (sbyte i = 0; i < _visibleNpcs.Length; i++)
        {
            if (_visibleNpcs[i] == client)
            {
                DespawnOtherLocalPlayer(i);
                return;
            }
        }
    }
    
    public void Ping()
    {
        if (!_completedConnection) return;
        
        _ = SendPacketAsync(new Op01Ping());
    }

    public void SetBlock(BigEndianShort x, BigEndianShort y, BigEndianShort z, byte blockType)
    {
        _ = SendPacketAsync(new Op06SetBlock
        {
            packetId = 0x05,
            x = x,
            y = y,
            z = z,
            blockType = blockType
        });
    }

    // fire and forget a packet
    private async Task<int> SendPacketAsync<T>(T packet, CancellationToken token = default) where T : unmanaged
    {
        int sizeofT;
        unsafe
        {
            sizeofT = sizeof(T);
        }

        using var mem = MemoryPool<byte>.Shared.Rent(sizeofT);
        MemoryMarshal.Write(mem.Memory.Span, in packet);
        Console.WriteLine("{0}: Sending packet {1}: {2}", _socketWrapper.RemoteEndPoint, typeof(T).Name, Encoding.ASCII.GetString(mem.Memory.Span[..sizeofT]));
        var bytesSent = await _socketWrapper.SendAsync(mem.Memory[..sizeofT], token);
        Console.WriteLine("{0}: Sent packet {1} with length {2}", _socketWrapper.RemoteEndPoint, typeof(T).Name, bytesSent);
        return bytesSent;
    }
}

public readonly record struct Vector3FShort(FShort X, FShort Y, FShort Z);

public readonly record struct Vector3FInt(FInt X, FInt Y, FInt Z)
{
    public static Vector3FInt operator +(Vector3FInt left, Vector3FInt right) => new(left.X + right.X, left.Y + right.Y, left.Z + right.Z);
    public static Vector3FInt operator -(Vector3FInt left, Vector3FInt right) => new(left.X - right.X, left.Y - right.Y, left.Z - right.Z);
    public static Vector3FInt operator *(Vector3FInt left, Vector3FInt right) => new(left.X * right.X, left.Y * right.Y, left.Z * right.Z);
    public static Vector3FInt operator /(Vector3FInt left, Vector3FInt right) => new(left.X / right.X, left.Y / right.Y, left.Z / right.Z);
    
    public static double DistanceSquared(Vector3FInt left, Vector3FInt right)
    {
        var dx = (double)(float)(left.X - right.X);
        var dy = (double)(float)(left.Y - right.Y);
        var dz = (double)(float)(left.Z - right.Z);
        return dx * dx + dy * dy + dz * dz;
    }
}
public readonly record struct Orientation(byte Yaw, byte Pitch);

// Client->Server

[StructLayout(LayoutKind.Sequential, Pack = 1)]
file struct Op00PlayerIdentification
{
    public byte packetId = 0x00;
    public byte protocolVersion;
    public McString username;
    public McString verificationKey;
    public byte unused; // 0x42 if client supports CPE

    public Op00PlayerIdentification()
    {
    }
}

[StructLayout(LayoutKind.Sequential, Pack = 1)]
file struct Op05SetBlock
{
    public byte packetId = 0x05;
    public BigEndianShort x;
    public BigEndianShort y;
    public BigEndianShort z;
    public byte mode;
    public byte blockType;
    
    public Op05SetBlock()
    {
    }
}

[StructLayout(LayoutKind.Sequential, Pack = 1)]
file struct Op08PositionAndOrientation
{
    public byte packetId = 0x08;
    public sbyte playerId; // always -1
    public FShort x;
    public FShort y;
    public FShort z;
    public byte yaw;
    public byte pitch;
    
    public Op08PositionAndOrientation()
    {
    }
}

[StructLayout(LayoutKind.Sequential, Pack = 1)]
file unsafe struct Op0DMessage
{
    public byte packetId = 0x0D;
    public sbyte playerId; // always -1
    public McString message;
    
    public Op0DMessage()
    {
    }
}

// Server->Client

[StructLayout(LayoutKind.Sequential, Pack = 1)]
file struct Op00ServerIdentification
{
    public byte packetId = 0x00;
    public byte protocolVersion = 0x07;
    public McString serverName;
    public McString serverMotd;
    public byte userType; // 0x00 = normal, 0x64 = operator
    
    public Op00ServerIdentification()
    {
    }
}

[StructLayout(LayoutKind.Sequential, Pack = 1)]
file struct Op01Ping
{
    public byte packetId = 0x01;
    
    public Op01Ping()
    {
    }
}

[StructLayout(LayoutKind.Sequential, Pack = 1)]
file struct Op02LevelInitialize
{
    public byte packetId = 0x02;
    
    public Op02LevelInitialize()
    {
    }
}

[StructLayout(LayoutKind.Sequential, Pack = 1)]
file unsafe struct Op03LevelDataChunk
{
    public byte packetId = 0x03;
    public BigEndianShort chunkLength;
    public McChunkData chunkData; // GZIP compressed
    public byte percentComplete;
    
    public Op03LevelDataChunk()
    {
    }
}

[StructLayout(LayoutKind.Sequential, Pack = 1)]
file struct Op04LevelFinalize
{
    public byte packetId = 0x04;
    public BigEndianShort xSize;
    public BigEndianShort ySize;
    public BigEndianShort zSize;
    
    public Op04LevelFinalize()
    {
    }
}

[StructLayout(LayoutKind.Sequential, Pack = 1)]
file struct Op06SetBlock
{
    public byte packetId = 0x06;
    public BigEndianShort x;
    public BigEndianShort y;
    public BigEndianShort z;
    public byte blockType;
    
    public Op06SetBlock()
    {
    }
}

[StructLayout(LayoutKind.Sequential, Pack = 1)]
file struct Op07SpawnPlayer
{
    public byte packetId = 0x07;
    public sbyte playerId;
    public McString playerName;
    public FShort x;
    public FShort y;
    public FShort z;
    public byte yaw;
    public byte pitch;
    
    public Op07SpawnPlayer()
    {
    }
}

[StructLayout(LayoutKind.Sequential, Pack = 1)]
file struct Op08SetPositionAndOrientation
{
    public byte packetId = 0x08;
    public sbyte playerId;
    public FShort x;
    public FShort y;
    public FShort z;
    public byte yaw;
    public byte pitch;
    
    public Op08SetPositionAndOrientation()
    {
    }
}

[StructLayout(LayoutKind.Sequential, Pack = 1)]
file struct Op09PositionAndOrientationUpdate
{
    public byte packetId = 0x09;
    public sbyte playerId;
    public FByte changeInX;
    public FByte changeInY;
    public FByte changeInZ;
    public byte yaw;
    public byte pitch;
    
    public Op09PositionAndOrientationUpdate()
    {
    }
}

[StructLayout(LayoutKind.Sequential, Pack = 1)]
file struct Op0APositionUpdate
{
    public byte packetId = 0x0A;
    public sbyte playerId;
    public FByte changeInX;
    public FByte changeInY;
    public FByte changeInZ;
    
    public Op0APositionUpdate()
    {
    }
}

[StructLayout(LayoutKind.Sequential, Pack = 1)]
file struct Op0BPositionOrientationUpdate
{
    public byte packetId = 0x0B;
    public sbyte playerId;
    public FByte changeInYaw;
    public FByte changeInPitch;
    
    public Op0BPositionOrientationUpdate()
    {
    }
}

[StructLayout(LayoutKind.Sequential, Pack = 1)]
file struct Op0CPlayerDespawn
{
    public byte packetId = 0x0C;
    public sbyte playerId;
    
    public Op0CPlayerDespawn()
    {
    }
}

[StructLayout(LayoutKind.Sequential, Pack = 1)]
file struct Op0DPlayerMessage
{
    public byte packetId = 0x0D;
    public sbyte playerId;
    public McString message;
    
    public Op0DPlayerMessage()
    {
    }
}

[StructLayout(LayoutKind.Sequential, Pack = 1)]
file struct Op0EPlayerDisconnect
{
    public byte packetId = 0x0E;
    public McString disconnectReason;
    
    public Op0EPlayerDisconnect()
    {
    }
}

[StructLayout(LayoutKind.Sequential, Pack = 1)]
file struct Op0FPlayerUpdateUserType
{
    public byte packetId = 0x0F;
    public byte userType;
    
    public Op0FPlayerUpdateUserType()
    {
    }
}

// Server->Client and Client->Server (CPE)

[StructLayout(LayoutKind.Sequential, Pack = 1)]
file struct Op10ExtInfo
{
    public byte packetId = 0x10;
    public McString appName;
    public BigEndianShort extensionCount;
    
    public Op10ExtInfo()
    {
    }
}

[StructLayout(LayoutKind.Sequential, Pack = 1)]
file struct Op11ExtEntry
{
    public byte packetId = 0x11;
    public McString extName;
    public BigEndianInt version;
    
    public Op11ExtEntry()
    {
    }
}

// ExtEntityPositions

// Client->Server

[StructLayout(LayoutKind.Sequential, Pack = 1)]
file struct Op08PositionAndOrientationExt
{
    public byte packetId = 0x08;
    public sbyte playerId; // always -1
    public FInt x;
    public FInt y;
    public FInt z;
    public byte yaw;
    public byte pitch;
    
    public Op08PositionAndOrientationExt()
    {
    }
}

// Server->Client

[StructLayout(LayoutKind.Sequential, Pack = 1)]
file struct Op07SpawnPlayerExt
{
    public byte packetId = 0x07;
    public sbyte playerId;
    public McString playerName;
    public FInt x;
    public FInt y;
    public FInt z;
    public byte yaw;
    public byte pitch;
    
    public Op07SpawnPlayerExt()
    {
    }
}

[StructLayout(LayoutKind.Sequential, Pack = 1)]
file struct Op08SetPositionAndOrientationExt
{
    public byte packetId = 0x08;
    public sbyte playerId;
    public FInt x;
    public FInt y;
    public FInt z;
    public byte yaw;
    public byte pitch;
    
    public Op08SetPositionAndOrientationExt()
    {
    }
}

// FastMap

// Server->Client

[StructLayout(LayoutKind.Sequential, Pack = 1)]
file struct Op02LevelInitializeExt
{
    public byte packetId = 0x02;
    public BigEndianInt mapSize;
    
    public Op02LevelInitializeExt()
    {
    }
}

[StructLayout(LayoutKind.Sequential, Pack = 1)]
file struct Op03LevelDataChunkExt
{
    public byte packetId = 0x03;
    public BigEndianShort chunkLength;
    public McChunkData chunkData; // DEFLATE compressed
    public byte percentComplete;
    
    public Op03LevelDataChunkExt()
    {
    }
}

file enum Opcode : byte
{
    Handshake = 0,
    Ping = 1,
    LevelInitialise = 2,
    LevelDataChunk = 3,
    LevelFinalise = 4,
    SetBlockClient = 5,
    SetBlock = 6,
    AddEntity = 7,
    EntityTeleport = 8,
    RelPosAndOrientationUpdate = 9,
    RelPosUpdate = 10,
    OrientationUpdate = 11,
    RemoveEntity = 12,
    Message = 13,
    Kick = 14,
    SetPermission = 15,

    CpeExtInfo = 16,
    CpeExtEntry = 17,
    CpeSetClickDistance = 18,
    CpeCustomBlockSupportLevel = 19,
    CpeHoldThis = 20,
    CpeSetTextHotkey = 21,
    CpeExtAddPlayerName = 22,
    CpeExtAddEntity = 23,
    CpeExtRemovePlayerName = 24,
    CpeEnvColors = 25,
    CpeMakeSelection = 26,
    CpeRemoveSelection = 27,
    CpeSetBlockPermission = 28,
    CpeChangeModel = 29,
    CpeEnvSetMapApperance = 30,
    CpeEnvWeatherType = 31,
    CpeHackControl = 32,
    CpeExtAddEntity2 = 33,
    CpePlayerClick = 34,
    CpeDefineBlock = 35,
    CpeUndefineBlock = 36,
    CpeDefineBlockExt = 37,
    CpeBulkBlockUpdate = 38,
    CpeSetTextColor = 39,
    CpeSetMapEnvUrl = 40,
    CpeSetMapEnvProperty = 41,
    CpeSetEntityProperty = 42,
    CpeTwoWayPing = 43,
    CpeSetInventoryOrder = 44,
    CpeSetHotbar = 45,
    CpeSetSpawnpoint = 46,
    CpeVelocityControl = 47,
    CpeDefineEffect = 48,
    CpeSpawnEffect = 49,
    CpeDefineModel = 50,
    CpeDefineModelPart = 51,
    CpeUndefineModel = 52,
    CpePluginMessage = 53,
    CpeEntityTeleportExt = 54,
    CpeLightingMode = 55,
    CpeCinematicGui = 56,
    CpeNotifyAction = 57,
    CpeNotifyPositionAction = 58,
    CpeToggleBlockList = 59,
}