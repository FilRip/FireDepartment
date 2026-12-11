using System.Runtime.InteropServices;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using SN = System.Numerics;

namespace OpenFD.MG;

/// <summary>Textures du jeu (DDS DXT1/3/5 ou 32 bits, TGA) chargées directement en Texture2D.</summary>
public static class Tex
{
    public static Texture2D White = null!;
    public static Texture2D Soft = null!;      // disque à bord adouci (particules, disques de la carte)

    /// <summary>
    /// La carte graphique lit les textures DXT1/3/5 (S3TC), comme celles des PC. Non sur la plupart des téléphones et
    /// tablettes (Mali, Adreno…) : elles sont alors décompressées au chargement (couleurs 32 bits, mêmes niveaux de
    /// détail que le fichier). Essais : FD3_SANS_DXT=1 fait comme si la carte ne les lisait pas.
    /// </summary>
    public static bool S3tc { get; private set; } = true;

    public static void Init(GraphicsDevice gd)
    {
        try
        {
            if (Environment.GetEnvironmentVariable("FD3_SANS_DXT") == "1")
                throw new NotSupportedException("FD3_SANS_DXT");
            using Texture2D t1 = new Texture2D(gd, 4, 4, false, SurfaceFormat.Dxt1);
            using Texture2D t5 = new Texture2D(gd, 4, 4, false, SurfaceFormat.Dxt5);
        }
        catch (NotSupportedException)
        {
            S3tc = false;
            Console.WriteLine("Carte graphique sans textures DXT (S3TC) : elles sont décompressées au chargement.");
        }
        White = new Texture2D(gd, 1, 1);
        White.SetData(new[] { Color.White });
        const int S = 64;
        Color[] px = new Color[S * S];
        for (int y = 0; y < S; y++)
            for (int x = 0; x < S; x++)
            {
                float dx = (x + 0.5f) / S * 2 - 1, dy = (y + 0.5f) / S * 2 - 1, r = dx * dx + dy * dy;
                float a = r > 1 ? 0 : (1 - r) * (1 - r);
                px[y * S + x] = new Color(1f, 1f, 1f, a);
            }
        Soft = new Texture2D(gd, S, S);
        Soft.SetData(px);
    }

    /// <summary>
    /// Décor de reflet en 6 faces (DDS « cube », DXT1/3/5 : …_cube.dds du jeu), dans l'ordre +X, −X, +Y, −Y, +Z, −Z.
    /// null si le fichier n'est pas un cube compressé lisible.
    /// </summary>
    public static TextureCube? DdsCube(GraphicsDevice gd, byte[] d)
    {
        if (d.Length < 128 || d[0] != 'D' || d[1] != 'D' || d[2] != 'S' || (BitConverter.ToUInt32(d, 112) & 0x200) == 0)
            return null;
        int size = BitConverter.ToInt32(d, 16), mips = Math.Max(1, BitConverter.ToInt32(d, 28));
        (SurfaceFormat fmt, int block) = BitConverter.ToUInt32(d, 84) switch
        {
            0x31545844 => (SurfaceFormat.Dxt1, 8),
            0x33545844 => (SurfaceFormat.Dxt3, 16),
            0x35545844 => (SurfaceFormat.Dxt5, 16),
            _ => (SurfaceFormat.Color, 0),
        };
        if (block == 0 || size <= 0)
            return null;
        int full = 1 + (int)MathF.Floor(MathF.Log2(size));
        int LevelBytes(int l) => Math.Max(1, ((size >> l) + 3) / 4) * Math.Max(1, ((size >> l) + 3) / 4) * block;
        int faceBytes = Enumerable.Range(0, mips).Sum(LevelBytes);
        if (128 + 6 * faceBytes > d.Length)
            return null;
        // toute la chaîne de niveaux dans le fichier : on la garde ; sinon le premier niveau seul
        bool chain = mips >= full;
        int kind = block == 8 ? 1 : fmt == SurfaceFormat.Dxt3 ? 3 : 5;
        TextureCube t = new TextureCube(gd, size, chain, S3tc ? fmt : SurfaceFormat.Color);
        for (int f = 0; f < 6; f++)
        {
            int off = 128 + f * faceBytes;
            for (int l = 0; l < (chain ? full : 1); l++)
            {
                if (S3tc)
                    t.SetData((CubeMapFace)f, l, null, d, off, LevelBytes(l));
                else
                {
                    // sans DXT : le niveau décompressé
                    int ls = Math.Max(1, size >> l);
                    byte[] rgba = new byte[ls * ls * 4];
                    DecodeLevel(d, off, kind, ls, ls, rgba);
                    t.SetData((CubeMapFace)f, l, null, rgba, 0, rgba.Length);
                }
                off += LevelBytes(l);
            }
        }
        return t;
    }

