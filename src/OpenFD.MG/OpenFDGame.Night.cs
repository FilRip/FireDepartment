using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using OpenFD.Fire;
using OpenFD.Formats;
using OpenFD.Game;
using SN = System.Numerics;

namespace OpenFD.MG;

// Mission jouée de nuit (choix « Normal / Nuit » de l'écran des missions, Settings.NightMode) : une mission de jour devient
// presque noire, éclairée seulement par des lumières posées sur une carte vue de dessus (une texture qui couvre la carte,
// 25 cm par texel), refaite à chaque image et lue par les shaders du décor et des objets (SceneEffect.NightAt) :
//  • les phares des véhicules : deux cônes blancs de 20 m devant eux ;
//  • les pompiers : un cône blanc très fort de 5 m devant eux, qui bouge un peu quand ils marchent ;
//  • les feux : rouge sur 10 m autour (en demi-cercle devant un feu de façade), d'autant plus faible que le feu l'est ;
//  • un feu dans un bâtiment : lueur rouge de 5 m devant ses fenêtres et ses portes ouvertes ou cassées (à moins de 15 m) ;
//  • les lampadaires (« lamp ») et les feux de circulation (« traffic » + « light ») dehors : un rond de lumière au pied ;
//  • dedans : une lampe faible et jaune au plafond (au milieu d'une petite pièce, tous les 10 m dans une grande) et 5 m
//    de lumière blanche autour des lampes (« light »).
// Chaque lumière s'estompe en s'éloignant de sa source. Dans l'alpha de la carte : la hauteur jusqu'où elle éclaire (la plus
// haute des lumières qui se croisent), pour ne pas éclairer les toits au-dessus. Les repères d'action restent comme de jour.
public partial class OpenFDGame
{
    private bool _night;                                  // nuit en cours (mission de jour, choix « Nuit »)
    private bool? _loadNight;                             // partie rechargée ou replay : nuit ou jour comme à l'enregistrement (null : le choix actuel)
    private const float NightTexel = 25f;                 // cm par texel de la carte des lumières
    private RenderTarget2D? _nightRt, _nightRtIn;           // lumières du dehors, du dedans
    private Texture2D? _nightMaskTex;                       // carte du dedans (une case de grille par texel, blanc = dedans)
    private readonly List<(Texture2D tex, SN.Vector2 at, float rot, SN.Vector2 size, SN.Vector2 origin, SN.Vector3 color, float top, int where)> _nightSprites = new();
    private SpriteBatch? _nightBatch;
    private Texture2D? _nightDisc, _nightCone, _nightArc;
    private SN.Vector2 _nightWorld;                       // taille de la carte couverte (cm)
    private bool[] _nightIndoor = Array.Empty<bool>();    // case sous un toit (couverte par le dessus d'un bâtiment) ou dans une pièce
    private float[] _nightGround = Array.Empty<float>();  // sol de chaque case (lu une fois, pour NightMarkIndoor)
    private bool _nightReady;
    private bool _nightBright;                            // dessin en cours d'un repère d'action : comme de jour
    private float _nightDim = 1f;                         // tuyaux, fumée : assombris la nuit
    private float _nightFrameDt = 1 / 60f;                // durée de l'image (marche des pompiers)

    /// <summary>Lumière fixe (lampes, plafonds) : centre, rayon (cm), couleur (intensité comprise), hauteur jusqu'où elle éclaire.</summary>
    private readonly List<(SN.Vector2 at, float radius, SN.Vector3 color, float top, bool inside)> _nightFixed = new();
    /// <summary>Fenêtres et portes : direction du dehors, foyers à l'intérieur à moins de 15 m.</summary>
    private readonly List<(Opening o, SN.Vector2 outward, List<HotPoint> fires)> _nightOpenings = new();
    /// <summary>Feux de façade : direction du dehors (null : rond complet).</summary>
    private readonly Dictionary<HotPoint, SN.Vector2?> _nightWallDir = new();
    private readonly Dictionary<string, (float front, float side)> _nightVehicleSize = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<int, (SN.Vector3 pos, float move)> _nightWalk = new();
    // lampes, lampadaires, feux de circulation : points de leur modèle (pour trouver leur tête, en haut, au bout du bras)
    private readonly Dictionary<string, List<SN.Vector3>> _nightLampPts = new(StringComparer.OrdinalIgnoreCase);
    private Texture2D? _nightSoft, _nightSoftArc;           // formes du feu : s'estompent plus lentement

