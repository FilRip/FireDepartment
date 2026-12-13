using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

using OpenFD.Fire;
using OpenFD.Game;

using SN = System.Numerics;

namespace OpenFD.MG;

// toits par bâtiment : le toit d'un bâtiment disparaît (pour de bon) dès qu'un pompier y entre, ou s'approche d'une de
// ses portes ouverte ou cassée (ou l'ouvre). La touche T enlève ou remet tous les toits (essais).
// Bâtiment = maillages du décor regroupés quand l'un est presque entièrement dans l'emprise de l'autre
// (London : « Bank_fasad », « Bank_fasad_ROOF », « Bank_ROOM… », « roof_bank_glass » forment la banque).
public sealed partial class OpenFDGame
{
    private sealed class Building
    {
        public SN.Vector2 Min, Max;
        public float MinZ = float.MaxValue;
        public readonly List<string> Nodes = [];
        public bool Open;
        public bool HasRooms;
        /// <summary>
        /// Salle souterraine avec, au-dessus, ce qui est en surface (Maidan : « Room6 » sous la place de la statue) : en plus
        /// du toit habituel, la tranche entre le sol et la hauteur d'étage (le dallage de la place) part quand un pompier est
        /// dessous, sous terre (SurfaceOpen) ; pas quand il marche dessus.
        /// </summary>
        public bool Underground;
        public bool SurfaceOpen;
    }
    private readonly List<Building> _buildings = [];
    private readonly Dictionary<string, int> _nodeBuilding = new(StringComparer.OrdinalIgnoreCase);
    private int _curBuilding = -1;
    private float _roofCheck;

    // bld : bâtiment du toit ; -(bld + 2) : tranche de surface au-dessus d'une salle souterraine (voir Building.Underground) ;
    // -(LinkBase + n) : posé sur un toit nommé (voir _roofLinks), montré tant que les deux le sont
    private bool RoofShown(int bld)
    {
        if (bld <= -LinkBase)
        {
            int n = -bld - LinkBase;
            if (n >= _roofLinks.Count)
                return _roofs;
            (int own, int cover) = _roofLinks[n];
            return RoofShown(own) && RoofShown(cover);
        }
        return _roofs && (bld <= -2
            ? !(-bld - 2 < _buildings.Count && _buildings[-bld - 2].SurfaceOpen)
            : !(bld >= 0 && bld < _buildings.Count && _buildings[bld].Open));
    }

    // ---- ce qui est posé sur un toit nommé (« Bank_fasad_ROOF » de London : les paraboles de « bank_Roof_items ») -------
    // Le jeu n'a qu'un étage : tout ce qui dépasse la hauteur d'étage au-dessus de l'emprise d'un toit nommé part avec ce
    // toit (en plus de partir avec son propre bâtiment). Emprise : cases de la grille sous le haut du toit.
    private const int LinkBase = 100000;
    private int[] _coverOf = Array.Empty<int>();      // case → bâtiment du toit nommé au-dessus (−1 : aucun)
    private readonly List<(int own, int cover)> _roofLinks = [];
    private readonly Dictionary<(int own, int cover), int> _roofLinkIds = [];

    /// <summary>Emprise des toits nommés : cases dont le centre est sous un triangle du toit situé au-dessus de la hauteur d'étage.</summary>
    private void FindRoofCovers(string mission, IReadOnlyList<SceneAssets.Node> scenery)
    {
        _roofLinks.Clear();
        _roofLinkIds.Clear();
        if (_session.Grid is not { } g)
        {
            _coverOf = Array.Empty<int>();
            return;
        }
        const float Cell = OpenFD.Formats.Grid.CellSize;
        _coverOf = Enumerable.Repeat(-1, g.Width * g.Height).ToArray();
        int cells = 0;
        foreach (SceneAssets.Node n in scenery)
        {
            if (!n.Mesh.EndsWith("_ROOF", StringComparison.OrdinalIgnoreCase) || !_nodeBuilding.TryGetValue(n.Mesh, out int bld))
                continue;
            Formats.Mesh m;
            try
            {
                m = _assets.LoadMesh(mission, n.Mesh, null).Mesh;
            }
            catch (Exception)
            {
                continue;
            }
            for (int k = 0; k + 2 < m.Indices.Length; k += 3)
            {
                SN.Vector3 a = P(m, (int)m.Indices[k], n.World), b = P(m, (int)m.Indices[k + 1], n.World), c = P(m, (int)m.Indices[k + 2], n.World);
                SN.Vector3 mid = (a + b + c) / 3;
                // seulement le haut du toit (pas la place de Maidan, au niveau du sol, au-dessus d'une salle souterraine)
                if (mid.Z < MathF.Max(0, GroundAt(mid.X, mid.Y)) + RoofCut)
                    continue;
                int x0 = Math.Max(0, (int)(MathF.Min(a.X, MathF.Min(b.X, c.X)) / Cell)), x1 = Math.Min(g.Width - 1, (int)(MathF.Max(a.X, MathF.Max(b.X, c.X)) / Cell));
                int y0 = Math.Max(0, (int)(MathF.Min(a.Y, MathF.Min(b.Y, c.Y)) / Cell)), y1 = Math.Min(g.Height - 1, (int)(MathF.Max(a.Y, MathF.Max(b.Y, c.Y)) / Cell));
                for (int y = y0; y <= y1; y++)
                    for (int x = x0; x <= x1; x++)
                    {
                        int i = y * g.Width + x;
                        if (_coverOf[i] >= 0 || !InTri(new SN.Vector2((x + 0.5f) * Cell, (y + 0.5f) * Cell), new Vector3(a.X, a.Y, 0), new Vector3(b.X, b.Y, 0), new Vector3(c.X, c.Y, 0)))
                            continue;
                        _coverOf[i] = bld;
                        cells++;
                    }
            }
        }
        if (cells > 0)
            Console.WriteLine($"Emprise des toits nommés : {cells} case(s) (ce qui est posé dessus part avec eux)");
        // essais (captures) : FD3_OUVRIR_TOIT=nom → toits retirés au départ (London : Bank_fasad_ROOF)
        if (Environment.GetEnvironmentVariable("FD3_OUVRIR_TOIT") is { Length: > 0 } open)
            foreach (string nm in open.Split(','))
                if (_nodeBuilding.TryGetValue(nm, out int ob))
                    _buildings[ob].Open = true;
    }

