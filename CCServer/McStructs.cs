using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace CCServer;

[StructLayout(LayoutKind.Sequential, Pack = 1)]
public readonly struct BigEndianShort(byte b1, byte b2) : IEquatable<BigEndianShort>
{
    public short Value
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => (short)((b1 << 8) | b2);
    }

    public static implicit operator short(BigEndianShort value) => value.Value;
    public static implicit operator BigEndianShort(short value) => new((byte)(value >> 8), (byte)value);

    public bool Equals(BigEndianShort other) => other.Value == Value;
    public override bool Equals(object? obj) => obj is BigEndianShort other && Equals(other);
    public override int GetHashCode() => Value.GetHashCode();
    public static bool operator ==(BigEndianShort left, BigEndianShort right) => left.Equals(right);
    public static bool operator !=(BigEndianShort left, BigEndianShort right) => !left.Equals(right);
}

/// <summary>
/// Signed fixed-point, 5 fractional bits (-4 to 3.96875)
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 1)]
public readonly struct FByte(byte b) : IEquatable<FByte>
{
    public byte Value
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => b;
    }

    public byte Floor => (byte)(b >> 5);
    public float Fraction => (b & 0b11111) / 32.0f;
    public float ValueAsFloat => b / 32.0f;

    public static explicit operator FByte(byte value) => new(value);
    public static explicit operator byte(FByte value) => value.Value;
    public static implicit operator float(FByte value) => value.ValueAsFloat;

    public bool Equals(FByte other) => other.Value == Value;
    public override bool Equals(object? obj) => obj is FByte other && Equals(other);
    public override int GetHashCode() => Value.GetHashCode();
    public static bool operator ==(FByte left, FByte right) => left.Equals(right);
    public static bool operator !=(FByte left, FByte right) => !left.Equals(right);
}

[StructLayout(LayoutKind.Sequential, Pack = 1)]
public readonly struct FShort(BigEndianShort s) : IEquatable<FShort>, IComparable<FShort>
{
    public short Value
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => s.Value;
    }

    public short Floor => (short)(s.Value >> 5);
    public float Fraction => (s.Value & 0b11111) / 32.0f;
    public float ValueAsFloat => s.Value / 32.0f;

    public static explicit operator FShort(short value) => new(value);
    public static explicit operator short(FShort value) => value.Value;
    public static implicit operator float(FShort value) => value.ValueAsFloat;

    public bool Equals(FShort other) => other.Value == Value;
    public override bool Equals(object? obj) => obj is FShort other && Equals(other);
    public override int GetHashCode() => Value.GetHashCode();
    public static bool operator ==(FShort left, FShort right) => left.Equals(right);
    public static bool operator !=(FShort left, FShort right) => !left.Equals(right);
    
    public static FShort operator +(FShort left, FShort right) => (FShort)(short)(left.Value + right.Value);
    public static FShort operator -(FShort left, FShort right) => (FShort)(short)(left.Value - right.Value);
    public static FShort operator *(FShort left, FShort right) => (FShort)(short)(left.Value * right.Value);
    public static FShort operator /(FShort left, FShort right) => (FShort)(short)(left.Value / right.Value);
    public static FShort operator %(FShort left, FShort right) => (FShort)(short)(left.Value % right.Value);
    public static bool operator <(FShort left, FShort right) => left.Value < right.Value;
    public static bool operator >(FShort left, FShort right) => left.Value > right.Value;
    public static bool operator <=(FShort left, FShort right) => left.Value <= right.Value;
    public static bool operator >=(FShort left, FShort right) => left.Value >= right.Value;

    public int CompareTo(FShort other) => Value.CompareTo(other.Value);
}

[StructLayout(LayoutKind.Sequential, Pack = 1)]
public readonly struct BigEndianInt(byte b1, byte b2, byte b3, byte b4) : IEquatable<BigEndianInt>
{
    public int Value
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => (b1 << 24) | (b2 << 16) | (b3 << 8) | b4;
    }

    public static implicit operator int(BigEndianInt value) => value.Value;
    public static implicit operator BigEndianInt(int value) => new((byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value);

    public bool Equals(BigEndianInt other) => other.Value == Value;
    public override bool Equals(object? obj) => obj is BigEndianInt other && Equals(other);
    public override int GetHashCode() => Value.GetHashCode();
    public static bool operator ==(BigEndianInt left, BigEndianInt right) => left.Equals(right);
    public static bool operator !=(BigEndianInt left, BigEndianInt right) => !left.Equals(right);
    public static BigEndianInt operator +(BigEndianInt left, BigEndianInt right) => left.Value + right.Value;
    public static BigEndianInt operator -(BigEndianInt left, BigEndianInt right) => left.Value - right.Value;
    public static BigEndianInt operator *(BigEndianInt left, BigEndianInt right) => left.Value * right.Value;
    public static BigEndianInt operator /(BigEndianInt left, BigEndianInt right) => left.Value / right.Value;
}

