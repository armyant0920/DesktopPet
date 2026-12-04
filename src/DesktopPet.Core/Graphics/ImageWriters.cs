using System.IO.Compression;
using System.Text;

namespace DesktopPet.Core.Graphics;

/// <summary>極簡 PNG 輸出（RGBA 8-bit），不依賴任何繪圖函式庫，跨平台可用。</summary>
public static class PngWriter
{
    public static void Save(PixelCanvas canvas, string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        File.WriteAllBytes(path, Encode(canvas));
    }

    public static byte[] Encode(PixelCanvas c)
    {
        using var ms = new MemoryStream();
        ms.Write(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A });

        var ihdr = new byte[13];
        WriteBE(ihdr, 0, (uint)c.Width);
        WriteBE(ihdr, 4, (uint)c.Height);
        ihdr[8] = 8;  // bit depth
        ihdr[9] = 6;  // RGBA
        WriteChunk(ms, "IHDR", ihdr);

        var raw = new byte[(c.Width * 4 + 1) * c.Height];
        int p = 0;
        for (int y = 0; y < c.Height; y++)
        {
            raw[p++] = 0; // filter: none
            for (int x = 0; x < c.Width; x++)
            {
                uint v = c.Pixels[y * c.Width + x];
                raw[p++] = (byte)Argb.R(v);
                raw[p++] = (byte)Argb.G(v);
                raw[p++] = (byte)Argb.B(v);
                raw[p++] = (byte)Argb.A(v);
            }
        }
        using (var z = new MemoryStream())
        {
            using (var zs = new ZLibStream(z, CompressionLevel.Optimal, leaveOpen: true)) zs.Write(raw);
            WriteChunk(ms, "IDAT", z.ToArray());
        }
        WriteChunk(ms, "IEND", Array.Empty<byte>());
        return ms.ToArray();
    }

    private static void WriteChunk(Stream s, string type, byte[] data)
    {
        var len = new byte[4];
        WriteBE(len, 0, (uint)data.Length);
        s.Write(len);
        var td = new byte[4 + data.Length];
        Encoding.ASCII.GetBytes(type, 0, 4, td, 0);
        Buffer.BlockCopy(data, 0, td, 4, data.Length);
        s.Write(td);
        var crc = new byte[4];
        WriteBE(crc, 0, Crc32(td));
        s.Write(crc);
    }

    private static void WriteBE(byte[] b, int o, uint v)
    {
        b[o] = (byte)(v >> 24); b[o + 1] = (byte)(v >> 16); b[o + 2] = (byte)(v >> 8); b[o + 3] = (byte)v;
    }

    private static uint[]? _crcTable;

    private static uint Crc32(byte[] data)
    {
        _crcTable ??= Enumerable.Range(0, 256).Select(n =>
        {
            uint c = (uint)n;
            for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            return c;
        }).ToArray();
        uint crc = 0xFFFFFFFFu;
        foreach (var b in data) crc = _crcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
        return crc ^ 0xFFFFFFFFu;
    }
}

/// <summary>極簡動畫 GIF 輸出（全域調色盤 + LZW）。alpha &lt; 128 的像素視為透明。</summary>
public static class GifWriter
{
    public static void Save(IReadOnlyList<PixelCanvas> frames, IReadOnlyList<int> delaysCs, string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        File.WriteAllBytes(path, Encode(frames, delaysCs));
    }