    private static readonly BlendState NightBlend = new()
    {
        ColorSourceBlend = Blend.One, ColorDestinationBlend = Blend.One, ColorBlendFunction = BlendFunction.Add,
        AlphaSourceBlend = Blend.One, AlphaDestinationBlend = Blend.One, AlphaBlendFunction = BlendFunction.Max,
    };

    /// <summary>Appelé à la fin de LoadSun : la nuit ne se fait que sur une mission de jour (et pas dans l'éditeur).</summary>
    private void DecideNight(bool alreadyNight)
    {
        bool want = _loadNight ?? _settings.NightMode;
        want |= Environment.GetEnvironmentVariable("FD3_NUIT") == "1";
        _night = want && !alreadyNight && !EditorMode;
        _nightReady = false;
        _nightFixed.Clear();
        _nightOpenings.Clear();
        _nightWallDir.Clear();
        _nightWalk.Clear();
        _nightLampPts.Clear();
        _nightIndoor = _night && _session.Grid is { } g ? new bool[g.Width * g.Height] : Array.Empty<bool>();
        _nightGround = Array.Empty<float>();
        _nightDim = _night ? 0.22f : 1f;
        if (!_night)
            return;
        // presque noir, un peu bleuté
        _tint = new SN.Vector3(0.055f, 0.06f, 0.09f);
        _sceneTint = _tint;
        Console.WriteLine("Nuit : mission de jour assombrie, éclairée par les phares, les feux et les lampes");
    }

    /// <summary>Triangle du dessus d'un bâtiment (toit, plafond) : ses cases sont « dedans » (lumières du plafond, lampes).</summary>
    private void NightMarkIndoor(SN.Vector3 a, SN.Vector3 b, SN.Vector3 c)
    {
        if (_nightIndoor.Length == 0 || _session.Grid is not { } g || _nightIndoor.Length != g.Width * g.Height)
            return;
        SN.Vector3 n = SN.Vector3.Cross(b - a, c - a);
        float len = n.Length();
        if (len < 1e-3f || MathF.Abs(n.Z) < 0.7f * len)
            return;   // seulement les faces à plat (toits, plafonds), pas les murs
        const float Cell = Grid.CellSize;
        SN.Vector3 mid = (a + b + c) / 3;
        // au-dessus du sol de la case d'au moins 2 m (un toit où l'on marche n'est pas un plafond)
        bool Over(float x, float y)
        {
            (int cx, int cy) = g.CellOf(new SN.Vector3(x, y, 0));
            int i = g.Index(cx, cy);
            if (_nightGround.Length != _nightIndoor.Length)
            {
                _nightGround = new float[_nightIndoor.Length];
                Array.Fill(_nightGround, float.NaN);
            }
            if (float.IsNaN(_nightGround[i]))
                _nightGround[i] = _session.Units.GroundZ(new SN.Vector2((cx + 0.5f) * Cell, (cy + 0.5f) * Cell));
            return mid.Z > _nightGround[i] + 200;
        }
        (int mx, int my) = g.CellOf(mid);
        if (g.Inside(mx, my) && Over(mid.X, mid.Y))
            _nightIndoor[g.Index(mx, my)] = true;
        int x0 = Math.Max(0, (int)(MathF.Min(a.X, MathF.Min(b.X, c.X)) / Cell)), x1 = Math.Min(g.Width - 1, (int)(MathF.Max(a.X, MathF.Max(b.X, c.X)) / Cell));
        int y0 = Math.Max(0, (int)(MathF.Min(a.Y, MathF.Min(b.Y, c.Y)) / Cell)), y1 = Math.Min(g.Height - 1, (int)(MathF.Max(a.Y, MathF.Max(b.Y, c.Y)) / Cell));
        for (int y = y0; y <= y1; y++)
            for (int x = x0; x <= x1; x++)
                if (!_nightIndoor[g.Index(x, y)] && InTri(new SN.Vector2((x + 0.5f) * Cell, (y + 0.5f) * Cell), new Vector3(a.X, a.Y, 0), new Vector3(b.X, b.Y, 0), new Vector3(c.X, c.Y, 0)) && Over((x + 0.5f) * Cell, (y + 0.5f) * Cell))
                    _nightIndoor[g.Index(x, y)] = true;
    }

    private bool NightIndoorAt(float x, float y)
    {
        if (_session.Grid is not { } g || _nightIndoor.Length != g.Width * g.Height)
            return false;
        (int cx, int cy) = g.CellOf(new SN.Vector3(x, y, 0));
        return g.Inside(cx, cy) && _nightIndoor[g.Index(cx, cy)];
    }