    private static SN.Vector3 P(Formats.Mesh m, int i, SN.Matrix4x4 w) => SN.Vector3.Transform(new SN.Vector3(m.Positions[3 * i], m.Positions[3 * i + 1], m.Positions[3 * i + 2]), w);

    /// <summary>Toit nommé au-dessus de ce point (son bâtiment), ou −1.</summary>
    private int CoverAt(float x, float y)
    {
        if (_coverOf.Length == 0 || _session.Grid is not { } g)
            return -1;
        (int cx, int cy) = g.CellOf(new SN.Vector3(x, y, 0));
        return g.Inside(cx, cy) && _coverOf.Length == g.Width * g.Height ? _coverOf[g.Index(cx, cy)] : -1;
    }

    /// <summary>Numéro de toit d'un morceau à montrer tant que son bâtiment et le toit nommé au-dessus le sont.</summary>
    private int RoofLink(int own, int cover)
    {
        if (cover < 0 || cover == own || own <= -LinkBase)
            return own;
        if (!_roofLinkIds.TryGetValue((own, cover), out int id))
        {
            id = -(LinkBase + _roofLinks.Count);
            _roofLinks.Add((own, cover));
            _roofLinkIds[(own, cover)] = id;
        }
        return id;
    }

    /// <summary>Bâtiment dont le toit s'efface pièce par pièce (carte des pièces) plutôt que d'un coup.</summary>
    private bool RoofByRoom(int bld) => false;   // (ancien essai : toit effacé pièce par pièce ; remplacé par les couvercles noirs)

    // ---- couvercles noirs des pièces (« …_ROOMn_MASK » du décor), comme le jeu d'origine -----------------------------
    // Le toit part d'un bloc (script ou pompier qui entre) ; chaque pièce que l'on ne peut pas encore atteindre reste
    // couverte de son couvercle noir. Pièces : zones de cases libres de la grille séparées par les murs et les ouvertures.
    // Une pièce est atteinte quand on y arrive depuis un pompier en passant par des portes ouvertes ou cassées, ou par
    // des gravats (même intacts) ; une porte fermée arrête. London, cinéma : la porte d'entrée découvre le couloir, la
    // porte de gauche les pièces de gauche, la troisième la salle.
    private int[] _roomOf = Array.Empty<int>();       // case → pièce (−1 : mur, ouverture, ou dehors)
    private bool[] _roomOpen = Array.Empty<bool>();
    private int[] _openingAt = Array.Empty<int>();    // case → indice de l'ouverture qui l'occupe (−1 : aucune)

