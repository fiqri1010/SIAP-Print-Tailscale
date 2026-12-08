using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Text;

namespace SiapPrintServer;

/// <summary>
/// Generator QR Code mandiri sesuai standar ISO/IEC 18004 (Byte Mode UTF-8, ECC Level M, Versi 1–20).
/// Tanpa dependensi NuGet eksternal sehingga build 100% offline dan footprint memori tetap minimal.
/// </summary>
public static class QrCodeGenerator
{
    private const int MinVersion = 1;
    private const int MaxVersion = 20;

    // ECC Level M: format bits = 00 (0)
    private const int EccFormatBitsM = 0;

    // Tabel ISO/IEC 18004 untuk ECC Level M (indeks 1..20)
    private static readonly int[] EccCodewordsPerBlockM =
    {
        0,
        10, 16, 26, 18, 24, 16, 18, 22, 22, 26,
        30, 22, 22, 24, 24, 28, 28, 26, 26, 26
    };

    private static readonly int[] NumErrorCorrectionBlocksM =
    {
        0,
        1, 1, 1, 2, 2, 4, 4, 4, 5, 5,
        5, 8, 9, 9, 10, 10, 11, 13, 14, 16
    };

    /// <summary>
    /// Menghasilkan matriks modul QR (true = hitam, false = putih) dari teks UTF-8.
    /// </summary>
    public static bool[,] EncodeText(string text)
    {
        byte[] dataBytes = Encoding.UTF8.GetBytes(text ?? string.Empty);

        int version = -1;
        for (int v = MinVersion; v <= MaxVersion; v++)
        {
            int dataCapBits = GetNumDataCodewords(v) * 8;
            int ccBits = v <= 9 ? 8 : 16;
            int neededBits = 4 + ccBits + dataBytes.Length * 8;
            if (neededBits <= dataCapBits)
            {
                version = v;
                break;
            }
        }

        if (version == -1)
        {
            throw new InvalidOperationException($"Data QR terlalu panjang ({dataBytes.Length} byte, maks versi {MaxVersion}).");
        }

        // 1. Susun bitstream data (Mode 0100 + panjang + byte + terminator + padding)
        int dataCapacityBits = GetNumDataCodewords(version) * 8;
        var bits = new List<bool>(dataCapacityBits);
        AppendBits(bits, 0b0100, 4); // Byte mode
        AppendBits(bits, dataBytes.Length, version <= 9 ? 8 : 16);
        foreach (byte b in dataBytes)
        {
            AppendBits(bits, b, 8);
        }

        // Terminator (hingga 4 bit nol)
        int terminatorLen = Math.Min(4, dataCapacityBits - bits.Count);
        AppendBits(bits, 0, terminatorLen);

        // Bulatkan ke kelipatan 8 bit
        int padZeroBits = (8 - (bits.Count % 8)) % 8;
        AppendBits(bits, 0, padZeroBits);

        // Padding bergantian 0xEC dan 0x11
        byte[] padBytes = { 0xEC, 0x11 };
        int padIdx = 0;
        while (bits.Count < dataCapacityBits)
        {
            AppendBits(bits, padBytes[padIdx], 8);
            padIdx ^= 1;
        }

        byte[] dataCodewords = new byte[bits.Count / 8];
        for (int i = 0; i < bits.Count; i++)
        {
            if (bits[i])
            {
                dataCodewords[i >> 3] |= (byte)(1 << (7 - (i & 7)));
            }
        }

        // 2. Hitung blok Reed-Solomon dan interleave seluruh codeword
        byte[] allCodewords = AddEccAndInterleave(dataCodewords, version);

        // 3. Bangun matriks fungsi (finder, separator, alignment, timing, version)
        int size = version * 4 + 17;
        bool[,] modules = new bool[size, size];
        bool[,] isFunction = new bool[size, size];

        DrawFunctionPatterns(modules, isFunction, version, size);
        DrawCodewords(modules, isFunction, allCodewords, size);

        // 4. Evaluasi 8 pola mask dan pilih penalti terendah
        int bestMask = 0;
        long bestPenalty = long.MaxValue;
        for (int mask = 0; mask < 8; mask++)
        {
            ApplyMask(modules, isFunction, mask, size);
            DrawFormatBits(modules, isFunction, mask, size);
            long penalty = GetPenaltyScore(modules, size);
            if (penalty < bestPenalty)
            {
                bestPenalty = penalty;
                bestMask = mask;
            }
            ApplyMask(modules, isFunction, mask, size); // Kembalikan mask (XOR)
        }

        ApplyMask(modules, isFunction, bestMask, size);
        DrawFormatBits(modules, isFunction, bestMask, size);

        return modules;
    }

