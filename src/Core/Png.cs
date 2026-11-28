using System.IO.Compression;

namespace DroneCam;

/// Minimal RGBA PNG encoder (Unity's EncodeToPNG/JPG are stripped in SR2).
public static class Png
{
    static readonly uint[] Crc = MakeCrc();
    static uint[] MakeCrc()
    {
        var t = new uint[256];
        for (uint n = 0; n < 256; n++) { uint c = n; for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1; t[n] = c; }
        return t;
    }

    /// rgba: bottom-up rows (Unity readback order), w*h*4 bytes.
    public static byte[] Encode(byte[] rgba, int w, int h)
    {
        var raw = new byte[(w * 4 + 1) * h];
        for (int y = 0; y < h; y++)
        {
            int src = (h - 1 - y) * w * 4, dst = y * (w * 4 + 1);
            raw[dst] = 0;
            Buffer.BlockCopy(rgba, src, raw, dst + 1, w * 4);
        }
        byte[] z;
        using (var ms = new MemoryStream())
        {
            using (var zs = new ZLibStream(ms, CompressionLevel.Optimal, true)) zs.Write(raw, 0, raw.Length);
            z = ms.ToArray();
        }
        using var o = new MemoryStream();
        o.Write(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 });
        var ihdr = new byte[13];
        Be(ihdr, 0, (uint)w); Be(ihdr, 4, (uint)h); ihdr[8] = 8; ihdr[9] = 6;
        Chunk(o, "IHDR", ihdr); Chunk(o, "IDAT", z); Chunk(o, "IEND", Array.Empty<byte>());
        return o.ToArray();
    }

    static void Be(byte[] b, int o, uint v) { b[o] = (byte)(v >> 24); b[o + 1] = (byte)(v >> 16); b[o + 2] = (byte)(v >> 8); b[o + 3] = (byte)v; }

    static void Chunk(Stream s, string type, byte[] data)
    {
        var len = new byte[4]; Be(len, 0, (uint)data.Length); s.Write(len);
        var td = new byte[4 + data.Length];
        for (int i = 0; i < 4; i++) td[i] = (byte)type[i];
        Buffer.BlockCopy(data, 0, td, 4, data.Length);
        s.Write(td);
        uint c = 0xFFFFFFFF; foreach (var x in td) c = Crc[(c ^ x) & 0xFF] ^ (c >> 8);
        var cb = new byte[4]; Be(cb, 0, c ^ 0xFFFFFFFF); s.Write(cb);
    }
}
