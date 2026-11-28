namespace DroneCam;

// Minimal baseline JPEG encoder (YCbCr 4:2:0, standard Huffman tables, float AAN DCT).
public sealed class JpegEncoder
{
    static readonly byte[] ZigZag = {
        0,1,5,6,14,15,27,28,2,4,7,13,16,26,29,42,3,8,12,17,25,30,41,43,9,11,18,24,31,40,44,53,
        10,19,23,32,39,45,52,54,20,22,33,38,46,51,55,60,21,34,37,47,50,56,59,61,35,36,48,49,57,58,62,63 };
    static readonly int[] YQ = {16,11,10,16,24,40,51,61,12,12,14,19,26,58,60,55,14,13,16,24,40,57,69,56,14,17,22,29,51,87,80,62,
        18,22,37,56,68,109,103,77,24,35,55,64,81,104,113,92,49,64,78,87,103,121,120,101,72,92,95,98,112,100,103,99};
    static readonly int[] UVQ = {17,18,24,47,99,99,99,99,18,21,26,66,99,99,99,99,24,26,56,99,99,99,99,99,47,66,99,99,99,99,99,99,
        99,99,99,99,99,99,99,99,99,99,99,99,99,99,99,99,99,99,99,99,99,99,99,99,99,99,99,99,99,99,99,99};
    static readonly byte[] DcLumNrcodes = {0,0,1,5,1,1,1,1,1,1,0,0,0,0,0,0,0};
    static readonly byte[] DcLumValues = {0,1,2,3,4,5,6,7,8,9,10,11};
    static readonly byte[] AcLumNrcodes = {0,0,2,1,3,3,2,4,3,5,5,4,4,0,0,1,0x7d};
    static readonly byte[] AcLumValues = {
        0x01,0x02,0x03,0x00,0x04,0x11,0x05,0x12,0x21,0x31,0x41,0x06,0x13,0x51,0x61,0x07,0x22,0x71,0x14,0x32,0x81,0x91,0xa1,0x08,
        0x23,0x42,0xb1,0xc1,0x15,0x52,0xd1,0xf0,0x24,0x33,0x62,0x72,0x82,0x09,0x0a,0x16,0x17,0x18,0x19,0x1a,0x25,0x26,0x27,0x28,
        0x29,0x2a,0x34,0x35,0x36,0x37,0x38,0x39,0x3a,0x43,0x44,0x45,0x46,0x47,0x48,0x49,0x4a,0x53,0x54,0x55,0x56,0x57,0x58,0x59,
        0x5a,0x63,0x64,0x65,0x66,0x67,0x68,0x69,0x6a,0x73,0x74,0x75,0x76,0x77,0x78,0x79,0x7a,0x83,0x84,0x85,0x86,0x87,0x88,0x89,
        0x8a,0x92,0x93,0x94,0x95,0x96,0x97,0x98,0x99,0x9a,0xa2,0xa3,0xa4,0xa5,0xa6,0xa7,0xa8,0xa9,0xaa,0xb2,0xb3,0xb4,0xb5,0xb6,
        0xb7,0xb8,0xb9,0xba,0xc2,0xc3,0xc4,0xc5,0xc6,0xc7,0xc8,0xc9,0xca,0xd2,0xd3,0xd4,0xd5,0xd6,0xd7,0xd8,0xd9,0xda,0xe1,0xe2,
        0xe3,0xe4,0xe5,0xe6,0xe7,0xe8,0xe9,0xea,0xf1,0xf2,0xf3,0xf4,0xf5,0xf6,0xf7,0xf8,0xf9,0xfa };
    static readonly byte[] DcChrNrcodes = {0,0,3,1,1,1,1,1,1,1,1,1,0,0,0,0,0};
    static readonly byte[] DcChrValues = {0,1,2,3,4,5,6,7,8,9,10,11};
    static readonly byte[] AcChrNrcodes = {0,0,2,1,2,4,4,3,4,7,5,4,4,0,1,2,0x77};
    static readonly byte[] AcChrValues = {
        0x00,0x01,0x02,0x03,0x11,0x04,0x05,0x21,0x31,0x06,0x12,0x41,0x51,0x07,0x61,0x71,0x13,0x22,0x32,0x81,0x08,0x14,0x42,0x91,
        0xa1,0xb1,0xc1,0x09,0x23,0x33,0x52,0xf0,0x15,0x62,0x72,0xd1,0x0a,0x16,0x24,0x34,0xe1,0x25,0xf1,0x17,0x18,0x19,0x1a,0x26,
        0x27,0x28,0x29,0x2a,0x35,0x36,0x37,0x38,0x39,0x3a,0x43,0x44,0x45,0x46,0x47,0x48,0x49,0x4a,0x53,0x54,0x55,0x56,0x57,0x58,
        0x59,0x5a,0x63,0x64,0x65,0x66,0x67,0x68,0x69,0x6a,0x73,0x74,0x75,0x76,0x77,0x78,0x79,0x7a,0x82,0x83,0x84,0x85,0x86,0x87,
        0x88,0x89,0x8a,0x92,0x93,0x94,0x95,0x96,0x97,0x98,0x99,0x9a,0xa2,0xa3,0xa4,0xa5,0xa6,0xa7,0xa8,0xa9,0xaa,0xb2,0xb3,0xb4,
        0xb5,0xb6,0xb7,0xb8,0xb9,0xba,0xc2,0xc3,0xc4,0xc5,0xc6,0xc7,0xc8,0xc9,0xca,0xd2,0xd3,0xd4,0xd5,0xd6,0xd7,0xd8,0xd9,0xda,
        0xe2,0xe3,0xe4,0xe5,0xe6,0xe7,0xe8,0xe9,0xea,0xf2,0xf3,0xf4,0xf5,0xf6,0xf7,0xf8,0xf9,0xfa };