    /// <summary>
    /// Merender matriks QR ke Bitmap tajam (tanpa blur) dengan quiet zone putih standar (4 modul).
    /// </summary>
    public static Bitmap RenderBitmap(string text, int pixelsPerModule = 6, int quietZoneModules = 4)
    {
        bool[,] modules = EncodeText(text);
        int moduleCount = modules.GetLength(0);
        int totalModules = moduleCount + quietZoneModules * 2;
        int imgSize = totalModules * pixelsPerModule;

        var bmp = new Bitmap(imgSize, imgSize, PixelFormat.Format24bppRgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.Clear(Color.White);
            using var darkBrush = new SolidBrush(Color.FromArgb(15, 23, 42)); // Slate-900 kontras tinggi
            for (int y = 0; y < moduleCount; y++)
            {
                for (int x = 0; x < moduleCount; x++)
                {
                    if (modules[y, x])
                    {
                        g.FillRectangle(
                            darkBrush,
                            (x + quietZoneModules) * pixelsPerModule,
                            (y + quietZoneModules) * pixelsPerModule,
                            pixelsPerModule,
                            pixelsPerModule);
                    }
                }
            }
        }
        return bmp;
    }

    private static void AppendBits(List<bool> bits, int val, int len)
    {
        for (int i = len - 1; i >= 0; i--)
        {
            bits.Add(((val >> i) & 1) != 0);
        }
    }

    private static int GetNumRawDataModules(int ver)
    {
        int result = (16 * ver + 128) * ver + 64;
        if (ver >= 2)
        {
            int numAlign = ver / 7 + 2;
            result -= (25 * numAlign - 10) * numAlign - 55;
            if (ver >= 7)
            {
                result -= 36;
            }
        }
        return result;
    }

    private static int GetNumDataCodewords(int ver)
    {
        return GetNumRawDataModules(ver) / 8 - EccCodewordsPerBlockM[ver] * NumErrorCorrectionBlocksM[ver];
    }

    private static byte[] AddEccAndInterleave(byte[] data, int ver)
    {
        int numBlocks = NumErrorCorrectionBlocksM[ver];
        int blockEccLen = EccCodewordsPerBlockM[ver];
        int rawCodewords = GetNumRawDataModules(ver) / 8;
        int numShortBlocks = numBlocks - rawCodewords % numBlocks;
        int shortBlockLen = rawCodewords / numBlocks;

        byte[][] blocks = new byte[numBlocks][];
        byte[] rsDiv = ReedSolomonComputeDivisor(blockEccLen);

        int k = 0;
        for (int i = 0; i < numBlocks; i++)
        {
            int datLen = shortBlockLen - blockEccLen + (i < numShortBlocks ? 0 : 1);
            byte[] dat = new byte[datLen];
            Array.Copy(data, k, dat, 0, datLen);
            k += datLen;

            byte[] ecc = ReedSolomonComputeRemainder(dat, rsDiv);
            byte[] block = new byte[shortBlockLen + 1];
            Array.Copy(dat, 0, block, 0, datLen);
            Array.Copy(ecc, 0, block, shortBlockLen - blockEccLen + 1, blockEccLen);
            blocks[i] = block;
        }

        byte[] result = new byte[rawCodewords];
        int r = 0;
        for (int i = 0; i < shortBlockLen + 1; i++)
        {
            for (int j = 0; j < numBlocks; j++)
            {
                // Lewati slot kosong pada short blocks sebelum bagian ECC
                if (i != shortBlockLen - blockEccLen || j >= numShortBlocks)
                {
                    result[r++] = blocks[j][i];
                }
            }
        }
        return result;
    }