    public static Texture2D? Dds(GraphicsDevice gd, byte[] d)
    {
        if (d.Length < 128 || d[0] != 'D' || d[1] != 'D' || d[2] != 'S')
            return null;
        int h = BitConverter.ToInt32(d, 12), w = BitConverter.ToInt32(d, 16), mips = Math.Max(1, BitConverter.ToInt32(d, 28));
        uint pfFlags = BitConverter.ToUInt32(d, 80), fourcc = BitConverter.ToUInt32(d, 84);
        int bits = BitConverter.ToInt32(d, 88), off = 128;
        if ((pfFlags & 4) != 0)
        {
            SurfaceFormat fmt;
            int block;
            switch (fourcc)
            {
                // textures lues telles quelles (luminosité proche du jeu d'origine) ; FD3_SRGB=1 : lues en sRGB, plus sombres
                case 0x31545844:
                    fmt = Srgb ? SurfaceFormat.Dxt1SRgb : SurfaceFormat.Dxt1;
                    block = 8;
                    break;
                case 0x33545844:
                    fmt = Srgb ? SurfaceFormat.Dxt3SRgb : SurfaceFormat.Dxt3;
                    block = 16;
                    break;
                case 0x35545844:
                    fmt = Srgb ? SurfaceFormat.Dxt5SRgb : SurfaceFormat.Dxt5;
                    block = 16;
                    break;
                default: return null;
            }
            // niveaux présents dans le fichier (le plus petit niveau compressé fait 4 × 4)
            List<(int off, int size)> levels = new List<(int off, int size)>();
            int lw = w, lh = h;
            for (int i = 0; i < mips; i++)
            {
                int size = ((Math.Max(1, lw) + 3) / 4) * ((Math.Max(1, lh) + 3) / 4) * block;
                if (off + size > d.Length)
                    break;
                levels.Add((off, size));
                off += size;
                if (lw == 1 && lh == 1)
                    break;
                lw = Math.Max(1, lw / 2);
                lh = Math.Max(1, lh / 2);
            }
            // DXT1 avec pixels transparents (détourage). DirectX : le DXT1 (BC1) a déjà ces pixels transparents, et
            // MonoGame 3.8.1 n'y connaît pas Dxt1a (texture créée en 32 bits puis remplie en DXT : plantage)
            if (block == 8 && Dxt1HasAlpha(d, levels[0].off, levels[0].size))
            {
                if (!Srgb)
#if DIRECTX
                    fmt = SurfaceFormat.Dxt1;
#else
                    fmt = SurfaceFormat.Dxt1a;
#endif
                else
                    return FromColors(gd, w, h, DecodeDxt1(d, levels[0].off, w, h), true, SurfaceFormat.ColorSRgb);   // le DXT1 sRGB n'a pas d'alpha
            }
            int full = 1;
            for (int x = Math.Max(w, h); x > 1; x /= 2)
                full++;
            bool mip = levels.Count == full;
            if (!S3tc)
                return DecodedDxt(gd, d, levels, block == 8 ? 1 : fourcc == 0x33545844 ? 3 : 5, w, h, mip);
            Texture2D t = new Texture2D(gd, w, h, mip, fmt);
            for (int i = 0; i < (mip ? levels.Count : 1); i++)
                t.SetData(i, null, d, levels[i].off, levels[i].size);
            return t;
        }
        int bpp = bits / 8;
        Color[] px = new Color[w * h];
        for (int i = 0; i < w * h && off + i * bpp + bpp <= d.Length; i++)
        {
            int s = off + i * bpp;
            px[i] = new Color(d[s + 2], d[s + 1], d[s], bpp == 4 && (pfFlags & 1) != 0 ? d[s + 3] : (byte)255);
        }
        return FromColors(gd, w, h, px, true, Srgb ? SurfaceFormat.ColorSRgb : SurfaceFormat.Color);
    }

    public static readonly bool Srgb = Environment.GetEnvironmentVariable("FD3_SRGB") == "1";

