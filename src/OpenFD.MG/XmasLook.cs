namespace OpenFD.MG;

/// <summary>
/// Tenue de Noël (« Nationalité des unités » : Noël) : la texture de chaque pompier est transformée au chargement, rien
/// n'est copié des fichiers du jeu. Le tissu de la veste, du dos et des manches, et du pantalon devient rouge (ombré
/// comme l'original : les plis restent) ; les bandes et liserés de couleur deviennent blancs (fourrure) ; les cheveux et
/// les sourcils blanchissent, et une barbe blanche est peinte sur le visage.
/// Les textures des pompiers suivent toutes la même disposition : veste en haut à gauche, dos et manches en haut à
/// droite, visage (une moitié, le nez sur le bord droit) en bas à gauche, pantalon en bas à droite. Le bord du visage
/// est cherché dans l'image (là où la peau s'arrête) : sa largeur change d'une texture à l'autre.
/// </summary>
public static class XmasLook
{
    /// <summary>Textures de couleur des pompiers (toutes nationalités et tous métiers), sans extension.</summary>
    private static readonly HashSet<string> Names = new(StringComparer.OrdinalIgnoreCase)
    {
        "ch_p_us", "ch_p_fr", "ch_p_gr", "ch_p_ang", "ua_fireman", "ch_p_hero", "ch_p_medic", "ch_p_des", "ch_p_ing",
        "ch_p_scout", "ch_p_bio", "ch_p_igni", "ch_p_cyno",
    };

    /// <summary>Valeur de Settings.Nationality (et UnitManager.Nationality) de la tenue de Noël.</summary>
    public const string Nationality = "xmas";

    private const float RedR = 178, RedG = 18, RedB = 24;
    /// <summary>sRGB (0..255) → linéaire (0..1).</summary>
    private static readonly float[] LinearOf = [.. Enumerable.Range(0, 256).Select(c => c / 255f <= 0.04045f ? c / 255f / 12.92f : MathF.Pow((c / 255f + 0.055f) / 1.055f, 2.4f))];
    private const float WhiteR = 246, WhiteG = 246, WhiteB = 242;

    /// <summary>Vrai si cette texture (nom de fichier, avec ou sans dossier et extension) est celle d'un pompier.</summary>
    public static bool Applies(string name)
    {
        string leaf = Path.GetFileNameWithoutExtension(name.Replace('\\', '/'));
        return Names.Contains(leaf);
    }

    /// <summary>Transforme l'image (RGBA, w × h) en tenue de Noël, sur place.</summary>
    public static void Apply(int w, int h, byte[] rgba)
    {
        int n = w * h;
        float[] lab = new float[n * 3];
        float[] hsv = new float[n * 3];
        for (int i = 0; i < n; i++)
        {
            (float l, float a, float b) = Lab(rgba[i * 4], rgba[i * 4 + 1], rgba[i * 4 + 2]);
            lab[i * 3] = l;
            lab[i * 3 + 1] = a;
            lab[i * 3 + 2] = b;
            (float hh, float s, float v) = Hsv(rgba[i * 4], rgba[i * 4 + 1], rgba[i * 4 + 2]);
            hsv[i * 3] = hh;
            hsv[i * 3 + 1] = s;
            hsv[i * 3 + 2] = v;
        }
        float fe = FaceEdge(w, h, hsv);
        float[] outRgb = new float[n * 3];
        for (int i = 0; i < n; i++)
        {
            outRgb[i * 3] = rgba[i * 4];
            outRgb[i * 3 + 1] = rgba[i * 4 + 1];
            outRgb[i * 3 + 2] = rgba[i * 4 + 2];
        }
        Cloth(w, h, lab, outRgb);
        Hair(w, h, fe, lab, hsv, outRgb);
        Beard(w, h, fe, outRgb);
        for (int i = 0; i < n; i++)
        {
            rgba[i * 4] = (byte)Math.Clamp(outRgb[i * 3] + 0.5f, 0, 255);
            rgba[i * 4 + 1] = (byte)Math.Clamp(outRgb[i * 3 + 1] + 0.5f, 0, 255);
            rgba[i * 4 + 2] = (byte)Math.Clamp(outRgb[i * 3 + 2] + 0.5f, 0, 255);
        }
    }

