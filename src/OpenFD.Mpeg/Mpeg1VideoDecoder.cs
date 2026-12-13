namespace OpenFD.Mpeg;

/// <summary>
/// Décodeur d'image MPEG-1 (ISO/IEC 11172-2), écrit d'après la norme : images I, P et B, compensation de mouvement au
/// demi-pixel, quantification inverse et transformée en cosinus inverse 8 × 8. Rend les images dans l'ordre d'affichage.
/// </summary>
public sealed class Mpeg1VideoDecoder
{
    private const int TypeI = 1, TypeP = 2, TypeB = 3;

    private readonly BitReader _br;
    public int Width { get; private set; }
    public int Height { get; private set; }
    public double Fps { get; private set; } = 25;
    private int _mbw, _mbh;
    private readonly byte[] _intraQ = new byte[64], _interQ = new byte[64];

    // images : les deux références (ancienne, récente) et l'image B en cours
    private Mpeg1Picture? _fwd, _bwd, _bPic, _spare;
    private bool _bwdShown = true;

    // image en cours
    private int _type;
    private bool _fullPelF, _fullPelB;
    private int _fCodeF, _fCodeB;
    private Mpeg1Picture _cur = null!;

    // macrobloc en cours
    private int _q;
    private readonly int[] _dc = new int[3];
    private int _pfx, _pfy, _pbx, _pby;     // prédiction des vecteurs (unités du flux)
    private int _mfx, _mfy, _mbx, _mby;     // vecteurs du macrobloc (demi-pixels)
    private int _lastFlags;
    private readonly int[] _block = new int[64];
    private readonly byte[] _predY = new byte[256], _predC = new byte[128], _tmpY = new byte[256], _tmpC = new byte[128];

    public Mpeg1VideoDecoder(byte[] es, int length)
    {
        _br = new BitReader(es, length);
        Array.Copy(Mpeg1Tables.DefaultIntra, _intraQ, 64);
        Array.Fill(_interQ, (byte)16);
        // premier en-tête de séquence : taille et cadence
        for (; ; )
        {
            int code = _br.NextStartCode();
            if (code < 0)
                break;
            if (code == 0xB3)
            {
                SequenceHeader();
                break;
            }
        }
        Rewind();
    }

    /// <summary>Le flux a un en-tête de séquence valable.</summary>
    public bool Valid => Width > 0 && Height > 0;

    /// <summary>Retour au début du flux.</summary>
    public void Rewind()
    {
        _br.Seek(0);
        _fwd = null;
        _bwd = null;
        _bwdShown = true;
    }

    /// <summary>Image suivante dans l'ordre d'affichage, null en fin de flux.</summary>
    public Mpeg1Picture? Next()
    {
        for (; ; )
        {
            int code = _br.NextStartCode();
            if (code == 0xB3)
            {
                SequenceHeader();
                continue;
            }
            if (code == 0x00)
            {
                if (!Valid)
                    continue;
                Mpeg1Picture? shown = DecodePicture();
                if (shown != null)
                    return shown;
                continue;
            }
            if (code < 0 || code == 0xB7)
            {
                // fin : la dernière référence pas encore montrée
                if (_bwd != null && !_bwdShown)
                {
                    _bwdShown = true;
                    return _bwd;
                }
                if (code < 0)
                    return null;
            }
        }
    }

    private void SequenceHeader()
    {
        int w = _br.Read(12), h = _br.Read(12);
        _br.Skip(4);   // proportions
        int rate = _br.Read(4);
        _br.Skip(18 + 1 + 10 + 1);   // débit, marqueur, tampon, contraint
        if (_br.ReadBool())
            for (int i = 0; i < 64; i++)
                _intraQ[Mpeg1Tables.Zigzag[i]] = (byte)_br.Read(8);
        else
            Array.Copy(Mpeg1Tables.DefaultIntra, _intraQ, 64);
        if (_br.ReadBool())
            for (int i = 0; i < 64; i++)
                _interQ[Mpeg1Tables.Zigzag[i]] = (byte)_br.Read(8);
        else
            Array.Fill(_interQ, (byte)16);
        if (w == 0 || h == 0)
            return;
        if (rate >= 1 && rate <= 8)
            Fps = Mpeg1Tables.PictureRate[rate];
        if (w != Width || h != Height)
        {
            Width = w;
            Height = h;
            _mbw = (w + 15) / 16;
            _mbh = (h + 15) / 16;
            _fwd = _bwd = _bPic = _spare = null;
            _bwdShown = true;
        }
    }