    /// <summary>Direction du dehors autour d'un point (moyenne des directions qui mènent à une case qui n'est pas dedans) ; null : aucune.</summary>
    private SN.Vector2? NightOutward(SN.Vector2 p)
    {
        if (_session.Grid is not { } g)
            return null;
        SN.Vector2 sum = SN.Vector2.Zero;
        int hits = 0;
        for (int i = 0; i < 16; i++)
        {
            SN.Vector2 d = new SN.Vector2(MathF.Cos(i * MathF.Tau / 16), MathF.Sin(i * MathF.Tau / 16));
            foreach (float r in new[] { 150f, 250f })
            {
                SN.Vector2 q = p + d * r;
                (int cx, int cy) = g.CellOf(new SN.Vector3(q, 0));
                if (!g.Inside(cx, cy) || NightIndoorAt(q.X, q.Y))
                    continue;
                sum += d;
                hits++;
            }
        }
        return hits == 0 || sum.LengthSquared() < 1e-4f ? null : SN.Vector2.Normalize(sum);
    }

    /// <summary>Une fois la mission chargée : textures des formes de lumière, lumières fixes, fenêtres et feux de façade.</summary>
    private void PrepareNight()
    {
        _nightReady = true;
        if (_session.Grid is not { } g)
        {
            _night = false;
            return;
        }
        GraphicsDevice gd = GraphicsDevice;
        _nightWorld = new SN.Vector2(g.Width * Grid.CellSize, g.Height * Grid.CellSize);
        int tw = Math.Clamp((int)(_nightWorld.X / NightTexel), 16, 2048), th = Math.Clamp((int)(_nightWorld.Y / NightTexel), 16, 2048);
        _nightRt?.Dispose();
        _nightRtIn?.Dispose();
        _nightRt = new RenderTarget2D(gd, tw, th, false, SurfaceFormat.Color, DepthFormat.None);
        _nightRtIn = new RenderTarget2D(gd, tw, th, false, SurfaceFormat.Color, DepthFormat.None);
        _nightBatch ??= new SpriteBatch(gd);
        _nightDisc ??= NightShape(gd, 128, 128, (u, v) => Falloff(MathF.Sqrt(u * u + v * v)));
        // cône : sommet au bord gauche, au milieu ; 30° de chaque côté, plus faible en s'éloignant et vers ses bords
        float half = 30 * MathF.PI / 180;
        _nightCone ??= NightShape(gd, 256, 256, (u, v) =>
        {
            float x = (u + 1) / 2, y = v / 2;   // x : 0 (sommet) à 1 (bout) ; y : ± 0,5
            if (x <= 0)
                return 0;
            float ang = MathF.Atan2(MathF.Abs(y), x);
            float edge = Math.Clamp((half - ang) / (half * 0.35f), 0, 1);
            float d = MathF.Sqrt(x * x + y * y);
            return (d >= 1 ? 0 : MathF.Pow(1 - d, 1.2f)) * edge * Math.Clamp(x * 6, 0, 1);
        });
        // demi-cercle : centre au bord gauche, au milieu (feu de façade, vers le dehors)
        _nightArc ??= NightShape(gd, 128, 256, (u, v) => Falloff(MathF.Sqrt((u + 1) / 2 * ((u + 1) / 2) + v * v)));
        _nightSoft ??= NightShape(gd, 128, 128, (u, v) => SoftFalloff(MathF.Sqrt(u * u + v * v)));
        _nightSoftArc ??= NightShape(gd, 128, 256, (u, v) => SoftFalloff(MathF.Sqrt((u + 1) / 2 * ((u + 1) / 2) + v * v)));
        // le dedans : les toits et plafonds vus au chargement, et les pièces
        if (_nightIndoor.Length == g.Width * g.Height && _roomOf.Length == _nightIndoor.Length)
            for (int c = 0; c < _roomOf.Length; c++)
                if (_roomOf[c] >= 0)
                    _nightIndoor[c] = true;
        CeilingLights(g);
        _nightMaskTex?.Dispose();
        _nightMaskTex = new Texture2D(gd, g.Width, g.Height);
        _nightMaskTex.SetData(_nightIndoor.Select(b => b ? Color.White : Color.Black).ToArray());
        // essais (captures) : FD3_NUIT_PIECES=1 → toutes les pièces découvertes (pour voir les lampes du plafond)
        if (Environment.GetEnvironmentVariable("FD3_NUIT_PIECES") == "1")
        {
            Array.Fill(_roomOpen, true);
            foreach (RoomLid lid in _lids)
                lid.Shown = false;
        }
        // lampes, lampadaires, feux de circulation (les arbres « …_light… » n'en sont pas)
        foreach (LevelObject o in _session.Level.Objects.Where(o => o.Kind == EntityKind.Placeable && o.HasTransform))
        {
            string cls = o.ClassPath.Replace('/', '\\');
            if (cls.Contains("\\tree\\", StringComparison.OrdinalIgnoreCase))
                continue;
            string name = cls[(cls.LastIndexOf('\\') + 1)..];
            bool lamp = name.Contains("lamp", StringComparison.OrdinalIgnoreCase);
            bool light = name.Contains("light", StringComparison.OrdinalIgnoreCase);
            if (!lamp && !light)
                continue;
            SN.Vector2 at = new SN.Vector2(o.Position.X, o.Position.Y);
            float floor = MathF.Max(GroundAt(at.X, at.Y), -1500);
            bool inside = NightIndoorAt(at.X, at.Y);
            // dehors : la lumière tombe de la tête (en haut, au bout du bras) et éclaire tout ce qui est dessous
            (SN.Vector2 at, float top)? head = inside ? null : NightLampHead(o);
            SN.Vector2 under = head?.at ?? at;
            if (inside)
                _nightFixed.Add((at, 500, new SN.Vector3(1f, 1f, 0.95f) * 0.42f, floor + 350, true));
            else if (light && name.Contains("traffic", StringComparison.OrdinalIgnoreCase))
                _nightFixed.Add((under, 350, new SN.Vector3(1f, 0.2f, 0.12f) * 0.6f, MathF.Max(floor + 450, (head?.top ?? 0) + 50), false));
            else
                _nightFixed.Add((under, 650, new SN.Vector3(1f, 0.9f, 0.7f) * 0.65f, MathF.Max(floor + 550, (head?.top ?? 0) + 50), false));
        }
        // fenêtres et portes : vers le dehors, et les foyers du dedans à moins de 15 m
        List<HotPoint> inner = _session.Fire.HotPoints.Where(h => NightIndoorAt(h.Position.X, h.Position.Y)).ToList();
        foreach (Opening o in _session.Units.Openings.Where(o => !o.IsObstacle))
        {
            SN.Vector2 at = new SN.Vector2(o.Position.X, o.Position.Y);
            if (NightOutward(at) is not { } dir)
                continue;
            List<HotPoint> near = inner.Where(h => SN.Vector2.Distance(new SN.Vector2(h.Position.X, h.Position.Y), at) < 1500).ToList();
            if (near.Count > 0)
                _nightOpenings.Add((o, dir, near));
        }
        foreach (HotPoint h in _session.Fire.HotPoints.Where(h => h.Class.Name.StartsWith("wall", StringComparison.OrdinalIgnoreCase)))
            _nightWallDir[h] = NightOutward(new SN.Vector2(h.Position.X, h.Position.Y));
        if (Environment.GetEnvironmentVariable("FD3_NUIT_LISTE") == "1")
            foreach ((SN.Vector2 at, float radius, SN.Vector3 color, float top, bool inside) in _nightFixed)
                Console.WriteLine($"  lumière {at.X:0},{at.Y:0} r {radius:0} haut {top:0} {(inside ? "dedans" : "dehors")} {color}");
        Console.WriteLine($"Nuit : {_nightFixed.Count} lumière(s) fixe(s), {_nightOpenings.Count} ouverture(s) près d'un foyer, carte {tw}×{th}");
    }

