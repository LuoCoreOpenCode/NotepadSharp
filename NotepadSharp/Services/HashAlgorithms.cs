using System;
using System.Buffers.Binary;
using System.Text;

namespace NotepadSharp.Services;

/// <summary>
/// .NET 基础类库没有的两种摘要算法：MD4 与 Keccak-256（以太坊口径的原始 Keccak，不是 NIST SHA3-256）。
/// 对应 ND2 <c>md5hash.cpp</c> 里的 QCryptographicHash::Md4 / Keccak_256 两个可选算法；
/// 输入输出都是整块字节数组，不做流式分块（与 HashWindow 现有实现口径一致）。
/// </summary>
public static class HashAlgorithms
{
    // ==================== MD4 (RFC 1320) ====================

    /// <summary>计算 MD4 摘要（16 字节）。</summary>
    /// <param name="data">待摘要的字节</param>
    /// <returns>16 字节小端序摘要</returns>
    public static byte[] Md4(byte[] data)
    {
        uint a = 0x67452301, b = 0xEFCDAB89, c = 0x98BADCFE, d = 0x10325476;

        // 填充：0x80 + 若干 0x00，使长度 ≡ 56 (mod 64)，再补 64 位小端位长
        int padded = ((data.Length + 8) / 64 + 1) * 64;
        byte[] msg = new byte[padded];
        Buffer.BlockCopy(data, 0, msg, 0, data.Length);
        msg[data.Length] = 0x80;
        ulong bitLen = (ulong)data.Length * 8;
        BinaryPrimitives.WriteUInt64LittleEndian(msg.AsSpan(padded - 8), bitLen);

        uint[] x = new uint[16];
        for (int block = 0; block < padded; block += 64)
        {
            for (int i = 0; i < 16; i++)
                x[i] = BinaryPrimitives.ReadUInt32LittleEndian(msg.AsSpan(block + i * 4));

            uint aa = a, bb = b, cc = c, dd = d;

            // 第 1 轮：F(x,y,z) = (x & y) | (~x & z)，位移序列 3,7,11,19
            for (int i = 0; i < 16; i += 4)
            {
                a = RotL(a + F(b, c, d) + x[i], 3);
                d = RotL(d + F(a, b, c) + x[i + 1], 7);
                c = RotL(c + F(d, a, b) + x[i + 2], 11);
                b = RotL(b + F(c, d, a) + x[i + 3], 19);
            }

            // 第 2 轮：G(x,y,z) = (x & y) | (x & z) | (y & z)，索引顺序 (0,4,8,12) 起按 +1 轮转
            int[] order2 = { 0, 4, 8, 12, 1, 5, 9, 13, 2, 6, 10, 14, 3, 7, 11, 15 };
            for (int i = 0; i < 16; i += 4)
            {
                a = RotL(a + G(b, c, d) + x[order2[i]] + 0x5A827999, 3);
                d = RotL(d + G(a, b, c) + x[order2[i + 1]] + 0x5A827999, 5);
                c = RotL(c + G(d, a, b) + x[order2[i + 2]] + 0x5A827999, 9);
                b = RotL(b + G(c, d, a) + x[order2[i + 3]] + 0x5A827999, 13);
            }

            // 第 3 轮：H(x,y,z) = x ^ y ^ z，索引顺序 (0,8,4,12) 起按 +2 轮转
            int[] order3 = { 0, 8, 4, 12, 2, 10, 6, 14, 1, 9, 5, 13, 3, 11, 7, 15 };
            for (int i = 0; i < 16; i += 4)
            {
                a = RotL(a + H(b, c, d) + x[order3[i]] + 0x6ED9EBA1, 3);
                d = RotL(d + H(a, b, c) + x[order3[i + 1]] + 0x6ED9EBA1, 9);
                c = RotL(c + H(d, a, b) + x[order3[i + 2]] + 0x6ED9EBA1, 11);
                b = RotL(b + H(c, d, a) + x[order3[i + 3]] + 0x6ED9EBA1, 15);
            }

            // 链式累加（模 2^32）
            a += aa; b += bb; c += cc; d += dd;
        }

        byte[] result = new byte[16];
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(0), a);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(4), b);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(8), c);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(12), d);
        return result;
    }

    /// <summary>MD4 的 F 轮函数：选择函数（b 为 1 时选 c，否则选 d）。</summary>
    private static uint F(uint x, uint y, uint z) => (x & y) | (~x & z);

    /// <summary>MD4 的 G 轮函数：多数表决函数。</summary>
    private static uint G(uint x, uint y, uint z) => (x & y) | (x & z) | (y & z);

    /// <summary>MD4 的 H 轮函数：异或函数。</summary>
    private static uint H(uint x, uint y, uint z) => x ^ y ^ z;

    /// <summary>32 位循环左移。</summary>
    private static uint RotL(uint v, int shift) => (v << shift) | (v >> (32 - shift));

    // ==================== Keccak-256（legacy Keccak，padding 0x01） ====================

    /// <summary>Keccak-f[1600] 的 24 轮常量。</summary>
    private static readonly ulong[] KeccakRC =
    {
        0x0000000000000001UL, 0x0000000000008082UL, 0x800000000000808AUL, 0x8000000080008000UL,
        0x000000000000808BUL, 0x0000000080000001UL, 0x8000000080008081UL, 0x8000000000008009UL,
        0x000000000000008AUL, 0x0000000000000088UL, 0x0000000080008009UL, 0x000000008000000AUL,
        0x000000008000808BUL, 0x800000000000008BUL, 0x8000000000008089UL, 0x8000000000008003UL,
        0x8000000000008002UL, 0x8000000000000080UL, 0x000000000000800AUL, 0x800000008000000AUL,
        0x8000000080008081UL, 0x8000000000008080UL, 0x0000000080000001UL, 0x8000000080008008UL,
    };

    /// <summary>Keccak 旋转偏移表（按 x + 5*y 索引）。</summary>
    private static readonly int[] KeccakRot =
    {
         0,  1, 62, 28, 27,
        36, 44,  6, 55, 20,
         3, 10, 43, 25, 39,
        41, 45, 15, 21,  8,
        18,  2, 61, 56, 14,
    };

    /// <summary>计算 Keccak-256 摘要（32 字节）。注意与 NIST SHA3-256 的填充字节不同：这里是 0x01 结尾 0x80。</summary>
    /// <param name="data">待摘要的字节</param>
    /// <returns>32 字节摘要</returns>
    public static byte[] Keccak256(byte[] data)
    {
        const int rate = 136;      // (1600 - 2*256) / 8 字节
        ulong[] state = new ulong[25];

        // 吸收：整块直接异或进 state，最后一块补 0x01 ... 0x80
        int offset = 0;
        while (data.Length - offset >= rate)
        {
            AbsorbBlock(state, data, offset, rate);
            KeccakF1600(state);
            offset += rate;
        }

        byte[] last = new byte[rate];
        int remain = data.Length - offset;
        if (remain > 0) Buffer.BlockCopy(data, offset, last, 0, remain);
        last[remain] ^= 0x01;              // legacy Keccak 域分隔符（SHA3 是 0x06）
        last[rate - 1] ^= 0x80;            // 末字节最高位收尾
        AbsorbBlock(state, last, 0, rate);
        KeccakF1600(state);

        // 挤出：前 32 字节就是摘要（小端序按字节取出）
        byte[] result = new byte[32];
        for (int i = 0; i < 4; i++)
            BinaryPrimitives.WriteUInt64LittleEndian(result.AsSpan(i * 8), state[i]);
        return result;
    }

    /// <summary>把一块（rate 字节）异或进海绵状态的 64 位通道。</summary>
    private static void AbsorbBlock(ulong[] state, byte[] block, int offset, int rate)
    {
        for (int i = 0; i < rate / 8; i++)
            state[i] ^= BinaryPrimitives.ReadUInt64LittleEndian(block.AsSpan(offset + i * 8));
    }

    /// <summary>Keccak-f[1600] 置换：θ、ρ+π、χ、ι 四步共 24 轮。</summary>
    private static void KeccakF1600(ulong[] a)
    {
        ulong[] c = new ulong[5];
        ulong[] d = new ulong[5];
        ulong[] b = new ulong[25];

        for (int round = 0; round < 24; round++)
        {
            // θ：每列奇偶校验后扩散到相邻列
            for (int x = 0; x < 5; x++)
                c[x] = a[x] ^ a[x + 5] ^ a[x + 10] ^ a[x + 15] ^ a[x + 20];
            for (int x = 0; x < 5; x++)
            {
                d[x] = c[(x + 4) % 5] ^ RotL64(c[(x + 1) % 5], 1);
                for (int y = 0; y < 5; y++) a[x + 5 * y] ^= d[x];
            }

            // ρ + π：循环移位 + 坐标置换
            for (int x = 0; x < 5; x++)
            {
                for (int y = 0; y < 5; y++)
                {
                    int idx = x + 5 * y;
                    int newX = y;
                    int newY = (2 * x + 3 * y) % 5;
                    b[newX + 5 * newY] = RotL64(a[idx], KeccakRot[idx]);
                }
            }

            // χ：按行做非线性混合
            for (int x = 0; x < 5; x++)
            {
                for (int y = 0; y < 5; y++)
                {
                    a[x + 5 * y] = b[x + 5 * y] ^ (~b[(x + 1) % 5 + 5 * y] & b[(x + 2) % 5 + 5 * y]);
                }
            }

            // ι：轮常量注入到 (0,0)
            a[0] ^= KeccakRC[round];
        }
    }

    /// <summary>64 位循环左移。</summary>
    private static ulong RotL64(ulong v, int shift)
        => shift == 0 ? v : (v << shift) | (v >> (64 - shift));
}
