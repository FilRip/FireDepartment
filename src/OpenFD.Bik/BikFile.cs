using System.Buffers.Binary;

namespace OpenFD.Bik;

/// <summary>
/// Conteneur Bink (.bik) : en-tête (taille, nombre d'images, cadence, pistes de son), index des images, et lecture du
/// paquet de chaque image (le son de chaque piste, puis l'image). D'après libavformat/bink.c de FFmpeg.
/// </summary>
internal sealed class BikFile : IDisposable
{
    public const int AudioStereo = 0x2000;
    public const int AudioUseDct = 0x1000;
    private const int MaxTracks = 256;

    private readonly Stream _s;
    private readonly long[] _pos;
    private readonly int[] _size;

    public uint FourCc { get; }
    public int Frames { get; }
    public int Width { get; }
    public int Height { get; }
    public int FpsNum { get; }
    public int FpsDen { get; }
    public int VideoFlags { get; }
    public int Tracks { get; }
    public int[] TrackRate { get; } = Array.Empty<int>();
    public int[] TrackFlags { get; } = Array.Empty<int>();
    public bool[] Keyframe { get; }

    /// <summary>Le fichier commence par « BIK » (Bink 1).</summary>
    public static bool IsBink(ReadOnlySpan<byte> head) => head.Length >= 4 && head[0] == 'B' && head[1] == 'I' && head[2] == 'K';

    public BikFile(Stream s)
    {
        _s = s;
        Span<byte> h = stackalloc byte[44];
        ReadExactly(h);
        FourCc = BinaryPrimitives.ReadUInt32LittleEndian(h);
        if (!IsBink(h))
            throw new InvalidDataException("pas un fichier Bink 1");
        uint fileSize = BinaryPrimitives.ReadUInt32LittleEndian(h[4..]) + 8;
        Frames = BinaryPrimitives.ReadInt32LittleEndian(h[8..]);
        Width = BinaryPrimitives.ReadInt32LittleEndian(h[20..]);
        Height = BinaryPrimitives.ReadInt32LittleEndian(h[24..]);
        FpsNum = BinaryPrimitives.ReadInt32LittleEndian(h[28..]);
        FpsDen = BinaryPrimitives.ReadInt32LittleEndian(h[32..]);
        VideoFlags = BinaryPrimitives.ReadInt32LittleEndian(h[36..]);
        Tracks = BinaryPrimitives.ReadInt32LittleEndian(h[40..]);
        if (Frames <= 0 || Frames > 1000000 || Width <= 0 || Width > 7680 || Height <= 0 || Height > 4800 || FpsNum <= 0 || FpsDen <= 0
            || Tracks < 0 || Tracks > MaxTracks)
            throw new InvalidDataException("en-tête Bink invalide");
        byte rev = (byte)(FourCc >> 24);
        if (rev == 'k')
            Skip(4);   // champ ajouté dans la version « k »
        if (Tracks > 0)
        {
            Skip(4 * Tracks);   // taille maximale décodée de chaque piste
            TrackRate = new int[Tracks];
            TrackFlags = new int[Tracks];
            Span<byte> t = stackalloc byte[4];
            for (int i = 0; i < Tracks; i++)
            {
                ReadExactly(t);
                TrackRate[i] = BinaryPrimitives.ReadUInt16LittleEndian(t);
                TrackFlags[i] = BinaryPrimitives.ReadUInt16LittleEndian(t[2..]);
            }
            Skip(4 * Tracks);   // numéros des pistes
        }
        // index : début de chaque image (bit 0 : image clé) ; la dernière va jusqu'à la fin du fichier
        _pos = new long[Frames];
        _size = new int[Frames];
        Keyframe = new bool[Frames];
        byte[] idx = new byte[4 * (Frames + 1)];
        ReadExactly(idx.AsSpan(0, 4 * Frames));
        uint next = BinaryPrimitives.ReadUInt32LittleEndian(idx);
        bool nextKey = true;
        for (int i = 0; i < Frames; i++)
        {
            uint pos = next;
            bool key = nextKey;
            if (i == Frames - 1)
            {
                next = fileSize;
                nextKey = false;
            }
            else
            {
                next = BinaryPrimitives.ReadUInt32LittleEndian(idx.AsSpan(4 * (i + 1)));
                nextKey = (next & 1) != 0;
            }
            pos &= ~1u;
            uint end = next & ~1u;
            if (end <= pos)
                throw new InvalidDataException("index des images Bink invalide");
            _pos[i] = pos;
            _size[i] = (int)Math.Min(end - pos, int.MaxValue);
            Keyframe[i] = key;
        }
    }

    private void ReadExactly(Span<byte> b)
    {
        int got = 0;
        while (got < b.Length)
        {
            int n = _s.Read(b[got..]);
            if (n <= 0)
                throw new EndOfStreamException();
            got += n;
        }
    }

    private void Skip(int n) => _s.Seek(n, SeekOrigin.Current);

    /// <summary>Paquet complet de l'image <paramref name="frame"/> dans <paramref name="buf"/> (agrandi au besoin) ; sa taille.</summary>
    public int ReadFrame(int frame, ref byte[] buf)
    {
        int size = _size[frame];
        if (buf.Length < size)
            buf = new byte[Math.Max(size, buf.Length * 2)];
        _s.Seek(_pos[frame], SeekOrigin.Begin);
        int got = 0;
        while (got < size)
        {
            int n = _s.Read(buf, got, size - got);
            if (n <= 0)
                break;
            got += n;
        }
        return got;
    }

    public void Dispose() => _s.Dispose();
}