    /// <summary>
    /// Lampes du plafond : chaque zone de cases « dedans » où l'on marche (entre murs et portes) en reçoit une au milieu si
    /// elle tient dans 10 m × 10 m, sinon une tous les 10 m.
    /// </summary>
    private void CeilingLights(Grid g)
    {
        int w = g.Width, h = g.Height, n = w * h;
        if (_nightIndoor.Length != n)
            return;
        bool Open(int c) => _nightIndoor[c] && !_session.Units.IsBlocked(c) && g.ZoneA[c] != 0 && (_openingAt.Length != n || _openingAt[c] < 0);
        int[] comp = Enumerable.Repeat(-1, n).ToArray();
        Queue<int> q = new Queue<int>();
        SN.Vector3 yellow = new SN.Vector3(1f, 0.82f, 0.45f) * 0.2f;
        int id = 0;
        for (int s = 0; s < n; s++)
        {
            if (comp[s] >= 0 || !Open(s))
                continue;
            List<int> cells = new List<int>();
            comp[s] = id;
            q.Enqueue(s);
            while (q.Count > 0)
            {
                int c = q.Dequeue();
                cells.Add(c);
                int cx = c % w, cy = c / w;
                foreach ((int dx, int dy) in new[] { (1, 0), (-1, 0), (0, 1), (0, -1) })
                {
                    int nx = cx + dx, ny = cy + dy;
                    if (nx < 0 || ny < 0 || nx >= w || ny >= h)
                        continue;
                    int k = ny * w + nx;
                    if (comp[k] >= 0 || !Open(k))
                        continue;
                    comp[k] = id;
                    q.Enqueue(k);
                }
            }
            if (cells.Count >= 2)
            {
                int minX = cells.Min(c => c % w), maxX = cells.Max(c => c % w), minY = cells.Min(c => c / w), maxY = cells.Max(c => c / w);
                int sx = maxX - minX + 1, sy = maxY - minY + 1;
                if (sx <= 10 && sy <= 10)
                {
                    // petite pièce : une lampe, à la case de la pièce la plus proche de son milieu
                    float ax = (float)cells.Average(c => c % w), ay = (float)cells.Average(c => c / w);
                    int best = cells.OrderBy(c => (c % w - ax) * (c % w - ax) + (c / w - ay) * (c / w - ay)).First();
                    AddCeiling(g, best, MathF.Max(sx, sy) * 50 + 300, yellow);
                }
                else
                    for (int ly = minY + Math.Min(5, sy / 2); ly <= maxY; ly += 10)
                        for (int lx = minX + Math.Min(5, sx / 2); lx <= maxX; lx += 10)
                        {
                            // la case de la zone la plus proche de ce point (à 3 cases au plus)
                            int best = -1;
                            float bd = 10;
                            for (int dy = -3; dy <= 3; dy++)
                                for (int dx = -3; dx <= 3; dx++)
                                {
                                    int x = lx + dx, y = ly + dy;
                                    if (x < 0 || y < 0 || x >= w || y >= h || comp[y * w + x] != id || dx * dx + dy * dy >= bd)
                                        continue;
                                    bd = dx * dx + dy * dy;
                                    best = y * w + x;
                                }
                            if (best >= 0)
                                AddCeiling(g, best, 750, yellow);
                        }
            }
            id++;
        }
    }