[StructLayout(LayoutKind.Sequential, Pack = 1)]
public readonly struct FInt(BigEndianInt i) : IEquatable<FInt>, IComparable<FInt>
{
    public int Value
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => i.Value;
    }

    public int Floor => i.Value >> 5;
    public float Fraction => (i.Value & 0b11111) / 32.0f;
    public float ValueAsFloat => i.Value / 32.0f;

    public static explicit operator FInt(int value) => new(value);
    public static explicit operator int(FInt value) => value.Value;
    public static implicit operator float(FInt value) => value.ValueAsFloat;

    public bool Equals(FInt other) => other.Value == Value;
    public override bool Equals(object? obj) => obj is FInt other && Equals(other);
    public override int GetHashCode() => Value.GetHashCode();
    public static bool operator ==(FInt left, FInt right) => left.Equals(right);
    public static bool operator !=(FInt left, FInt right) => !left.Equals(right);
    
    public static FInt operator +(FInt left, FInt right) => (FInt)(left.Value + right.Value);
    public static FInt operator -(FInt left, FInt right) => (FInt)(left.Value - right.Value);
    public static FInt operator *(FInt left, FInt right) => (FInt)(left.Value * right.Value);
    public static FInt operator /(FInt left, FInt right) => (FInt)(left.Value / right.Value);
    public static FInt operator %(FInt left, FInt right) => (FInt)(left.Value % right.Value);
    public static bool operator <(FInt left, FInt right) => left.Value < right.Value;
    public static bool operator >(FInt left, FInt right) => left.Value > right.Value;
    public static bool operator <=(FInt left, FInt right) => left.Value <= right.Value;
    public static bool operator >=(FInt left, FInt right) => left.Value >= right.Value;

    public int CompareTo(FInt other) => Value.CompareTo(other.Value);
}

[InlineArray(64)]
public struct McString : IEquatable<McString>
{
    private byte _buf;
    
    public Span<byte> Span => MemoryMarshal.CreateSpan(ref _buf, 64);
    public string Value => Encoding.GetEncoding(437).GetString(Span);

    public static implicit operator McString(string value)
    {
        var mcString = new McString();
        mcString.Span.Fill(0x20);
        Encoding.GetEncoding(437).GetBytes(value, mcString.Span);
        return mcString;
    }
    public static implicit operator McString(ReadOnlySpan<byte> value)
    {
        var mcString = new McString();
        mcString.Span.Fill(0x20);
        value.CopyTo(mcString.Span);
        return mcString;
    }
    public static implicit operator McString(Span<byte> value)
    {
        var mcString = new McString();
        mcString.Span.Fill(0x20);
        value.CopyTo(mcString.Span);
        return mcString;
    }
    public static implicit operator McString(byte[] value)
    {
        var mcString = new McString();
        mcString.Span.Fill(0x20);
        value.CopyTo(mcString.Span);
        return mcString;
    }

    public static implicit operator string(McString value) => value.Value;

    public bool Equals(McString other) => Span.SequenceEqual(other.Span);
    public override bool Equals(object? obj) => obj is McString other && Equals(other);
    public override int GetHashCode() {
        var hashCode = new HashCode();
        hashCode.AddBytes(Span);
        return hashCode.ToHashCode();
    }
    public static bool operator ==(McString left, McString right) => left.Equals(right);
    public static bool operator !=(McString left, McString right) => !left.Equals(right);
    public static bool operator ==(McString left, ReadOnlySpan<byte> right) => CompareSpans(left.Span, right);
    public static bool operator !=(McString left, ReadOnlySpan<byte> right) => !CompareSpans(left.Span, right);
    public static bool operator ==(McString left, Span<byte> right) => CompareSpans(left.Span, right);
    public static bool operator !=(McString left, Span<byte> right) => !CompareSpans(left.Span, right);
    public static bool operator ==(ReadOnlySpan<byte> left, McString right) => CompareSpans(left, right.Span);
    public static bool operator !=(ReadOnlySpan<byte> left, McString right) => !CompareSpans(left, right.Span);
    public static bool operator ==(Span<byte> left, McString right) => CompareSpans(left, right.Span);
    public static bool operator !=(Span<byte> left, McString right) => !CompareSpans(left, right.Span);

    private static bool CompareSpans(ReadOnlySpan<byte> left, ReadOnlySpan<byte> right)
    {
        return TrimEnd(left).SequenceEqual(TrimEnd(right));

        static ReadOnlySpan<byte> TrimEnd(ReadOnlySpan<byte> span)
        {
            var i = span.Length - 1;
            while (i >= 0)
            {
                if (span[i] != 0x20) break;
                i--;
            }
            return span[..(i + 1)];
        }
    }
}

[InlineArray(1024)]
public struct McChunkData
{
    private byte _buf;
    
    public Span<byte> Span => MemoryMarshal.CreateSpan(ref _buf, 1024);

    public static implicit operator McChunkData(ReadOnlySpan<byte> value)
    {
        var mcChunkData = new McChunkData();
        value.CopyTo(mcChunkData.Span);
        return mcChunkData;
    }
    public static implicit operator McChunkData(Span<byte> value)
    {
        var mcChunkData = new McChunkData();
        value.CopyTo(mcChunkData.Span);
        return mcChunkData;
    }
}