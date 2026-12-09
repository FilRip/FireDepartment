namespace OpenFD.Bik;

/// <summary>
/// Lecture d'une vidéo Bink (.bik, Bink 1) entièrement en C# : images RGBA et son 16 bits entrelacé, dans l'ordre du
/// fichier (pour chaque image : ses blocs de son, puis l'image). Même usage que OpenFD.Mpeg.MpegPlayer
/// (Open, Next, Rewind) ; a remplacé la bibliothèque native openfdvideo (FFmpeg).
/// </summary>
public sealed class BikPlayer : IDisposable
{
    private readonly BikFile _file;
    private readonly BikVideo _video;
    private readonly BikAudio? _audio;
    private readonly int _audioTrack = -1;
    private byte[] _packet = new byte[65536];
    private readonly List<short[]> _blocks = new List<short[]>();
    private int _blockAt;
    private int _frame;
    private bool _imagePending;
    private int _packetLength, _videoOffset;
    private long _audioSamples;

    public int Width => _file.Width;
    public int Height => _file.Height;
    public double Fps => (double)_file.FpsNum / _file.FpsDen;
    public double Duration => _file.Frames * (double)_file.FpsDen / _file.FpsNum;
    public int Frames => _file.Frames;
    public int AudioRate => _audio?.SampleRate ?? 0;
    public int AudioChannels => _audio?.Channels ?? 0;

    /// <summary>Dernière erreur à l'ouverture.</summary>
    public static string? LastError { get; private set; }

    public enum Item { End = 0, Image = 1, Sound = 2 }

    private BikPlayer(BikFile file)
    {
        _file = file;
        _video = new BikVideo(file.Width, file.Height, file.FourCc, file.VideoFlags);
        // première piste de son en DCT (celles des jeux) ; la variante RDFT n'est pas lue
        for (int t = 0; t < file.Tracks; t++)
        {
            if ((file.TrackFlags[t] & BikFile.AudioUseDct) == 0 || file.TrackRate[t] <= 0)
                continue;
            _audio = new BikAudio(file.TrackRate[t], (file.TrackFlags[t] & BikFile.AudioStereo) != 0 ? 2 : 1);
            _audioTrack = t;
            break;
        }
    }

    /// <summary>Le fichier est une vidéo Bink 1 (« BIK »).</summary>
    public static bool IsBink(string path)
    {
        try
        {
            using FileStream f = File.OpenRead(path);
            Span<byte> h = stackalloc byte[4];
            return f.Read(h) == 4 && BikFile.IsBink(h);
        }
        catch
        {
            return false;
        }
    }