    private void FindRooms()
    {
        if (_session.Grid is not { } g)
            return;
        int w = g.Width, h = g.Height, n = w * h;
        _openingAt = Enumerable.Repeat(-1, n).ToArray();
        IReadOnlyList<Opening> ops = _session.Units.Openings;
        for (int k = 0; k < ops.Count; k++)
            if (!ops[k].IsWindow && ops[k].OnGround)
                foreach (int c in ops[k].Cells)
                    if (c >= 0 && c < n)
                        _openingAt[c] = k;
        _roomOf = Enumerable.Repeat(-1, n).ToArray();
        List<List<int>> comps = [];
        Queue<int> q = new Queue<int>();
        for (int s0 = 0; s0 < n; s0++)
        {
            if (_roomOf[s0] != -1 || _session.Units.IsBlocked(s0) || _openingAt[s0] >= 0 || g.ZoneA[s0] == 0)
                continue;
            List<int> comp = [];
            int id = comps.Count;
            _roomOf[s0] = id;
            q.Enqueue(s0);
            while (q.Count > 0)
            {
                int c = q.Dequeue();
                comp.Add(c);
                int cx = c % w, cy = c / w;
                foreach ((int dx, int dy) in new[] { (1, 0), (-1, 0), (0, 1), (0, -1) })
                {
                    int nx = cx + dx, ny = cy + dy;
                    if (nx < 0 || ny < 0 || nx >= w || ny >= h)
                        continue;
                    int k2 = ny * w + nx;
                    if (_roomOf[k2] != -1 || _session.Units.IsBlocked(k2) || _openingAt[k2] >= 0 || g.ZoneA[k2] == 0)
                        continue;
                    _roomOf[k2] = id;
                    q.Enqueue(k2);
                }
            }
            comps.Add(comp);
        }
        // une pièce : petite zone fermée, posée dans un bâtiment du décor (le dehors, lui, touche le bord ou est immense)
        const float Cell = OpenFD.Formats.Grid.CellSize;
        int rooms = 0;
        for (int id = 0; id < comps.Count; id++)
        {
            List<int> comp = comps[id];
            bool border = comp.Any(c => c % w == 0 || c / w == 0 || c % w == w - 1 || c / w == h - 1);
            SN.Vector2 centre = new SN.Vector2((float)comp.Average(c => c % w + 0.5) * Cell, (float)comp.Average(c => c / w + 0.5) * Cell);
            Building? b = border || comp.Count > n / 20 ? null
                : _buildings.Where(b => !RoofOnly(b) && Inside(centre, b.Min, b.Max, 0)).OrderBy(b => (b.Max.X - b.Min.X) * (b.Max.Y - b.Min.Y)).FirstOrDefault();
            if (b == null)
            {
                foreach (int c in comp)
                    _roomOf[c] = -1;
                continue;
            }
            // le bâtiment, et tout toit posé au-dessus (« …_ROOF » seul, parapet…), s'effacent pièce par pièce
            foreach (Building over in _buildings.Where(o => Inside(centre, o.Min, o.Max, 0)))
                over.HasRooms = true;
            rooms++;
        }
        _roomOpen = new bool[comps.Count];
        // essais (captures) : FD3_OUVRIR_PORTES=nom1,nom2 ouvre ces portes au départ
        if (Environment.GetEnvironmentVariable("FD3_OUVRIR_PORTES") is { } names)
            foreach (string nm in names.Split(','))
                foreach (Opening o in ops.Where(o => o.Name.Equals(nm.TrimStart('!'), StringComparison.OrdinalIgnoreCase)))
                    o.State = nm.StartsWith('!') ? OpeningState.Broken : OpeningState.Open;   // « !nom » : cassée
        // essais (captures) : FD3_ALLUMER=préfixe → allume au départ les foyers dont le nom commence ainsi
        if (Environment.GetEnvironmentVariable("FD3_ALLUMER") is { Length: > 0 } fire)
            foreach (HotPoint hp in _session.Fire.HotPoints.Where(hp => hp.Name.StartsWith(fire, StringComparison.OrdinalIgnoreCase)))
                _session.Fire.Ignite(hp, hp.Class.IntensityMax);
        if (rooms == 0)
            return;
        Console.WriteLine($"Pièces : {rooms} dans {_buildings.Count(b => b.HasRooms)} bâtiment(s)");
    }

    /// <summary>Pièces que les pompiers peuvent atteindre : portes fermées = arrêt ; portes ouvertes, cassées et gravats = passage.</summary>
    private void UpdateRoomRoofs()
    {
        if (_roomOf.Length == 0 || _session.Grid is not { } g)
            return;
        int w = g.Width, h = g.Height, n = w * h;
        IReadOnlyList<Opening> ops = _session.Units.Openings;
        bool[] seen = new bool[n];
        Queue<int> q = new Queue<int>();
        foreach (Unit u in _session.Units.Active.Where(u => !u.IsVehicle))
        {
            (int cx, int cy) = g.CellOf(u.Position);
            if (g.Inside(cx, cy) && !seen[g.Index(cx, cy)])
            {
                seen[g.Index(cx, cy)] = true;
                q.Enqueue(g.Index(cx, cy));
            }
        }
        bool changed = false;
        while (q.Count > 0)
        {
            int c = q.Dequeue();
            if (_roomOf[c] >= 0 && !_roomOpen[_roomOf[c]])
            {
                _roomOpen[_roomOf[c]] = true;
                changed = true;
            }
            int cx = c % w, cy = c / w;
            foreach ((int dx, int dy) in new[] { (1, 0), (-1, 0), (0, 1), (0, -1) })
            {
                int nx = cx + dx, ny = cy + dy;
                if (nx < 0 || ny < 0 || nx >= w || ny >= h)
                    continue;
                int k = ny * w + nx;
                if (seen[k] || g.ZoneA[k] == 0)
                    continue;
                int o = _openingAt[k];
                if (o >= 0)
                {
                    // gravats : on découvre ce qu'il y a derrière avant de les dégager ; porte : seulement ouverte ou cassée
                    if (!ops[o].IsObstacle && ops[o].State == OpeningState.Closed)
                        continue;
                }
                else if (_session.Units.IsBlocked(k))
                    continue;
                seen[k] = true;
                q.Enqueue(k);
            }
        }
        if (changed)
            foreach (RoomLid lid in _lids.Where(l => l.Shown && l.Rooms.Count > 0 && l.Rooms.Any(r => _roomOpen[r])))
                lid.Shown = false;   // une de ses pièces atteinte (la grille coupe parfois une pièce en deux) : le couvercle part
        // couvercle sans pièce reconnue : il part quand un pompier passe dessous
        foreach (RoomLid lid in _lids.Where(l => l.Shown && l.Rooms.Count == 0))
            if (_session.Units.Active.Any(u => !u.IsVehicle && Inside(new(u.Position.X, u.Position.Y), lid.Min, lid.Max, -50)))
                lid.Shown = false;
        // couvercle lié à des pièces, mais qui couvre aussi des couloirs (Eurotunnel : « GROUND_MASK » noircit tous les
        // tunnels, et les wagons sont ses pièces) : il part aussi quand un pompier est dessous, sous l'un de ses triangles
        foreach (RoomLid lid in _lids.Where(l => l.Shown && l.Rooms.Count > 0))
            if (_session.Units.Active.FirstOrDefault(u => !u.IsVehicle && u.Position.Z < lid.MaxZ && UnderLid(lid, new(u.Position.X, u.Position.Y))) is { } under)
            {
                lid.Shown = false;
                Console.WriteLine($"Couvercle retiré ({under.Name} dessous) : {lid.Name}");
            }
    }

