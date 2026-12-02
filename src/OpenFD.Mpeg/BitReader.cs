namespace OpenFD.Mpeg;

/// <summary>Lecture bit à bit (poids fort d'abord) d'un flux élémentaire MPEG, avec recherche des codes de départ (00 00 01 xx).</summary>
internal sealed class BitReader
{
    private readonly byte[] _data;
    private readonly int _length;
    private long _bit;

    public BitReader(byte[] data, int length)
    {
        _data = data;
        _length = length;
    }

    /// <summary>Position en bits.</summary>
    public long Position => _bit;

    /// <summary>Fin des données atteinte.</summary>
    public bool End => _bit >= (long)_length * 8;

    /// <summary>Les <paramref name="n"/> bits suivants (32 au plus), sans avancer ; zéros au-delà de la fin.</summary>
    public int Peek(int n)
    {
        int byteAt = (int)(_bit >> 3);
        int shift = (int)(_bit & 7);
        ulong v = 0;
        for (int i = 0; i < 8; i++)
        {
            int at = byteAt + i;
            v = (v << 8) | (at < _length ? _data[at] : (byte)0);
        }
        return (int)((v << shift) >> (64 - n));
    }

    public int Read(int n)
    {
        int v = Peek(n);
        _bit += n;
        return v;
    }

    public bool ReadBool() => Read(1) == 1;

    public void Skip(int n) => _bit += n;

    /// <summary>Va à la position <paramref name="bit"/> (en bits).</summary>
    public void Seek(long bit) => _bit = bit;

    /// <summary>Aligné sur l'octet suivant.</summary>
    public void Align() => _bit = (_bit + 7) & ~7L;

    /// <summary>Un code de départ (00 00 01) commence ici (après alignement sur l'octet).</summary>
    public bool AtStartCode()
    {
        int at = (int)((_bit + 7) >> 3);
        return at + 3 <= _length && _data[at] == 0 && _data[at + 1] == 0 && _data[at + 2] == 1;
    }

    /// <summary>Va au code de départ suivant et le rend (octet après 00 00 01), ou -1 en fin de données.</summary>
    public int NextStartCode()
    {
        int at = (int)((_bit + 7) >> 3);
        for (; at + 3 < _length; at++)
            if (_data[at] == 0 && _data[at + 1] == 0 && _data[at + 2] == 1)
            {
                _bit = (long)(at + 4) * 8;
                return _data[at + 3];
            }
        _bit = (long)_length * 8;
        return -1;
    }

    /// <summary>Recule au début du code de départ qui vient d'être lu (00 00 01 xx).</summary>
    public void BackToStartCode() => _bit -= 32;
}