    /// <summary>Décode une image ; rend celle à montrer maintenant (ordre d'affichage), ou null.</summary>
    private Mpeg1Picture? DecodePicture()
    {
        _br.Skip(10);   // référence temporelle
        _type = _br.Read(3);
        _br.Skip(16);   // délai du tampon
        if (_type == TypeP || _type == TypeB)
        {
            _fullPelF = _br.ReadBool();
            _fCodeF = _br.Read(3);
        }
        if (_type == TypeB)
        {
            _fullPelB = _br.ReadBool();
            _fCodeB = _br.Read(3);
        }
        while (_br.ReadBool())
            _br.Skip(8);
        if (_type < TypeI || _type > TypeB)
            return null;
        // image B sans ses deux références (début d'un groupe ouvert) : sautée
        if (_type == TypeB && (_fwd == null || _bwd == null))
            return null;
        if (_type == TypeP && _bwd == null)
            return null;
        Mpeg1Picture? shown = null;
        if (_type == TypeB)
            _cur = _bPic ??= new Mpeg1Picture(_mbw, _mbh);
        else
        {
            // nouvelle référence : la plus ancienne est libérée, la récente devient l'ancienne et peut être montrée
            Mpeg1Picture target = _spare ?? new Mpeg1Picture(_mbw, _mbh);
            _spare = _fwd;
            _fwd = _bwd;
            if (_fwd != null && !_bwdShown)
                shown = _fwd;
            _bwd = target;
            _bwdShown = false;
            _cur = target;
        }
        for (; ; )
        {
            int code = _br.NextStartCode();
            if (code >= 0x01 && code <= 0xAF)
            {
                Slice(code);
                continue;
            }
            if (code == 0xB2 || code == 0xB5)
                continue;   // données utilisateur, extension
            if (code >= 0)
                _br.BackToStartCode();
            break;
        }
        if (_type == TypeB)
            return _cur;
        return shown;
    }

    private void Slice(int code)
    {
        int row = code - 1;
        if (row >= _mbh)
            return;
        _q = _br.Read(5);
        while (_br.ReadBool())
            _br.Skip(8);
        ResetDc();
        _pfx = _pfy = _pbx = _pby = 0;
        _lastFlags = 0;
        int addr = row * _mbw - 1;
        bool first = true;
        int count = _mbw * _mbh;
        for (; ; )
        {
            int inc = 0;
            for (; ; )
            {
                int v = Mpeg1Tables.MbAddressIncrement.Read(_br, out bool ok);
                if (!ok)
                    return;
                if (v == Mpeg1Tables.MbaStuffing)
                    continue;
                if (v == Mpeg1Tables.MbaEscape)
                {
                    inc += 33;
                    continue;
                }
                inc += v;
                break;
            }
            if (first)
            {
                addr += inc;
                first = false;
            }
            else
            {
                for (int k = 1; k < inc && addr + 1 < count; k++)
                {
                    addr++;
                    Skipped(addr);
                }
                addr++;
            }
            if (addr < 0 || addr >= count)
                return;
            if (!Macroblock(addr))
                return;
            if (_br.End || _br.Peek(23) == 0)
                return;
        }
    }

    private void ResetDc()
    {
        _dc[0] = _dc[1] = _dc[2] = 128;
    }

    /// <summary>Macrobloc sauté : copie de la référence (P, sans mouvement) ou même prédiction que le précédent (B).</summary>
    private void Skipped(int addr)
    {
        ResetDc();
        int x = addr % _mbw, y = addr / _mbw;
        if (_type == TypeP)
        {
            _pfx = _pfy = 0;
            _mfx = _mfy = 0;
            Predict(x, y, Mpeg1Tables.MbForward);
            Store(x, y);
        }
        else if (_type == TypeB)
        {
            Predict(x, y, _lastFlags);
            Store(x, y);
        }
    }