    public static byte[] Encode(IReadOnlyList<PixelCanvas> frames, IReadOnlyList<int> delaysCs)
    {
        if (frames.Count == 0) throw new ArgumentException("no frames");
        int w = frames[0].Width, h = frames[0].Height;

        // 建立調色盤（必要時逐步降低色彩精度直到 ≤ 255 色，保留 index 0 為透明）
        int dropBits = 0;
        Dictionary<uint, int> map;
        while (true)
        {
            map = new Dictionary<uint, int>();
            uint mask = MaskFor(dropBits);
            bool overflow = false;
            foreach (var f in frames)
            {
                foreach (var px in f.Pixels)
                {
                    if (Argb.A(px) < 128) continue;
                    uint key = px & mask & 0x00FFFFFF;
                    if (!map.ContainsKey(key))
                    {
                        if (map.Count >= 255) { overflow = true; break; }
                        map[key] = map.Count + 1;
                    }
                }
                if (overflow) break;
            }
            if (!overflow) break;
            dropBits++;
        }
        uint m = MaskFor(dropBits);

        int colors = map.Count + 1;
        int tableBits = 1;
        while ((1 << tableBits) < colors) tableBits++;
        int tableSize = 1 << tableBits;

        using var ms = new MemoryStream();
        ms.Write("GIF89a"u8);
        WriteU16(ms, w);
        WriteU16(ms, h);
        ms.WriteByte((byte)(0x80 | 0x70 | (tableBits - 1)));
        ms.WriteByte(0);
        ms.WriteByte(0);
        var table = new byte[tableSize * 3];
        foreach (var (key, idx) in map)
        {
            table[idx * 3] = (byte)Argb.R(key);
            table[idx * 3 + 1] = (byte)Argb.G(key);
            table[idx * 3 + 2] = (byte)Argb.B(key);
        }
        ms.Write(table);

        // NETSCAPE2.0：無限循環
        ms.Write(new byte[] { 0x21, 0xFF, 0x0B });
        ms.Write("NETSCAPE2.0"u8);
        ms.Write(new byte[] { 0x03, 0x01, 0x00, 0x00, 0x00 });

        int minCode = Math.Max(2, tableBits);
        for (int i = 0; i < frames.Count; i++)
        {
            var f = frames[i];
            int delay = i < delaysCs.Count ? delaysCs[i] : delaysCs[^1];
            ms.Write(new byte[] { 0x21, 0xF9, 0x04, (byte)((2 << 2) | 1) });
            WriteU16(ms, delay);
            ms.WriteByte(0); // 透明色 index
            ms.WriteByte(0);

            ms.WriteByte(0x2C);
            WriteU16(ms, 0); WriteU16(ms, 0); WriteU16(ms, w); WriteU16(ms, h);
            ms.WriteByte(0);

            var idx = new byte[w * h];
            for (int p = 0; p < idx.Length; p++)
            {
                uint px = f.Pixels[p];
                idx[p] = Argb.A(px) < 128 ? (byte)0 : (byte)map[px & m & 0x00FFFFFF];
            }
            ms.WriteByte((byte)minCode);
            var data = Lzw(idx, minCode);
            for (int o = 0; o < data.Length; o += 255)
            {
                int n = Math.Min(255, data.Length - o);
                ms.WriteByte((byte)n);
                ms.Write(data, o, n);
            }
            ms.WriteByte(0);
        }
        ms.WriteByte(0x3B);
        return ms.ToArray();
    }

    private static uint MaskFor(int dropBits)
    {
        uint c = (uint)(0xFF << dropBits) & 0xFF;
        return (c << 16) | (c << 8) | c;
    }

    private static void WriteU16(Stream s, int v) { s.WriteByte((byte)v); s.WriteByte((byte)(v >> 8)); }

    private static byte[] Lzw(byte[] pixels, int minCodeSize)
    {
        var output = new List<byte>(pixels.Length / 2);
        int bitBuf = 0, bitCount = 0;
        void Emit(int code, int size)
        {
            bitBuf |= code << bitCount;
            bitCount += size;
            while (bitCount >= 8) { output.Add((byte)bitBuf); bitBuf >>= 8; bitCount -= 8; }
        }

        int clear = 1 << minCodeSize, eoi = clear + 1;
        int codeSize = minCodeSize + 1, next = eoi + 1;
        int maxCode = (1 << codeSize) - 1;
        var dict = new Dictionary<int, int>();

        void EmitAndGrow(int code)
        {
            Emit(code, codeSize);
            if (next > maxCode && codeSize < 12)
            {
                codeSize++;
                maxCode = codeSize == 12 ? 4096 : (1 << codeSize) - 1;
            }
        }

        Emit(clear, codeSize);
        int prefix = pixels[0];
        for (int i = 1; i < pixels.Length; i++)
        {
            int k = pixels[i];
            int key = (prefix << 8) | k;
            if (dict.TryGetValue(key, out int code)) { prefix = code; continue; }
            EmitAndGrow(prefix);
            if (next < 4096) dict[key] = next++;
            else
            {
                Emit(clear, codeSize);
                dict.Clear();
                codeSize = minCodeSize + 1;
                maxCode = (1 << codeSize) - 1;
                next = eoi + 1;
            }
            prefix = k;
        }
        EmitAndGrow(prefix);
        Emit(eoi, codeSize);
        if (bitCount > 0) output.Add((byte)bitBuf);
        return output.ToArray();
    }
}
