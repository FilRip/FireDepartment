namespace OpenFD.MG;

/// <summary>
/// Textures du jeu → pixels RGBA (premier niveau), pour l'export : DDS DXT1, DXT3, DXT5, non compressé 24 ou 32 bits ;
/// TGA non compressé ou RLE, 24 ou 32 bits. Null : format non pris en charge.
/// </summary>
internal static class ImageDecode
{
    public static (int w, int h, byte[] rgba)? Decode(byte[] d)
    {
        if (d.Length >= 128 && BitConverter.ToUInt32(d, 0) == 0x20534444)
            return Dds(d);
        return Tex.DecodeTga(d);   // lignes déjà remises le haut en premier
    }

    private static (int w, int h, byte[] rgba)? Dds(byte[] d) => Tex.DecodeDdsRgba(d);
}