    private bool Macroblock(int addr)
    {
        int x = addr % _mbw, y = addr / _mbw;
        Vlc table = _type == TypeI ? Mpeg1Tables.MbTypeI : _type == TypeP ? Mpeg1Tables.MbTypeP : Mpeg1Tables.MbTypeB;
        int flags = table.Read(_br, out bool ok);
        if (!ok)
            return false;
        if ((flags & Mpeg1Tables.MbQuant) != 0)
            _q = _br.Read(5);
        if ((flags & Mpeg1Tables.MbForward) != 0)
        {
            _mfx = Vector(_fCodeF, ref _pfx, _fullPelF);
            _mfy = Vector(_fCodeF, ref _pfy, _fullPelF);
        }
        if ((flags & Mpeg1Tables.MbBackward) != 0)
        {
            _mbx = Vector(_fCodeB, ref _pbx, _fullPelB);
            _mby = Vector(_fCodeB, ref _pby, _fullPelB);
        }
        int cbp;
        if ((flags & Mpeg1Tables.MbPattern) != 0)
        {
            cbp = Mpeg1Tables.CodedBlockPattern.Read(_br, out ok);
            if (!ok)
                return false;
        }
        else
            cbp = (flags & Mpeg1Tables.MbIntra) != 0 ? 63 : 0;
        if ((flags & Mpeg1Tables.MbIntra) != 0)
        {
            _pfx = _pfy = _pbx = _pby = 0;
            _lastFlags = 0;
            for (int b = 0; b < 6; b++)
            {
                if (!IntraBlock(b))
                    return false;
                Idct(_block);
                PutBlock(x, y, b, null);
            }
            return true;
        }
        ResetDc();
        if (_type == TypeP && (flags & Mpeg1Tables.MbForward) == 0)
        {
            // P sans vecteur : mouvement nul
            _pfx = _pfy = 0;
            _mfx = _mfy = 0;
        }
        int dir = _type == TypeP ? Mpeg1Tables.MbForward : flags & (Mpeg1Tables.MbForward | Mpeg1Tables.MbBackward);
        _lastFlags = dir;
        Predict(x, y, dir);
        for (int b = 0; b < 6; b++)
        {
            byte[] pred = b < 4 ? _predY : _predC;
            if ((cbp & (32 >> b)) == 0)
            {
                PutPrediction(x, y, b);
                continue;
            }
            if (!InterBlock())
                return false;
            Idct(_block);
            PutBlock(x, y, b, pred);
        }
        return true;
    }

    /// <summary>Lit une composante de vecteur et met à jour sa prédiction ; rend le vecteur en demi-pixels.</summary>
    private int Vector(int fCode, ref int pred, bool fullPel)
    {
        int code = Mpeg1Tables.MotionCode.Read(_br, out bool ok);
        if (!ok)
            code = 0;
        int rSize = Math.Max(0, fCode - 1);
        int f = 1 << rSize;
        int delta;
        if (f == 1 || code == 0)
            delta = code;
        else
        {
            int r = _br.Read(rSize);
            delta = (Math.Abs(code) - 1) * f + r + 1;
            if (code < 0)
                delta = -delta;
        }
        int v = pred + delta;
        if (v > 16 * f - 1)
            v -= 32 * f;
        else if (v < -16 * f)
            v += 32 * f;
        pred = v;
        return fullPel ? v << 1 : v;
    }

    private bool IntraBlock(int b)
    {
        Array.Clear(_block);
        int comp = b < 4 ? 0 : b - 3;
        int size = (comp == 0 ? Mpeg1Tables.DcSizeLuma : Mpeg1Tables.DcSizeChroma).Read(_br, out bool ok);
        if (!ok)
            return false;
        int diff = 0;
        if (size > 0)
        {
            diff = _br.Read(size);
            if ((diff & (1 << (size - 1))) == 0)
                diff -= (1 << size) - 1;
        }
        _dc[comp] += diff;
        _block[0] = _dc[comp] * 8;
        return Coefficients(1, true);
    }

    private bool InterBlock()
    {
        Array.Clear(_block);
        // premier coefficient : « 1s » = course 0, niveau ±1
        if (_br.Peek(1) == 1)
        {
            _br.Skip(1);
            int level = _br.ReadBool() ? -1 : 1;
            _block[0] = Dequant(level, 0, false);
            return Coefficients(1, false);
        }
        return Coefficients(0, false);
    }

