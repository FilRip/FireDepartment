namespace OpenFD.Bik;

/// <summary>
/// Décodeur d'images Bink 1 (versions « c » à « k » ; la très ancienne « b » n'est pas prise en charge) : chaque image
/// est faite de blocs 8×8 (ou 16×16 agrandis) : copie de l'image précédente (avec ou sans déplacement et correction),
/// aplat, deux couleurs selon un motif, suites de couleurs, DCT, pixels bruts. Plans Y, U, V (et alpha), à la moitié de
/// la taille pour U et V. Traduction du décodeur de FFmpeg (libavcodec/bink.c, Konstantin Shishkov et Peter Ross).
/// Les plans ont une marge de 16 pixels à droite et en bas : un bloc 16×16 commencé sur la dernière colonne (ou ligne)
/// de blocs d'un plan à nombre impair de blocs déborde de 8 pixels (vidéos de 200 pixels de large de Fire Department 2).
/// </summary>
internal sealed class BikVideo
{
    private const int FlagAlpha = 0x00100000;
    private const int DcStartBits = 11;

    // types de données (« bundles ») d'un plan
    private const int SrcBlockTypes = 0, SrcSubBlockTypes = 1, SrcColors = 2, SrcPattern = 3, SrcXOff = 4, SrcYOff = 5,
        SrcIntraDc = 6, SrcInterDc = 7, SrcRun = 8, SrcCount = 9;

    // types de blocs
    private const int SkipBlock = 0, ScaledBlock = 1, MotionBlock = 2, RunBlock = 3, ResidueBlock = 4, IntraBlock = 5,
        FillBlock = 6, InterBlock = 7, PatternBlock = 8, RawBlock = 9;

    private static readonly int[] RleLens = { 4, 8, 12, 32 };

    private readonly int _version;
    private readonly bool _swapPlanes;
    public int Width { get; }
    public int Height { get; }
    public bool HasAlpha { get; }

    /// <summary>Plans de l'image : [tampon (2, l'actuelle et la précédente)][plan : Y, U, V, A].</summary>
    private readonly byte[][][] _planes = new byte[2][][];
    private readonly int[] _stride = new int[4];
    private int _cur = -1;
    private bool _hasLast;

    private readonly Bundle[] _bundles = new Bundle[SrcCount];
    private readonly Tree[] _colHigh = new Tree[16];
    private int _colLastVal;
    private readonly BikBits _gb = new BikBits();

    // tampons d'un bloc
    private readonly int[] _dct = new int[64];
    private readonly short[] _residue = new short[64];
    private readonly byte[] _ublock = new byte[64];
    private readonly int[] _coefIdx = new int[64];
    private readonly int[] _coefList = new int[128];
    private readonly int[] _modeList = new int[128];
    private readonly int[] _nzCoeff = new int[64];
    private readonly int[] _idctTmp = new int[64];

    private sealed class Tree
    {
        public int VlcNum;
        public readonly byte[] Syms = new byte[16];
    }

    private sealed class Bundle
    {
        public int Len;
        public readonly Tree Tree = new Tree();
        public int[] Data = Array.Empty<int>();
        public int CurDec;
        public int CurPtr;
        public bool DecDone;   // cur_dec = NULL de FFmpeg : plus rien à lire dans ce plan
    }

    public BikVideo(int width, int height, uint fourcc, int flags)
    {
        Width = width;
        Height = height;
        _version = (int)(fourcc >> 24);
        if (_version < 'c')
            throw new NotSupportedException("Bink version « " + (char)_version + " » non prise en charge");
        HasAlpha = (flags & FlagAlpha) != 0;
        _swapPlanes = _version >= 'h';
        int bw = (width + 7) >> 3, bh = (height + 7) >> 3;
        int bwc = (width + 15) >> 4, bhc = (height + 15) >> 4;
        _stride[0] = _stride[3] = bw * 8 + 16;
        _stride[1] = _stride[2] = bwc * 8 + 16;
        int rows = bh * 8 + 16, rowsC = bhc * 8 + 16;
        for (int b = 0; b < 2; b++)
        {
            _planes[b] = new byte[4][];
            _planes[b][0] = new byte[_stride[0] * rows];
            _planes[b][1] = new byte[_stride[1] * rowsC];
            _planes[b][2] = new byte[_stride[2] * rowsC];
            _planes[b][3] = HasAlpha ? new byte[_stride[3] * rows] : Array.Empty<byte>();
        }
        int blocks = bw * bh;
        for (int i = 0; i < SrcCount; i++)
        {
            // valeurs de 16 bits (DC) : moitié moins de place, comme dans FFmpeg (même mémoire en octets)
            int cap = i == SrcIntraDc || i == SrcInterDc ? blocks * 32 : blocks * 64;
            _bundles[i] = new Bundle { Data = new int[cap] };
        }
        for (int i = 0; i < 16; i++)
            _colHigh[i] = new Tree();
    }