    /// <summary>Ce point (vu de dessus) est sous l'un des triangles du couvercle.</summary>
    private static bool UnderLid(RoomLid lid, SN.Vector2 p)
    {
        if (!Inside(p, lid.Min, lid.Max, 0))
            return false;
        for (int t = 0; t + 2 < lid.Flat.Length; t += 3)
        {
            SN.Vector2 a = lid.Flat[t];
            SN.Vector2 b = lid.Flat[t + 1];
            SN.Vector2 c = lid.Flat[t + 2];
            float d1 = (p.X - b.X) * (a.Y - b.Y) - (a.X - b.X) * (p.Y - b.Y);
            float d2 = (p.X - c.X) * (b.Y - c.Y) - (b.X - c.X) * (p.Y - c.Y);
            float d3 = (p.X - a.X) * (c.Y - a.Y) - (c.X - a.X) * (p.Y - a.Y);
            bool neg = d1 < 0 || d2 < 0 || d3 < 0;
            bool pos = d1 > 0 || d2 > 0 || d3 > 0;
            if (!(neg && pos))
                return true;
        }
        return false;
    }

    private readonly HashSet<uint> _revealedWindows = [];

    /// <summary>
    /// Fenêtre cassée : on découvre ce qu'il y a derrière (Mriya, House_02 : la pièce à backdraft s'attaque de dehors) —
    /// les pièces de part et d'autre perdent leur couvercle noir, et le toit du bâtiment part.
    /// </summary>
    private void RevealBrokenWindows()
    {
        foreach (Opening o in _session.Units.Openings.Where(o => o.IsWindow && o.State == OpeningState.Broken && !_revealedWindows.Contains(o.Id)))
        {
            _revealedWindows.Add(o.Id);
            SN.Vector2 c = new SN.Vector2(o.Center.X, o.Center.Y);
            // pièces autour de la fenêtre (le mur fait une ou deux cases d'épaisseur)
            if (_roomOf.Length > 0 && _session.Grid is { } g)
            {
                (int cx, int cy) = g.CellOf(o.Center);
                for (int dy = -3; dy <= 3; dy++)
                    for (int dx = -3; dx <= 3; dx++)
                        if (g.Inside(cx + dx, cy + dy) && _roomOf[g.Index(cx + dx, cy + dy)] is int r and >= 0)
                            _roomOpen[r] = true;
                foreach (RoomLid lid in _lids.Where(l => l.Shown && l.Rooms.Any(r => _roomOpen[r])))
                    lid.Shown = false;
            }
            // couvercle dont le bord passe par la fenêtre (la fenêtre est dans le mur, au bord du couvercle)
            foreach (RoomLid lid in _lids.Where(l => l.Shown && Inside(c, l.Min, l.Max, 120)))
                lid.Shown = false;
            // toit du bâtiment : le plus petit toit qui couvre la fenêtre (« House_02_ROOF », pas le toit du hangar
            // qui couvre tout), et le bâtiment de plusieurs maillages qui la contient (pas un groupe géant)
            float Area(Building b) => (b.Max.X - b.Min.X) * (b.Max.Y - b.Min.Y);
            List<Building> around = _buildings.Where(b => Inside(c, b.Min, b.Max, 150)).ToList();
            Building? roof = around.Where(RoofOnly).OrderBy(Area).FirstOrDefault(b => b.Nodes.Any(n => n.Contains("ROOF", StringComparison.OrdinalIgnoreCase)) || b.MinZ > o.Center.Z + 150);
            Building? group = around.Where(b => !RoofOnly(b) && Area(b) <= 0.25f * _gridW * _gridH).OrderBy(Area).FirstOrDefault();
            foreach (Building? b in new[] { roof, group })
            {
                if (b == null || b.Open)
                    continue;
                b.Open = true;
                Log($"Toit retiré (fenêtre cassée : {o.Name}) : {b.Nodes[0]}");
                Console.WriteLine($"Toit retiré (fenêtre cassée : {o.Name}) : {b.Nodes[0]}");
            }
        }
    }

    private sealed class RoomLid
    {
        public required string Name;
        public required VertexBuffer Vb;
        public required int Tris;
        public SN.Vector2 Min, Max;
        /// <summary>Hauteur la plus haute du couvercle.</summary>
        public float MaxZ = float.MinValue;
        /// <summary>Ses triangles vus de dessus (x, y), trois points par triangle.</summary>
        public SN.Vector2[] Flat = Array.Empty<SN.Vector2>();
        public readonly List<int> Rooms = [];
        public bool Shown = true;
        /// <summary>Objet posé qui porte ce couvercle (0 : décor de la mission).</summary>
        public uint Owner;
    }
    private readonly List<RoomLid> _lids = [];
    private BasicEffect? _lidFx;