    private void AddCeiling(Grid g, int cell, float radius, SN.Vector3 color)
    {
        SN.Vector2 at = new SN.Vector2((cell % g.Width + 0.5f) * Grid.CellSize, (cell / g.Width + 0.5f) * Grid.CellSize);
        _nightFixed.Add((at, Math.Clamp(radius, 400, 900), color, MathF.Max(GroundAt(at.X, at.Y), -1500) + 350, true));
    }

    private static float Falloff(float d) => d >= 1 ? 0 : (1 - d) * (1 - d);

    // feu : plus étalé (s'estompe moins vite), encore un peu de lumière au bord
    private static float SoftFalloff(float d) => d >= 1 ? 0 : MathF.Pow(1 - d, 0.75f);

    /// <summary>Objet placé : garde les points de son modèle si c'est une lampe, un lampadaire ou un feu de circulation.</summary>
    private void NightCollectLamp(string name, SceneAssets.MeshAsset a, SN.Matrix4x4 w)
    {
        string n = name.ToLowerInvariant();
        if (!n.Contains("lamp") && !n.Contains("light") || n.Contains("tree"))
            return;
        if (!_nightLampPts.TryGetValue(name, out List<SN.Vector3>? pts))
            _nightLampPts[name] = pts = new List<SN.Vector3>();
        Formats.Mesh m = a.Mesh;
        int step = Math.Max(1, m.VertexCount / 400);
        for (int i = 0; i < m.VertexCount; i += step)
            pts.Add(SN.Vector3.Transform(new SN.Vector3(m.Positions[3 * i], m.Positions[3 * i + 1], m.Positions[3 * i + 2]), w));
    }

    /// <summary>Tête d'une lampe : le milieu de ses points les plus hauts (au bout du bras, côté opposé au poteau) et sa hauteur.</summary>
    private (SN.Vector2 at, float top)? NightLampHead(LevelObject o)
    {
        if (!_nightLampPts.TryGetValue(o.Name, out List<SN.Vector3>? pts) || pts.Count == 0)
            return null;
        float zmax = pts.Max(p => p.Z), zmin = pts.Min(p => p.Z);
        float cut = zmax - MathF.Max(30, (zmax - zmin) * 0.25f);
        List<SN.Vector3> high = pts.Where(p => p.Z >= cut).ToList();
        // poteau : la colonne la plus proche de la base de l'objet ; la tête : les points hauts les plus loin de lui
        SN.Vector2 basePt = new SN.Vector2(o.Position.X, o.Position.Y);
        float far = high.Max(p => SN.Vector2.Distance(new SN.Vector2(p.X, p.Y), basePt));
        List<SN.Vector3> head = far > 60 ? high.Where(p => SN.Vector2.Distance(new SN.Vector2(p.X, p.Y), basePt) > far * 0.6f).ToList() : high;
        return (new SN.Vector2(head.Average(p => p.X), head.Average(p => p.Y)), zmax);
    }