    /// <summary>Coefficients suivants d'un bloc, jusqu'à la fin de bloc ; quantification inverse.</summary>
    private bool Coefficients(int i, bool intra)
    {
        for (; ; )
        {
            int v = Mpeg1Tables.Coeff.Read(_br, out bool ok);
            if (!ok)
                return false;
            if (v == Mpeg1Tables.CoeffEnd)
                return true;
            int run, level;
            if (v == Mpeg1Tables.CoeffEscape)
            {
                run = _br.Read(6);
                level = _br.Read(8);
                if (level == 0)
                    level = _br.Read(8);
                else if (level == 128)
                    level = _br.Read(8) - 256;
                else if (level > 128)
                    level -= 256;
            }
            else
            {
                run = v >> 8;
                level = v & 0xFF;
                if (_br.ReadBool())
                    level = -level;
            }
            i += run;
            if (i > 63)
                return false;
            int pos = Mpeg1Tables.Zigzag[i];
            _block[pos] = Dequant(level, pos, intra);
            i++;
        }
    }

    private int Dequant(int level, int pos, bool intra)
    {
        int v;
        if (intra)
            v = level * _q * _intraQ[pos] / 8;
        else
            v = (2 * level + Math.Sign(level)) * _q * _interQ[pos] / 16;
        // rendu impair vers zéro, borné
        if ((v & 1) == 0 && v != 0)
            v -= Math.Sign(v);
        return Math.Clamp(v, -2048, 2047);
    }

    // ---- transformée en cosinus inverse ----

    private static readonly float[] Cos = BuildCos();
    private readonly float[] _tmp = new float[64];

    private static float[] BuildCos()
    {
        float[] c = new float[64];
        for (int u = 0; u < 8; u++)
            for (int x = 0; x < 8; x++)
                c[u * 8 + x] = (float)((u == 0 ? Math.Sqrt(0.5) : 1.0) / 2 * Math.Cos((2 * x + 1) * u * Math.PI / 16));
        return c;
    }

    /// <summary>Transformée inverse 8 × 8 sur place (lignes puis colonnes) ; résultat arrondi.</summary>
    private void Idct(int[] blk)
    {
        bool dcOnly = true;
        for (int i = 1; i < 64 && dcOnly; i++)
            if (blk[i] != 0)
                dcOnly = false;
        if (dcOnly)
        {
            int v = (int)MathF.Round(blk[0] / 8f, MidpointRounding.AwayFromZero);
            Array.Fill(blk, v);
            return;
        }
        // lignes : coefficient horizontal u → colonne x
        for (int r = 0; r < 8; r++)
        {
            int o = r * 8;
            bool zero = true;
            for (int u = 0; u < 8; u++)
                if (blk[o + u] != 0)
                {
                    zero = false;
                    break;
                }
            if (zero)
            {
                for (int x = 0; x < 8; x++)
                    _tmp[o + x] = 0;
                continue;
            }
            for (int x = 0; x < 8; x++)
            {
                float s = 0;
                for (int u = 0; u < 8; u++)
                    s += blk[o + u] * Cos[u * 8 + x];
                _tmp[o + x] = s;
            }
        }
        // colonnes
        for (int x = 0; x < 8; x++)
            for (int y = 0; y < 8; y++)
            {
                float s = 0;
                for (int v = 0; v < 8; v++)
                    s += _tmp[v * 8 + x] * Cos[v * 8 + y];
                blk[y * 8 + x] = (int)MathF.Round(s, MidpointRounding.AwayFromZero);
            }
    }

    // ---- prédiction (compensation de mouvement) ----

    /// <summary>Prédiction du macrobloc (x, y) selon les directions : avant, arrière ou la moyenne des deux.</summary>
    private void Predict(int x, int y, int dir)
    {
        bool f = (dir & Mpeg1Tables.MbForward) != 0 && _fwd != null;
        bool b = (dir & Mpeg1Tables.MbBackward) != 0 && _bwd != null;
        // en P, la référence avant est la plus récente (décalée dans _fwd au début de l'image) ; en B, _fwd est l'ancienne
        // et _bwd la récente
        if (f)
            Motion(_fwd!, x, y, _mfx, _mfy, _predY, _predC);
        if (b)
            Motion(_bwd!, x, y, _mbx, _mby, f ? _tmpY : _predY, f ? _tmpC : _predC);
        if (f && b)
        {
            for (int i = 0; i < 256; i++)
                _predY[i] = (byte)((_predY[i] + _tmpY[i] + 1) >> 1);
            for (int i = 0; i < 128; i++)
                _predC[i] = (byte)((_predC[i] + _tmpC[i] + 1) >> 1);
        }
        if (!f && !b)
        {
            Array.Fill(_predY, (byte)128);
            Array.Fill(_predC, (byte)128);
        }
    }

