using OpenFD.Fire;
using OpenFD.Game;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using SN = System.Numerics;

namespace OpenFD.MG;

// liaison d'eau : un camion à lance garé à portée d'une bouche d'incendie (ResupplyRadius, 20 m) est relié à elle par une
// ligne de petites flèches vertes posées sur le sol, de la bouche vers le camion, qui défilent doucement ; de même un camion
// dans le rayon d'action d'un camion-citerne du même agent (30 m), de la citerne vers lui ;
// un pompier « canon » est relié de même à son camion, par des flèches bleues
public sealed partial class OpenFDGame
{
    // débogage (touche D) : portée où chaque pompier repère un feu (vert), portée de propagation de chaque feu (orange)
    private bool _debugAi = Environment.GetEnvironmentVariable("FD3_DEBUG_IA") != null;
    private void RenderDebugCircles()
    {
        if (!_debugAi || _map || _session == null)
            return;
        float px = MathF.Max(1, _scale);
        void Circle(SN.Vector3 c, float r, SN.Vector4 col)
        {
            SN.Vector2? prev = null;
            const int N = 48;
            for (int i = 0; i <= N; i++)
            {
                float a = i * MathF.Tau / N;
                SN.Vector2? q = Project(c + new SN.Vector3(MathF.Cos(a) * r, MathF.Sin(a) * r, 10));
                if (q is { } cur && prev is { } p0)
                    _ui.Line(p0.X, p0.Y, cur.X, cur.Y, col, 1.5f * px);
                prev = q;
            }
        }
        // grille de marche autour du point visé : croix rouge = case interdite à un pompier ordinaire
        if (_session.Grid is { } g)
        {
            (int tx, int ty) = g.CellOf(_target);
            for (int cy = ty - 25; cy <= ty + 25; cy++)
                for (int cx = tx - 25; cx <= tx + 25; cx++)
                {
                    if (!g.Inside(cx, cy) || _session.Units.WalkableCell(cx, cy))
                        continue;
                    float x = (cx + 0.5f) * OpenFD.Formats.Grid.CellSize, y = (cy + 0.5f) * OpenFD.Formats.Grid.CellSize, z = _session.Units.GroundZ(new(x, y)) + 12;
                    if (Project(new(x - 35, y - 35, z)) is { } a && Project(new(x + 35, y + 35, z)) is { } b)
                        _ui.Line(a.X, a.Y, b.X, b.Y, new SN.Vector4(1f, 0.15f, 0.1f, 0.6f), 1.5f * px);
                    if (Project(new(x - 35, y + 35, z)) is { } c && Project(new(x + 35, y - 35, z)) is { } d)
                        _ui.Line(c.X, c.Y, d.X, d.Y, new SN.Vector4(1f, 0.15f, 0.1f, 0.6f), 1.5f * px);
                }
        }
        foreach (Fire.HotPoint h in _session.Fire.HotPoints.Where(h => h.IsBurning))
            Circle(h.Position, FireWorld.SpreadRadiusFactor * h.Class.LightingRange, new SN.Vector4(1f, 0.55f, 0.1f, 0.7f));
        // unités : seulement celles qui sont choisies (sinon trop de cercles)
        foreach (Unit u in _session.Units.Active.Where(u => !u.IsVehicle && u.Nozzle != null && !u.Unconscious && _sel.Contains(u)))
        {
            float reach = MathF.Max(150, u.Nozzle!.RangeMax) + UnitManager.ExtraStandoff;
            Circle(u.Position, reach * MathF.Max(1, UnitManager.AutoAttackRange), new SN.Vector4(0.3f, 1f, 0.4f, 0.8f));   // il y va de lui-même
            Circle(u.Position, reach, new SN.Vector4(0.3f, 1f, 0.4f, 0.35f));                                              // il arrose d'où il est
        }
        // véhicules à lance : ils arrosent d'eux-mêmes les feux entre la portée minimale et la portée maximale de leur lance,
        // tout autour (ceux de l'angle de la lance d'abord, traits clairs ; les autres après une manœuvre)
        foreach (Unit v in _session.Units.Active.Where(v => v.IsVehicle && v.Nozzle != null && !v.Destroyed && _sel.Contains(v)))
        {
            SN.Vector4 col = new SN.Vector4(0.3f, 0.75f, 1f, 0.8f);
            Circle(v.Position, v.Nozzle!.RangeMax, col);
            Circle(v.Position, v.Nozzle.RangeMin, col with { W = 0.35f });
            foreach (float side in new[] { -1f, 1f })
            {
                float a = v.Heading + side * UnitManager.CannonAngle;
                SN.Vector3 dir = new SN.Vector3(MathF.Cos(a), MathF.Sin(a), 0);
                SN.Vector3 z = new SN.Vector3(0, 0, 12);
                if (Project(v.Position + z + dir * v.Nozzle.RangeMin) is { } p0 && Project(v.Position + z + dir * v.Nozzle.RangeMax) is { } p1)
                    _ui.Line(p0.X, p0.Y, p1.X, p1.Y, col with { W = 0.5f }, 1.5f * MathF.Max(1, _scale));
            }
        }
    }

