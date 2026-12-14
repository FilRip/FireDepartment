using OpenFD.Formats;

namespace OpenFD.MG;

/// <summary>
/// Tenue de Noël (« Nationalité des unités » : Noël) : la texture de chaque pompier est transformée au chargement, rien
/// n'est copié des fichiers du jeu. Le tissu de la veste, du dos et des manches, et du pantalon devient rouge (ombré
/// comme l'original : les plis restent) ; les bandes et liserés de couleur deviennent blancs (fourrure) ; les cheveux et
/// les sourcils blanchissent, une barbe blanche est peinte sur le visage, et le casque devient un bonnet (rouge, bord de
/// fourrure blanche, pompon blanc). Le collier du chien devient rouge à rayures blanches.
/// Les textures des pompiers suivent toutes la même disposition : veste en haut à gauche, dos et manches en haut à
/// droite, visage (une moitié, le nez sur le bord droit) en bas à gauche, pantalon en bas à droite. Le bord du visage
/// est cherché dans l'image (là où la peau s'arrête) : sa largeur change d'une texture à l'autre. Le casque, lui, change
/// de forme : sa place dans la texture vient du modèle (HelmetTriangles : les triangles attachés à l'os de la tête,
/// hors du visage, avec leur hauteur).
/// </summary>
public static class XmasLook
{
    /// <summary>Textures de couleur des pompiers (toutes nationalités et tous métiers) et du chien, sans extension.</summary>
    private static readonly HashSet<string> Names = new(StringComparer.OrdinalIgnoreCase)
    {
        "ch_p_us", "ch_p_fr", "ch_p_gr", "ch_p_ang", "ua_fireman", "ch_p_hero", "ch_p_medic", "ch_p_des", "ch_p_ing",
        "ch_p_scout", "ch_p_bio", "ch_p_igni", "ch_p_cyno", Dog,
    };

    private const string Dog = "ch_p_cyno_dog";

    /// <summary>Valeur de Settings.Nationality (et UnitManager.Nationality) de la tenue de Noël.</summary>
    public const string Nationality = "xmas";

    private const float RedR = 178, RedG = 18, RedB = 24;
    private const float WhiteR = 246, WhiteG = 246, WhiteB = 242;
    /// <summary>sRGB (0..255) → linéaire (0..1).</summary>
    private static readonly float[] LinearOf = [.. Enumerable.Range(0, 256).Select(c => c / 255f <= 0.04045f ? c / 255f / 12.92f : MathF.Pow((c / 255f + 0.055f) / 1.055f, 2.4f))];

    /// <summary>Maillages de chaque texture de pompier (cherchés une fois dans Gfx\Unit\Fireman).</summary>
    private static Dictionary<string, List<string>>? _meshOf;

    /// <summary>Textures concernées (sans extension).</summary>
    public static IEnumerable<string> Leaves => Names;

    /// <summary>Vrai si cette texture (nom de fichier, avec ou sans dossier et extension) est celle d'un pompier ou du chien.</summary>
    public static bool Applies(string name) => Names.Contains(Leaf(name));

    private static string Leaf(string name) => Path.GetFileNameWithoutExtension(name.Replace('\\', '/'));

    /// <summary>
    /// Triangles du casque dans la texture leaf (u, v, hauteur, trois sommets par triangle) : ceux attachés à l'os de la
    /// tête, dans le maillage de ce pompier qui en a le plus (d'autres maillages prennent la même texture : casque posé,
    /// variante simplifiée…) ; null : aucun. À appeler sur le fil principal (lit les fichiers).
    /// </summary>
    public static float[]? HelmetTriangles(GameFiles files, string leaf)
    {
        const string dir = "Gfx\\Unit\\Fireman\\";
        if (_meshOf == null)
        {
            // chaque maillage de pompier : la texture de son premier groupe
            _meshOf = new(StringComparer.OrdinalIgnoreCase);
            foreach (string p in files.List(dir).Where(p => p.EndsWith(".mesh", StringComparison.OrdinalIgnoreCase)))
            {
                string path = p[..^5];
                try
                {
                    byte[]? mb = files.TryRead(path + ".mesh");
                    byte[]? md = files.TryRead(path + ".meshdata");
                    if (mb == null || md == null)
                        continue;
                    Mesh m = Mesh.Load(mb, md, path);
                    if (m.Groups.Count == 0 || files.TryRead(dir + "Shaders\\" + m.Groups[0].material) is not { } sb)
                        continue;
                    string? tex = Material.Load(sb, m.Groups[0].material).Diffuse;
                    if (tex != null && Names.Contains(Leaf(tex)))
                    {
                        if (!_meshOf.TryGetValue(Leaf(tex), out List<string>? list))
                            _meshOf[Leaf(tex)] = list = [];
                        list.Add(path);
                    }
                }
                catch (Exception e) when (e is IOException or InvalidDataException or ArgumentException or IndexOutOfRangeException)
                {
                    // maillage illisible : ignoré
                }
            }
        }
        if (!_meshOf.TryGetValue(leaf, out List<string>? paths))
            return null;
        float[]? best = null;
        foreach (string meshPath in paths)
            if (HeadTriangles(files, meshPath) is { } tris && tris.Length > (best?.Length ?? 0))
                best = tris;
        return best;
    }