    private static void Motion(Mpeg1Picture src, int mx, int my, int vx, int vy, byte[] outY, byte[] outC)
    {
        Copy(src.Y, src.Stride, src.Rows, mx * 16, my * 16, vx, vy, 16, outY, 0);
        // couleur : vecteur divisé par deux (vers zéro)
        int cvx = vx / 2, cvy = vy / 2;
        int cs = src.Stride / 2, cr = src.Rows / 2;
        Copy(src.Cb, cs, cr, mx * 8, my * 8, cvx, cvy, 8, outC, 0);
        Copy(src.Cr, cs, cr, mx * 8, my * 8, cvx, cvy, 8, outC, 64);
    }

    /// <summary>Bloc n × n de la référence au vecteur (vx, vy) en demi-pixels, avec moyenne aux demi-positions.</summary>
    private static void Copy(byte[] plane, int stride, int rows, int bx, int by, int vx, int vy, int n, byte[] dst, int dstAt)
    {
        int sx = bx + (vx >> 1), sy = by + (vy >> 1);
        bool hx = (vx & 1) != 0, hy = (vy & 1) != 0;
        bool inside = sx >= 0 && sy >= 0 && sx + n + 1 <= stride && sy + n + 1 <= rows;
        for (int j = 0; j < n; j++)
            for (int i = 0; i < n; i++)
            {
                int a, b, c, d;
                if (inside)
                {
                    int p = (sy + j) * stride + sx + i;
                    a = plane[p];
                    b = hx ? plane[p + 1] : a;
                    c = hy ? plane[p + stride] : a;
                    d = hx && hy ? plane[p + stride + 1] : a;
                }
                else
                {
                    a = At(plane, stride, rows, sx + i, sy + j);
                    b = hx ? At(plane, stride, rows, sx + i + 1, sy + j) : a;
                    c = hy ? At(plane, stride, rows, sx + i, sy + j + 1) : a;
                    d = hx && hy ? At(plane, stride, rows, sx + i + 1, sy + j + 1) : a;
                }
                int v;
                if (hx && hy)
                    v = (a + b + c + d + 2) >> 2;
                else if (hx)
                    v = (a + b + 1) >> 1;
                else if (hy)
                    v = (a + c + 1) >> 1;
                else
                    v = a;
                dst[dstAt + j * n + i] = (byte)v;
            }
    }

    private static int At(byte[] plane, int stride, int rows, int x, int y) => plane[Math.Clamp(y, 0, rows - 1) * stride + Math.Clamp(x, 0, stride - 1)];

    // ---- écriture dans l'image ----

    /// <summary>Bloc b du macrobloc (x, y) : le résultat de la transformée, ajouté à la prédiction s'il y en a une.</summary>
    private void PutBlock(int mx, int my, int b, byte[]? pred)
    {
        Target(mx, my, b, out byte[] plane, out int at, out int stride, out int predAt, out int predStride);
        for (int j = 0; j < 8; j++)
            for (int i = 0; i < 8; i++)
            {
                int v = _block[j * 8 + i];
                if (pred != null)
                    v += pred[predAt + j * predStride + i];
                plane[at + j * stride + i] = (byte)Math.Clamp(v, 0, 255);
            }
    }

    private void PutPrediction(int mx, int my, int b)
    {
        Target(mx, my, b, out byte[] plane, out int at, out int stride, out int predAt, out int predStride);
        byte[] pred = b < 4 ? _predY : _predC;
        for (int j = 0; j < 8; j++)
            Buffer.BlockCopy(pred, predAt + j * predStride, plane, at + j * stride, 8);
    }

    private void Target(int mx, int my, int b, out byte[] plane, out int at, out int stride, out int predAt, out int predStride)
    {
        if (b < 4)
        {
            plane = _cur.Y;
            stride = _cur.Stride;
            int ox = (b & 1) * 8, oy = (b >> 1) * 8;
            at = (my * 16 + oy) * stride + mx * 16 + ox;
            predAt = oy * 16 + ox;
            predStride = 16;
            return;
        }
        plane = b == 4 ? _cur.Cb : _cur.Cr;
        stride = _cur.Stride / 2;
        at = my * 8 * stride + mx * 8;
        predAt = b == 4 ? 0 : 64;
        predStride = 8;
    }

    /// <summary>Copie un macrobloc entier de prédiction (macrobloc sauté).</summary>
    private void Store(int mx, int my)
    {
        for (int b = 0; b < 6; b++)
            PutPrediction(mx, my, b);
    }
}