    private static byte[] ReedSolomonComputeDivisor(int degree)
    {
        byte[] result = new byte[degree];
        result[degree - 1] = 1;
        int root = 1;
        for (int i = 0; i < degree; i++)
        {
            for (int j = 0; j < degree; j++)
            {
                result[j] = ReedSolomonMultiply(result[j], (byte)root);
                if (j + 1 < degree)
                {
                    result[j] ^= result[j + 1];
                }
            }
            root = ReedSolomonMultiply((byte)root, 0x02);
        }
        return result;
    }

    private static byte[] ReedSolomonComputeRemainder(byte[] data, byte[] divisor)
    {
        byte[] result = new byte[divisor.Length];
        foreach (byte b in data)
        {
            byte factor = (byte)(b ^ result[0]);
            Array.Copy(result, 1, result, 0, result.Length - 1);
            result[^1] = 0;
            for (int i = 0; i < divisor.Length; i++)
            {
                result[i] ^= ReedSolomonMultiply(divisor[i], factor);
            }
        }
        return result;
    }

    private static byte ReedSolomonMultiply(byte x, byte y)
    {
        int z = 0;
        for (int i = 7; i >= 0; i--)
        {
            z = (z << 1) ^ ((z >> 7) * 0x11D);
            z ^= ((y >> i) & 1) * x;
        }
        return (byte)z;
    }

    private static void SetFunctionModule(bool[,] modules, bool[,] isFunction, int x, int y, bool isDark)
    {
        modules[y, x] = isDark;
        isFunction[y, x] = true;
    }

    private static void DrawFunctionPatterns(bool[,] modules, bool[,] isFunction, int ver, int size)
    {
        // Timing patterns
        for (int i = 0; i < size; i++)
        {
            SetFunctionModule(modules, isFunction, 6, i, i % 2 == 0);
            SetFunctionModule(modules, isFunction, i, 6, i % 2 == 0);
        }

        // 3 Finder patterns + separators
        DrawFinderPattern(modules, isFunction, 3, 3, size);
        DrawFinderPattern(modules, isFunction, size - 4, 3, size);
        DrawFinderPattern(modules, isFunction, 3, size - 4, size);

        // Alignment patterns
        int[] alignPos = GetAlignmentPatternPositions(ver, size);
        int numAlign = alignPos.Length;
        for (int i = 0; i < numAlign; i++)
        {
            for (int j = 0; j < numAlign; j++)
            {
                if (!((i == 0 && j == 0) || (i == 0 && j == numAlign - 1) || (i == numAlign - 1 && j == 0)))
                {
                    DrawAlignmentPattern(modules, isFunction, alignPos[i], alignPos[j]);
                }
            }
        }

        // Placeholder format bits (akan diisi ulang setelah pemilihan mask)
        DrawFormatBits(modules, isFunction, 0, size);

        // Version bits (versi >= 7)
        if (ver >= 7)
        {
            DrawVersionBits(modules, isFunction, ver, size);
        }
    }

    private static void DrawFinderPattern(bool[,] modules, bool[,] isFunction, int cx, int cy, int size)
    {
        for (int dy = -4; dy <= 4; dy++)
        {
            for (int dx = -4; dx <= 4; dx++)
            {
                int dist = Math.Max(Math.Abs(dx), Math.Abs(dy));
                int xx = cx + dx;
                int yy = cy + dy;
                if (xx >= 0 && xx < size && yy >= 0 && yy < size)
                {
                    SetFunctionModule(modules, isFunction, xx, yy, dist != 2 && dist != 4);
                }
            }
        }
    }

    private static void DrawAlignmentPattern(bool[,] modules, bool[,] isFunction, int cx, int cy)
    {
        for (int dy = -2; dy <= 2; dy++)
        {
            for (int dx = -2; dx <= 2; dx++)
            {
                int dist = Math.Max(Math.Abs(dx), Math.Abs(dy));
                SetFunctionModule(modules, isFunction, cx + dx, cy + dy, dist != 1);
            }
        }
    }