    /// <summary>Charge les couvercles noirs et repère les pièces que chacun recouvre (cases dont le centre est sous lui).</summary>
    private void LoadLids(string mission)
    {
        foreach (RoomLid l in _lids)
            l.Vb.Dispose();
        _lids.Clear();
        _revealedWindows.Clear();
        _lidFx ??= new BasicEffect(GraphicsDevice) { LightingEnabled = false, VertexColorEnabled = false, TextureEnabled = false, DiffuseColor = Vector3.Zero };
        foreach (SceneAssets.Node node in _assets.Masks(mission))
        {
            try
            {
                AddLid(node.Mesh, _assets.LoadMesh(mission, node.Mesh, null).Mesh, node.World, 0);
            }
            catch
            {
            }
        }
        if (_lids.Count > 0)
            Console.WriteLine($"Couvercles des pièces : {_lids.Count} ({_lids.Count(l => l.Rooms.Count > 0)} liés à une pièce de la grille)");
    }

    /// <summary>Un couvercle noir : ses triangles (en coordonnées du monde) et les pièces de la grille qu'il recouvre.</summary>
    private void AddLid(string name, Formats.Mesh m, SN.Matrix4x4 world, uint owner)
    {
        Formats.Grid? g = _session.Grid;
        const float Cell = OpenFD.Formats.Grid.CellSize;
        if (m.Indices.Length < 3)
            return;
        VertexPosition[] v = new VertexPosition[m.Indices.Length];
        SN.Vector2 mn = new(float.MaxValue), mx = new(float.MinValue);
        for (int k = 0; k < m.Indices.Length; k++)
        {
            int i = (int)m.Indices[k];
            SN.Vector3 p = SN.Vector3.Transform(new SN.Vector3(m.Positions[3 * i], m.Positions[3 * i + 1], m.Positions[3 * i + 2]), world);
            v[k] = new VertexPosition(new Vector3(p.X, p.Y, p.Z + 2));
            mn = SN.Vector2.Min(mn, new(p.X, p.Y));
            mx = SN.Vector2.Max(mx, new(p.X, p.Y));
        }
        VertexBuffer vb = new VertexBuffer(GraphicsDevice, VertexPosition.VertexDeclaration, v.Length, BufferUsage.WriteOnly);
        vb.SetData(v);
        RoomLid lid = new RoomLid { Name = name, Vb = vb, Tris = v.Length / 3, Min = mn, Max = mx, Owner = owner };
        lid.Flat = v.Select(p => new SN.Vector2(p.Position.X, p.Position.Y)).ToArray();
        lid.MaxZ = v.Max(p => p.Position.Z);
        // pièces dont au moins un tiers des cases est sous le couvercle (vu de dessus)
        if (g != null && _roomOf.Length == g.Width * g.Height)
        {
            Dictionary<int, int> under = [], total = [];
            for (int c = 0; c < _roomOf.Length; c++)
            {
                int r = _roomOf[c];
                if (r < 0)
                    continue;
                total[r] = total.GetValueOrDefault(r) + 1;
                SN.Vector2 cp = new SN.Vector2((c % g.Width + 0.5f) * Cell, (c / g.Width + 0.5f) * Cell);
                if (!Inside(cp, mn, mx, 0))
                    continue;
                for (int t = 0; t + 2 < v.Length; t += 3)
                    if (InTri(cp, v[t].Position, v[t + 1].Position, v[t + 2].Position))
                    {
                        under[r] = under.GetValueOrDefault(r) + 1;
                        break;
                    }
            }
            foreach ((int r, int cnt) in under)
                if (cnt * 3 >= total[r])
                    lid.Rooms.Add(r);
        }
        _lids.Add(lid);
        if (Environment.GetEnvironmentVariable("FD3_DEBUG_COUVERCLES") != null)
            Console.WriteLine($"  couvercle {lid.Name} ({mn.X:0},{mn.Y:0})-({mx.X:0},{mx.Y:0}) pièces [{string.Join(", ", lid.Rooms)}]");
    }

    /// <summary>
    /// Couvercles noirs des objets posés (modèle avec un nœud « …_MASK », comme le toit du hangar de Mriya, ou le masque
    /// de toit de l'éditeur) : comme ceux du décor ; ENT_SetVisibility sur l'objet les cache ou les remontre.
    /// </summary>
    private void LoadPlacedLids(string mission, IEnumerable<SceneAssets.Placed> placed)
    {
        Dictionary<string, uint> ids = new(StringComparer.OrdinalIgnoreCase);
        foreach (Formats.LevelObject o in _session.Level.Objects)
            ids.TryAdd(o.Name, o.Id);
        int before = _lids.Count;
        foreach (SceneAssets.Placed p in placed)
        {
            List<SceneAssets.Node> masks;
            try
            {
                masks = _assets.ModelMasks(p.Model);
            }
            catch
            {
                continue;
            }
            foreach (SceneAssets.Node node in masks)
            {
                try
                {
                    AddLid(node.Mesh, _assets.LoadMesh(mission, node.Mesh, "gfx").Mesh, node.World * p.World, ids.GetValueOrDefault(p.Name));
                }
                catch
                {
                }
            }
        }
        if (_lids.Count > before)
            Console.WriteLine($"Couvercles des objets posés : {_lids.Count - before}");
    }