    /// <summary>Triangles d'un maillage attachés à l'os de la tête (au moins deux sommets sur trois) ; null : pas d'os de la tête.</summary>
    private static float[]? HeadTriangles(GameFiles files, string meshPath)
    {
        try
        {
            byte[] mb = files.Read(meshPath + ".mesh");
            Mesh m = Mesh.Load(mb, files.Read(meshPath + ".meshdata"), meshPath);
            Skin? sk = Skin.Parse(mb, m.VertexCount);
            if (sk == null || m.Uv[0] is not { } uv)
                return null;
            int head = Array.FindIndex(sk.Bones, b => b.EndsWith("Head", StringComparison.OrdinalIgnoreCase));
            if (head < 0)
                return null;
            bool OnHead(int v)
            {
                int best = -1;
                float w = -1;
                for (int j = sk.Start[v]; j < sk.Start[v + 1]; j++)
                    if (sk.Weight[j] > w)
                    {
                        w = sk.Weight[j];
                        best = sk.Bone[j];
                    }
                return best == head;
            }
            List<float> tris = [];
            for (int t = 0; t + 2 < m.Indices.Length; t += 3)
            {
                int a = (int)m.Indices[t], b = (int)m.Indices[t + 1], c = (int)m.Indices[t + 2];
                if ((OnHead(a) ? 1 : 0) + (OnHead(b) ? 1 : 0) + (OnHead(c) ? 1 : 0) < 2)
                    continue;
                foreach (int v in (int[])[a, b, c])
                {
                    tris.Add(uv[2 * v]);
                    tris.Add(uv[2 * v + 1]);
                    tris.Add(m.Positions[3 * v + 2]);
                }
            }
            return [.. tris];
        }
        catch (Exception e) when (e is IOException or InvalidDataException or ArgumentException or IndexOutOfRangeException)
        {
            return null;
        }
    }