    /// <summary>Plan de la dernière image décodée (0 Y, 1 U, 2 V, 3 A) et sa largeur de ligne.</summary>
    public byte[] Plane(int p) => _planes[Math.Max(_cur, 0)][p];

    public int Stride(int p) => _stride[p];

    /// <summary>Début de la vidéo (après un retour au début) : plus d'image précédente.</summary>
    public void Reset()
    {
        _hasLast = false;
    }

    /// <summary>Décode une image ; false : paquet invalide (l'image précédente reste la dernière).</summary>
    public bool Decode(byte[] data, int offset, int length)
    {
        int next = _cur < 0 ? 0 : _cur ^ 1;
        int last = _cur < 0 ? 0 : _cur;
        byte[][] frame = _planes[next];
        byte[][] prev = _hasLast ? _planes[last] : frame;
        _gb.Reset(data, offset, length);
        int bitsCount = length * 8;
        try
        {
            if (HasAlpha)
            {
                if (_version >= 'i')
                    _gb.Skip(32);
                DecodePlane(frame, prev, 3, false);
            }
            if (_version >= 'i')
                _gb.Skip(32);
            for (int plane = 0; plane < 3; plane++)
            {
                int planeIdx = plane == 0 || !_swapPlanes ? plane : plane ^ 3;
                DecodePlane(frame, prev, planeIdx, plane != 0);
                if (_gb.Position >= bitsCount)
                    break;
            }
        }
        catch (InvalidDataException)
        {
            return false;
        }
        catch (IndexOutOfRangeException)
        {
            return false;
        }
        _cur = next;
        _hasLast = true;
        return true;
    }

    private static int Log2(int v) => 31 - System.Numerics.BitOperations.LeadingZeroCount((uint)v);

    private void InitLengths(int width, int bw)
    {
        width = (width + 7) & ~7;
        _bundles[SrcBlockTypes].Len = Log2((width >> 3) + 511) + 1;
        _bundles[SrcSubBlockTypes].Len = Log2((width >> 4) + 511) + 1;
        _bundles[SrcColors].Len = Log2(bw * 64 + 511) + 1;
        _bundles[SrcIntraDc].Len = _bundles[SrcInterDc].Len = _bundles[SrcXOff].Len = _bundles[SrcYOff].Len = Log2((width >> 3) + 511) + 1;
        _bundles[SrcPattern].Len = Log2((bw << 3) + 511) + 1;
        _bundles[SrcRun].Len = Log2(bw * 48 + 511) + 1;
    }

    private static void Merge(BikBits gb, byte[] dst, int d, byte[] src, int s, int size)
    {
        int s2 = s + size, size2 = size;
        do
        {
            if (!gb.Bit())
            {
                dst[d++] = src[s++];
                size--;
            }
            else
            {
                dst[d++] = src[s2++];
                size2--;
            }
        }
        while (size != 0 && size2 != 0);
        while (size-- > 0)
            dst[d++] = src[s++];
        while (size2-- > 0)
            dst[d++] = src[s2++];
    }

    private void ReadTree(Tree tree)
    {
        if (_gb.Left < 4)
            throw new InvalidDataException();
        tree.VlcNum = _gb.Read(4);
        if (tree.VlcNum == 0)
        {
            for (int i = 0; i < 16; i++)
                tree.Syms[i] = (byte)i;
            return;
        }
        if (_gb.Bit())
        {
            Span<bool> used = stackalloc bool[16];
            int len = _gb.Read(3);
            for (int i = 0; i <= len; i++)
            {
                tree.Syms[i] = (byte)_gb.Read(4);
                used[tree.Syms[i]] = true;
            }
            for (int i = 0; i < 16 && len < 15; i++)
                if (!used[i])
                    tree.Syms[++len] = (byte)i;
        }
        else
        {
            byte[] a = new byte[16], b = new byte[16];
            byte[] input = a, output = b;
            int len = _gb.Read(2);
            for (int i = 0; i < 16; i++)
                input[i] = (byte)i;
            for (int i = 0; i <= len; i++)
            {
                int size = 1 << i;
                for (int t = 0; t < 16; t += size << 1)
                    Merge(_gb, output, t, input, t, size);
                (input, output) = (output, input);
            }
            Array.Copy(input, tree.Syms, 16);
        }
    }

