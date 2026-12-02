using NLayer;

namespace OpenFD.Mpeg;

/// <summary>
/// Lecture d'une vidéo .mpg (MPEG-1) entièrement en C# : images RGBA et son 16 bits entrelacé, dans l'ordre du temps.
/// Même usage que OpenFD.Video.VideoDecoder (Open, Next, Rewind).
/// </summary>
public sealed class MpegPlayer : IDisposable
{
    private readonly MpegDemuxer _demux;
    private readonly Mpeg1VideoDecoder _video;
    private MpegFile? _audio;
    private float[] _floats = new float[4096];
    private double _videoOffset, _audioOffset;
    private long _frames, _samples;
    private bool _videoEnd, _audioEnd;

    public int Width => _video.Width;
    public int Height => _video.Height;
    public double Fps => _video.Fps;
    public double Duration { get; }
    public int AudioRate { get; private set; }
    public int AudioChannels { get; private set; }

    /// <summary>Dernière erreur à l'ouverture.</summary>
    public static string? LastError { get; private set; }

    public enum Item { End = 0, Image = 1, Sound = 2 }

    private MpegPlayer(MpegDemuxer demux, Mpeg1VideoDecoder video)
    {
        _demux = demux;
        _video = video;
        Duration = CountPictures(demux.Video, demux.VideoLength) / Math.Max(1, video.Fps);
        // écart de départ entre image et son (horodatages du conteneur), le plus tôt des deux à 0
        if (demux.VideoStart >= 0 && demux.AudioStart >= 0)
        {
            double start = Math.Min(demux.VideoStart, demux.AudioStart);
            _videoOffset = demux.VideoStart - start;
            _audioOffset = demux.AudioStart - start;
        }
        OpenAudio();
    }

    /// <summary>Le début du fichier est celui d'un .mpg (00 00 01 BA ou B3).</summary>
    public static bool IsMpeg(string path)
    {
        try
        {
            using FileStream f = File.OpenRead(path);
            byte[] head = new byte[4];
            return f.Read(head, 0, 4) == 4 && MpegDemuxer.Looks(head);
        }
        catch (IOException)
        {
            return false;
        }
    }

    public static MpegPlayer? Open(string path)
    {
        try
        {
            byte[] file = File.ReadAllBytes(path);
            if (!MpegDemuxer.Looks(file))
            {
                LastError = "pas une vidéo MPEG : " + path;
                return null;
            }
            MpegDemuxer d = MpegDemuxer.Read(file);
            Mpeg1VideoDecoder v = new Mpeg1VideoDecoder(d.Video, d.VideoLength);
            if (!v.Valid)
            {
                LastError = "image MPEG-1 introuvable : " + path;
                return null;
            }
            return new MpegPlayer(d, v);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            LastError = "vidéo illisible : " + e.Message;
            return null;
        }
    }

    private void OpenAudio()
    {
        _audio?.Dispose();
        _audio = null;
        _audioEnd = true;
        if (_demux.AudioLength < 4)
            return;
        try
        {
            _audio = new MpegFile(new MemoryStream(_demux.Audio, 0, _demux.AudioLength, false));
            AudioRate = _audio.SampleRate;
            AudioChannels = _audio.Channels;
            _audioEnd = AudioRate <= 0;
        }
        catch (Exception e)
        {
            Console.WriteLine("Son MPEG illisible : " + e.Message);
            _audio = null;
        }
    }

    private static int CountPictures(byte[] es, int length)
    {
        int n = 0;
        for (int i = 0; i + 3 < length; i++)
            if (es[i] == 0 && es[i + 1] == 0 && es[i + 2] == 1 && es[i + 3] == 0)
                n++;
        return n;
    }

