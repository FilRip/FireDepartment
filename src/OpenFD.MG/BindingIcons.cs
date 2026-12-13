using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using SN = System.Numerics;

namespace OpenFD.MG;

/// <summary>
/// Petites images de l'écran « Redéfinir les touches », calculées au démarrage (bords adoucis) : la souris (corps, bouton
/// gauche, droit, molette, contour) et un triangle pointé vers le haut (flèches, tournées au dessin).
/// </summary>
public static class BindingIcons
{
    public const int MouseW = 40, MouseH = 64;

    public static Texture2D MouseBody = null!, MouseLeft = null!, MouseRight = null!, MouseWheel = null!, MouseOutline = null!;
    public static Texture2D Triangle = null!;

    public static void Init(GraphicsDevice gd)
    {
        MouseBody = Make(gd, MouseW, MouseH, (x, y) => Cover(x, y, (px, py) => -BodyDist(px, py)));
        MouseLeft = Make(gd, MouseW, MouseH, (x, y) => Cover(x, y, (px, py) => MathF.Min(-BodyDist(px, py), MathF.Min(25 - py, 19 - px))));
        MouseRight = Make(gd, MouseW, MouseH, (x, y) => Cover(x, y, (px, py) => MathF.Min(-BodyDist(px, py), MathF.Min(25 - py, px - 21))));
        MouseWheel = Make(gd, MouseW, MouseH, (x, y) => Cover(x, y, (px, py) => -RoundRect(px, py, 16.5f, 7, 23.5f, 22, 3.5f)));
        MouseOutline = Make(gd, MouseW, MouseH, (x, y) => Cover(x, y, (px, py) =>
        {
            float body = BodyDist(px, py);
            float edge = 1.4f - MathF.Abs(body + 1.4f);
            float split = body < 0 && py < 26 ? 1 - MathF.Abs(px - 20) : -1;
            float bar = body < 0 ? 1 - MathF.Abs(py - 26) : -1;
            return MathF.Max(edge, MathF.Max(split, bar));
        }));
        Triangle = Make(gd, 32, 32, (x, y) => Cover(x, y, TriangleDist));
    }

    /// <summary>Distance (négative dedans) au corps de la souris : rectangle aux coins très arrondis.</summary>
    private static float BodyDist(float x, float y) => RoundRect(x, y, 1, 1, MouseW - 1, MouseH - 1, 18);

    private static float RoundRect(float x, float y, float x0, float y0, float x1, float y1, float r)
    {
        float cx = (x0 + x1) / 2, cy = (y0 + y1) / 2, hx = (x1 - x0) / 2 - r, hy = (y1 - y0) / 2 - r;
        float qx = MathF.Abs(x - cx) - hx, qy = MathF.Abs(y - cy) - hy;
        return MathF.Sqrt(MathF.Max(qx, 0) * MathF.Max(qx, 0) + MathF.Max(qy, 0) * MathF.Max(qy, 0)) + MathF.Min(MathF.Max(qx, qy), 0) - r;
    }

    /// <summary>Triangle pointé vers le haut : valeur positive dedans (distance au bord le plus proche).</summary>
    private static float TriangleDist(float x, float y)
    {
        SN.Vector2 a = new SN.Vector2(16, 3), b = new SN.Vector2(29, 28), c = new SN.Vector2(3, 28), p = new SN.Vector2(x, y);
        float Side(SN.Vector2 u, SN.Vector2 v)
        {
            SN.Vector2 e = v - u;
            SN.Vector2 n = SN.Vector2.Normalize(new SN.Vector2(e.Y, -e.X));
            return -SN.Vector2.Dot(p - u, n);
        }
        return MathF.Min(Side(a, b), MathF.Min(Side(b, c), Side(c, a)));
    }

    /// <summary>Couverture d'un pixel (0 à 1) : la valeur f (positive dedans) prise sur 4 × 4 points du pixel.</summary>
    private static float Cover(int x, int y, Func<float, float, float> f)
    {
        int n = 0;
        for (int i = 0; i < 4; i++)
            for (int j = 0; j < 4; j++)
                if (f(x + (i + 0.5f) / 4, y + (j + 0.5f) / 4) > 0)
                    n++;
        return n / 16f;
    }

    private static Texture2D Make(GraphicsDevice gd, int w, int h, Func<int, int, float> alpha)
    {
        Color[] px = new Color[w * h];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
                px[y * w + x] = new Color(1f, 1f, 1f, alpha(x, y));
        Texture2D t = new Texture2D(gd, w, h);
        t.SetData(px);
        return t;
    }
}
