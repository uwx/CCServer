using System.IO.Compression;
using System.Runtime.InteropServices;

namespace CCServer
{
    [StructLayout(LayoutKind.Sequential)]
    public struct Lvl
    {
        public ushort magic; // 1874
        
        public short xSize;
        public short ySize;
        public short zSize;

        public ushort spawnX;
        public ushort spawnY;
        public ushort spawnZ;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Level
    {
        public BigEndianShort xSize;
        public BigEndianShort ySize;
        public BigEndianShort zSize;

        public FInt spawnX;
        public FInt spawnY;
        public FInt spawnZ;

        public byte[] Data;

        public static Level CreateFlat(short xSize, short ySize, short zSize)
        {
            var data = new byte[xSize * ySize * zSize];

            var maxY = ySize >> 1;
            for (var y = 0; y < maxY; y++)
            for (var x = 0; x < xSize; x++)
            for (var z = 0; z < zSize; z++)
            {
                var calculatedIndex = x + xSize * (z + zSize * y);
                if (y == maxY - 1)
                    data[calculatedIndex] = 2;
                else
                    data[calculatedIndex] = 3;
            }
            
            return new Level
            {
                xSize = xSize,
                ySize = ySize,
                zSize = zSize,
                spawnX = new((xSize >> 1) << 5),
                spawnY = new(((ySize >> 1) + 1) << 5),
                spawnZ = new((zSize >> 1) << 5),
                Data = data
            };
        }
    }
    
    public class LvlCodec
    {
        public static unsafe Level Decode(byte[] data)
        {
            using var stream = new GZipStream(new MemoryStream(data), CompressionMode.Decompress);
            Span<byte> metaBytes = stackalloc byte[sizeof(Lvl)];
            stream.ReadExactly(metaBytes);
            
            var meta = MemoryMarshal.Read<Lvl>(metaBytes);
            var dataStream = new MemoryStream();
            stream.CopyTo(dataStream);
            
            return new Level
            {
                xSize = meta.xSize,
                ySize = meta.ySize,
                zSize = meta.zSize,
                spawnX = new(meta.spawnX << 5),
                spawnY = new(meta.spawnY << 5),
                spawnZ = new(meta.spawnZ << 5),
                Data = dataStream.ToArray()
            };
        }
    }
}