    /// <summary>
    /// Bord du visage (fraction de la largeur) : première colonne, après 15 % de la largeur, où la peau ne domine plus
    /// entre le nez et la bouche.
    /// </summary>
    private static float FaceEdge(int w, int h, float[] hsv)
    {
        int y0 = (int)(0.80f * h), y1 = (int)(0.90f * h);
        for (int x = (int)(0.15f * w); x < (int)(0.35f * w); x++)
        {
            int skin = 0;
            for (int y = y0; y < y1; y++)
            {
                int i = (y * w + x) * 3;
                float hh = hsv[i], s = hsv[i + 1], v = hsv[i + 2];
                if ((hh < 25 || hh > 170) && s > 30 && s < 200 && v > 90)
                    skin++;
            }
            if (skin < 0.4f * (y1 - y0))
                return (float)x / w;
        }
        return 0.257f;
    }

    /// <summary>Partie du costume (0 veste, 1 dos et manches, 2 pantalon ; -1 : autre) d'un point (u, v).</summary>
    private static int Part(float u, float v)
    {
        if (u < 0.61f && v < 0.665f)
            return 0;
        if (u >= 0.61f && v < 0.50f)
            return 1;
        if (u > 0.675f && v > 0.67f)
            return 2;
        return -1;
    }

    /// <summary>Zone où se mesure la couleur du tissu de chaque partie (au milieu, loin des bords).</summary>
    private static bool Sample(int part, float u, float v) => part switch
    {
        0 => u > 0.05f && u < 0.55f && v > 0.12f && v < 0.6f,
        1 => u > 0.65f && u < 0.97f && v > 0.08f && v < 0.42f,
        _ => u > 0.70f && u < 0.98f && v > 0.70f && v < 0.98f,
    };

