namespace OpenFD.Mpeg;

/// <summary>Image décodée : plans Y (luminance) et Cb, Cr (couleur, moitié de largeur et de hauteur), en macroblocs entiers.</summary>
public sealed class Mpeg1Picture
{
    /// <summary>Largeur et hauteur des plans (multiples de 16) ; l'image utile est en haut à gauche.</summary>
    public readonly int Stride, Rows;
    public readonly byte[] Y, Cb, Cr;

    public Mpeg1Picture(int mbWidth, int mbHeight)
    {
        Stride = mbWidth * 16;
        Rows = mbHeight * 16;
        Y = new byte[Stride * Rows];
        Cb = new byte[Stride * Rows / 4];
        Cr = new byte[Stride * Rows / 4];
    }
}
