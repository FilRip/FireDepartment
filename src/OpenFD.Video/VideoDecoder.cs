using OpenFD.Bik;
using OpenFD.Mpeg;

namespace OpenFD.Video;

/// <summary>
/// Décodeur de vidéo : images RGBA et son 16 bits entrelacé, dans l'ordre du fichier, entièrement en C# (aucune
/// bibliothèque native) : les vidéos Bink (.bik) sont lues par OpenFD.Bik, les MPEG-1 (.mpg) par OpenFD.Mpeg.
/// Si le fichier est illisible, <see cref="Open"/> renvoie null et le jeu continue sans vidéo.
/// </summary>
public sealed class VideoDecoder : IDisposable
{
    private readonly MpegPlayer? _mpeg;
    private readonly BikPlayer? _bik;
    public int Width { get; }
    public int Height { get; }
    public double Fps { get; }
    public double Duration { get; }
    public int AudioRate { get; }
    public int AudioChannels { get; }

    /// <summary>Dernière erreur à l'ouverture (fichier introuvable, illisible…).</summary>
    public static string? LastError { get; private set; }

    private VideoDecoder(MpegPlayer mpeg)
    {
        _mpeg = mpeg;
        Width = mpeg.Width;
        Height = mpeg.Height;
        Fps = mpeg.Fps;
        Duration = mpeg.Duration;
        AudioRate = mpeg.AudioRate;
        AudioChannels = mpeg.AudioChannels;
    }

    private VideoDecoder(BikPlayer bik)
    {
        _bik = bik;
        Width = bik.Width;
        Height = bik.Height;
        Fps = bik.Fps;
        Duration = bik.Duration;
        AudioRate = bik.AudioRate;
        AudioChannels = bik.AudioChannels;
    }

    public static VideoDecoder? Open(string path)
    {
        if (!File.Exists(path))
        {
            LastError = "fichier introuvable : " + path;
            return null;
        }
        if (MpegPlayer.IsMpeg(path))
        {
            MpegPlayer? m = MpegPlayer.Open(path);
            if (m == null)
            {
                LastError = MpegPlayer.LastError;
                return null;
            }
            return new VideoDecoder(m);
        }
        if (BikPlayer.IsBink(path))
        {
            BikPlayer? b = BikPlayer.Open(path);
            if (b == null)
            {
                LastError = BikPlayer.LastError;
                return null;
            }
            // son que OpenFD.Bik ne lit pas (Bink Audio RDFT, inutilisé par les jeux) : la vidéo sans le son
            if (b.AudioRate == 0 && HasAudioTracks(path))
                Console.WriteLine("Vidéo : son Bink non pris en charge, vidéo sans son : " + path);
            return new VideoDecoder(b);
        }
        LastError = "format de vidéo inconnu : " + path;
        return null;
    }

    /// <summary>Le fichier Bink annonce au moins une piste de son.</summary>
    private static bool HasAudioTracks(string path)
    {
        try
        {
            using FileStream f = File.OpenRead(path);
            byte[] h = new byte[44];
            return f.Read(h, 0, 44) == 44 && BitConverter.ToInt32(h, 40) > 0;
        }
        catch
        {
            return false;
        }
    }

    public enum Item { End = 0, Image = 1, Sound = 2 }

    /// <summary>
    /// Élément suivant du fichier : une image (copiée dans <paramref name="rgba"/>, Width × Height × 4 octets) ou du son
    /// (dans <paramref name="audio"/>, <paramref name="samples"/> échantillons par canal) ; <paramref name="pts"/> en secondes.
    /// </summary>
    public Item Next(byte[] rgba, short[] audio, out double pts, out int samples)
    {
        pts = 0;
        samples = 0;
        if (_mpeg != null)
            return (Item)(int)_mpeg.Next(rgba, audio, out pts, out samples);
        if (_bik != null)
            return (Item)(int)_bik.Next(rgba, audio, out pts, out samples);
        return Item.End;
    }

    /// <summary>Retour au début (lecture en boucle).</summary>
    public bool Rewind()
    {
        if (_mpeg != null)
            return _mpeg.Rewind();
        if (_bik != null)
            return _bik.Rewind();
        return false;
    }

    public void Dispose()
    {
        _mpeg?.Dispose();
        _bik?.Dispose();
    }
}