    static readonly (int code, int len)[] YDC = Huff(DcLumNrcodes, DcLumValues), UVDC = Huff(DcChrNrcodes, DcChrValues),
        YAC = Huff(AcLumNrcodes, AcLumValues), UVAC = Huff(AcChrNrcodes, AcChrValues);

    static (int, int)[] Huff(byte[] nr, byte[] vals)
    {
        var t = new (int, int)[256];
        int code = 0, k = 0;
        for (int len = 1; len <= 16; len++)
        {
            for (int j = 0; j < nr[len]; j++) { t[vals[k++]] = (code, len); code++; }
            code <<= 1;
        }
        return t;
    }

    readonly float[] fdtblY = new float[64], fdtblUV = new float[64];
    readonly byte[] qY = new byte[64], qUV = new byte[64];
    int quality = -1;

    void SetQuality(int q)
    {
        if (q == quality) return;
        quality = q;
        q = Math.Clamp(q, 1, 100);
        int sf = q < 50 ? 5000 / q : 200 - q * 2;
        for (int i = 0; i < 64; i++)
        {
            qY[ZigZag[i]] = (byte)Math.Clamp((YQ[i] * sf + 50) / 100, 1, 255);
            qUV[ZigZag[i]] = (byte)Math.Clamp((UVQ[i] * sf + 50) / 100, 1, 255);
        }
        double[] aasf = { 1.0, 1.387039845, 1.306562965, 1.175875602, 1.0, 0.785694958, 0.541196100, 0.275899379 };
        int k = 0;
        for (int r = 0; r < 8; r++)
            for (int c = 0; c < 8; c++, k++)
            {
                fdtblY[k] = (float)(1.0 / (qY[ZigZag[k]] * aasf[r] * aasf[c] * 8.0));
                fdtblUV[k] = (float)(1.0 / (qUV[ZigZag[k]] * aasf[r] * aasf[c] * 8.0));
            }
    }

    // bit writer
    byte[] buf = new byte[1 << 16];
    int pos, bitBuf, bitCnt;
    void Byte(int b) { if (pos >= buf.Length) Array.Resize(ref buf, buf.Length * 2); buf[pos++] = (byte)b; }
    void Word(int w) { Byte(w >> 8); Byte(w & 0xff); }
    void Bits((int code, int len) bs)
    {
        bitBuf = (bitBuf << bs.len) | (bs.code & ((1 << bs.len) - 1));
        bitCnt += bs.len;
        while (bitCnt >= 8)
        {
            int b = (bitBuf >> (bitCnt - 8)) & 0xff;
            Byte(b); if (b == 0xff) Byte(0);
            bitCnt -= 8;
        }
        bitBuf &= (1 << bitCnt) - 1;
    }

    static (int, int) Cat(int v)
    {
        int a = v < 0 ? -v : v, len = 0;
        while (a > 0) { len++; a >>= 1; }
        return (v < 0 ? v + (1 << len) - 1 : v, len);
    }

    readonly float[] blk = new float[64];
    readonly int[] du = new int[64];

    int ProcessDU(float[] d, float[] fdtbl, int dc, (int, int)[] htdc, (int, int)[] htac)
    {
        // rows
        for (int o = 0; o < 64; o += 8) Dct1(d, o, 1);
        for (int o = 0; o < 8; o++) Dct1(d, o, 8);
        for (int i = 0; i < 64; i++)
        {
            float v = d[i] * fdtbl[i];
            du[ZigZag[i]] = (int)(v > 0 ? v + 0.5f : v - 0.5f);
        }
        int diff = du[0] - dc;
        if (diff == 0) Bits(htdc[0]);
        else { var c = Cat(diff); Bits(htdc[c.Item2]); Bits(c); }
        int end = 63;
        while (end > 0 && du[end] == 0) end--;
        if (end == 0) { Bits(htac[0x00]); return du[0]; }
        for (int i = 1; i <= end;)
        {
            int start = i;
            while (du[i] == 0 && i <= end) i++;
            int run = i - start;
            while (run >= 16) { Bits(htac[0xF0]); run -= 16; }
            var c = Cat(du[i]);
            Bits(htac[(run << 4) + c.Item2]); Bits(c);
            i++;
        }
        if (end != 63) Bits(htac[0x00]);
        return du[0];
    }