    private static bool Dxt1HasAlpha(byte[] d, int off, int size)
    {
        for (int b = off; b + 8 <= off + size; b += 8)
        {
            ushort c0 = BitConverter.ToUInt16(d, b), c1 = BitConverter.ToUInt16(d, b + 2);
            if (c0 > c1)
                continue;
            uint bits = BitConverter.ToUInt32(d, b + 4);
            for (int i = 0; i < 16; i++)
                if (((bits >> (2 * i)) & 3) == 3)
                    return true;
        }
        return false;
    }

    private static Color DxtColor(ushort c) => new((c >> 11 & 31) * 255 / 31, (c >> 5 & 63) * 255 / 63, (c & 31) * 255 / 31);

    private static Color[] DecodeDxt1(byte[] d, int off, int w, int h)
    {
        Color[] px = new Color[w * h];
        int bw = (w + 3) / 4, bh = (h + 3) / 4;
        Color[] pal = new Color[4];
        for (int by = 0; by < bh; by++)
            for (int bx = 0; bx < bw; bx++)
            {
                int b = off + (by * bw + bx) * 8;
                ushort c0 = BitConverter.ToUInt16(d, b), c1 = BitConverter.ToUInt16(d, b + 2);
                pal[0] = DxtColor(c0);
                pal[1] = DxtColor(c1);
                if (c0 > c1)
                {
                    pal[2] = Color.Lerp(pal[0], pal[1], 1 / 3f);
                    pal[3] = Color.Lerp(pal[0], pal[1], 2 / 3f);
                }
                else
                {
                    pal[2] = Color.Lerp(pal[0], pal[1], 0.5f);
                    pal[3] = Color.Transparent;
                }
                uint bits = BitConverter.ToUInt32(d, b + 4);
                for (int i = 0; i < 16; i++)
                {
                    int x = bx * 4 + i % 4, y = by * 4 + i / 4;
                    if (x < w && y < h)
                        px[y * w + x] = pal[(bits >> (2 * i)) & 3];
                }
            }
        return px;
    }

    public static Texture2D FromColors(GraphicsDevice gd, int w, int h, Color[] px, bool mip = true, SurfaceFormat format = SurfaceFormat.Color)
    {
        Texture2D t = new Texture2D(gd, w, h, mip, format);
        t.SetData(px);
        if (mip)
        {
            // niveaux réduits calculés ici (moyenne 2 × 2)
            Color[] cur = px;
            int cw = w, ch = h, level = 1;
            while (cw > 1 || ch > 1)
            {
                int nw = Math.Max(1, cw / 2), nh = Math.Max(1, ch / 2);
                Color[] next = new Color[nw * nh];
                for (int y = 0; y < nh; y++)
                    for (int x = 0; x < nw; x++)
                    {
                        int r = 0, g = 0, b = 0, a = 0, n = 0;
                        for (int dy = 0; dy < 2; dy++)
                            for (int dx = 0; dx < 2; dx++)
                            {
                                int sx = Math.Min(cw - 1, x * 2 + dx), sy = Math.Min(ch - 1, y * 2 + dy);
                                Color c = cur[sy * cw + sx];
                                r += c.R;
                                g += c.G;
                                b += c.B;
                                a += c.A;
                                n++;
                            }
                        next[y * nw + x] = new Color(r / n, g / n, b / n, a / n);
                    }
                t.SetData(level++, null, next, 0, next.Length);
                cur = next;
                cw = nw;
                ch = nh;
            }
        }
        return t;
    }

    public static Texture2D? FromRgba(GraphicsDevice gd, int w, int h, byte[] rgba, bool mip = true, bool srgb = true)
    {
        Color[] px = new Color[w * h];
        for (int i = 0; i < px.Length; i++)
            px[i] = new Color(rgba[i * 4], rgba[i * 4 + 1], rgba[i * 4 + 2], rgba[i * 4 + 3]);
        return FromColors(gd, w, h, px, mip, srgb && Srgb ? SurfaceFormat.ColorSRgb : SurfaceFormat.Color);
    }

    /// <summary>DDS (DXT1 ou 32 bits) → couleurs du premier niveau, pour les images qu'on analyse (mini-carte).</summary>
    public static (int w, int h, Color[] px)? DecodeColors(byte[] d)
    {
        if (d.Length < 128 || BitConverter.ToUInt32(d, 0) != 0x20534444)
            return null;
        int h = BitConverter.ToInt32(d, 12), w = BitConverter.ToInt32(d, 16);
        if (BitConverter.ToUInt32(d, 84) == 0x31545844)
            return d.Length >= 128 + ((w + 3) / 4) * ((h + 3) / 4) * 8 ? (w, h, DecodeDxt1(d, 128, w, h)) : null;
        if (DecodeDds32(d) is not { } r)
            return null;
        Color[] px = new Color[w * h];
        for (int i = 0; i < px.Length; i++)
            px[i] = new Color(r.rgba[i * 4], r.rgba[i * 4 + 1], r.rgba[i * 4 + 2], (byte)255);
        return (w, h, px);
    }