    // corde du grappin : de l'accroche en haut du mur jusqu'aux mains du grimpeur
    private void RenderRopes()
    {
        if (_map || _session == null)
            return;
        float px = MathF.Max(1, _scale);
        // corde : pendant la montée (accrochée en haut du mur, côté montée), puis pendant la descente (accrochée en haut du
        // mur, côté descente : au-dessus de la case où il descend) ; pas pendant qu'il est debout en haut
        foreach (Unit u in _session.Units.Active.Where(u => (u.Climb is ClimbPhase.Climb or ClimbPhase.Descend || u.Climb == ClimbPhase.Launch && u.ClimbTimer >= 1.2f)))
        {
            SN.Vector3 anchor = u.ClimbAnchor;
            if (u.Climb == ClimbPhase.Descend)
            {
                SN.Vector2 wall = new SN.Vector2(u.ClimbAnchor.X, u.ClimbAnchor.Y);
                SN.Vector2 back = new SN.Vector2(u.ClimbWall.X, u.ClimbWall.Y) - wall;   // vers le côté de la montée
                back = back.LengthSquared() > 1 ? SN.Vector2.Normalize(back) : SN.Vector2.UnitX;
                SN.Vector2 edge = new SN.Vector2(u.ClimbTo.X, u.ClimbTo.Y) + back * 40;   // le bord du mur, au-dessus de l'arrivée
                anchor = new SN.Vector3(edge, u.ClimbAnchor.Z);
            }
            SN.Vector3 hand = PoseOf(u, u.Position, u.Heading).p + new SN.Vector3(0, 0, 140);
            if (Project(anchor) is not { } a || Project(hand) is not { } b)
                continue;
            _ui.Line(a.X, a.Y, b.X, b.Y, new SN.Vector4(0.1f, 0.08f, 0.05f, 0.85f), 3 * px);
            _ui.Line(a.X, a.Y, b.X, b.Y, new SN.Vector4(0.82f, 0.72f, 0.5f, 1f), 1.6f * px);
        }
    }

    private void RenderSupplyLinks(float time)
    {
        // tuyaux en 3D (option Gameplay.EnableHoses) : ils remplacent les flèches
        if (_map || _session == null || HosesOn)
            return;
        SN.Vector4 green = new SN.Vector4(0.25f, 1f, 0.35f, 0.95f);
        SN.Vector4 greenShade = new SN.Vector4(0, 0.15f, 0, 0.6f);
        foreach (Unit v in _session.Units.Active.Where(u => u.IsVehicle && (u.Nozzle is { InfiniteReserve: false } || (u.Nozzle == null && u.TankMax > 0)) && !u.Moving))
        {
            SN.Vector2 vp = new SN.Vector2(v.Position.X, v.Position.Y);
            bool hydrant = false;
            foreach (SupplyPoint sp in _session.Units.Supplies)
            {
                if (sp.Agent != UnitManager.SupplyAgentOf(v))
                    continue;
                SN.Vector2 hp = new SN.Vector2(sp.Position.X, sp.Position.Y);
                float d = SN.Vector2.Distance(vp, hp);
                if (d > sp.Radius || d < 50)
                    continue;
                Chevrons(hp, vp, 200, green, greenShade, time);
                hydrant = true;
            }
            // sans bouche d'incendie à portée : le camion-citerne (ou le bateau-pompe) qui le ravitaille, de lui vers le camion
            if (!hydrant && _session.Units.VehicleDonor(v) is { } donor)
            {
                SN.Vector2 dp = new SN.Vector2(donor.Position.X, donor.Position.Y);
                if (SN.Vector2.Distance(dp, vp) > 300)
                    Chevrons(dp, vp, 200, green, greenShade, time);
            }
        }
        // pompier « canon » : flèches bleues du camion qui l'alimente jusqu'à lui
        SN.Vector4 blue = new SN.Vector4(0.3f, 0.6f, 1f, 0.95f);
        SN.Vector4 blueShade = new SN.Vector4(0, 0.05f, 0.2f, 0.6f);
        foreach (Unit u in _session.Units.Active.Where(u => u.IsCanon && u.FeedTruck != null))
        {
            SN.Vector2 tp = new SN.Vector2(u.FeedTruck!.Position.X, u.FeedTruck.Position.Y), up = new SN.Vector2(u.Position.X, u.Position.Y);
            if (SN.Vector2.Distance(tp, up) > 150)
                Chevrons(tp, up, 60, blue, blueShade, time);
        }
    }