    static void Dct1(float[] d, int o, int s)
    {
        float d0 = d[o], d1 = d[o + s], d2 = d[o + 2 * s], d3 = d[o + 3 * s], d4 = d[o + 4 * s], d5 = d[o + 5 * s], d6 = d[o + 6 * s], d7 = d[o + 7 * s];
        float t0 = d0 + d7, t7 = d0 - d7, t1 = d1 + d6, t6 = d1 - d6, t2 = d2 + d5, t5 = d2 - d5, t3 = d3 + d4, t4 = d3 - d4;
        float t10 = t0 + t3, t13 = t0 - t3, t11 = t1 + t2, t12 = t1 - t2;
        d[o] = t10 + t11; d[o + 4 * s] = t10 - t11;
        float z1 = (t12 + t13) * 0.707106781f;
        d[o + 2 * s] = t13 + z1; d[o + 6 * s] = t13 - z1;
        t10 = t4 + t5; t11 = t5 + t6; t12 = t6 + t7;
        float z5 = (t10 - t12) * 0.382683433f, z2 = 0.541196100f * t10 + z5, z4 = 1.306562965f * t12 + z5, z3 = t11 * 0.707106781f;
        float z11 = t7 + z3, z13 = t7 - z3;
        d[o + 5 * s] = z13 + z2; d[o + 3 * s] = z13 - z2; d[o + s] = z11 + z4; d[o + 7 * s] = z11 - z4;
    }

    void Dqt(byte[] q) { for (int i = 0; i < 64; i++) Byte(q[i]); }
    void Dht(byte[] nr, byte[] vals) { for (int i = 1; i <= 16; i++) Byte(nr[i]); foreach (var v in vals) Byte(v); }

    /// rgb: tightly packed RGB24 rows, bottom-up (Unity convention) when flip=true.
    public byte[] Encode(byte[] rgb, int w, int h, int q, bool flip, int bpp = 3)
    {
        SetQuality(q);
        pos = 0; bitBuf = 0; bitCnt = 0;
        Word(0xFFD8);
        Word(0xFFE0); Word(16); Byte('J'); Byte('F'); Byte('I'); Byte('F'); Byte(0); Byte(1); Byte(1); Byte(0); Word(1); Word(1); Byte(0); Byte(0);
        Word(0xFFDB); Word(132); Byte(0); Dqt(qY); Byte(1); Dqt(qUV);
        Word(0xFFC0); Word(17); Byte(8); Word(h); Word(w); Byte(3);
        Byte(1); Byte(0x22); Byte(0); Byte(2); Byte(0x11); Byte(1); Byte(3); Byte(0x11); Byte(1);
        Word(0xFFC4); Word(0x01A2);
        Byte(0); Dht(DcLumNrcodes, DcLumValues); Byte(0x10); Dht(AcLumNrcodes, AcLumValues);
        Byte(1); Dht(DcChrNrcodes, DcChrValues); Byte(0x11); Dht(AcChrNrcodes, AcChrValues);
        Word(0xFFDA); Word(12); Byte(3); Byte(1); Byte(0); Byte(2); Byte(0x11); Byte(3); Byte(0x11); Byte(0); Byte(0x3f); Byte(0);

        int dcY = 0, dcU = 0, dcV = 0;
        var Y = new float[4][]; for (int i = 0; i < 4; i++) Y[i] = new float[64];
        var U = new float[64]; var V = new float[64];
        for (int my = 0; my < h; my += 16)
            for (int mx = 0; mx < w; mx += 16)
            {
                Array.Clear(U); Array.Clear(V);
                for (int yy = 0; yy < 16; yy++)
                {
                    int sy = Math.Min(my + yy, h - 1);
                    int row = (flip ? h - 1 - sy : sy) * w * bpp;
                    for (int xx = 0; xx < 16; xx++)
                    {
                        int sx = Math.Min(mx + xx, w - 1);
                        int p = row + sx * bpp;
                        float r = rgb[p], g = rgb[p + 1], b = rgb[p + 2];
                        int bi = (yy >> 3) * 2 + (xx >> 3);
                        Y[bi][(yy & 7) * 8 + (xx & 7)] = 0.299f * r + 0.587f * g + 0.114f * b - 128f;
                        int ci = (yy >> 1) * 8 + (xx >> 1);
                        U[ci] += (-0.16874f * r - 0.33126f * g + 0.5f * b) * 0.25f;
                        V[ci] += (0.5f * r - 0.41869f * g - 0.08131f * b) * 0.25f;
                    }
                }
                for (int i = 0; i < 4; i++) dcY = ProcessDU(Y[i], fdtblY, dcY, YDC, YAC);
                dcU = ProcessDU(U, fdtblUV, dcU, UVDC, UVAC);
                dcV = ProcessDU(V, fdtblUV, dcV, UVDC, UVAC);
            }
        if (bitCnt > 0) Bits(((1 << (8 - bitCnt)) - 1, 8 - bitCnt));
        Word(0xFFD9);
        var outb = new byte[pos];
        Buffer.BlockCopy(buf, 0, outb, 0, pos);
        return outb;
    }
}