    /// <summary>
    /// DDS → RGBA du premier niveau : DXT1, DXT3, DXT5, non compressé 24 ou 32 bits (null : autre format). Sert aux
    /// images qu'on lit pixel par pixel (curseurs, export de l'éditeur).
    /// </summary>
    public static (int w, int h, byte[] rgba)? DecodeDdsRgba(byte[] d)
    {
        if (d.Length < 128 || BitConverter.ToUInt32(d, 0) != 0x20534444)
            return null;
        int h = BitConverter.ToInt32(d, 12), w = BitConverter.ToInt32(d, 16);
        uint four = BitConverter.ToUInt32(d, 84);
        if (w <= 0 || h <= 0 || w > 16384 || h > 16384)
            return null;
        if (four == 0x31545844 || four == 0x33545844 || four == 0x35545844)
        {
            int kind = four == 0x31545844 ? 1 : four == 0x33545844 ? 3 : 5;
            int block = kind == 1 ? 8 : 16;
            int bw = (w + 3) / 4, bh = (h + 3) / 4;
            if (d.Length < 128 + bw * bh * block)
                return null;
            byte[] rgba = new byte[w * h * 4];
            for (int by = 0; by < bh; by++)
                for (int bx = 0; bx < bw; bx++)
                    DxtBlock(d, 128 + (by * bw + bx) * block, kind, rgba, w, h, bx * 4, by * 4);
            return (w, h, rgba);
        }
        if (four != 0)
            return null;
        int bpp = BitConverter.ToInt32(d, 88);
        if (bpp == 32)
            return DecodeDds32(d);
        if (bpp != 24 || d.Length < 128 + w * h * 3)
            return null;
        byte[] o = new byte[w * h * 4];
        for (int i = 0; i < w * h; i++)
        {
            o[i * 4] = d[128 + i * 3 + 2];
            o[i * 4 + 1] = d[128 + i * 3 + 1];
            o[i * 4 + 2] = d[128 + i * 3];
            o[i * 4 + 3] = 255;
        }
        return (w, h, o);
    }

    /// <summary>
    /// Carte graphique sans DXT : texture 32 bits faite des niveaux du fichier décompressés (tous, si le fichier a toute la
    /// chaîne ; sinon le premier).
    /// </summary>
    private static Texture2D DecodedDxt(GraphicsDevice gd, byte[] d, List<(int off, int size)> levels, int kind, int w, int h, bool mip)
    {
        Texture2D t = new Texture2D(gd, w, h, mip, Srgb ? SurfaceFormat.ColorSRgb : SurfaceFormat.Color);
        byte[] rgba = new byte[w * h * 4];
        int lw = w, lh = h;
        for (int i = 0; i < (mip ? levels.Count : 1); i++)
        {
            DecodeLevel(d, levels[i].off, kind, lw, lh, rgba);
            t.SetData(i, null, rgba, 0, lw * lh * 4);
            lw = Math.Max(1, lw / 2);
            lh = Math.Max(1, lh / 2);
        }
        return t;
    }