    private int Huff(Tree t) => t.Syms[BikHuffman.Decode(_gb, t.VlcNum)];

    private void ReadBundle(int num)
    {
        if (num == SrcColors)
        {
            for (int i = 0; i < 16; i++)
                ReadTree(_colHigh[i]);
            _colLastVal = 0;
        }
        if (num != SrcIntraDc && num != SrcInterDc)
            ReadTree(_bundles[num].Tree);
        Bundle b = _bundles[num];
        b.CurDec = b.CurPtr = 0;
        b.DecDone = false;
    }

    /// <summary>Nombre de valeurs à décoder maintenant (0 : rien, celles déjà lues ne sont pas toutes utilisées).</summary>
    private int CheckReadVal(Bundle b)
    {
        if (b.DecDone || b.CurDec > b.CurPtr)
            return 0;
        int t = _gb.Read(b.Len);
        if (t == 0)
            b.DecDone = true;
        return t;
    }

    private void ReadRuns(Bundle b)
    {
        int t = CheckReadVal(b);
        if (t == 0)
            return;
        int end = b.CurDec + t;
        if (end > b.Data.Length || _gb.Left < 1)
            throw new InvalidDataException();
        if (_gb.Bit())
        {
            int v = _gb.Read(4);
            Array.Fill(b.Data, v, b.CurDec, t);
            b.CurDec += t;
        }
        else
            while (b.CurDec < end)
                b.Data[b.CurDec++] = Huff(b.Tree);
    }

    private void ReadMotionValues(Bundle b)
    {
        int t = CheckReadVal(b);
        if (t == 0)
            return;
        int end = b.CurDec + t;
        if (end > b.Data.Length || _gb.Left < 1)
            throw new InvalidDataException();
        if (_gb.Bit())
        {
            int v = _gb.Read(4);
            if (v != 0 && _gb.Bit())
                v = -v;
            Array.Fill(b.Data, v, b.CurDec, t);
            b.CurDec += t;
        }
        else
            while (b.CurDec < end)
            {
                int v = Huff(b.Tree);
                if (v != 0 && _gb.Bit())
                    v = -v;
                b.Data[b.CurDec++] = v;
            }
    }

    private void ReadBlockTypes(Bundle b)
    {
        int t = CheckReadVal(b);
        if (t == 0)
            return;
        if (_version == 'k')
        {
            t ^= 0xBB;
            if (t == 0)
            {
                b.DecDone = true;
                return;
            }
        }
        int end = b.CurDec + t;
        if (end > b.Data.Length || _gb.Left < 1)
            throw new InvalidDataException();
        if (_gb.Bit())
        {
            int v = _gb.Read(4);
            Array.Fill(b.Data, v, b.CurDec, t);
            b.CurDec += t;
        }
        else
        {
            int last = 0;
            while (b.CurDec < end)
            {
                int v = Huff(b.Tree);
                if (v < 12)
                {
                    last = v;
                    b.Data[b.CurDec++] = v;
                }
                else
                {
                    int run = RleLens[v - 12];
                    if (end - b.CurDec < run)
                        throw new InvalidDataException();
                    Array.Fill(b.Data, last, b.CurDec, run);
                    b.CurDec += run;
                }
            }
        }
    }

    private void ReadPatterns(Bundle b)
    {
        int t = CheckReadVal(b);
        if (t == 0)
            return;
        int end = b.CurDec + t;
        if (end > b.Data.Length)
            throw new InvalidDataException();
        while (b.CurDec < end)
        {
            if (_gb.Left < 2)
                throw new InvalidDataException();
            int v = Huff(b.Tree);
            v |= Huff(b.Tree) << 4;
            b.Data[b.CurDec++] = v;
        }
    }