    /// <summary>
    /// Tissu de chaque partie : sa couleur est la médiane de sa zone ; ce qui a la même teinte (quelle que soit l'ombre)
    /// devient rouge, ombré dans le même rapport ; les bandes de couleur vive, ou très claires, deviennent blanches.
    /// </summary>
    private static void Cloth(int w, int h, float[] lab, float[] outRgb)
    {
        for (int part = 0; part < 3; part++)
        {
            List<float> ls = [], aas = [], bs = [];
            for (int y = 0; y < h; y += 2)
                for (int x = 0; x < w; x += 2)
                {
                    float u = (x + 0.5f) / w, v = (y + 0.5f) / h;
                    int i = (y * w + x) * 3;
                    if (Part(u, v) == part && Sample(part, u, v) && lab[i] > 10)
                    {
                        ls.Add(lab[i]);
                        aas.Add(lab[i + 1]);
                        bs.Add(lab[i + 2]);
                    }
                }
            if (ls.Count < 50)
                continue;
            float bl = Median(ls), ba = Median(aas), bb = Median(bs);
            bool neutral = MathF.Sqrt(ba * ba + bb * bb) < 12;
            float minL = neutral ? MathF.Max(14, bl * 0.45f) : 3;
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    float u = (x + 0.5f) / w, v = (y + 0.5f) / h;
                    if (Part(u, v) != part)
                        continue;
                    int i = (y * w + x) * 3;
                    float l = lab[i];
                    float dc = MathF.Sqrt((lab[i + 1] - ba) * (lab[i + 1] - ba) + (lab[i + 2] - bb) * (lab[i + 2] - bb));
                    if (dc < 16 && l > minL && l < bl + 38)
                    {
                        float k = Math.Clamp(l / MathF.Max(bl, 1), 0.45f, 1.3f);
                        Set(outRgb, i, RedR * k, RedG * k, RedB * k);
                    }
                    else if (l > 32 && (dc > 22 || l > 65))
                    {
                        float k = Math.Clamp(l / 85, 0.75f, 1.05f);
                        Set(outRgb, i, WhiteR * k, WhiteG * k, WhiteB * k);
                    }
                }
        }
    }

    /// <summary>Cheveux, favoris et sourcils (bruns, sombres) : blancs, avec un bord adouci.</summary>
    private static void Hair(int w, int h, float fe, float[] lab, float[] hsv, float[] outRgb)
    {
        float[] mask = new float[w * h];
        for (int y = (int)(0.665f * h); y < h; y++)
            for (int x = 0; x < (int)(fe * w); x++)
            {
                float u = (x + 0.5f) / w, v = (y + 0.5f) / h, fx = u / fe;
                bool zone = fx < 0.45f || v < 0.728f || (fx > 0.48f && v > 0.742f && v < 0.772f);
                int i = (y * w + x) * 3;
                if (zone && hsv[i + 2] < 112 && (hsv[i] < 30 || hsv[i] > 160) && hsv[i + 1] > 40)
                    mask[y * w + x] = 1;
            }
        mask = Blur(mask, w, h, 1);
        for (int p = 0; p < w * h; p++)
        {
            float m = mask[p];
            if (m <= 0)
                continue;
            int i = p * 3;
            float k = Math.Clamp(0.72f + lab[i] / 160, 0.7f, 1f);
            Mix(outRgb, i, WhiteR * k, WhiteG * k, WhiteB * k, m);
        }
    }

    /// <summary>
    /// Barbe et moustache blanches : formes douces sous le nez et sur les joues (en fraction de la largeur du visage),
    /// la bouche reste un peu visible ; des mèches verticales (bruit) leur donnent du relief.
    /// </summary>
    private static void Beard(int w, int h, float fe, float[] outRgb)
    {
        (float x, float y)[] poly =
        [
            (1.2f, 0.884f), (0.92f, 0.878f), (0.80f, 0.872f), (0.66f, 0.86f), (0.53f, 0.83f), (0.41f, 0.80f),
            (0.29f, 0.80f), (0.23f, 0.86f), (0.27f, 0.93f), (0.39f, 0.985f), (0.62f, 1.0f), (1.2f, 1.0f),
        ];
        float fw = fe * w;
        float[] mask = new float[w * h];
        int top = (int)(0.78f * h);
        float cos8 = MathF.Cos(8 * MathF.PI / 180), sin8 = MathF.Sin(8 * MathF.PI / 180);
        for (int y = top; y < h; y++)
            for (int x = 0; x < w && x < fw * 1.3f; x++)
            {
                float px = (x + 0.5f) / fw, py = (y + 0.5f) / h;
                float m = Inside(poly, px, py) ? 1 : 0;
                // moustache : ellipse inclinée centrée sur le bord du visage, sous le nez
                float dx = (x + 0.5f) - fw, dy = (y + 0.5f) - 0.879f * h;
                float ex = (dx * cos8 + dy * sin8) / (0.29f * fw), ey = (-dx * sin8 + dy * cos8) / (0.014f * h);
                if (ex * ex + ey * ey <= 1)
                    m = 1;
                // bouche : laissée un peu visible
                float mx = dx / (0.16f * fw), my = ((y + 0.5f) - 0.899f * h) / (0.005f * h);
                if (mx * mx + my * my <= 1)
                    m *= 0.15f;
                mask[y * w + x] = m;
            }
        int r = Math.Max(1, (int)(w * 0.006f)) | 1;
        mask = Blur(mask, w, h, r);
        float[] edge = Blur(mask, w, h, r * 2);
        for (int y = top; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int p = y * w + x;
                float m = mask[p];
                if (m <= 0 || x >= fw)
                    continue;
                // mèches : bruit étiré à la verticale (deux échelles)
                float n1 = Noise(x / (w * 0.006f), y / (h * 0.03f), 1), n2 = Noise(x / (w * 0.003f), y / (h * 0.012f), 2);
                float shade = (0.80f + 0.12f * n1 + 0.08f * n2) * (0.88f + 0.12f * edge[p]);
                Mix(outRgb, p * 3, WhiteR * shade, WhiteG * shade, WhiteB * shade, m);
            }
    }

    private static bool Inside((float x, float y)[] poly, float px, float py)
    {
        bool inside = false;
        for (int i = 0, j = poly.Length - 1; i < poly.Length; j = i++)
            if ((poly[i].y > py) != (poly[j].y > py) && px < (poly[j].x - poly[i].x) * (py - poly[i].y) / (poly[j].y - poly[i].y) + poly[i].x)
                inside = !inside;
        return inside;
    }

    /// <summary>Bruit de valeur lissé (0..1), le même à chaque chargement.</summary>
    private static float Noise(float x, float y, int seed)
    {
        int x0 = (int)MathF.Floor(x), y0 = (int)MathF.Floor(y);
        float tx = x - x0, ty = y - y0;
        tx = tx * tx * (3 - 2 * tx);
        ty = ty * ty * (3 - 2 * ty);
        float a = Hash(x0, y0, seed), b = Hash(x0 + 1, y0, seed), c = Hash(x0, y0 + 1, seed), d = Hash(x0 + 1, y0 + 1, seed);
        return (a + (b - a) * tx) + ((c + (d - c) * tx) - (a + (b - a) * tx)) * ty;
    }

    private static float Hash(int x, int y, int seed)
    {
        uint k = (uint)(x * 374761393 + y * 668265263 + seed * 982451653);
        k = (k ^ (k >> 13)) * 1274126177;
        k ^= k >> 16;
        return (k & 0xFFFFFF) / (float)0xFFFFFF;
    }

    /// <summary>Flou (deux passes de moyenne glissante, horizontale puis verticale) de rayon r.</summary>
    private static float[] Blur(float[] src, int w, int h, int r)
    {
        float[] a = src;
        for (int pass = 0; pass < 2; pass++)
        {
            float[] t = new float[w * h];
            for (int y = 0; y < h; y++)
            {
                float sum = 0;
                for (int x = -r; x <= r; x++)
                    sum += a[y * w + Math.Clamp(x, 0, w - 1)];
                for (int x = 0; x < w; x++)
                {
                    t[y * w + x] = sum / (2 * r + 1);
                    sum += a[y * w + Math.Min(x + r + 1, w - 1)] - a[y * w + Math.Max(x - r, 0)];
                }
            }
            float[] o = new float[w * h];
            for (int x = 0; x < w; x++)
            {
                float sum = 0;
                for (int y = -r; y <= r; y++)
                    sum += t[Math.Clamp(y, 0, h - 1) * w + x];
                for (int y = 0; y < h; y++)
                {
                    o[y * w + x] = sum / (2 * r + 1);
                    sum += t[Math.Min(y + r + 1, h - 1) * w + x] - t[Math.Max(y - r, 0) * w + x];
                }
            }
            a = o;
        }
        return a;
    }

    private static float Median(List<float> values)
    {
        values.Sort();
        return values[values.Count / 2];
    }

    private static void Set(float[] rgb, int i, float r, float g, float b)
    {
        rgb[i] = r;
        rgb[i + 1] = g;
        rgb[i + 2] = b;
    }

    private static void Mix(float[] rgb, int i, float r, float g, float b, float m)
    {
        rgb[i] += (r - rgb[i]) * m;
        rgb[i + 1] += (g - rgb[i + 1]) * m;
        rgb[i + 2] += (b - rgb[i + 2]) * m;
    }

    /// <summary>sRGB (0..255) → Lab (L 0..100), blanc D65.</summary>
    private static (float l, float a, float b) Lab(byte r8, byte g8, byte b8)
    {
        float r = LinearOf[r8], g = LinearOf[g8], b = LinearOf[b8];
        float x = (0.412453f * r + 0.357580f * g + 0.180423f * b) / 0.950456f;
        float y = 0.212671f * r + 0.715160f * g + 0.072169f * b;
        float z = (0.019334f * r + 0.119193f * g + 0.950227f * b) / 1.088754f;
        float fx = F(x), fy = F(y), fz = F(z);
        return (116 * fy - 16, 500 * (fx - fy), 200 * (fy - fz));
    }

    private static float F(float t) => t > 0.008856f ? MathF.Cbrt(t) : 7.787f * t + 16f / 116;

    /// <summary>RGB → TSV comme OpenCV : teinte 0..180, saturation et valeur 0..255.</summary>
    private static (float h, float s, float v) Hsv(byte r, byte g, byte b)
    {
        float max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b)), d = max - min;
        float s = max > 0 ? d / max * 255 : 0;
        float hue = 0;
        if (d > 0)
        {
            if (max == r)
                hue = 60 * ((g - b) / d);
            else if (max == g)
                hue = 60 * ((b - r) / d) + 120;
            else
                hue = 60 * ((r - g) / d) + 240;
            if (hue < 0)
                hue += 360;
        }
        return (hue / 2, s, max);
    }
}