    /// <summary>
    /// Un niveau DXT1 (kind 1), DXT3 (3) ou DXT5 (5) → RGBA (w × h × 4 octets au début de rgba). Même résultat que DxtBlock,
    /// sans allocation par bloc (les textures entières d'une mission, au chargement).
    /// </summary>
    public static void DecodeLevel(byte[] d, int off, int kind, int w, int h, byte[] rgba)
    {
        int bw = (w + 3) / 4, bh = (h + 3) / 4, block = kind == 1 ? 8 : 16;
        Span<byte> pal = stackalloc byte[16];
        Span<byte> alpha = stackalloc byte[16];
        Span<byte> ap = stackalloc byte[8];
        for (int by = 0; by < bh; by++)
            for (int bx = 0; bx < bw; bx++)
            {
                int o = off + (by * bw + bx) * block;
                if (o + block > d.Length)
                    return;
                int colorOff = kind == 1 ? o : o + 8;
                ushort c0 = (ushort)(d[colorOff] | d[colorOff + 1] << 8), c1 = (ushort)(d[colorOff + 2] | d[colorOff + 3] << 8);
                pal[0] = (byte)((c0 >> 11 & 31) * 255 / 31);
                pal[1] = (byte)((c0 >> 5 & 63) * 255 / 63);
                pal[2] = (byte)((c0 & 31) * 255 / 31);
                pal[3] = 255;
                pal[4] = (byte)((c1 >> 11 & 31) * 255 / 31);
                pal[5] = (byte)((c1 >> 5 & 63) * 255 / 63);
                pal[6] = (byte)((c1 & 31) * 255 / 31);
                pal[7] = 255;
                bool four = kind != 1 || c0 > c1;
                for (int c = 0; c < 3; c++)
                    if (four)
                    {
                        pal[8 + c] = (byte)((2 * pal[c] + pal[4 + c]) / 3);
                        pal[12 + c] = (byte)((pal[c] + 2 * pal[4 + c]) / 3);
                    }
                    else
                    {
                        pal[8 + c] = (byte)((pal[c] + pal[4 + c]) / 2);
                        pal[12 + c] = 0;
                    }
                pal[11] = 255;
                pal[15] = (byte)(four ? 255 : 0);
                uint bits = (uint)(d[colorOff + 4] | d[colorOff + 5] << 8 | d[colorOff + 6] << 16 | d[colorOff + 7] << 24);
                if (kind == 3)
                    for (int i = 0; i < 16; i++)
                        alpha[i] = (byte)((d[o + i / 2] >> (i % 2 * 4) & 15) * 17);
                else if (kind == 5)
                {
                    byte a0 = d[o], a1 = d[o + 1];
                    ap[0] = a0;
                    ap[1] = a1;
                    for (int i = 2; i < 8; i++)
                        ap[i] = a0 > a1 ? (byte)(((8 - i) * a0 + (i - 1) * a1) / 7) : i < 6 ? (byte)(((6 - i) * a0 + (i - 1) * a1) / 5) : i == 6 ? (byte)0 : (byte)255;
                    ulong ab = 0;
                    for (int i = 0; i < 6; i++)
                        ab |= (ulong)d[o + 2 + i] << (8 * i);
                    for (int i = 0; i < 16; i++)
                        alpha[i] = ap[(int)(ab >> (3 * i) & 7)];
                }
                int x0 = bx * 4, y0 = by * 4;
                for (int i = 0; i < 16; i++)
                {
                    int x = x0 + (i & 3), y = y0 + (i >> 2);
                    if (x >= w || y >= h)
                        continue;
                    int idx = (int)(bits >> (2 * i) & 3) * 4, p = (y * w + x) * 4;
                    rgba[p] = pal[idx];
                    rgba[p + 1] = pal[idx + 1];
                    rgba[p + 2] = pal[idx + 2];
                    rgba[p + 3] = kind == 1 ? pal[idx + 3] : alpha[i];
                }
            }
    }

    private static void DxtBlock(byte[] d, int off, int kind, byte[] rgba, int w, int h, int x0, int y0)
    {
        int colorOff = kind == 1 ? off : off + 8;
        ushort c0 = BitConverter.ToUInt16(d, colorOff), c1 = BitConverter.ToUInt16(d, colorOff + 2);
        byte[,] pal = new byte[4, 4];
        Rgb565(c0, pal, 0);
        Rgb565(c1, pal, 1);
        bool four = kind != 1 || c0 > c1;
        for (int c = 0; c < 3; c++)
            if (four)
            {
                pal[2, c] = (byte)((2 * pal[0, c] + pal[1, c]) / 3);
                pal[3, c] = (byte)((pal[0, c] + 2 * pal[1, c]) / 3);
            }
            else
            {
                pal[2, c] = (byte)((pal[0, c] + pal[1, c]) / 2);
                pal[3, c] = 0;
            }
        pal[0, 3] = 255;
        pal[1, 3] = 255;
        pal[2, 3] = 255;
        pal[3, 3] = (byte)(four ? 255 : 0);
        uint bits = BitConverter.ToUInt32(d, colorOff + 4);
        byte[] alpha = new byte[16];
        if (kind == 3)
            for (int i = 0; i < 16; i++)
            {
                int a = d[off + i / 2] >> (i % 2 * 4) & 15;
                alpha[i] = (byte)(a * 17);
            }
        else if (kind == 5)
        {
            byte a0 = d[off], a1 = d[off + 1];
            byte[] ap = new byte[8];
            ap[0] = a0;
            ap[1] = a1;
            for (int i = 2; i < 8; i++)
                ap[i] = a0 > a1 ? (byte)(((8 - i) * a0 + (i - 1) * a1) / 7) : i < 6 ? (byte)(((6 - i) * a0 + (i - 1) * a1) / 5) : i == 6 ? (byte)0 : (byte)255;
            ulong ab = 0;
            for (int i = 0; i < 6; i++)
                ab |= (ulong)d[off + 2 + i] << (8 * i);
            for (int i = 0; i < 16; i++)
                alpha[i] = ap[(int)(ab >> (3 * i) & 7)];
        }
        for (int i = 0; i < 16; i++)
        {
            int x = x0 + i % 4, y = y0 + i / 4;
            if (x >= w || y >= h)
                continue;
            int idx = (int)(bits >> (2 * i) & 3), p = (y * w + x) * 4;
            rgba[p] = pal[idx, 0];
            rgba[p + 1] = pal[idx, 1];
            rgba[p + 2] = pal[idx, 2];
            rgba[p + 3] = kind == 1 ? pal[idx, 3] : alpha[i];
        }
    }