    private int ColorValue(Bundle b)
    {
        _colLastVal = Huff(_colHigh[_colLastVal]);
        int v = (_colLastVal << 4) | Huff(b.Tree);
        if (_version < 'i')
        {
            int sign = (sbyte)v >> 7;
            v = (((v & 0x7F) ^ sign) - sign + 0x80) & 0xFF;
        }
        return v;
    }

    private void ReadColors(Bundle b)
    {
        int t = CheckReadVal(b);
        if (t == 0)
            return;
        int end = b.CurDec + t;
        if (end > b.Data.Length || _gb.Left < 1)
            throw new InvalidDataException();
        if (_gb.Bit())
        {
            int v = ColorValue(b);
            Array.Fill(b.Data, v, b.CurDec, t);
            b.CurDec += t;
        }
        else
            while (b.CurDec < end)
            {
                if (_gb.Left < 2)
                    throw new InvalidDataException();
                b.Data[b.CurDec++] = ColorValue(b);
            }
    }

    private void ReadDcs(Bundle b, int startBits, bool hasSign)
    {
        int len = CheckReadVal(b);
        if (len == 0)
            return;
        int s = hasSign ? 1 : 0;
        if (_gb.Left < startBits - s)
            throw new InvalidDataException();
        int v = _gb.Read(startBits - s);
        if (v != 0 && hasSign && _gb.Bit())
            v = -v;
        int[] dst = b.Data;
        int d = b.CurDec;
        if (dst.Length - d < 1)
            throw new InvalidDataException();
        dst[d++] = (short)v;
        len--;
        for (int i = 0; i < len; i += 8)
        {
            int len2 = Math.Min(len - i, 8);
            if (dst.Length - d < len2)
                throw new InvalidDataException();
            int bsize = _gb.Read(4);
            if (bsize != 0)
            {
                for (int j = 0; j < len2; j++)
                {
                    int v2 = _gb.Read(bsize);
                    if (v2 != 0 && _gb.Bit())
                        v2 = -v2;
                    v += v2;
                    dst[d++] = (short)v;
                    if (v < -32768 || v > 32767)
                        throw new InvalidDataException();
                }
            }
            else
                for (int j = 0; j < len2; j++)
                    dst[d++] = (short)v;
        }
        b.CurDec = d;
    }

    /// <summary>Valeur suivante d'un type de données (octet, déplacement signé, ou DC sur 16 bits).</summary>
    private int Value(int num)
    {
        Bundle b = _bundles[num];
        return b.Data[b.CurPtr++];
    }

    private int ReadDctCoeffs(int[] block, int q)
    {
        int[] coefList = _coefList, modeList = _modeList;
        int listStart = 64, listEnd = 64;
        int coefCount = 0;
        if (_gb.Left < 4)
            throw new InvalidDataException();
        coefList[listEnd] = 4;
        modeList[listEnd++] = 0;
        coefList[listEnd] = 24;
        modeList[listEnd++] = 0;
        coefList[listEnd] = 44;
        modeList[listEnd++] = 0;
        coefList[listEnd] = 1;
        modeList[listEnd++] = 3;
        coefList[listEnd] = 2;
        modeList[listEnd++] = 3;
        coefList[listEnd] = 3;
        modeList[listEnd++] = 3;
        for (int bits = _gb.Read(4) - 1; bits >= 0; bits--)
        {
            int listPos = listStart;
            while (listPos < listEnd)
            {
                if ((modeList[listPos] | coefList[listPos]) == 0 || !_gb.Bit())
                {
                    listPos++;
                    continue;
                }
                int ccoef = coefList[listPos];
                int mode = modeList[listPos];
                switch (mode)
                {
                    case 0:
                    case 2:
                        if (mode == 0)
                        {
                            coefList[listPos] = ccoef + 4;
                            modeList[listPos] = 1;
                        }
                        else
                        {
                            coefList[listPos] = 0;
                            modeList[listPos++] = 0;
                        }
                        for (int i = 0; i < 4; i++, ccoef++)
                        {
                            if (_gb.Bit())
                            {
                                coefList[--listStart] = ccoef;
                                modeList[listStart] = 3;
                            }
                            else
                            {
                                block[BikTables.Scan[ccoef]] = CoefValue(bits);
                                _coefIdx[coefCount++] = ccoef;
                            }
                        }
                        break;
                    case 1:
                        modeList[listPos] = 2;
                        for (int i = 0; i < 3; i++)
                        {
                            ccoef += 4;
                            coefList[listEnd] = ccoef;
                            modeList[listEnd++] = 2;
                        }
                        break;
                    case 3:
                        block[BikTables.Scan[ccoef]] = CoefValue(bits);
                        _coefIdx[coefCount++] = ccoef;
                        coefList[listPos] = 0;
                        modeList[listPos++] = 0;
                        break;
                }
            }
        }
        int quantIdx = q == -1 ? _gb.Read(4) : q;
        if ((uint)quantIdx > 15)
            throw new InvalidDataException();
        _lastCoefCount = coefCount;
        return quantIdx;
    }