    /// <summary>Ligne de petits chevrons posés sur le sol, de <paramref name="from"/> vers <paramref name="to"/>, qui défilent doucement.</summary>
    private void Chevrons(SN.Vector2 from, SN.Vector2 to, float endMargin, SN.Vector4 color, SN.Vector4 shade, float time)
    {
        float px = MathF.Max(1, _scale);
        float d = SN.Vector2.Distance(from, to);
        SN.Vector2 dir = (to - from) / d;
        // hauteur du sol attendue le long de la ligne : de celle du départ à celle de l'arrivée
        float z0 = _session!.Units.GroundZ(from), z1 = _session.Units.GroundZ(to);
        Formats.Grid? grid = _session.Grid;
        const float Step = 110f, Margin = 60f;
        float off = (time * 120f) % Step;
        for (float t = Margin + off; t < d - endMargin; t += Step)
        {
            SN.Vector2 c = from + dir * t;
            float zg = _session.Units.GroundZ(c);
            // pas de flèche sur un toit ou dans un bâtiment : seulement au niveau du sol, hors des cases fermées
            if (MathF.Abs(zg - (z0 + (z1 - z0) * t / d)) > 80)
                continue;
            if (grid != null)
            {
                (int gx, int gy) = grid.CellOf(new SN.Vector3(c, 0));
                if (grid.Inside(gx, gy) && _session.Units.IsBlocked(grid.Index(gx, gy)))
                    continue;
            }
            float z = zg + 15;
            // chevron : pointe vers l'arrivée
            SN.Vector2 tip = c + dir * 30;
            SN.Vector2 side = new SN.Vector2(-dir.Y, dir.X) * 22;
            SN.Vector2 back = c - dir * 10;
            if (Project(new(tip, z)) is not { } a || Project(new(back + side, z)) is not { } b || Project(new(back - side, z)) is not { } e)
                continue;
            _ui.Line(b.X, b.Y, a.X, a.Y, shade, 4 * px);
            _ui.Line(e.X, e.Y, a.X, a.Y, shade, 4 * px);
            _ui.Line(b.X, b.Y, a.X, a.Y, color, 2.2f * px);
            _ui.Line(e.X, e.Y, a.X, a.Y, color, 2.2f * px);
        }
    }

