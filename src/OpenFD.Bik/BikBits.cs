using System.Buffers.Binary;

namespace OpenFD.Bik;

/// <summary>
/// Lecture bit à bit d'un paquet Bink, poids faible d'abord (le premier bit lu est le bit 0 du premier octet). Au-delà de
/// la fin, des zéros ; la position ne dépasse jamais la fin de plus de 8 bits (comme le lecteur « sûr » de FFmpeg).
/// </summary>
internal sealed class BikBits
{
    private byte[] _data = new byte[64];
    private int _bits;
    private int _pos;

    /// <summary>Paquet à lire (<paramref name="length"/> octets depuis <paramref name="offset"/>).</summary>
    public void Reset(byte[] src, int offset, int length)
    {
        if (_data.Length < length + 16)
            _data = new byte[length + 64];
        Array.Copy(src, offset, _data, 0, length);
        Array.Clear(_data, length, _data.Length - length);
        _bits = length * 8;
        _pos = 0;
    }

    /// <summary>Position en bits.</summary>
    public int Position => _pos;

    /// <summary>Bits restants (négatif : au-delà de la fin).</summary>
    public int Left => _bits - _pos;

    /// <summary>Les <paramref name="n"/> bits suivants (0 à 32), sans avancer.</summary>
    public uint Peek(int n)
    {
        if (n == 0)
            return 0;
        int at = _pos >> 3;
        ulong v = BinaryPrimitives.ReadUInt64LittleEndian(_data.AsSpan(at, 8)) >> (_pos & 7);
        return (uint)(v & ((1UL << n) - 1));
    }

    public void Skip(int n) => _pos = Math.Min(_pos + n, _bits + 8);

    /// <summary>Les <paramref name="n"/> bits suivants (0 à 32).</summary>
    public int Read(int n)
    {
        uint v = Peek(n);
        Skip(n);
        return (int)v;
    }

    public uint ReadU32()
    {
        uint v = Peek(32);
        Skip(32);
        return v;
    }

    public bool Bit() => Read(1) != 0;

    /// <summary>Jusqu'au prochain multiple de 32 bits.</summary>
    public void Align32()
    {
        int n = -_pos & 31;
        if (n != 0)
            Skip(n);
    }
}
