using System.Runtime.InteropServices;
using System.Text;
using OpenFD.Mpeg;

namespace OpenFD.Video;

/// <summary>
/// Décodeur de vidéo (Bink .bik du jeu) : images RGBA et son 16 bits entrelacé, dans l'ordre du fichier.
/// S'appuie sur la bibliothèque native « openfdvideo » (FFmpeg) ; si elle manque, <see cref="Open"/> renvoie null
/// et le jeu continue sans vidéo. Les vidéos MPEG-1 (.mpg) sont lues en C# par OpenFD.Mpeg, sans bibliothèque native.
/// </summary>
public sealed class VideoDecoder : IDisposable
{
    private IntPtr _h;
    private readonly MpegPlayer? _mpeg;
    private readonly string _path;
    public int Width { get; }
    public int Height { get; }
    public double Fps { get; }
    public double Duration { get; }
    public int AudioRate { get; }
    public int AudioChannels { get; }

    /// <summary>Dernière erreur à l'ouverture (bibliothèque absente, fichier illisible…).</summary>
    public static string? LastError { get; private set; }

    private VideoDecoder(IntPtr h, string path)
    {
        _h = h;
        _path = path;
        Width = Native.fv_width(h);
        Height = Native.fv_height(h);
        Fps = Native.fv_fps(h);
        Duration = Native.fv_duration(h);
        AudioRate = Native.fv_audio_rate(h);
        AudioChannels = Native.fv_audio_channels(h);
    }

    private VideoDecoder(MpegPlayer mpeg, string path)
    {
        _mpeg = mpeg;
        _path = path;
        Width = mpeg.Width;
        Height = mpeg.Height;
        Fps = mpeg.Fps;
        Duration = mpeg.Duration;
        AudioRate = mpeg.AudioRate;
        AudioChannels = mpeg.AudioChannels;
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
            return new VideoDecoder(m, path);
        }
        try
        {
            nint h = Native.fv_open(Utf8(path));
            if (h == IntPtr.Zero)
            {
                LastError = "vidéo illisible : " + path;
                return null;
            }
            return new VideoDecoder(h, path);
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            LastError = "bibliothèque vidéo openfdvideo absente : " + e.Message;
            return null;
        }
    }

    private static byte[] Utf8(string s)
    {
        byte[] b = Encoding.UTF8.GetBytes(s);
        Array.Resize(ref b, b.Length + 1);
        return b;
    }

    public enum Item { End = 0, Image = 1, Sound = 2 }

    /// <summary>
    /// Élément suivant du fichier : une image (copiée dans <paramref name="rgba"/>, Width × Height × 4 octets) ou du son
    /// (dans <paramref name="audio"/>, <paramref name="samples"/> échantillons par canal) ; <paramref name="pts"/> en secondes.
    /// </summary>
    public unsafe Item Next(byte[] rgba, short[] audio, out double pts, out int samples)
    {
        pts = 0;
        samples = 0;
        if (_mpeg != null)
            return (Item)(int)_mpeg.Next(rgba, audio, out pts, out samples);
        if (_h == IntPtr.Zero)
            return Item.End;
        fixed (byte* p = rgba) fixed (short* a = audio)
        {
            double t;
            int n;
            int r = Native.fv_next(_h, p, &t, a, audio.Length, &n);
            pts = t;
            samples = n;
            return r == 1 ? Item.Image : r == 2 ? Item.Sound : Item.End;
        }
    }

    /// <summary>Retour au début (lecture en boucle) ; à défaut, le fichier est rouvert.</summary>
    public bool Rewind()
    {
        if (_mpeg != null)
            return _mpeg.Rewind();
        if (_h == IntPtr.Zero)
            return false;
        if (Native.fv_rewind(_h) == 0)
            return true;
        Native.fv_close(_h);
        _h = Native.fv_open(Utf8(_path));
        return _h != IntPtr.Zero;
    }

    public void Dispose()
    {
        _mpeg?.Dispose();
        if (_h != IntPtr.Zero)
        {
            Native.fv_close(_h);
            _h = IntPtr.Zero;
        }
    }

    private static unsafe class Native
    {
#if IOS && OPENFD_IOS_VIDEO
        // iOS : bibliothèque statique liée dans l'application (OpenFD.iOS.csproj, si elle a été compilée)
        private const string Lib = "__Internal";
#else
        private const string Lib = "openfdvideo";
#endif
        [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] public static extern IntPtr fv_open(byte[] utf8Path);
        [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] public static extern void fv_close(IntPtr v);
        [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] public static extern int fv_width(IntPtr v);
        [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] public static extern int fv_height(IntPtr v);
        [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] public static extern double fv_fps(IntPtr v);
        [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] public static extern double fv_duration(IntPtr v);
        [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] public static extern int fv_audio_rate(IntPtr v);
        [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] public static extern int fv_audio_channels(IntPtr v);
        [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] public static extern int fv_next(IntPtr v, byte* rgba, double* pts, short* audio, int cap, int* samples);
        [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] public static extern int fv_rewind(IntPtr v);
    }
}