    /// <summary>
    /// Unités choisies : un cercle vert (le contour seulement) posé à plat sur le sol, autour de chacune. Dessiné en 3D avec
    /// le tampon de profondeur : la partie du cercle qui passe sous ou derrière un véhicule (ou un mur) reste cachée.
    /// </summary>
    private BasicEffect? _ringFx;
    private readonly StreamVertices<VertexPositionColor> _ringStream = new();
    private void RenderSelectionRings(Matrix viewProj)
    {
        SN.Vector3? selector = PadSelectorGround();   // manette : le sélecteur, au centre de l'écran
        if (_map || _session == null || _cineOn || (_sel.Count == 0 && selector == null))
            return;
        _ringFx ??= new BasicEffect(GraphicsDevice) { LightingEnabled = false, VertexColorEnabled = true, TextureEnabled = false };
        _ringFx.World = Matrix.Identity;
        _ringFx.View = Matrix.Identity;
        _ringFx.Projection = viewProj;
        const int N = 48;
        List<VertexPositionColor> v = new List<VertexPositionColor>();
        List<(SN.Vector3 c, float r)> rings = _sel.Where(u => !u.OnBoard && !u.Hidden)
            .Select(u => (new SN.Vector3(u.Position.X, u.Position.Y, u.Position.Z + 8), u.IsVehicle ? VehicleRingRadius(u.Model) : 75f)).ToList();
        if (selector is { } sp)
            rings.Add((sp, 90f));
        foreach ((SN.Vector3 c, float r) in rings)
        {
            // épaisseur : environ 2,5 pixels à l'écran, quel que soit le zoom (liseré sombre de 1,5 pixel de chaque côté)
            if (Project(c) is not { } pc || Project(c + new SN.Vector3(100, 0, 0)) is not { } pa || Project(c + new SN.Vector3(0, 100, 0)) is not { } pb)
                continue;
            float perUnit = MathF.Max(SN.Vector2.Distance(pa, pc), SN.Vector2.Distance(pb, pc)) / 100;
            if (perUnit < 1e-4f)
                continue;
            float px = MathF.Max(1, _scale) / perUnit;
            void Band(float r0, float r1, float dz, Color col)
            {
                for (int i = 0; i < N; i++)
                {
                    float a0 = i * MathF.Tau / N, a1 = (i + 1) * MathF.Tau / N;
                    Vector3 i0 = new Vector3(c.X + MathF.Cos(a0) * r0, c.Y + MathF.Sin(a0) * r0, c.Z + dz), o0 = new Vector3(c.X + MathF.Cos(a0) * r1, c.Y + MathF.Sin(a0) * r1, c.Z + dz);
                    Vector3 i1 = new Vector3(c.X + MathF.Cos(a1) * r0, c.Y + MathF.Sin(a1) * r0, c.Z + dz), o1 = new Vector3(c.X + MathF.Cos(a1) * r1, c.Y + MathF.Sin(a1) * r1, c.Z + dz);
                    v.Add(new(i0, col));
                    v.Add(new(o0, col));
                    v.Add(new(o1, col));
                    v.Add(new(i0, col));
                    v.Add(new(o1, col));
                    v.Add(new(i1, col));
                }
            }
            Band(r - 2.75f * px, r + 2.75f * px, 0, new Color(0, 0, 0, 120));
            Band(r - 1.25f * px, r + 1.25f * px, 1.5f, new Color(64, 255, 77, 242));
        }
        if (v.Count == 0)
            return;
        GraphicsDevice gd = GraphicsDevice;
        gd.DepthStencilState = DepthStencilState.DepthRead;
        gd.BlendState = BlendState.NonPremultiplied;
        gd.RasterizerState = RasterizerState.CullNone;
        foreach (EffectPass pass in _ringFx.CurrentTechnique.Passes)
        {
            pass.Apply();
            _ringStream.Draw(gd, v.ToArray(), 0, v.Count / 3);
        }
        gd.DepthStencilState = DepthStencilState.Default;
        gd.BlendState = BlendState.Opaque;
    }

    // rayon du cercle d'un véhicule : un peu plus que la moitié de sa longueur (d'après son modèle)
    private readonly Dictionary<string, float> _ringRadius = new();
    private float VehicleRingRadius(string? model)
    {
        if (model == null)
            return 450;
        if (_ringRadius.TryGetValue(model, out float r))
            return r;
        r = 450;
        try
        {
            SN.Vector2 mn = new(float.MaxValue), mx = new(float.MinValue);
            foreach (SceneAssets.Node part in _assets.ModelParts(model))
            {
                OpenFD.Formats.Mesh m = _assets.LoadMesh(_mission, part.Mesh, null).Mesh;
                for (int i = 0; i < m.VertexCount; i++)
                {
                    SN.Vector3 v = SN.Vector3.Transform(new SN.Vector3(m.Positions[3 * i], m.Positions[3 * i + 1], m.Positions[3 * i + 2]), part.World);
                    mn = SN.Vector2.Min(mn, new(v.X, v.Y));
                    mx = SN.Vector2.Max(mx, new(v.X, v.Y));
                }
            }
            if (mn.X < mx.X)
                r = Math.Clamp(0.55f * MathF.Max(mx.X - mn.X, mx.Y - mn.Y), 200, 900);
        }
        catch (Exception)
        {
            // modèle illisible : rayon par défaut
        }
        return _ringRadius[model] = r;
    }