    private static int[] GetAlignmentPatternPositions(int ver, int size)
    {
        if (ver == 1) return Array.Empty<int>();
        int numAlign = ver / 7 + 2;
        int step = (ver == 32) ? 26 : (ver * 4 + numAlign * 2 + 1) / (numAlign * 2 - 2) * 2;
        int[] result = new int[numAlign];
        result[0] = 6;
        for (int i = numAlign - 1, pos = size - 7; i >= 1; i--, pos -= step)
        {
            result[i] = pos;
        }
        return result;
    }

    private static void DrawFormatBits(bool[,] modules, bool[,] isFunction, int mask, int size)
    {
        int data = (EccFormatBitsM << 3) | mask;
        int rem = data;
        for (int i = 0; i < 10; i++)
        {
            rem = (rem << 1) ^ ((rem >> 9) * 0x537);
        }
        int bits = ((data << 10) | rem) ^ 0x5412;

        // Salinan pertama (sekitar finder kiri-atas)
        for (int i = 0; i <= 5; i++) SetFunctionModule(modules, isFunction, 8, i, GetBit(bits, i));
        SetFunctionModule(modules, isFunction, 8, 7, GetBit(bits, 6));
        SetFunctionModule(modules, isFunction, 8, 8, GetBit(bits, 7));
        SetFunctionModule(modules, isFunction, 7, 8, GetBit(bits, 8));
        for (int i = 9; i < 15; i++) SetFunctionModule(modules, isFunction, 14 - i, 8, GetBit(bits, i));

        // Salinan kedua (kanan-atas & kiri-bawah)
        for (int i = 0; i < 8; i++) SetFunctionModule(modules, isFunction, size - 1 - i, 8, GetBit(bits, i));
        for (int i = 8; i < 15; i++) SetFunctionModule(modules, isFunction, 8, size - 15 + i, GetBit(bits, i));
        SetFunctionModule(modules, isFunction, 8, size - 8, true); // Dark module wajib
    }

    private static void DrawVersionBits(bool[,] modules, bool[,] isFunction, int ver, int size)
    {
        int rem = ver;
        for (int i = 0; i < 12; i++)
        {
            rem = (rem << 1) ^ ((rem >> 11) * 0x1F25);
        }
        int bits = (ver << 12) | rem;

        for (int i = 0; i < 18; i++)
        {
            bool bit = GetBit(bits, i);
            int a = size - 11 + i % 3;
            int b = i / 3;
            SetFunctionModule(modules, isFunction, a, b, bit);
            SetFunctionModule(modules, isFunction, b, a, bit);
        }
    }

    private static void DrawCodewords(bool[,] modules, bool[,] isFunction, byte[] data, int size)
    {
        int i = 0;
        for (int right = size - 1; right >= 1; right -= 2)
        {
            if (right == 6) right = 5;
            for (int vert = 0; vert < size; vert++)
            {
                for (int j = 0; j < 2; j++)
                {
                    int x = right - j;
                    bool upward = ((right + 1) & 2) == 0;
                    int y = upward ? size - 1 - vert : vert;
                    if (!isFunction[y, x] && i < data.Length * 8)
                    {
                        modules[y, x] = GetBit(data[i >> 3], 7 - (i & 7));
                        i++;
                    }
                }
            }
        }
    }

