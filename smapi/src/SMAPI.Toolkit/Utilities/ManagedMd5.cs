using System;
using System.IO;

namespace StardewModdingAPI.Toolkit.Utilities;

/// <summary>SMAPI-NX: managed MD5 (RFC 1321), used when the platform has no native crypto (Nintendo Switch / mono-nx).</summary>
internal static class ManagedMd5
{
    private static readonly int[] S =
    [
        7, 12, 17, 22, 7, 12, 17, 22, 7, 12, 17, 22, 7, 12, 17, 22,
        5, 9, 14, 20, 5, 9, 14, 20, 5, 9, 14, 20, 5, 9, 14, 20,
        4, 11, 16, 23, 4, 11, 16, 23, 4, 11, 16, 23, 4, 11, 16, 23,
        6, 10, 15, 21, 6, 10, 15, 21, 6, 10, 15, 21, 6, 10, 15, 21
    ];

    private static readonly uint[] K = BuildK();

    private static uint[] BuildK()
    {
        uint[] k = new uint[64];
        for (int i = 0; i < 64; i++)
            k[i] = (uint)(long)Math.Floor(Math.Abs(Math.Sin(i + 1)) * 4294967296.0);
        return k;
    }

    /// <summary>Compute the MD5 hash of a stream.</summary>
    public static byte[] Compute(Stream stream)
    {
        uint a0 = 0x67452301, b0 = 0xefcdab89, c0 = 0x98badcfe, d0 = 0x10325476;
        byte[] buffer = new byte[64 * 1024];
        byte[] tail = new byte[128];
        int tailLength = 0;
        long totalLength = 0;
        uint[] m = new uint[16];

        void Block(byte[] data, int offset)
        {
            for (int i = 0; i < 16; i++)
                m[i] = BitConverter.ToUInt32(data, offset + i * 4);
            uint a = a0, b = b0, c = c0, d = d0;
            for (int i = 0; i < 64; i++)
            {
                uint f;
                int g;
                if (i < 16) { f = (b & c) | (~b & d); g = i; }
                else if (i < 32) { f = (d & b) | (~d & c); g = (5 * i + 1) % 16; }
                else if (i < 48) { f = b ^ c ^ d; g = (3 * i + 5) % 16; }
                else { f = c ^ (b | ~d); g = (7 * i) % 16; }
                f = f + a + K[i] + m[g];
                a = d;
                d = c;
                c = b;
                b += (f << S[i]) | (f >> (32 - S[i]));
            }
            a0 += a; b0 += b; c0 += c; d0 += d;
        }

        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            totalLength += read;
            int offset = 0;
            if (tailLength > 0)
            {
                int take = Math.Min(64 - tailLength, read);
                Array.Copy(buffer, 0, tail, tailLength, take);
                tailLength += take;
                offset = take;
                if (tailLength < 64)
                    continue;
                Block(tail, 0);
                tailLength = 0;
            }
            for (; offset + 64 <= read; offset += 64)
                Block(buffer, offset);
            tailLength = read - offset;
            Array.Copy(buffer, offset, tail, 0, tailLength);
        }

        // padding
        tail[tailLength++] = 0x80;
        int padTo = tailLength <= 56 ? 56 : 120;
        while (tailLength < padTo)
            tail[tailLength++] = 0;
        Array.Copy(BitConverter.GetBytes(totalLength * 8), 0, tail, tailLength, 8);
        tailLength += 8;
        for (int offset = 0; offset < tailLength; offset += 64)
            Block(tail, offset);

        byte[] result = new byte[16];
        Array.Copy(BitConverter.GetBytes(a0), 0, result, 0, 4);
        Array.Copy(BitConverter.GetBytes(b0), 0, result, 4, 4);
        Array.Copy(BitConverter.GetBytes(c0), 0, result, 8, 4);
        Array.Copy(BitConverter.GetBytes(d0), 0, result, 12, 4);
        return result;
    }
}