    public static BikPlayer? Open(string path)
    {
        FileStream? f = null;
        try
        {
            f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);
            return new BikPlayer(new BikFile(f));
        }
        catch (Exception e)
        {
            f?.Dispose();
            LastError = "vidéo Bink illisible : " + path + " (" + e.Message + ")";
            return null;
        }
    }

    /// <summary>
    /// Élément suivant : une image (dans <paramref name="rgba"/>, Width × Height × 4 octets) ou un bloc de son (dans
    /// <paramref name="audio"/>, <paramref name="samples"/> échantillons par canal) ; <paramref name="pts"/> en secondes.
    /// </summary>
    public Item Next(byte[] rgba, short[] audio, out double pts, out int samples)
    {
        pts = 0;
        samples = 0;
        while (true)
        {
            if (_blockAt < _blocks.Count)
            {
                short[] b = _blocks[_blockAt++];
                int ch = Math.Max(1, AudioChannels);
                int n = Math.Min(b.Length, audio.Length - audio.Length % ch);
                Array.Copy(b, audio, n);
                samples = n / ch;
                pts = _audioSamples / (double)AudioRate;
                _audioSamples += samples;
                return Item.Sound;
            }
            if (_imagePending)
            {
                _imagePending = false;
                int frame = _frame - 1;
                if (_video.Decode(_packet, _videoOffset, _packetLength - _videoOffset))
                {
                    ToRgba(rgba);
                    pts = frame * (double)_file.FpsDen / _file.FpsNum;
                    return Item.Image;
                }
                continue;
            }
            if (_frame >= _file.Frames)
                return Item.End;
            ReadPacket(_frame++);
        }
    }

    /// <summary>Paquet d'une image : son de chaque piste (taille sur 4 octets, puis les données), puis l'image.</summary>
    private void ReadPacket(int frame)
    {
        _blocks.Clear();
        _blockAt = 0;
        _packetLength = _file.ReadFrame(frame, ref _packet);
        int at = 0;
        for (int t = 0; t < _file.Tracks; t++)
        {
            if (_packetLength - at < 4)
                break;
            int size = (int)BitConverter.ToUInt32(_packet, at);
            if (size < 0 || size > _packetLength - at - 4)
            {
                at = _packetLength;
                break;
            }
            if (t == _audioTrack && size >= 4)
                _audio!.DecodePacket(_packet, at + 4, size, _blocks);
            at += 4 + size;
        }
        _videoOffset = at;
        _imagePending = at < _packetLength;
    }

    private int[] _rowU = Array.Empty<int>(), _rowV = Array.Empty<int>();

    /// <summary>
    /// YUV 4:2:0 (BT.601, plage vidéo 16–235) vers RGBA. Chaque ligne de chrominance est entre deux lignes d'image :
    /// une ligne d'image prend ¾ de la plus proche et ¼ de la suivante (le rendu le plus proche de celui de FFmpeg) ;
    /// en largeur, chaque point de chrominance couvre deux pixels.
    /// </summary>
    private void ToRgba(byte[] rgba)
    {
        int w = Width, h = Height;
        byte[] yp = _video.Plane(0), up = _video.Plane(1), vp = _video.Plane(2);
        int ys = _video.Stride(0), cs = _video.Stride(1);
        int cw = (w + 1) >> 1, ch = (h + 1) >> 1;
        if (_rowU.Length < cw)
        {
            _rowU = new int[cw];
            _rowV = new int[cw];
        }
        int[] ru = _rowU, rv = _rowV;
        byte[]? ap = _video.HasAlpha ? _video.Plane(3) : null;
        for (int y = 0; y < h; y++)
        {
            int c0 = y >> 1;
            int c1 = (y & 1) == 0 ? Math.Max(c0 - 1, 0) : Math.Min(c0 + 1, ch - 1);
            int o0 = c0 * cs, o1 = c1 * cs;
            // chrominance de la ligne, ×4, centrée sur 0
            for (int x = 0; x < cw; x++)
            {
                ru[x] = 3 * up[o0 + x] + up[o1 + x] - 512;
                rv[x] = 3 * vp[o0 + x] + vp[o1 + x] - 512;
            }
            int yo = y * ys, o = y * w * 4;
            for (int x = 0; x < w; x++, o += 4)
            {
                int c = 298 * 4 * (yp[yo + x] - 16);
                int u = ru[x >> 1], v = rv[x >> 1];
                rgba[o] = Clamp((c + 409 * v + 512) >> 10);
                rgba[o + 1] = Clamp((c - 100 * u - 208 * v + 512) >> 10);
                rgba[o + 2] = Clamp((c + 516 * u + 512) >> 10);
                rgba[o + 3] = ap != null ? ap[yo + x] : (byte)255;
            }
        }
    }

    private static byte Clamp(int v) => (byte)(v < 0 ? 0 : v > 255 ? 255 : v);

    /// <summary>Retour au début (lecture en boucle).</summary>
    public bool Rewind()
    {
        _frame = 0;
        _blocks.Clear();
        _blockAt = 0;
        _imagePending = false;
        _audioSamples = 0;
        _video.Reset();
        _audio?.Reset();
        return true;
    }

    public void Dispose() => _file.Dispose();
}