    private int _lastCoefCount;

    private int CoefValue(int bits)
    {
        if (bits == 0)
            return 1 - (_gb.Read(1) << 1);
        int t = _gb.Read(bits) | (1 << bits);
        return _gb.Bit() ? -t : t;
    }

    private void Unquantize(int[] block, int[] quant, int qOff)
    {
        block[0] = unchecked((int)((uint)block[0] * (uint)quant[qOff])) >> 11;
        for (int i = 0; i < _lastCoefCount; i++)
        {
            int idx = _coefIdx[i];
            int at = BikTables.Scan[idx];
            block[at] = unchecked((int)((uint)block[at] * (uint)quant[qOff + idx])) >> 11;
        }
    }

    private void ReadResidue(short[] block, int masksCount)
    {
        int[] coefList = _coefList, modeList = _modeList;
        int listStart = 64, listEnd = 64;
        int nzCount = 0;
        coefList[listEnd] = 4;
        modeList[listEnd++] = 0;
        coefList[listEnd] = 24;
        modeList[listEnd++] = 0;
        coefList[listEnd] = 44;
        modeList[listEnd++] = 0;
        coefList[listEnd] = 0;
        modeList[listEnd++] = 2;
        for (int mask = 1 << _gb.Read(3); mask != 0; mask >>= 1)
        {
            for (int i = 0; i < nzCount; i++)
            {
                if (!_gb.Bit())
                    continue;
                int at = _nzCoeff[i];
                block[at] = (short)(block[at] < 0 ? block[at] - mask : block[at] + mask);
                if (--masksCount < 0)
                    return;
            }
            int listPos = listStart;
            while (listPos < listEnd)
            {
                if ((coefList[listPos] | modeList[listPos]) == 0 || !_gb.Bit())
                {
                    listPos++;
                    continue;
                }
                int ccoef = coefList[listPos];
                int mode = modeList[listPos];
                switch (mode)
                {
                    case 0:
                    case 2:
                        if (mode == 0)
                        {
                            coefList[listPos] = ccoef + 4;
                            modeList[listPos] = 1;
                        }
                        else
                        {
                            coefList[listPos] = 0;
                            modeList[listPos++] = 0;
                        }
                        for (int i = 0; i < 4; i++, ccoef++)
                        {
                            if (_gb.Bit())
                            {
                                coefList[--listStart] = ccoef;
                                modeList[listStart] = 3;
                            }
                            else
                            {
                                int at = BikTables.Scan[ccoef];
                                _nzCoeff[nzCount++] = at;
                                block[at] = (short)(_gb.Bit() ? -mask : mask);
                                if (--masksCount < 0)
                                    return;
                            }
                        }
                        break;
                    case 1:
                        modeList[listPos] = 2;
                        for (int i = 0; i < 3; i++)
                        {
                            ccoef += 4;
                            coefList[listEnd] = ccoef;
                            modeList[listEnd++] = 2;
                        }
                        break;
                    case 3:
                        {
                            int at = BikTables.Scan[ccoef];
                            _nzCoeff[nzCount++] = at;
                            block[at] = (short)(_gb.Bit() ? -mask : mask);
                            coefList[listPos] = 0;
                            modeList[listPos++] = 0;
                            if (--masksCount < 0)
                                return;
                        }
                        break;
                }
            }
        }
    }

    // ------------------------------------------------------------------ DCT inverse entière de Bink (binkdsp.c)

    private const int A1 = 2896, A2 = 2217, A3 = 3784, A4 = -5352;

    private static int Mul(int x, int y) => unchecked(x * y) >> 11;

