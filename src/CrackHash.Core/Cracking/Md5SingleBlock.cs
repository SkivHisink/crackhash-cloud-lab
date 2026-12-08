using System.Buffers.Binary;
using System.Runtime.CompilerServices;

namespace CrackHash.Core.Cracking;

/// <summary>
/// Allocation-free MD5 (RFC 1321) for messages that fit into one 64-byte block (≤ 55 bytes).
/// Brute force hashes billions of tiny inputs; the generic MD5 API pays per-call overhead that
/// dominates for such inputs, so the hot loop uses this specialised version instead.
/// Correctness is pinned by tests against <see cref="System.Security.Cryptography.MD5"/>.
/// </summary>
public static class Md5SingleBlock
{
    public const int MaxMessageLength = 55;

    private const uint InitA = 0x67452301;
    private const uint InitB = 0xefcdab89;
    private const uint InitC = 0x98badcfe;
    private const uint InitD = 0x10325476;

    /// <summary>Digest as four little-endian 32-bit words (A, B, C, D).</summary>
    public readonly record struct Digest(uint A, uint B, uint C, uint D)
    {
        public static Digest Parse(string hex)
        {
            if (!HashFormat.TryNormalize(hex, out var normalized))
            {
                throw new FormatException("MD5 digest must be 32 hexadecimal characters");
            }

            Span<byte> bytes = stackalloc byte[16];
            Convert.FromHexString(normalized, bytes, out _, out _);
            return new Digest(
                BinaryPrimitives.ReadUInt32LittleEndian(bytes[..4]),
                BinaryPrimitives.ReadUInt32LittleEndian(bytes[4..8]),
                BinaryPrimitives.ReadUInt32LittleEndian(bytes[8..12]),
                BinaryPrimitives.ReadUInt32LittleEndian(bytes[12..16]));
        }

        public override string ToString()
        {
            Span<byte> bytes = stackalloc byte[16];
            BinaryPrimitives.WriteUInt32LittleEndian(bytes[..4], A);
            BinaryPrimitives.WriteUInt32LittleEndian(bytes[4..8], B);
            BinaryPrimitives.WriteUInt32LittleEndian(bytes[8..12], C);
            BinaryPrimitives.WriteUInt32LittleEndian(bytes[12..16], D);
            return Convert.ToHexStringLower(bytes);
        }
    }

    /// <summary>Writes MD5 padding and bit length for a message of <paramref name="length"/> bytes.</summary>
    public static void PreparePadding(Span<byte> block, int length)
    {
        if (block.Length != 64)
        {
            throw new ArgumentException("Block must be 64 bytes", nameof(block));
        }

        ArgumentOutOfRangeException.ThrowIfNegative(length);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(length, MaxMessageLength);

        block[length..].Clear();
        block[length] = 0x80;
        BinaryPrimitives.WriteUInt64LittleEndian(block[56..], (ulong)length * 8);
    }

    /// <summary>Hashes an arbitrary short message (convenience path, not used in the hot loop).</summary>
    public static Digest Hash(ReadOnlySpan<byte> message)
    {
        Span<byte> block = stackalloc byte[64];
        PreparePadding(block, message.Length);
        message.CopyTo(block);
        return Compress(block);
    }