    private static void ApplyMask(bool[,] modules, bool[,] isFunction, int mask, int size)
    {
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                if (isFunction[y, x]) continue;
                bool invert = mask switch
                {
                    0 => (x + y) % 2 == 0,
                    1 => y % 2 == 0,
                    2 => x % 3 == 0,
                    3 => (x + y) % 3 == 0,
                    4 => (x / 3 + y / 2) % 2 == 0,
                    5 => (x * y) % 2 + (x * y) % 3 == 0,
                    6 => ((x * y) % 2 + (x * y) % 3) % 2 == 0,
                    7 => ((x + y) % 2 + (x * y) % 3) % 2 == 0,
                    _ => false
                };
                if (invert)
                {
                    modules[y, x] = !modules[y, x];
                }
            }
        }
    }

    private static long GetPenaltyScore(bool[,] modules, int size)
    {
        long penalty = 0;

        // Rule 1: 5+ modul berurutan berwarna sama per baris & kolom
        for (int y = 0; y < size; y++)
        {
            bool runColor = modules[y, 0];
            int runLen = 1;
            for (int x = 1; x < size; x++)
            {
                if (modules[y, x] == runColor)
                {
                    runLen++;
                    if (runLen == 5) penalty += 3;
                    else if (runLen > 5) penalty += 1;
                }
                else
                {
                    runColor = modules[y, x];
                    runLen = 1;
                }
            }
        }

        for (int x = 0; x < size; x++)
        {
            bool runColor = modules[0, x];
            int runLen = 1;
            for (int y = 1; y < size; y++)
            {
                if (modules[y, x] == runColor)
                {
                    runLen++;
                    if (runLen == 5) penalty += 3;
                    else if (runLen > 5) penalty += 1;
                }
                else
                {
                    runColor = modules[y, x];
                    runLen = 1;
                }
            }
        }

        // Rule 2: Blok 2x2 berwarna sama
        for (int y = 0; y < size - 1; y++)
        {
            for (int x = 0; x < size - 1; x++)
            {
                bool c = modules[y, x];
                if (c == modules[y, x + 1] && c == modules[y + 1, x] && c == modules[y + 1, x + 1])
                {
                    penalty += 3;
                }
            }
        }

        // Rule 3: Pola mirip finder 1:1:3:1:1 dengan 4 putih di kiri/kanan
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x <= size - 11; x++)
            {
                if (MatchesFinderLikeRow(modules, y, x)) penalty += 40;
            }
        }
        for (int x = 0; x < size; x++)
        {
            for (int y = 0; y <= size - 11; y++)
            {
                if (MatchesFinderLikeCol(modules, x, y)) penalty += 40;
            }
        }

        // Rule 4: Keseimbangan modul gelap vs terang
        int dark = 0;
        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
                if (modules[y, x]) dark++;

        int total = size * size;
        int k = (Math.Abs(dark * 20 - total * 10) + total - 1) / total - 1;
        if (k > 0) penalty += k * 10;

        return penalty;
    }

    private static bool MatchesFinderLikeRow(bool[,] m, int y, int x)
    {
        bool p1 = m[y, x] && !m[y, x + 1] && m[y, x + 2] && m[y, x + 3] && m[y, x + 4] && !m[y, x + 5] && m[y, x + 6]
                  && !m[y, x + 7] && !m[y, x + 8] && !m[y, x + 9] && !m[y, x + 10];
        bool p2 = !m[y, x] && !m[y, x + 1] && !m[y, x + 2] && !m[y, x + 3]
                  && m[y, x + 4] && !m[y, x + 5] && m[y, x + 6] && m[y, x + 7] && m[y, x + 8] && !m[y, x + 9] && m[y, x + 10];
        return p1 || p2;
    }

    private static bool MatchesFinderLikeCol(bool[,] m, int x, int y)
    {
        bool p1 = m[y, x] && !m[y + 1, x] && m[y + 2, x] && m[y + 3, x] && m[y + 4, x] && !m[y + 5, x] && m[y + 6, x]
                  && !m[y + 7, x] && !m[y + 8, x] && !m[y + 9, x] && !m[y + 10, x];
        bool p2 = !m[y, x] && !m[y + 1, x] && !m[y + 2, x] && !m[y + 3, x]
                  && m[y + 4, x] && !m[y + 5, x] && m[y + 6, x] && m[y + 7, x] && m[y + 8, x] && !m[y + 9, x] && m[y + 10, x];
        return p1 || p2;
    }

    private static bool GetBit(int val, int bitIndex) => ((val >> bitIndex) & 1) != 0;
}