    /// <summary>Une colonne (pas 8) ou une ligne (pas 1) : 8 valeurs de src (depuis s) vers dst (depuis d).</summary>
    private static void IdctPass(int[] src, int s, int step, Span<int> outv, bool row)
    {
        int s0 = src[s], s1 = src[s + step], s2 = src[s + 2 * step], s3 = src[s + 3 * step];
        int s4 = src[s + 4 * step], s5 = src[s + 5 * step], s6 = src[s + 6 * step], s7 = src[s + 7 * step];
        int a0 = s0 + s4, a1 = s0 - s4, a2 = s2 + s6, a3 = Mul(A1, s2 - s6);
        int a4 = s5 + s3, a5 = s5 - s3, a6 = s1 + s7, a7 = s1 - s7;
        int b0 = a4 + a6, b1 = Mul(A3, a5 + a7), b2 = Mul(A4, a5) - b0 + b1;
        int b3 = Mul(A1, a6 - a4) - b2, b4 = Mul(A2, a7) + b3 - b1;
        outv[0] = a0 + a2 + b0;
        outv[1] = a1 + a3 - a2 + b2;
        outv[2] = a1 - a3 + a2 + b3;
        outv[3] = a0 - a2 - b4;
        outv[4] = a0 - a2 + b4;
        outv[5] = a1 - a3 + a2 - b3;
        outv[6] = a1 + a3 - a2 - b2;
        outv[7] = a0 + a2 - b0;
        if (row)
            for (int i = 0; i < 8; i++)
                outv[i] = (outv[i] + 0x7F) >> 8;
    }

    /// <summary>Colonnes de block vers _idctTmp.</summary>
    private void IdctColumns(int[] block)
    {
        Span<int> o = stackalloc int[8];
        for (int i = 0; i < 8; i++)
        {
            if ((block[i + 8] | block[i + 16] | block[i + 24] | block[i + 32] | block[i + 40] | block[i + 48] | block[i + 56]) == 0)
            {
                for (int k = 0; k < 8; k++)
                    _idctTmp[i + 8 * k] = block[i];
                continue;
            }
            IdctPass(block, i, 8, o, false);
            for (int k = 0; k < 8; k++)
                _idctTmp[i + 8 * k] = o[k];
        }
    }

    /// <summary>DCT inverse posée dans dst (valeurs tronquées à l'octet, comme FFmpeg).</summary>
    private void IdctPut(byte[] dst, int d, int stride, int[] block)
    {
        IdctColumns(block);
        Span<int> o = stackalloc int[8];
        for (int i = 0; i < 8; i++)
        {
            IdctPass(_idctTmp, 8 * i, 1, o, true);
            for (int k = 0; k < 8; k++)
                dst[d + i * stride + k] = (byte)o[k];
        }
    }

    /// <summary>DCT inverse ajoutée à dst.</summary>
    private void IdctAdd(byte[] dst, int d, int stride, int[] block)
    {
        IdctColumns(block);
        Span<int> o = stackalloc int[8];
        for (int i = 0; i < 8; i++)
        {
            IdctPass(_idctTmp, 8 * i, 1, o, true);
            for (int k = 0; k < 8; k++)
                dst[d + i * stride + k] = (byte)(dst[d + i * stride + k] + o[k]);
        }
    }

    // ------------------------------------------------------------------ blocs

    /// <summary>Copie 8×8 (rangée par rangée, 4 octets à la fois : comme FFmpeg si les deux se recouvrent).</summary>
    private static void Copy8(byte[] dst, int d, byte[] src, int s, int stride)
    {
        for (int i = 0; i < 8; i++, d += stride, s += stride)
        {
            for (int k = 0; k < 4; k++)
                dst[d + k] = src[s + k];
            for (int k = 4; k < 8; k++)
                dst[d + k] = src[s + k];
        }
    }

    private void PutPixels(byte[] dst, int d, byte[] prev, int p, int stride, int refStart, int refEnd)
    {
        int xoff = Value(SrcXOff);
        int yoff = Value(SrcYOff);
        int r = p + xoff + yoff * stride;
        if (r < refStart || r > refEnd)
            throw new InvalidDataException();
        Copy8(dst, d, prev, r, stride);
    }

    private static void Fill(byte[] dst, int d, int v, int stride, int size)
    {
        for (int i = 0; i < size; i++, d += stride)
            Array.Fill(dst, (byte)v, d, size);
    }