    /// <summary>Compresses one prepared (already padded) block.</summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static Digest Compress(ReadOnlySpan<byte> block)
    {
        var m0 = BinaryPrimitives.ReadUInt32LittleEndian(block);
        var m1 = BinaryPrimitives.ReadUInt32LittleEndian(block[4..]);
        var m2 = BinaryPrimitives.ReadUInt32LittleEndian(block[8..]);
        var m3 = BinaryPrimitives.ReadUInt32LittleEndian(block[12..]);
        var m4 = BinaryPrimitives.ReadUInt32LittleEndian(block[16..]);
        var m5 = BinaryPrimitives.ReadUInt32LittleEndian(block[20..]);
        var m6 = BinaryPrimitives.ReadUInt32LittleEndian(block[24..]);
        var m7 = BinaryPrimitives.ReadUInt32LittleEndian(block[28..]);
        var m8 = BinaryPrimitives.ReadUInt32LittleEndian(block[32..]);
        var m9 = BinaryPrimitives.ReadUInt32LittleEndian(block[36..]);
        var m10 = BinaryPrimitives.ReadUInt32LittleEndian(block[40..]);
        var m11 = BinaryPrimitives.ReadUInt32LittleEndian(block[44..]);
        var m12 = BinaryPrimitives.ReadUInt32LittleEndian(block[48..]);
        var m13 = BinaryPrimitives.ReadUInt32LittleEndian(block[52..]);
        var m14 = BinaryPrimitives.ReadUInt32LittleEndian(block[56..]);
        var m15 = BinaryPrimitives.ReadUInt32LittleEndian(block[60..]);

        uint a = InitA, b = InitB, c = InitC, d = InitD;

        // Round 1: F = (b & c) | (~b & d)
        a = R1(a, b, c, d, m0, 0xd76aa478, 7); d = R1(d, a, b, c, m1, 0xe8c7b756, 12);
        c = R1(c, d, a, b, m2, 0x242070db, 17); b = R1(b, c, d, a, m3, 0xc1bdceee, 22);
        a = R1(a, b, c, d, m4, 0xf57c0faf, 7); d = R1(d, a, b, c, m5, 0x4787c62a, 12);
        c = R1(c, d, a, b, m6, 0xa8304613, 17); b = R1(b, c, d, a, m7, 0xfd469501, 22);
        a = R1(a, b, c, d, m8, 0x698098d8, 7); d = R1(d, a, b, c, m9, 0x8b44f7af, 12);
        c = R1(c, d, a, b, m10, 0xffff5bb1, 17); b = R1(b, c, d, a, m11, 0x895cd7be, 22);
        a = R1(a, b, c, d, m12, 0x6b901122, 7); d = R1(d, a, b, c, m13, 0xfd987193, 12);
        c = R1(c, d, a, b, m14, 0xa679438e, 17); b = R1(b, c, d, a, m15, 0x49b40821, 22);

        // Round 2: G = (b & d) | (c & ~d)
        a = R2(a, b, c, d, m1, 0xf61e2562, 5); d = R2(d, a, b, c, m6, 0xc040b340, 9);
        c = R2(c, d, a, b, m11, 0x265e5a51, 14); b = R2(b, c, d, a, m0, 0xe9b6c7aa, 20);
        a = R2(a, b, c, d, m5, 0xd62f105d, 5); d = R2(d, a, b, c, m10, 0x02441453, 9);
        c = R2(c, d, a, b, m15, 0xd8a1e681, 14); b = R2(b, c, d, a, m4, 0xe7d3fbc8, 20);
        a = R2(a, b, c, d, m9, 0x21e1cde6, 5); d = R2(d, a, b, c, m14, 0xc33707d6, 9);
        c = R2(c, d, a, b, m3, 0xf4d50d87, 14); b = R2(b, c, d, a, m8, 0x455a14ed, 20);
        a = R2(a, b, c, d, m13, 0xa9e3e905, 5); d = R2(d, a, b, c, m2, 0xfcefa3f8, 9);
        c = R2(c, d, a, b, m7, 0x676f02d9, 14); b = R2(b, c, d, a, m12, 0x8d2a4c8a, 20);

        // Round 3: H = b ^ c ^ d
        a = R3(a, b, c, d, m5, 0xfffa3942, 4); d = R3(d, a, b, c, m8, 0x8771f681, 11);
        c = R3(c, d, a, b, m11, 0x6d9d6122, 16); b = R3(b, c, d, a, m14, 0xfde5380c, 23);
        a = R3(a, b, c, d, m1, 0xa4beea44, 4); d = R3(d, a, b, c, m4, 0x4bdecfa9, 11);
        c = R3(c, d, a, b, m7, 0xf6bb4b60, 16); b = R3(b, c, d, a, m10, 0xbebfbc70, 23);
        a = R3(a, b, c, d, m13, 0x289b7ec6, 4); d = R3(d, a, b, c, m0, 0xeaa127fa, 11);
        c = R3(c, d, a, b, m3, 0xd4ef3085, 16); b = R3(b, c, d, a, m6, 0x04881d05, 23);
        a = R3(a, b, c, d, m9, 0xd9d4d039, 4); d = R3(d, a, b, c, m12, 0xe6db99e5, 11);
        c = R3(c, d, a, b, m15, 0x1fa27cf8, 16); b = R3(b, c, d, a, m2, 0xc4ac5665, 23);

        // Round 4: I = c ^ (b | ~d)
        a = R4(a, b, c, d, m0, 0xf4292244, 6); d = R4(d, a, b, c, m7, 0x432aff97, 10);
        c = R4(c, d, a, b, m14, 0xab9423a7, 15); b = R4(b, c, d, a, m5, 0xfc93a039, 21);
        a = R4(a, b, c, d, m12, 0x655b59c3, 6); d = R4(d, a, b, c, m3, 0x8f0ccc92, 10);
        c = R4(c, d, a, b, m10, 0xffeff47d, 15); b = R4(b, c, d, a, m1, 0x85845dd1, 21);
        a = R4(a, b, c, d, m8, 0x6fa87e4f, 6); d = R4(d, a, b, c, m15, 0xfe2ce6e0, 10);
        c = R4(c, d, a, b, m6, 0xa3014314, 15); b = R4(b, c, d, a, m13, 0x4e0811a1, 21);
        a = R4(a, b, c, d, m4, 0xf7537e82, 6); d = R4(d, a, b, c, m11, 0xbd3af235, 10);
        c = R4(c, d, a, b, m2, 0x2ad7d2bb, 15); b = R4(b, c, d, a, m9, 0xeb86d391, 21);

        return new Digest(a + InitA, b + InitB, c + InitC, d + InitD);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint R1(uint a, uint b, uint c, uint d, uint m, uint k, int s)
        => b + uint.RotateLeft(a + ((b & c) | (~b & d)) + m + k, s);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint R2(uint a, uint b, uint c, uint d, uint m, uint k, int s)
        => b + uint.RotateLeft(a + ((b & d) | (c & ~d)) + m + k, s);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint R3(uint a, uint b, uint c, uint d, uint m, uint k, int s)
        => b + uint.RotateLeft(a + (b ^ c ^ d) + m + k, s);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint R4(uint a, uint b, uint c, uint d, uint m, uint k, int s)
        => b + uint.RotateLeft(a + (c ^ (b | ~d)) + m + k, s);
}