    /// <summary>
    /// Transforme l'image (RGBA, w × h) en tenue de Noël, sur place ; helmet : les triangles du casque (HelmetTriangles),
    /// ou null (le casque reste tel quel). Se fait sur n'importe quel fil.
    /// </summary>
    public static void Apply(string name, int w, int h, byte[] rgba, float[]? helmet)
    {
        if (Leaf(name).Equals(Dog, StringComparison.OrdinalIgnoreCase))
        {
            Collar(w, h, rgba);
            return;
        }
        int n = w * h;
        float[] lab = new float[n * 3];
        float[] hsv = new float[n * 3];
        Parallel.For(0, h, y =>
        {
            for (int i = y * w; i < (y + 1) * w; i++)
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
        });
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
        if (helmet != null)
            Hat(w, h, fe, helmet, lab, outRgb);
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
            int p = part;
            Parallel.For(0, h, y =>
            {
                for (int x = 0; x < w; x++)
                {
                    float u = (x + 0.5f) / w, v = (y + 0.5f) / h;
                    if (Part(u, v) != p)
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
            });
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

    /// <summary>
    /// Bonnet : la place du casque dans la texture (ses triangles, hors du visage et du haut de la veste), avec la hauteur
    /// de chaque point. Le bas (le bord) devient une bande de fourrure blanche, le sommet un pompon blanc, le reste rouge
    /// (ombré comme l'original). Le bord est un peu étendu, pour qu'aucun liseré de l'ancienne couleur ne reste.
    /// </summary>
    private static void Hat(int w, int h, float fe, float[] tris, float[] lab, float[] outRgb)
    {
        float[] z = new float[w * h];
        bool[] on = new bool[w * h];
        for (int t = 0; t + 8 < tris.Length; t += 9)
        {
            float u0 = tris[t], v0 = tris[t + 1], z0 = tris[t + 2];
            float u1 = tris[t + 3], v1 = tris[t + 4], z1 = tris[t + 5];
            float u2 = tris[t + 6], v2 = tris[t + 7], z2 = tris[t + 8];
            float cu = (u0 + u1 + u2) / 3, cv = (v0 + v1 + v2) / 3;
            if (cv < 0.6f || (cu < fe && cv > 0.6f))
                continue;   // visage, ou morceaux de col attachés à la tête
            float x0 = u0 * w, y0 = v0 * h, x1 = u1 * w, y1 = v1 * h, x2 = u2 * w, y2 = v2 * h;
            float area = (x1 - x0) * (y2 - y0) - (x2 - x0) * (y1 - y0);
            if (MathF.Abs(area) < 1e-6f)
                continue;
            int minX = Math.Max(0, (int)MathF.Floor(MathF.Min(x0, MathF.Min(x1, x2)))), maxX = Math.Min(w - 1, (int)MathF.Ceiling(MathF.Max(x0, MathF.Max(x1, x2))));
            int minY = Math.Max(0, (int)MathF.Floor(MathF.Min(y0, MathF.Min(y1, y2)))), maxY = Math.Min(h - 1, (int)MathF.Ceiling(MathF.Max(y0, MathF.Max(y1, y2))));
            for (int y = minY; y <= maxY; y++)
                for (int x = minX; x <= maxX; x++)
                {
                    float px = x + 0.5f, py = y + 0.5f;
                    float b0 = ((x1 - px) * (y2 - py) - (x2 - px) * (y1 - py)) / area;
                    float b1 = ((x2 - px) * (y0 - py) - (x0 - px) * (y2 - py)) / area;
                    float b2 = 1 - b0 - b1;
                    if (b0 < -0.02f || b1 < -0.02f || b2 < -0.02f)
                        continue;
                    int p = y * w + x;
                    on[p] = true;
                    z[p] = b0 * z0 + b1 * z1 + b2 * z2;
                }
        }
        float zMin = float.MaxValue, zMax = float.MinValue;
        int bx0 = w, by0 = h, bx1 = -1, by1 = -1;
        List<float> lums = [];
        for (int p = 0; p < w * h; p++)
            if (on[p])
            {
                zMin = MathF.Min(zMin, z[p]);
                zMax = MathF.Max(zMax, z[p]);
                lums.Add(lab[p * 3]);
                bx0 = Math.Min(bx0, p % w);
                bx1 = Math.Max(bx1, p % w);
                by0 = Math.Min(by0, p / w);
                by1 = Math.Max(by1, p / w);
            }
        if (lums.Count < 20 || zMax - zMin < 1)
            return;
        float medL = MathF.Max(Median(lums), 1);
        // distance (en pixels, jusqu'à band) au contour du casque dans la texture : le bord de la visière
        int band = Math.Max(2, (int)(0.012f * w));
        int[] dist = new int[w * h];
        for (int p = 0; p < w * h; p++)
            dist[p] = on[p] ? band + 1 : 0;
        for (int step = 1; step <= band; step++)
            for (int y = by0; y <= by1; y++)
                for (int x = bx0; x <= bx1; x++)
                {
                    int p = y * w + x;
                    if (dist[p] <= step)
                        continue;
                    bool near = (x > 0 && dist[p - 1] == step - 1) || (x < w - 1 && dist[p + 1] == step - 1)
                        || (y > 0 && dist[p - w] == step - 1) || (y < h - 1 && dist[p + w] == step - 1);
                    if (near)
                        dist[p] = step;
                }
        float[] col = new float[w * h * 3];
        for (int y = by0; y <= by1; y++)
            for (int x = bx0; x <= bx1; x++)
            {
                int p = y * w + x;
                if (!on[p])
                    continue;
                float zn = (z[p] - zMin) / (zMax - zMin);
                float k = Math.Clamp(lab[p * 3] / medL, 0.55f, 1.25f);
                // fourrure : bruit doux (deux échelles)
                float fur = 0.86f + 0.10f * Noise(x / (w * 0.004f), y / (h * 0.004f), 3) + 0.04f * Noise(x / (w * 0.0015f), y / (h * 0.0015f), 4);
                // blanc : le bas, le contour (sauf vers le sommet), le pompon
                float rim = dist[p] <= band ? (1 - Smooth(0.45f, 0.6f, zn)) : 0;
                float white = MathF.Max(MathF.Max(1 - Smooth(0.16f, 0.24f, zn), rim), Smooth(0.965f, 0.99f, zn));
                Set(col, p * 3,
                    RedR * k + (WhiteR * fur - RedR * k) * white,
                    RedG * k + (WhiteG * fur - RedG * k) * white,
                    RedB * k + (WhiteB * fur - RedB * k) * white);
            }
        // le bord du bonnet, étendu de deux pixels (le filtrage de la texture y lit aussi)
        for (int pass = 0; pass < 2; pass++)
        {
            bool[] next = (bool[])on.Clone();
            for (int y = Math.Max(0, by0 - 2); y <= Math.Min(h - 1, by1 + 2); y++)
                for (int x = Math.Max(0, bx0 - 2); x <= Math.Min(w - 1, bx1 + 2); x++)
                {
                    int p = y * w + x;
                    if (on[p])
                        continue;
                    float r = 0, g = 0, b = 0;
                    int cnt = 0;
                    for (int dy = -1; dy <= 1; dy++)
                        for (int dx = -1; dx <= 1; dx++)
                        {
                            int xx = x + dx, yy = y + dy;
                            if (xx < 0 || yy < 0 || xx >= w || yy >= h || !on[yy * w + xx])
                                continue;
                            int q = (yy * w + xx) * 3;
                            r += col[q];
                            g += col[q + 1];
                            b += col[q + 2];
                            cnt++;
                        }
                    if (cnt == 0 || (x + 0.5f) / w < fe)
                        continue;
                    Set(col, p * 3, r / cnt, g / cnt, b / cnt);
                    next[p] = true;
                }
            on = next;
        }
        for (int p = 0; p < w * h; p++)
            if (on[p])
                Set(outRgb, p * 3, col[p * 3], col[p * 3 + 1], col[p * 3 + 2]);
    }

    /// <summary>Collier du chien (la bande bleue du cou) : rouge à rayures blanches.</summary>
    private static void Collar(int w, int h, byte[] rgba)
    {
        for (int y = 0; y < h; y++)
            for (int x = 0; x < (int)(0.4f * w); x++)
            {
                int i = (y * w + x) * 4;
                (float hh, float s, float v) = Hsv(rgba[i], rgba[i + 1], rgba[i + 2]);
                if (hh < 88 || hh > 135 || s < 25 || v < 40)
                    continue;
                float k = Math.Clamp(v / 150f, 0.6f, 1.15f);
                bool stripe = ((int)(((float)y / h + (float)x / w * 0.5f) * 40)) % 2 == 0;
                float r = stripe ? WhiteR : RedR, g = stripe ? WhiteG : RedG, b = stripe ? WhiteB : RedB;
                rgba[i] = (byte)Math.Clamp(r * k, 0, 255);
                rgba[i + 1] = (byte)Math.Clamp(g * k, 0, 255);
                rgba[i + 2] = (byte)Math.Clamp(b * k, 0, 255);
            }
    }

    private static float Smooth(float a, float b, float t)
    {
        float x = Math.Clamp((t - a) / (b - a), 0, 1);
        return x * x * (3 - 2 * x);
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
            float[] from = a;
            Parallel.For(0, h, y =>
            {
                float sum = 0;
                for (int x = -r; x <= r; x++)
                    sum += from[y * w + Math.Clamp(x, 0, w - 1)];
                for (int x = 0; x < w; x++)
                {
                    t[y * w + x] = sum / (2 * r + 1);
                    sum += from[y * w + Math.Min(x + r + 1, w - 1)] - from[y * w + Math.Max(x - r, 0)];
                }
            });
            float[] o = new float[w * h];
            Parallel.For(0, w, x =>
            {
                float sum = 0;
                for (int y = -r; y <= r; y++)
                    sum += t[Math.Clamp(y, 0, h - 1) * w + x];
                for (int y = 0; y < h; y++)
                {
                    o[y * w + x] = sum / (2 * r + 1);
                    sum += t[Math.Min(y + r + 1, h - 1) * w + x] - t[Math.Max(y - r, 0) * w + x];
                }
            });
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