    /// <summary>Feu sous la souris : un rond rouge plein, de 16 pixels, au pied des flammes.</summary>
    private void RenderFireHover()
    {
        if (_map || _session == null || _cineOn)
            return;
        Microsoft.Xna.Framework.Input.MouseState ms = PointerState();
        if ((ms.X < 0 || ms.Y < 0 || ms.X >= _winW || ms.Y >= _winH) && Environment.GetEnvironmentVariable("FD3_SURVOL_FEU") == null)
            return;
        // essai (captures) : FD3_SURVOL_FEU → le feu le plus proche du centre de la vue
        HotPoint? hov = Environment.GetEnvironmentVariable("FD3_SURVOL_FEU") != null
            ? _session.Fire.HotPoints.Where(x => x.IsBurning).OrderBy(x => SN.Vector2.Distance(new(x.Position.X, x.Position.Y), new(_target.X, _target.Y))).FirstOrDefault()
            : FireAt(ms.X, ms.Y);
        if (hov is not { } h)
            return;
        // posé à plat sur le sol, vu en perspective comme une tache du décor ; taille réglée pour faire environ
        // 16 pixels de large à l'écran, quel que soit le zoom
        SN.Vector3 c = h.Position + new SN.Vector3(0, 0, 4);
        if (Project(c) is not { } p || Project(c + new SN.Vector3(100, 0, 0)) is not { } px || Project(c + new SN.Vector3(0, 100, 0)) is not { } py)
            return;
        SN.Vector2 ax = (px - p) / 100, ay = (py - p) / 100;
        float perUnit = MathF.Max(ax.Length(), ay.Length());
        if (perUnit < 1e-4f)
            return;
        float world = 8 * MathF.Max(1, _scale) / perUnit;   // rayon au sol, en unités du jeu
        _ui.DiscOnPlane(p.X, p.Y, ax * world * 1.15f, ay * world * 1.15f, new SN.Vector4(0, 0, 0, 0.45f));   // liseré sombre
        _ui.DiscOnPlane(p.X, p.Y, ax * world, ay * world, new SN.Vector4(0.95f, 0.1f, 0.08f, 0.9f));
    }

    private Texture2D? _electricTex;
    private bool _electricTried;

    /// <summary>
    /// Éclairs du jeu d'origine (« electric10 » : quatre éclairs bleus sur une image de 2 × 2, celle de son effet
    /// Gfx\Effect\electric1) ; null s'il manque (les arcs dessinés en traits servent alors).
    /// </summary>
    private Texture2D? ElectricTex()
    {
        if (_electricTried)
            return _electricTex;
        _electricTried = true;
        _electricTex = TexOf("electric10");
        if (_electricTex == null && _files.TryRead("Gfx\\Effect\\Shaders\\electric10.dds") is { } b)
            _electricTex = Tex.Dds(GraphicsDevice, b);
        return _electricTex;
    }

    /// <summary>
    /// Feux électriques sous tension : des éclairs apparaissent au hasard autour du foyer, chacun une demi-seconde, sans arrêt
    /// jusqu'à ce que le courant soit coupé : les images de l'effet du jeu (ElectricTex), qui crépitent (une autre des quatre
    /// toutes les 0,08 s) ; sans elles, des arcs bleu-gris dessinés en traits.
    /// </summary>
    private void RenderElectricArcs()
    {
        if (_map || _session == null)
            return;
        float px = MathF.Max(1, _scale);
        double time = _session.Time + (_paused ? 0 : Math.Clamp(_owed, 0, 1) * Session.Dt);
        if (ElectricTex() is { } tex)
        {
            RenderElectricSprites(tex, time);
            return;
        }
        foreach (HotPoint h in _session.Fire.HotPoints.Where(h => h.Electrified))
        {
            for (int k = 0; k < 4; k++)
            {
                // chaque « emplacement » d'arc tire un nouvel arc toutes les 0,5 s, décalé des autres
                double phase = time / 0.5 + k * 0.37 + (h.Id % 7) * 0.13;
                long slot = (long)Math.Floor(phase);
                System.Random rnd = new System.Random(unchecked((int)(h.Id * 7919 + k * 104729 + slot * 31)));
                if (rnd.NextDouble() < 0.35)
                    continue;   // pas d'arc cette fois-ci : apparitions irrégulières
                float a0 = (float)(rnd.NextDouble() * MathF.Tau), a1 = a0 + (float)(rnd.NextDouble() - 0.5) * 2.4f;
                float r0 = 40 + (float)rnd.NextDouble() * 140, r1 = 60 + (float)rnd.NextDouble() * 160;
                SN.Vector3 from = h.Position + new SN.Vector3(MathF.Cos(a0) * r0, MathF.Sin(a0) * r0, 10 + (float)rnd.NextDouble() * 220);
                SN.Vector3 to = h.Position + new SN.Vector3(MathF.Cos(a1) * r1, MathF.Sin(a1) * r1, 10 + (float)rnd.NextDouble() * 220);
                // ligne brisée : 7 segments, déviés au hasard (moins aux extrémités)
                const int N = 7;
                SN.Vector2? prev = null;
                float grey = (float)rnd.NextDouble();
                SN.Vector4 core = SN.Vector4.Lerp(new SN.Vector4(0.55f, 0.75f, 1f, 1f), new SN.Vector4(0.82f, 0.85f, 0.9f, 1f), grey);
                SN.Vector4 glow = new SN.Vector4(0.3f, 0.5f, 1f, 0.35f);
                for (int i = 0; i <= N; i++)
                {
                    float t = (float)i / N, j = MathF.Sin(t * MathF.PI) * 45;
                    SN.Vector3 q = SN.Vector3.Lerp(from, to, t) + new SN.Vector3((float)(rnd.NextDouble() - 0.5) * j * 2, (float)(rnd.NextDouble() - 0.5) * j * 2, (float)(rnd.NextDouble() - 0.5) * j * 2);
                    SN.Vector2? cur = Project(q);
                    if (cur is { } c && prev is { } b)
                    {
                        _ui.Line(b.X, b.Y, c.X, c.Y, glow, 5 * px);
                        _ui.Line(b.X, b.Y, c.X, c.Y, core, 1.6f * px);
                    }
                    prev = cur;
                }
            }
        }
    }