    private static void Rgb565(ushort c, byte[,] pal, int i)
    {
        pal[i, 0] = (byte)((c >> 11 & 31) * 255 / 31);
        pal[i, 1] = (byte)((c >> 5 & 63) * 255 / 63);
        pal[i, 2] = (byte)((c & 31) * 255 / 31);
    }

    /// <summary>DDS 32 bits non compressé (premier niveau) → RGBA, d'après les masques de couleur de l'en-tête.</summary>
    public static (int w, int h, byte[] rgba)? DecodeDds32(byte[] d)
    {
        if (d.Length < 128 || BitConverter.ToUInt32(d, 0) != 0x20534444 || BitConverter.ToUInt32(d, 84) != 0 || BitConverter.ToUInt32(d, 88) != 32)
            return null;
        int h = BitConverter.ToInt32(d, 12), w = BitConverter.ToInt32(d, 16);
        uint[] masks = { BitConverter.ToUInt32(d, 92), BitConverter.ToUInt32(d, 96), BitConverter.ToUInt32(d, 100), BitConverter.ToUInt32(d, 104) };
        int Shift(uint m) => m == 0 ? 0 : System.Numerics.BitOperations.TrailingZeroCount(m);
        if (d.Length < 128 + w * h * 4)
            return null;
        byte[] rgba = new byte[w * h * 4];
        for (int i = 0; i < w * h; i++)
        {
            uint px = BitConverter.ToUInt32(d, 128 + i * 4);
            for (int c = 0; c < 4; c++)
                rgba[i * 4 + c] = masks[c] == 0 ? (byte)255 : (byte)((px & masks[c]) >> Shift(masks[c]));
        }
        return (w, h, rgba);
    }

    /// <summary>TGA non compressé ou RLE, 24 ou 32 bits.</summary>
    public static (int w, int h, byte[] rgba)? DecodeTga(byte[] d)
    {
        int idLen = d[0], type = d[2], w = BitConverter.ToUInt16(d, 12), h = BitConverter.ToUInt16(d, 14), bpp = d[16] / 8;
        bool top = (d[17] & 0x20) != 0;
        if ((type != 2 && type != 10) || (bpp != 3 && bpp != 4))
            return null;
        int p = 18 + idLen;
        byte[] px = new byte[w * h * 4];
        int n = 0;
        void Put(int s)
        {
            px[n * 4] = d[s + 2];
            px[n * 4 + 1] = d[s + 1];
            px[n * 4 + 2] = d[s];
            px[n * 4 + 3] = bpp == 4 ? d[s + 3] : (byte)255;
            n++;
        }
        if (type == 2)
            while (n < w * h && p + bpp <= d.Length)
            {
                Put(p);
                p += bpp;
            }
        else
            while (n < w * h && p < d.Length)
            {
                int c = d[p++];
                if ((c & 0x80) != 0)
                {
                    int s = p;
                    p += bpp;
                    for (int k = 0; k <= (c & 0x7f) && n < w * h; k++)
                        Put(s);
                }
                else
                    for (int k = 0; k <= c && n < w * h; k++)
                    {
                        Put(p);
                        p += bpp;
                    }
            }
        if (!top)
        {
            byte[] flip = new byte[px.Length];
            int row = w * 4;
            for (int y = 0; y < h; y++)
                Buffer.BlockCopy(px, y * row, flip, (h - 1 - y) * row, row);
            px = flip;
        }
        return (w, h, px);
    }
}