    private static bool InTri(SN.Vector2 p, Vector3 a, Vector3 b, Vector3 c)
    {
        float d1 = (p.X - b.X) * (a.Y - b.Y) - (a.X - b.X) * (p.Y - b.Y);
        float d2 = (p.X - c.X) * (b.Y - c.Y) - (b.X - c.X) * (p.Y - c.Y);
        float d3 = (p.X - a.X) * (c.Y - a.Y) - (c.X - a.X) * (p.Y - a.Y);
        bool neg = d1 < 0 || d2 < 0 || d3 < 0, pos = d1 > 0 || d2 > 0 || d3 > 0;
        return !(neg && pos);
    }

    /// <summary>Couvercles noirs encore en place (sous le toit tant qu'il est là).</summary>
    private void RenderLids(Matrix viewProj)
    {
        if (_lidFx == null || _lids.Count == 0 || _map)
            return;
        GraphicsDevice gd = GraphicsDevice;
        _lidFx.World = Matrix.Identity;
        _lidFx.View = Matrix.Identity;
        _lidFx.Projection = viewProj;
        gd.DepthStencilState = DepthStencilState.Default;
        gd.BlendState = BlendState.Opaque;
        gd.RasterizerState = RasterizerState.CullNone;
        foreach (RoomLid lid in _lids.Where(l => l.Shown && !(l.Owner != 0 && Host?.Visibility.TryGetValue(l.Owner, out bool vis) == true && !vis)))
        {
            gd.SetVertexBuffer(lid.Vb);
            foreach (EffectPass pass in _lidFx.CurrentTechnique.Passes)
            {
                pass.Apply();
                gd.DrawPrimitives(PrimitiveType.TriangleList, 0, lid.Tris);
            }
        }
    }