    /// <summary>
    /// Élément suivant : une image (dans <paramref name="rgba"/>, Width × Height × 4 octets) ou du son (dans
    /// <paramref name="audio"/>, <paramref name="samples"/> échantillons par canal) ; <paramref name="pts"/> en secondes.
    /// </summary>
    public Item Next(byte[] rgba, short[] audio, out double pts, out int samples)
    {
        pts = 0;
        samples = 0;
        double videoTime = _videoOffset + _frames / Math.Max(1, Fps);
        double audioTime = _audioOffset + (AudioRate > 0 ? _samples / (double)AudioRate : 0);
        // le son passe d'abord tant qu'il est en retard sur l'image (ou quand l'image est finie)
        if (!_audioEnd && (_videoEnd || audioTime <= videoTime))
        {
            int ch = Math.Max(1, AudioChannels);
            int want = Math.Min(1152, audio.Length / ch) * ch;
            if (_floats.Length < want)
                _floats = new float[want];
            int got = 0;
            try
            {
                got = _audio!.ReadSamples(_floats, 0, want);
            }
            catch (Exception)
            {
                got = 0;
            }
            if (got > 0)
            {
                for (int i = 0; i < got; i++)
                    audio[i] = (short)Math.Clamp((int)MathF.Round(_floats[i] * 32767f), short.MinValue, short.MaxValue);
                samples = got / ch;
                pts = audioTime;
                _samples += samples;
                return Item.Sound;
            }
            _audioEnd = true;
        }
        if (!_videoEnd)
        {
            Mpeg1Picture? p = _video.Next();
            if (p != null)
            {
                ToRgba(p, rgba);
                pts = videoTime;
                _frames++;
                return Item.Image;
            }
            _videoEnd = true;
            if (!_audioEnd)
                return Next(rgba, audio, out pts, out samples);
        }
        return Item.End;
    }

    /// <summary>Retour au début (lecture en boucle).</summary>
    public bool Rewind()
    {
        _video.Rewind();
        _frames = 0;
        _samples = 0;
        _videoEnd = false;
        OpenAudio();
        return true;
    }

    /// <summary>Conversion YCbCr (BT.601, plage vidéo 16-235) vers RGBA, couleur doublée en largeur et en hauteur.</summary>
    private void ToRgba(Mpeg1Picture p, byte[] rgba)
    {
        int w = Width, h = Height, cs = p.Stride / 2;
        for (int y = 0; y < h; y++)
        {
            int o = y * w * 4;
            int yRow = y * p.Stride, cRow = (y >> 1) * cs;
            for (int x = 0; x < w; x++)
            {
                int c = (p.Y[yRow + x] - 16) * 298;
                int u = p.Cb[cRow + (x >> 1)] - 128, v = p.Cr[cRow + (x >> 1)] - 128;
                rgba[o] = Clip((c + 409 * v + 128) >> 8);
                rgba[o + 1] = Clip((c - 100 * u - 208 * v + 128) >> 8);
                rgba[o + 2] = Clip((c + 516 * u + 128) >> 8);
                rgba[o + 3] = 255;
                o += 4;
            }
        }
    }

    private static byte Clip(int v) => (byte)(v < 0 ? 0 : v > 255 ? 255 : v);

    public void Dispose()
    {
        _audio?.Dispose();
        _audio = null;
    }

    /// <summary>Pour les essais : images dans l'ordre d'affichage, plans YCbCr (Y puis Cb puis Cr, taille utile).</summary>
    public static IEnumerable<byte[]> DecodeYuv(string path)
    {
        MpegDemuxer d = MpegDemuxer.Read(File.ReadAllBytes(path));
        Mpeg1VideoDecoder v = new Mpeg1VideoDecoder(d.Video, d.VideoLength);
        int w = v.Width, h = v.Height, cw = (w + 1) / 2, chh = (h + 1) / 2;
        for (;;)
        {
            Mpeg1Picture? p = v.Next();
            if (p == null)
                yield break;
            byte[] o = new byte[w * h + cw * chh * 2];
            for (int y = 0; y < h; y++)
                Buffer.BlockCopy(p.Y, y * p.Stride, o, y * w, w);
            for (int y = 0; y < chh; y++)
            {
                Buffer.BlockCopy(p.Cb, y * p.Stride / 2, o, w * h + y * cw, cw);
                Buffer.BlockCopy(p.Cr, y * p.Stride / 2, o, w * h + cw * chh + y * cw, cw);
            }
            yield return o;
        }
    }
}