    /// <summary>Éclairs en images (electric10) autour des foyers sous tension, à la place des arcs en traits.</summary>
    private void RenderElectricSprites(Texture2D tex, double time)
    {
        int hw = tex.Width / 2, hh = tex.Height / 2;
        foreach (HotPoint h in _session!.Fire.HotPoints.Where(h => h.Electrified))
        {
            for (int k = 0; k < 4; k++)
            {
                // chaque emplacement tire un nouvel éclair toutes les 0,5 s, décalé des autres (comme les arcs en traits)
                double phase = time / 0.5 + k * 0.37 + (h.Id % 7) * 0.13;
                long slot = (long)Math.Floor(phase);
                float life = (float)(phase - slot);
                System.Random rnd = new System.Random(unchecked((int)(h.Id * 7919 + k * 104729 + slot * 31)));
                if (rnd.NextDouble() < 0.35)
                    continue;   // pas d'éclair cette fois-ci : apparitions irrégulières
                float a = (float)(rnd.NextDouble() * MathF.Tau), r = 30 + (float)rnd.NextDouble() * 150;
                SN.Vector3 at = h.Position + new SN.Vector3(MathF.Cos(a) * r, MathF.Sin(a) * r, 40 + (float)rnd.NextDouble() * 170);
                float size = 140 + (float)rnd.NextDouble() * 120;   // cm
                float rot = (float)(rnd.NextDouble() - 0.5) * 1.2f;
                int first = rnd.Next(4);
                // taille à l'écran d'après la distance à la caméra (profondeur w) : un point voisin projeté tout contre la
                // caméra donnait un éclair immense, qui couvrait la vue d'un flash bleu
                SN.Vector4 c = SN.Vector4.Transform(new SN.Vector4(at, 1), _viewProj);
                if (_map || c.W < 300)
                    continue;   // derrière la caméra ou presque contre elle
                SN.Vector2 p = new((c.X / c.W * 0.5f + 0.5f) * _fbW, (1 - (c.Y / c.W * 0.5f + 0.5f)) * _fbH);
                float perM = 100 * _proj.M22 * 0.5f * _fbH / c.W;   // pixels pour 1 m à cette distance
                if (perM < 0.5f)
                    continue;
                // crépitement : une autre des quatre images toutes les 0,08 s ; apparition et disparition rapides
                int frame = (first + (int)(life * 0.5 / 0.08)) % 4;
                Rectangle src = new Rectangle(frame % 2 * hw, frame / 2 * hh, hw, hh);
                float alpha = MathF.Min(1, MathF.Min(life, 1 - life) * 8);
                float w = size / 100 * perM;
                // jamais plus grand qu'un tiers de l'écran ; hors de l'écran : rien
                if (w > _fbH / 3f || p.X < -w || p.X > _fbW + w || p.Y < -w || p.Y > _fbH + w)
                    continue;
                _ui.ImageRotated(tex, p.X, p.Y, w, w, src, new SN.Vector4(1, 1, 1, alpha), rot);
            }
        }
    }
}
