namespace OpenFD.Mpeg;

/// <summary>
/// Conteneur MPEG (flux « programme » des fichiers .mpg, ISO/IEC 11172-1, aussi en-têtes MPEG-2) : sépare l'image et le son
/// en deux flux élémentaires. Le fichier est lu en entier (les vidéos du jeu font quelques Mo). Un fichier qui commence
/// directement par un en-tête de séquence (00 00 01 B3) est une image MPEG-1 seule.
/// </summary>
internal sealed class MpegDemuxer
{
    public byte[] Video = Array.Empty<byte>();
    public int VideoLength;
    public byte[] Audio = Array.Empty<byte>();
    public int AudioLength;
    /// <summary>Heure (s) du premier paquet d'image et de son, -1 si inconnue : écart de départ entre les deux.</summary>
    public double VideoStart = -1, AudioStart = -1;

    /// <summary>Le fichier commence comme un .mpg (paquet 00 00 01 BA ou séquence 00 00 01 B3).</summary>
    public static bool Looks(byte[] head) => head.Length >= 4 && head[0] == 0 && head[1] == 0 && head[2] == 1 && (head[3] == 0xBA || head[3] == 0xB3);

    public static MpegDemuxer Read(byte[] file)
    {
        MpegDemuxer d = new MpegDemuxer();
        if (file.Length >= 4 && file[3] == 0xB3)
        {
            d.Video = file;
            d.VideoLength = file.Length;
            return d;
        }
        MemoryStream video = new MemoryStream(), audio = new MemoryStream();
        int videoId = -1, audioId = -1;
        int at = 0;
        while (at + 4 <= file.Length)
        {
            // code de départ suivant
            if (file[at] != 0 || file[at + 1] != 0 || file[at + 2] != 1)
            {
                at++;
                continue;
            }
            int code = file[at + 3];
            at += 4;
            if (code == 0xB9)
                continue;   // fin d'un programme : un autre peut suivre (fichiers mis bout à bout), on continue
            if (code == 0xBA)
            {
                // paquet : MPEG-1 (8 octets) ou MPEG-2 (10 octets + bourrage)
                if (at < file.Length && (file[at] & 0xC0) == 0x40)
                    at += 10 + (at + 9 < file.Length ? file[at + 9] & 7 : 0);
                else
                    at += 8;
                continue;
            }
            if (code < 0xBB || at + 2 > file.Length)
                continue;
            int length = (file[at] << 8) | file[at + 1];
            at += 2;
            int end = Math.Min(file.Length, at + length);
            bool isVideo = code >= 0xE0 && code <= 0xEF, isAudio = code >= 0xC0 && code <= 0xDF;
            if (isVideo && videoId < 0)
                videoId = code;
            if (isAudio && audioId < 0)
                audioId = code;
            if (code == videoId || code == audioId)
            {
                int p = PesPayload(file, at, end, out double pts);
                if (p < end)
                {
                    MemoryStream target = code == videoId ? video : audio;
                    if (pts >= 0 && code == videoId && d.VideoStart < 0)
                        d.VideoStart = pts;
                    if (pts >= 0 && code == audioId && d.AudioStart < 0)
                        d.AudioStart = pts;
                    target.Write(file, p, end - p);
                }
            }
            at = end;
        }
        d.Video = video.GetBuffer();
        d.VideoLength = (int)video.Length;
        d.Audio = audio.GetBuffer();
        d.AudioLength = (int)audio.Length;
        return d;
    }

    /// <summary>Début des données d'un paquet élémentaire (après son en-tête) ; <paramref name="pts"/> en secondes ou -1.</summary>
    private static int PesPayload(byte[] f, int p, int end, out double pts)
    {
        pts = -1;
        if (p < end && (f[p] & 0xC0) == 0x80)
        {
            // en-tête MPEG-2
            if (p + 3 > end)
                return end;
            int flags = f[p + 1];
            int len = f[p + 2];
            if ((flags & 0x80) != 0 && p + 8 <= end)
                pts = Timestamp(f, p + 3);
            return Math.Min(end, p + 3 + len);
        }
        // en-tête MPEG-1 : bourrage, tampon, horodatage
        for (int i = 0; i < 16 && p < end && f[p] == 0xFF; i++)
            p++;
        if (p < end && (f[p] & 0xC0) == 0x40)
            p += 2;
        if (p >= end)
            return end;
        if ((f[p] & 0xF0) == 0x20)
        {
            if (p + 5 <= end)
                pts = Timestamp(f, p);
            return Math.Min(end, p + 5);
        }
        if ((f[p] & 0xF0) == 0x30)
        {
            if (p + 5 <= end)
                pts = Timestamp(f, p);
            return Math.Min(end, p + 10);
        }
        return p + 1;   // 0000 1111 : sans horodatage
    }

    /// <summary>Horodatage sur 33 bits (90 kHz) codé sur 5 octets.</summary>
    private static double Timestamp(byte[] f, int p)
    {
        long t = ((long)(f[p] >> 1) & 7) << 30;
        t |= (long)f[p + 1] << 22;
        t |= (long)(f[p + 2] >> 1) << 15;
        t |= (long)f[p + 3] << 7;
        t |= (long)(f[p + 4] >> 1);
        return t / 90000.0;
    }
}
