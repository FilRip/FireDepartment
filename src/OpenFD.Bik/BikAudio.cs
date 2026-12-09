namespace OpenFD.Bik;

/// <summary>
/// Décodeur du son Bink (Bink Audio, variante DCT, celle des vidéos de Fire Department 2 et 3) : chaque paquet contient
/// un ou plusieurs blocs ; un bloc donne, pour chaque canal, des coefficients par bandes de fréquence, transformés en
/// échantillons (DCT-III), le début de chaque bloc étant fondu avec la fin du précédent. D'après libavcodec/binkaudio.c
/// de FFmpeg. La variante RDFT (anciennes vidéos) n'est pas prise en charge : la vidéo est alors lue sans le son.
/// </summary>
internal sealed class BikAudio
{
    private const int MaxChannels = 2;
    private static readonly ushort[] CriticalFreqs =
    {
        100, 200, 300, 400, 510, 630, 770, 920, 1080, 1270, 1480, 1720, 2000, 2320, 2700, 3150, 3700, 4400, 5300, 6400,
        7700, 9500, 12000, 15500, 24500,
    };
    private static readonly byte[] RleLengths = { 2, 3, 4, 5, 6, 8, 9, 10, 11, 12, 13, 14, 15, 16, 32, 64 };

    private readonly int _frameLen, _overlapLen;
    private readonly float _root;
    private readonly float[] _quantTable = new float[96];
    private readonly int _numBands;
    private readonly int[] _bands = new int[26];
    private readonly float[][] _previous;
    private readonly float[] _coeffs;
    private readonly float[][] _out;
    private readonly BikDct _dct;
    private bool _first = true;
    private readonly BikBits _gb = new BikBits();

    public int Channels { get; }
    public int SampleRate { get; }

    /// <summary>Échantillons par canal donnés par chaque bloc.</summary>
    public int BlockSamples => _frameLen - _overlapLen;

    public BikAudio(int sampleRate, int channels)
    {
        if (channels < 1 || channels > MaxChannels)
            throw new NotSupportedException("son Bink : " + channels + " canaux");
        SampleRate = sampleRate;
        Channels = channels;
        int frameLenBits = sampleRate < 22050 ? 9 : sampleRate < 44100 ? 10 : 11;
        _frameLen = 1 << frameLenBits;
        _overlapLen = _frameLen / 16;
        int rateHalf = (int)((sampleRate + 1L) / 2);
        _root = (float)(_frameLen / (Math.Sqrt(_frameLen) * 32768.0));
        for (int i = 0; i < 96; i++)
            _quantTable[i] = MathF.Exp(i * 0.15289164787221953823f) * _root;
        for (_numBands = 1; _numBands < 25; _numBands++)
            if (rateHalf <= CriticalFreqs[_numBands - 1])
                break;
        _bands[0] = 2;
        for (int i = 1; i < _numBands; i++)
            _bands[i] = (CriticalFreqs[i - 1] * _frameLen / rateHalf) & ~1;
        _bands[_numBands] = _frameLen;
        _previous = new float[channels][];
        _out = new float[channels][];
        for (int c = 0; c < channels; c++)
        {
            _previous[c] = new float[_overlapLen];
            _out[c] = new float[_frameLen];
        }
        _coeffs = new float[_frameLen + 2];
        _dct = new BikDct(_frameLen);
    }

    /// <summary>Retour au début : pas de fondu avec le dernier bloc entendu.</summary>
    public void Reset() => _first = true;

    /// <summary>
    /// Décode un paquet de son : chaque bloc est ajouté à <paramref name="blocks"/> (16 bits entrelacés, BlockSamples ×
    /// Channels valeurs). false : paquet invalide (les blocs déjà décodés restent).
    /// </summary>
    public bool DecodePacket(byte[] data, int offset, int length, List<short[]> blocks)
    {
        if (length < 4)
            return false;
        _gb.Reset(data, offset, length);
        _gb.Skip(32);   // taille annoncée du son décodé
        while (true)
        {
            if (!DecodeBlock())
                return false;
            blocks.Add(ToShorts());
            _gb.Align32();
            if (_gb.Left <= 0)
                return true;
        }
    }

    private float GetFloat()
    {
        int power = _gb.Read(5);
        float f = MathF.ScaleB(_gb.Read(23), power - 23);
        return _gb.Bit() ? -f : f;
    }

    private bool DecodeBlock()
    {
        Span<float> quant = stackalloc float[25];
        float[] coeffs = _coeffs;
        _gb.Skip(2);   // variante DCT
        for (int ch = 0; ch < Channels; ch++)
        {
            if (_gb.Left < 58)
                return false;
            coeffs[0] = GetFloat() * _root;
            coeffs[1] = GetFloat() * _root;
            if (_gb.Left < _numBands * 8)
                return false;
            for (int i = 0; i < _numBands; i++)
                quant[i] = _quantTable[Math.Min(_gb.Read(8), 95)];
            int k = 0;
            float q = quant[0];
            int at = 2;
            while (at < _frameLen)
            {
                int j;
                if (_gb.Bit())
                    j = at + RleLengths[_gb.Read(4)] * 8;
                else
                    j = at + 8;
                j = Math.Min(j, _frameLen);
                int width = _gb.Read(4);
                if (width == 0)
                {
                    Array.Clear(coeffs, at, j - at);
                    at = j;
                    while (_bands[k] < at)
                        q = quant[k++];
                }
                else
                {
                    while (at < j)
                    {
                        if (_bands[k] == at)
                            q = quant[k++];
                        int coeff = _gb.Read(width);
                        if (coeff != 0)
                            coeffs[at] = _gb.Bit() ? -q * coeff : q * coeff;
                        else
                            coeffs[at] = 0f;
                        at++;
                    }
                }
            }
            coeffs[0] /= 0.5f;
            _dct.Inverse(coeffs, _out[ch]);
        }
        for (int ch = 0; ch < Channels; ch++)
        {
            float[] o = _out[ch];
            int count = _overlapLen * Channels;
            if (!_first)
            {
                int j = ch;
                for (int i = 0; i < _overlapLen; i++, j += Channels)
                    o[i] = (_previous[ch][i] * (count - j) + o[i] * j) / count;
            }
            Array.Copy(o, _frameLen - _overlapLen, _previous[ch], 0, _overlapLen);
        }
        _first = false;
        return true;
    }

    /// <summary>Le bloc en 16 bits entrelacés (arrondi au plus proche, borné), comme la conversion de FFmpeg.</summary>
    private short[] ToShorts()
    {
        int n = BlockSamples;
        short[] s = new short[n * Channels];
        for (int ch = 0; ch < Channels; ch++)
        {
            float[] o = _out[ch];
            for (int i = 0; i < n; i++)
            {
                int v = (int)MathF.Round(o[i] * 32768f, MidpointRounding.ToEven);
                s[i * Channels + ch] = (short)Math.Clamp(v, short.MinValue, short.MaxValue);
            }
        }
        return s;
    }
}