    private static void ScaleBlock(byte[] src, byte[] dst, int d, int stride)
    {
        for (int j = 0; j < 8; j++, d += 2 * stride)
            for (int i = 0; i < 8; i++)
            {
                byte v = src[j * 8 + i];
                dst[d + 2 * i] = dst[d + 2 * i + 1] = v;
                dst[d + stride + 2 * i] = dst[d + stride + 2 * i + 1] = v;
            }
    }

    private void DecodePlane(byte[][] frame, byte[][] prevFrame, int planeIdx, bool isChroma)
    {
        int stride = _stride[planeIdx];
        int bw = isChroma ? (Width + 15) >> 4 : (Width + 7) >> 3;
        int bh = isChroma ? (Height + 15) >> 4 : (Height + 7) >> 3;
        int width = Width >> (isChroma ? 1 : 0);
        int height = Height >> (isChroma ? 1 : 0);
        byte[] dstPlane = frame[planeIdx];
        byte[] prevPlane = prevFrame[planeIdx];

        if (_version == 'k' && _gb.Bit())
        {
            int fill = _gb.Read(8);
            for (int i = 0; i < height; i++)
                Array.Fill(dstPlane, (byte)fill, i * stride, width);
            AlignPlaneEnd();
            return;
        }

        InitLengths(Math.Max(width, 8), bw);
        for (int i = 0; i < SrcCount; i++)
            ReadBundle(i);

        int refStart = 0;
        int refEnd = (bw - 1 + stride * (bh - 1)) * 8;
        int[] block = _dct;
        short[] residue = _residue;
        byte[] ublock = _ublock;

        for (int by = 0; by < bh; by++)
        {
            ReadBlockTypes(_bundles[SrcBlockTypes]);
            ReadBlockTypes(_bundles[SrcSubBlockTypes]);
            ReadColors(_bundles[SrcColors]);
            ReadPatterns(_bundles[SrcPattern]);
            ReadMotionValues(_bundles[SrcXOff]);
            ReadMotionValues(_bundles[SrcYOff]);
            ReadDcs(_bundles[SrcIntraDc], DcStartBits, false);
            ReadDcs(_bundles[SrcInterDc], DcStartBits, true);
            ReadRuns(_bundles[SrcRun]);

            int dst = 8 * by * stride;
            int prev = dst;
            for (int bx = 0; bx < bw; bx++, dst += 8, prev += 8)
            {
                int blk = Value(SrcBlockTypes);
                // bloc 16×16 sur une ligne ou une colonne impaire : partie d'un bloc déjà décodé
                if (((by & 1) != 0 || (bx & 1) != 0) && blk == ScaledBlock)
                {
                    bx++;
                    dst += 8;
                    prev += 8;
                    continue;
                }
                switch (blk)
                {
                    case SkipBlock:
                        Copy8(dstPlane, dst, prevPlane, prev, stride);
                        break;
                    case ScaledBlock:
                        DecodeScaled(dstPlane, dst, stride, block, ublock);
                        bx++;
                        dst += 8;
                        prev += 8;
                        break;
                    case MotionBlock:
                        PutPixels(dstPlane, dst, prevPlane, prev, stride, refStart, refEnd);
                        break;
                    case RunBlock:
                        {
                            int scan = _gb.Read(4) * 64;
                            int i = 0;
                            do
                            {
                                int run = Value(SrcRun) + 1;
                                i += run;
                                if (i > 64)
                                    throw new InvalidDataException();
                                if (_gb.Bit())
                                {
                                    int v = Value(SrcColors);
                                    for (int j = 0; j < run; j++)
                                        dstPlane[dst + Coord(BikTables.Patterns[scan++], stride)] = (byte)v;
                                }
                                else
                                    for (int j = 0; j < run; j++)
                                        dstPlane[dst + Coord(BikTables.Patterns[scan++], stride)] = (byte)Value(SrcColors);
                            }
                            while (i < 63);
                            if (i == 63)
                                dstPlane[dst + Coord(BikTables.Patterns[scan], stride)] = (byte)Value(SrcColors);
                        }
                        break;
                    case ResidueBlock:
                        PutPixels(dstPlane, dst, prevPlane, prev, stride, refStart, refEnd);
                        Array.Clear(residue);
                        ReadResidue(residue, _gb.Read(7));
                        for (int i = 0; i < 8; i++)
                            for (int k = 0; k < 8; k++)
                                dstPlane[dst + i * stride + k] = (byte)(dstPlane[dst + i * stride + k] + residue[i * 8 + k]);
                        break;
                    case IntraBlock:
                        {
                            Array.Clear(block);
                            block[0] = Value(SrcIntraDc);
                            int q = ReadDctCoeffs(block, -1);
                            Unquantize(block, BikTables.IntraQuant, q * 64);
                            IdctPut(dstPlane, dst, stride, block);
                        }
                        break;
                    case FillBlock:
                        Fill(dstPlane, dst, Value(SrcColors), stride, 8);
                        break;
                    case InterBlock:
                        {
                            PutPixels(dstPlane, dst, prevPlane, prev, stride, refStart, refEnd);
                            Array.Clear(block);
                            block[0] = Value(SrcInterDc);
                            int q = ReadDctCoeffs(block, -1);
                            Unquantize(block, BikTables.InterQuant, q * 64);
                            IdctAdd(dstPlane, dst, stride, block);
                        }
                        break;
                    case PatternBlock:
                        {
                            int c0 = Value(SrcColors), c1 = Value(SrcColors);
                            for (int i = 0; i < 8; i++)
                            {
                                int v = Value(SrcPattern);
                                for (int j = 0; j < 8; j++, v >>= 1)
                                    dstPlane[dst + i * stride + j] = (byte)((v & 1) != 0 ? c1 : c0);
                            }
                        }
                        break;
                    case RawBlock:
                        {
                            Bundle colors = _bundles[SrcColors];
                            for (int i = 0; i < 8; i++)
                                for (int k = 0; k < 8; k++)
                                    dstPlane[dst + i * stride + k] = (byte)colors.Data[colors.CurPtr + i * 8 + k];
                            colors.CurPtr += 64;
                        }
                        break;
                    default:
                        throw new InvalidDataException();
                }
            }
        }
        AlignPlaneEnd();
    }