    /// <summary>Forme de lumière : f(u, v) de 0 à 1, u et v de −1 à 1 sur l'image ; alpha 1 partout où elle éclaire.</summary>
    private static Texture2D NightShape(GraphicsDevice gd, int w, int h, Func<float, float, float> f)
    {
        Color[] px = new Color[w * h];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                float v = f((x + 0.5f) / w * 2 - 1, (y + 0.5f) / h * 2 - 1);
                px[y * w + x] = v > 0.002f ? new Color(v, v, v, 1f) : new Color(0, 0, 0, 0);
            }
        Texture2D t = new Texture2D(gd, w, h);
        t.SetData(px);
        return t;
    }

    /// <summary>Taille d'un véhicule devant son centre (bout avant) et sur le côté, d'après la forme de son modèle au sol.</summary>
    private (float front, float side) NightVehicleSize(Unit u)
    {
        if (_nightVehicleSize.TryGetValue(u.Model, out (float front, float side) s))
            return s;
        s = (300, 100);
        try
        {
            // le modèle 3D lui-même (pas sa zone de collision, plus grande) : son bout avant, et sa largeur à l'avant
            List<SN.Vector3> pts = new List<SN.Vector3>();
            foreach (SceneAssets.Node part in _assets.ModelParts(u.Model).Where(n => !_assets.WreckParts(u.Model).Any(w => w.Mesh.Equals(n.Mesh, StringComparison.OrdinalIgnoreCase))))
            {
                Formats.Mesh m = _assets.LoadMesh(_mission, part.Mesh, "gfx").Mesh;
                // tourné comme au dessin (ModelYaw : le modèle est en long sur Y), l'avant du véhicule est vers +X
                SN.Matrix4x4 w = part.World * SN.Matrix4x4.CreateRotationZ(ModelYaw);
                for (int i = 0; i < m.VertexCount; i++)
                    pts.Add(SN.Vector3.Transform(new SN.Vector3(m.Positions[3 * i], m.Positions[3 * i + 1], m.Positions[3 * i + 2]), w));
            }
            if (pts.Count > 2)
            {
                float front = pts.Max(p => p.X);
                List<SN.Vector3> nose = pts.Where(p => p.X > front - 60 && p.Z < 200).ToList();
                float side = nose.Count > 0 ? nose.Max(p => MathF.Abs(p.Y)) : pts.Max(p => MathF.Abs(p.Y));
                s = (front, MathF.Max(40, side * 0.7f));
            }
        }
        catch (Exception)
        {
        }
        _nightVehicleSize[u.Model] = s;
        return s;
    }

    /// <summary>Refait la carte des lumières de cette image (avant le dessin de la scène).</summary>
    private void RenderNightMap(float dt)
    {
        if (!_night || _session == null || _menu)
            return;
        if (!_nightReady)
            PrepareNight();
        if (_nightRt == null || _nightRtIn == null || _nightBatch == null || _nightDisc == null || _nightCone == null || _nightArc == null)
            return;
        GraphicsDevice gd = GraphicsDevice;
        _nightSprites.Clear();
        float time = _visTime;
        const int Out = 1, In = 2, Both = 3;
        int where = Out;   // carte où vont les lumières suivantes
        // lumières fixes
        foreach ((SN.Vector2 at, float radius, SN.Vector3 color, float top, bool inside) in _nightFixed)
        {
            where = inside ? In : Out;
            Disc(at, radius, color, top);
        }
        // feux : rouge sur 10 m, d'autant plus faible que le feu l'est (demi-cercle vers le dehors pour un feu de façade)
        foreach (HotPoint h in _session.Fire.HotPoints)
        {
            if (!h.IsBurning)
                continue;
            // même un petit feu éclaire ; plus fort à mesure qu'il grandit, plus faible quand on l'éteint
            float k = 0.3f + 0.7f * Math.Clamp(h.Intensity / MathF.Max(1, h.Class.IntensityMax), 0f, 1f);
            k *= 0.9f + 0.1f * MathF.Sin(time * 11 + h.Id % 17);   // flammes qui vacillent
            SN.Vector3 red = new SN.Vector3(1f, 0.3f, 0.07f) * 0.6f * k;
            SN.Vector2 at = new SN.Vector2(h.Position.X, h.Position.Y);
            bool wall = _nightWallDir.TryGetValue(h, out SN.Vector2? dir);
            where = !wall && NightIndoorAt(at.X, at.Y) ? In : Out;
            if (wall && dir is { } d)
                Shape(_nightSoftArc ?? _nightArc, at, MathF.Atan2(d.Y, d.X), new SN.Vector2(1000, 2000), new SN.Vector2(0, 0.5f), red, h.Position.Z + 300);
            else
                Shape(_nightSoft ?? _nightDisc, at, 0, new SN.Vector2(2000, 2000), new SN.Vector2(0.5f, 0.5f), red, h.Position.Z + 450);
        }
        // feu dans un bâtiment : lueur rouge de 5 m devant les fenêtres et les portes ouvertes ou cassées
        where = Out;
        foreach ((Opening o, SN.Vector2 outward, List<HotPoint> fires) in _nightOpenings)
        {
            if (!o.IsWindow && o.State == OpeningState.Closed)
                continue;
            SN.Vector2 at = new SN.Vector2(o.Position.X, o.Position.Y);
            float k = 0;
            foreach (HotPoint h in fires)
                if (h.IsBurning)
                    k = MathF.Max(k, Math.Clamp(h.Intensity / MathF.Max(1, h.Class.IntensityMax), 0.05f, 1f) * (1 - 0.5f * SN.Vector2.Distance(new SN.Vector2(h.Position.X, h.Position.Y), at) / 1500));
            if (k > 0)
                Disc(at + outward * 250, 500, new SN.Vector3(1f, 0.3f, 0.08f) * 0.45f * k, o.Position.Z + 350);
        }
        // véhicules : deux phares, deux cônes blancs de 20 m devant
        foreach (Unit u in _session.Units.Active)
        {
            SN.Vector2 fwd = new SN.Vector2(MathF.Cos(u.Heading), MathF.Sin(u.Heading));
            SN.Vector2 side = new SN.Vector2(-fwd.Y, fwd.X);
            SN.Vector2 at = new SN.Vector2(u.Position.X, u.Position.Y);
            if (u.IsVehicle)
            {
                if (u.Destroyed || u.Fixed)
                    continue;
                (float front, float half) = NightVehicleSize(u);
                where = NightIndoorAt(at.X, at.Y) ? In : Out;
                foreach (float sgn in new[] { -1f, 1f })
                    Shape(_nightCone, at + fwd * (front - 5) + side * (half * sgn), u.Heading, new SN.Vector2(2000, 2000), new SN.Vector2(0, 0.5f), new SN.Vector3(1f, 0.98f, 0.92f) * 0.75f, u.Position.Z + 300);
                continue;
            }
            if (u.Destroyed)
                continue;
            // pompier : lampe accrochée au vêtement, 5 m devant, qui bouge un peu à la marche
            float moved = 0;
            if (_nightWalk.TryGetValue(u.Id, out (SN.Vector3 pos, float move) prev))
                moved = SN.Vector3.Distance(prev.pos, u.Position) / MathF.Max(1e-3f, dt);
            float walk = Math.Clamp((_nightWalk.TryGetValue(u.Id, out prev) ? prev.move : 0) * 0.85f + (moved > 20 ? 0.15f : 0), 0, 1);
            _nightWalk[u.Id] = (u.Position, walk);
            float sway = walk * (0.13f * MathF.Sin(time * 8.5f + u.Id) + 0.05f * MathF.Sin(time * 17 + u.Id * 3));
            float bob = walk * 0.08f * MathF.Sin(time * 17 + u.Id);
            where = Both;   // sa lampe éclaire devant lui, dedans comme dehors
            Shape(_nightCone, at + fwd * 25 + side * (12 * MathF.Sin(time * 8.5f + u.Id) * walk), u.Heading + sway, new SN.Vector2(500, 500),
                new SN.Vector2(0, 0.5f), SN.Vector3.One * (1.4f + bob), u.Position.Z + 300);
        }
        if (Environment.GetEnvironmentVariable("FD3_NUIT_NOIRE") == "1")
            _nightSprites.Clear();   // essais : la nuit sans aucune lumière
        RenderTargetBinding[] saved = gd.GetRenderTargets();
        foreach ((RenderTarget2D rt, int mask) in new[] { (_nightRt, Out), (_nightRtIn, In) })
        {
            gd.SetRenderTarget(rt);
            gd.Clear(Color.Transparent);
            _nightBatch.Begin(SpriteSortMode.Deferred, NightBlend, SamplerState.LinearClamp, DepthStencilState.None, RasterizerState.CullNone, null, Matrix.CreateScale(1f / NightTexel));
            foreach ((Texture2D tex, SN.Vector2 at, float rot, SN.Vector2 size, SN.Vector2 origin, SN.Vector3 color, float top, int w) in _nightSprites)
            {
                if ((w & mask) == 0)
                    continue;
                Vector4 c = new Vector4(Math.Clamp(color.X / 2, 0, 1), Math.Clamp(color.Y / 2, 0, 1), Math.Clamp(color.Z / 2, 0, 1), Math.Clamp((top + 2000) / 10000, 0, 1));
                _nightBatch.Draw(tex, new Vector2(at.X, at.Y), null, new Color(c), rot, new Vector2(origin.X * tex.Width, origin.Y * tex.Height),
                    new Vector2(size.X / tex.Width, size.Y / tex.Height), SpriteEffects.None, 0);
            }
            _nightBatch.End();
        }
        gd.SetRenderTargets(saved);
        // essais : FD3_NUIT_CARTE=fichier.png → la carte des lumières, enregistrée une fois
        if (Environment.GetEnvironmentVariable("FD3_NUIT_CARTE") is { Length: > 0 } dump && _frame == CaptureAfter)
            using (FileStream fs = File.Create(dump))
                _nightRt.SaveAsPng(fs, _nightRt.Width, _nightRt.Height);

        void Disc(SN.Vector2 at, float radius, SN.Vector3 color, float top) =>
            Shape(_nightDisc!, at, 0, new SN.Vector2(radius * 2, radius * 2), new SN.Vector2(0.5f, 0.5f), color, top);

        void Shape(Texture2D tex, SN.Vector2 at, float rot, SN.Vector2 size, SN.Vector2 origin, SN.Vector3 color, float top) =>
            _nightSprites.Add((tex, at, rot, size, origin, color, top, where));
    }

    /// <summary>Paramètres de nuit des effets pour cette image (carte des lumières, ou rien le jour).</summary>
    private void ApplyNight()
    {
        bool on = _night && _nightRt != null && _nightRtIn != null && _nightMaskTex != null && _nightReady;
        _scene.SetNight(on ? _nightRt : null, on ? _nightRtIn : null, on ? _nightMaskTex : null, _nightWorld.X, _nightWorld.Y);
        _nmFx.SetNight(on ? _nightRt : null, on ? _nightRtIn : null, on ? _nightMaskTex : null, _nightWorld.X, _nightWorld.Y);
        GraphicsDevice.SamplerStates[8] = SamplerState.LinearClamp;
        GraphicsDevice.SamplerStates[9] = SamplerState.LinearClamp;
        GraphicsDevice.SamplerStates[10] = SamplerState.LinearClamp;
    }

    // ---- choix « Normal / Nuit » des écrans de missions (en bas à gauche) ----
    private (float x, float y, float w, float h) NightButtonRect(int i)
    {
        float h = _ui.LineHeight * 1.5f + 6 * _scale, w = 150 * _scale, gap = 8 * _scale, m = CampaignMargin;
        return (m + i * (w + gap), _fbH - m - _ui.LineHeight - 14 * _scale - h, w, h);
    }

    /// <summary>Clic sur « Normal » ou « Nuit » (ou touche N) : gardé dans les réglages.</summary>
    private void NightChoiceInput(KeyboardState k, MouseState m)
    {
        (float mx, float my) = Fb(m.X, m.Y);
        bool click = m.LeftButton == ButtonState.Pressed && _mPrev.LeftButton == ButtonState.Released;
        bool want = _settings.NightMode;
        if (Pressed(k, Keys.N))
            want = !want;
        for (int i = 0; i < 2; i++)
            if (click && Inside(NightButtonRect(i), mx, my))
                want = i == 1;
        if (want == _settings.NightMode)
            return;
        _settings.NightMode = want;
        _settings.Save();
    }

    private void DrawNightChoice()
    {
        (float mx, float my) = Fb(Mouse.GetState().X, Mouse.GetState().Y);
        string[] names = { O("NightNormal"), O("NightDark") };
        for (int i = 0; i < 2; i++)
        {
            (float x, float y, float w, float h) = NightButtonRect(i);
            bool on = (i == 1) == _settings.NightMode;
            bool hover = Inside((x, y, w, h), mx, my);
            _ui.Rect(x, y, w, h, on ? new SN.Vector4(0.85f, 0.35f, 0.1f, 0.95f) : hover ? new SN.Vector4(0.2f, 0.2f, 0.24f, 0.95f) : new SN.Vector4(0.1f, 0.1f, 0.12f, 0.9f));
            _ui.Text(x + (w - _ui.Measure(names[i])) / 2, y + (h - _ui.LineHeight) / 2, names[i], new SN.Vector4(0.93f, 0.92f, 0.9f, 1));
        }
    }
}