    /// <summary>
    /// Toit nommé de la pièce : « …_ROOF » lui-même, ou une pièce « &lt;salle&gt;_R_&lt;nom&gt; » quand « &lt;salle&gt;_ROOF » existe
    /// (Maidan : la coupole « M_Parn_01_R_Kupol » au-dessus de la salle ronde, avec « M_Parn_01_ROOF »), ou un toit nommé
    /// en russe, « Krisha… » (« крыша », le toit : Lab, « Krisha_opa », le toit en pente du premier couloir du bâtiment
    /// central ; coupé à hauteur d'étage comme le reste, il restait en entier : le sol pris pour la coupure est le plus
    /// haut des cases voisines, celui des murs de 7 et 10 m qui bordent ce couloir étroit). Null sinon.
    /// </summary>
    private string? NamedRoof(string mesh)
    {
        if (mesh.EndsWith("_ROOF", StringComparison.OrdinalIgnoreCase) || mesh.StartsWith("Krisha", StringComparison.OrdinalIgnoreCase))
            return mesh;
        System.Text.RegularExpressions.Match m = System.Text.RegularExpressions.Regex.Match(mesh, @"^(.+)_R_[^_]+$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if (!m.Success)
            return null;
        string roof = m.Groups[1].Value + "_ROOF";
        return _roofNames.Contains(roof) ? roof : null;
    }

    /// <summary>Noms des toits « …_ROOF » du décor de la mission (pour NamedRoof).</summary>
    private readonly HashSet<string> _roofNames = new(StringComparer.OrdinalIgnoreCase);

    private void FindBuildings(string mission, IReadOnlyList<SceneAssets.Node> scenery)
    {
        _roofNames.Clear();
        foreach (SceneAssets.Node n in scenery)
            if (n.Mesh.EndsWith("_ROOF", StringComparison.OrdinalIgnoreCase))
                _roofNames.Add(n.Mesh);
        _buildings.Clear();
        _nodeBuilding.Clear();
        List<(string name, SN.Vector2 min, SN.Vector2 max)> boxes = [];
        Dictionary<string, float> zmin = new(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, float> zmax = new(StringComparer.OrdinalIgnoreCase);
        foreach (SceneAssets.Node n in scenery)
        {
            if (System.Text.RegularExpressions.Regex.IsMatch(n.Mesh, @"^(FGD_|GROUND|Tile_ground)", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                continue;
            try
            {
                Formats.Mesh m = _assets.LoadMesh(mission, n.Mesh, null).Mesh;
                SN.Vector2 mn = new(float.MaxValue), mx = new(float.MinValue);
                for (int i = 0; i < m.VertexCount; i++)
                {
                    SN.Vector3 v = SN.Vector3.Transform(new SN.Vector3(m.Positions[3 * i], m.Positions[3 * i + 1], m.Positions[3 * i + 2]), n.World);
                    mn = SN.Vector2.Min(mn, new(v.X, v.Y));
                    mx = SN.Vector2.Max(mx, new(v.X, v.Y));
                    zmin[n.Mesh] = MathF.Min(zmin.TryGetValue(n.Mesh, out float z0) ? z0 : float.MaxValue, v.Z);
                    zmax[n.Mesh] = MathF.Max(zmax.TryGetValue(n.Mesh, out float z1) ? z1 : float.MinValue, v.Z);
                }
                if (mn.X < mx.X)
                    boxes.Add((n.Mesh, mn, mx));
            }
            catch { }
        }
        // regroupement : l'emprise de l'un recouvre au moins 60 % de celle de l'autre
        int[] parent = Enumerable.Range(0, boxes.Count).ToArray();
        float mapArea = _session.Grid is { } gg ? gg.Width * gg.Height * OpenFD.Formats.Grid.CellSize * OpenFD.Formats.Grid.CellSize : float.MaxValue;
        int Find(int i)
        {
            while (parent[i] != i)
                i = parent[i] = parent[parent[i]];
            return i;
        }
        float Area(SN.Vector2 a, SN.Vector2 b) => MathF.Max(0, b.X - a.X) * MathF.Max(0, b.Y - a.Y);
        for (int i = 0; i < boxes.Count; i++)
            for (int j = i + 1; j < boxes.Count; j++)
            {
                (string name, SN.Vector2 min, SN.Vector2 max) a = boxes[i];
                (string name, SN.Vector2 min, SN.Vector2 max) b = boxes[j];
                // un toit nommé « …_ROOF » reste seul : il ne part que quand un pompier est dessous (pas dès qu'il est dans
                // l'emprise de tout un groupe : la place de Maidan couvre presque toute la carte)
                if (NamedRoof(a.name) != null || NamedRoof(b.name) != null)
                    continue;
                // maillage géant (couloirs et escalators de Maidan sur toute la carte) : il n'avale pas les autres
                if (MathF.Max(Area(a.min, a.max), Area(b.min, b.max)) > 0.25f * mapArea)
                    continue;
                float inter = Area(SN.Vector2.Max(a.min, b.min), SN.Vector2.Min(a.max, b.max));
                float small = MathF.Min(Area(a.min, a.max), Area(b.min, b.max));
                if (small > 0 && inter >= 0.6f * small)
                    parent[Find(i)] = Find(j);
            }
        // pièce d'un toit nommé (coupole de Maidan) : avec son toit, elle part en même temps que lui
        for (int i = 0; i < boxes.Count; i++)
        {
            string? roof = NamedRoof(boxes[i].name);
            if (roof == null || roof.Equals(boxes[i].name, StringComparison.OrdinalIgnoreCase))
                continue;
            int r = boxes.FindIndex(x => x.name.Equals(roof, StringComparison.OrdinalIgnoreCase));
            if (r >= 0)
                parent[Find(i)] = Find(r);
        }
        Dictionary<int, int> ids = [];
        for (int i = 0; i < boxes.Count; i++)
        {
            int r = Find(i);
            if (!ids.TryGetValue(r, out int id))
            {
                ids[r] = id = _buildings.Count;
                _buildings.Add(new Building { Min = new(float.MaxValue), Max = new(float.MinValue) });
            }
            Building b = _buildings[id];
            b.Min = SN.Vector2.Min(b.Min, boxes[i].min);
            b.Max = SN.Vector2.Max(b.Max, boxes[i].max);
            b.Nodes.Add(boxes[i].name);
            if (zmin.TryGetValue(boxes[i].name, out float bz))
                b.MinZ = MathF.Min(b.MinZ, bz);
            _nodeBuilding[boxes[i].name] = id;
        }
        // salle souterraine et sa surface (pas un groupe géant : les couloirs de Maidan sous toute la carte)
        foreach (Building b in _buildings.Where(b => !RoofOnly(b) && (b.Max.X - b.Min.X) * (b.Max.Y - b.Min.Y) <= 0.25f * mapArea))
        {
            bool below = b.Nodes.Any(n => zmax.TryGetValue(n, out float hi) && hi <= 20 && zmin.TryGetValue(n, out float lo) && lo < -150);
            bool above = b.Nodes.Any(n => zmin.TryGetValue(n, out float lo) && lo >= -20 && zmax.TryGetValue(n, out float hi) && hi > 50);
            b.Underground = below && above;
        }
        foreach (Building b in _buildings.Where(b => b.Nodes.Count > 1))
            Console.WriteLine($"Bâtiment : {string.Join(", ", b.Nodes.Take(6))}{(b.Nodes.Count > 6 ? "…" : "")} ({b.Min.X:0},{b.Min.Y:0})-({b.Max.X:0},{b.Max.Y:0}){(b.Underground ? " · souterrain : la surface part quand un pompier est dessous" : "")}");
    }

    /// <summary>Emprise d'un objet posé en hauteur (2,2 m au moins au-dessus du sol, 4 m² au moins vu de dessus), sinon null.</summary>
    private (SN.Vector2 min, SN.Vector2 max, float zmin)? OverheadBox(SceneAssets.MeshAsset a, SN.Matrix4x4 w)
    {
        Formats.Mesh m = a.Mesh;
        if (m.VertexCount == 0)
            return null;
        SN.Vector2 mn = new(float.MaxValue), mx = new(float.MinValue);
        float zmin = float.MaxValue;
        for (int i = 0; i < m.VertexCount; i++)
        {
            SN.Vector3 v = SN.Vector3.Transform(new SN.Vector3(m.Positions[3 * i], m.Positions[3 * i + 1], m.Positions[3 * i + 2]), w);
            mn = SN.Vector2.Min(mn, new(v.X, v.Y));
            mx = SN.Vector2.Max(mx, new(v.X, v.Y));
            zmin = MathF.Min(zmin, v.Z);
        }
        SN.Vector2 c = (mn + mx) / 2;
        float ground = _session.Units.GroundZ(c);
        if (zmin - ground < 220 || (mx.X - mn.X) * (mx.Y - mn.Y) < 40000)
            return null;
        return (mn, mx, zmin);
    }

    /// <summary>Toit seul : une seule pièce, ou seulement un toit nommé et ses pièces (NamedRoof).</summary>
    private bool RoofOnly(Building b) => b.Nodes.Count == 1 || b.Nodes.All(n => NamedRoof(n) != null);

    private static bool Inside(SN.Vector2 p, SN.Vector2 min, SN.Vector2 max, float margin) =>
        p.X >= min.X - margin && p.Y >= min.Y - margin && p.X <= max.X + margin && p.Y <= max.Y + margin;

    /// <summary>Quelques fois par seconde : un pompier dans un bâtiment ou près d'une de ses portes ouvertes en découvre le toit.</summary>
    private void UpdateRoofs(float dt)
    {
        // demandes des scripts (cinématiques : « montrer l'intérieur du hangar »)
        if (Host is { } h)
        {
            // LEV_RoofVisibility / LEV_MaskVisibility : toit d'un bâtiment, ou couvercle noir nommé
            foreach ((string? mesh, bool hidden) in h.RoofRequests)
            {
                foreach (RoomLid lid in _lids.Where(l => l.Name.Equals(mesh, StringComparison.OrdinalIgnoreCase)))
                    lid.Shown = !hidden;
                if (_nodeBuilding.TryGetValue(mesh, out int id))
                    _buildings[id].Open = hidden;
                else
                    foreach (Building b0 in _buildings.Where(b0 => b0.Nodes.Any(n => n.Contains(mesh, StringComparison.OrdinalIgnoreCase))))
                        b0.Open = hidden;
            }
            h.RoofRequests.Clear();
            // toits posés que le script cache ou remontre (ENT_SetVisibility : « angar_roof » de Mriya à l'interrupteur)
            foreach ((uint rid, string rname) in _scriptRoofs)
                if (h.Visibility.TryGetValue(rid, out bool rv) && !rv)
                    foreach (Building b0 in _buildings.Where(b0 => !b0.Open && b0.Nodes.Contains(rname, StringComparer.OrdinalIgnoreCase)))
                        b0.Open = true;
        }
        if ((_roofCheck -= dt) > 0 || _buildings.Count == 0)
            return;
        _roofCheck = 0.25f;
        UpdateRoomRoofs();
        RevealBrokenWindows();
        List<SN.Vector2> men = _session.Units.Active.Where(u => !u.IsVehicle).Select(u => new SN.Vector2(u.Position.X, u.Position.Y)).ToList();
        if (men.Count == 0)
            return;
        // toit seul (place au-dessus d'un souterrain à Maidan, verrière…) : il part quand un pompier passe dessous
        List<SN.Vector3> men3 = _session.Units.Active.Where(u => !u.IsVehicle).Select(u => u.Position).ToList();
        // (de même pour tout maillage seul suspendu au-dessus d'un pompier : verrière, auvent, dalle…)
        // (un toit nommé avec ses pièces, comme la coupole de Maidan, compte comme un toit seul)
        foreach (Building b in _buildings.Where(b => !b.Open && RoofOnly(b)))
            if (men3.Any(p => Inside(new(p.X, p.Y), b.Min, b.Max, 0) && p.Z < b.MinZ - 120))
            {
                b.Open = true;
                Log($"Toit retiré : {b.Nodes[0]}");
            }
        // salle souterraine : un pompier dessous, sous terre (pas celui qui marche sur la place), retire aussi la surface
        foreach (Building b in _buildings.Where(b => b.Underground && !b.SurfaceOpen))
            if (men3.Any(p => Inside(new(p.X, p.Y), b.Min, b.Max, 0) && p.Z < -120))
            {
                b.SurfaceOpen = true;
                b.Open = true;
                Log($"Surface retirée au-dessus d'une salle souterraine : {b.Nodes.First()}");
            }
        List<SN.Vector2> doors = _session.Units.Openings.Where(o => o.OnGround && o.State != OpeningState.Closed)
            .Select(o => new SN.Vector2(o.Center.X, o.Center.Y)).ToList();
        for (int i = 0; i < _buildings.Count; i++)
        {
            Building b = _buildings[i];
            if (b.Open || RoofOnly(b))
                continue;
            // groupe qui couvre une grande partie de la carte (souterrains de Maidan) : être dans son emprise ne veut rien dire
            if ((b.Max.X - b.Min.X) * (b.Max.Y - b.Min.Y) > 0.25f * _gridW * _gridH)
                continue;
            bool inside = men.Any(p => Inside(p, b.Min, b.Max, -200));
            bool atDoor = !inside && doors.Where(d => Inside(d, b.Min, b.Max, 200)).Any(d => men.Any(p => SN.Vector2.Distance(p, d) < 350));
            if (!inside && !atDoor)
                continue;
            b.Open = true;
            Log($"Toit retiré : {b.Nodes.OrderBy(n => n.Contains("ROOM", StringComparison.OrdinalIgnoreCase) || n.Contains("ROOF", StringComparison.OrdinalIgnoreCase) ? 1 : 0).First()}");
        }
    }
}