    private static int Coord(int i, int stride) => (i & 7) + (i >> 3) * stride;

    /// <summary>Le plan suivant commence sur un multiple de 32 bits.</summary>
    private void AlignPlaneEnd() => _gb.Align32();

    /// <summary>Bloc 16×16 : un bloc 8×8 (de l'un des types) agrandi deux fois, ou un aplat.</summary>
    private void DecodeScaled(byte[] dstPlane, int dst, int stride, int[] block, byte[] ublock)
    {
        int blk = Value(SrcSubBlockTypes);
        switch (blk)
        {
            case RunBlock:
                {
                    if (_gb.Left < 4)
                        throw new InvalidDataException();
                    int scan = _gb.Read(4) * 64;
                    int i = 0;
                    do
                    {
                        int run = Value(SrcRun) + 1;
                        i += run;
                        if (i > 64)
                            throw new InvalidDataException();
                        if (_gb.Bit())
                        {
                            int v = Value(SrcColors);
                            for (int j = 0; j < run; j++)
                                ublock[BikTables.Patterns[scan++]] = (byte)v;
                        }
                        else
                            for (int j = 0; j < run; j++)
                                ublock[BikTables.Patterns[scan++]] = (byte)Value(SrcColors);
                    }
                    while (i < 63);
                    if (i == 63)
                        ublock[BikTables.Patterns[scan]] = (byte)Value(SrcColors);
                }
                break;
            case IntraBlock:
                {
                    Array.Clear(block);
                    block[0] = Value(SrcIntraDc);
                    int q = ReadDctCoeffs(block, -1);
                    Unquantize(block, BikTables.IntraQuant, q * 64);
                    IdctPut(ublock, 0, 8, block);
                }
                break;
            case FillBlock:
                Fill(dstPlane, dst, Value(SrcColors), stride, 16);
                return;
            case PatternBlock:
                {
                    int c0 = Value(SrcColors), c1 = Value(SrcColors);
                    for (int j = 0; j < 8; j++)
                    {
                        int v = Value(SrcPattern);
                        for (int i = 0; i < 8; i++, v >>= 1)
                            ublock[i + j * 8] = (byte)((v & 1) != 0 ? c1 : c0);
                    }
                }
                break;
            case RawBlock:
                for (int j = 0; j < 8; j++)
                    for (int i = 0; i < 8; i++)
                        ublock[i + j * 8] = (byte)Value(SrcColors);
                break;
            default:
                throw new InvalidDataException();
        }
        ScaleBlock(ublock, dstPlane, dst, stride);
    }
}
