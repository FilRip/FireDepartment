using System.Numerics;

using OpenFD.Fire;
using OpenFD.Formats;

namespace OpenFD.Game;

/// <summary>
/// Recherche de chemin sur la grille de la mission : cases libres ou fermées (murs de la grille, objets posés, cloisons,
/// murs des pièces, portes fermées, véhicules garés, murs à grappin), hauteur du sol, chemin le plus court (A*) lissé,
/// ligne droite libre entre deux points.
/// </summary>
public sealed class PathFind(Session s, SceneAssets assets, Func<string, ClassFile?> classLoader, List<string> log)
{
    private readonly Session _s = s;
    private readonly SceneAssets _assets = assets;
    private readonly Func<string, ClassFile?> _class = classLoader;
    private readonly List<string> _log = log;

    public float Ground(Vector2 p)
    {
        if (_s.Grid is not { } g)
            return 0;
        (int cx, int cy) = g.CellOf(new Vector3(p, 0));
        if (!g.Inside(cx, cy))
            return 0;
        int k = g.Index(cx, cy);
        if (Surface != null && SurfaceWins.Contains(k))
            return Surface[k];
        return Surface != null && !float.IsNaN(Surface[k]) ? MathF.Max(Surface[k], g.GroundHeight[k]) : g.GroundHeight[k];
    }

    // hauteur du sol dessiné, case par case (relevée sur les maillages du décor) ; NaN : celle de la grille
    public float[]? Surface;
    /// <summary>Cases où le sol dessiné l'emporte même sous la grille (bords des portes : la grille y a la hauteur du haut du mur).</summary>
    public readonly HashSet<int> SurfaceWins = [];

    // case libre ; pour un véhicule conduit par le joueur, il faut aussi la place autour (gabarit de 3 × 3 cases)
    public bool Free(int cx, int cy)
    {
        if (Clearance <= 0)
            return FreeCell(cx, cy);
        for (int dx = -Clearance; dx <= Clearance; dx++)
            for (int dy = -Clearance; dy <= Clearance; dy++)
                if (!FreeCell(cx + dx, cy + dy))
                    return false;
        return true;
    }
    /// <summary>Recherche en cours : gabarit autour de la case (véhicule conduit), véhicule qui cherche (ses propres cases restent libres).</summary>
    public int Clearance, SelfId;
    /// <summary>Recherche en cours : véhicule qui suit sa route (ignore les véhicules garés), pompier au grappin (passe les murs à grappin).</summary>
    public bool PathingVehicle, PathingGrapple, PathingLadder;
    /// <summary>Recherche en cours pour un bateau : seulement sur l'eau (Water.cs).</summary>
    public bool PathingBoat;
    /// <summary>Cases d'eau (null : pas d'eau dans la mission).</summary>
    public bool[]? Water;
    /// <summary>Recherche en cours : le pompier peut casser (hache) ou ouvrir une fenêtre fermée pour passer par l'échelle.</summary>
    public bool PathingBreak, PathingUse;
    /// <summary>
    /// Échelles dressées devant une fenêtre : passages directs entre une case au sol et une case de l'étage. Fenêtre
    /// fermée : seulement pour qui peut la casser (breakable) ou l'ouvrir (usable).
    /// </summary>
    public readonly List<(int a, int b, bool closed, bool breakable, bool usable, bool ladder)> Links = [];

    public bool FreeCell(int cx, int cy) => _s.Grid is not { } g || (g.Inside(cx, cy) && g.ZoneA[g.Index(cx, cy)] != 0 && (Blocked.Length == 0 || !Blocked[g.Index(cx, cy)])
        && (Water == null ? !PathingBoat : Water[g.Index(cx, cy)] == PathingBoat)   // l'eau : aux bateaux seulement
        && (PathingVehicle || VehicleBlocked.Length == 0 || VehicleBlocked[g.Index(cx, cy)] == 0 || VehicleBlocked[g.Index(cx, cy)] == SelfId)
        && (Occupied.Length == 0 || Occupied[g.Index(cx, cy)] == 0)   // zone d'occupation posée par le script (Occupations.cs)
        && (SelfId == 0 || VehicleOccupied.Length == 0 || VehicleOccupied[g.Index(cx, cy)] == 0)   // un véhicule : une case de marge en plus
        && (DoorClosed.Length == 0 || !DoorClosed[g.Index(cx, cy)])
        && (PathingGrapple || !IsGrappleCell(g.Index(cx, cy))));   // mur à franchir au grappin : seulement avec un grappin

    /// <summary>Cases fermées par le décor (objets, cloisons, murs des pièces).</summary>
    public bool[] Blocked = [];
    /// <summary>Véhicules garés : numéro du véhicule qui occupe la case (0 : libre).</summary>
    public int[] VehicleBlocked = [];
    /// <summary>Zones d'occupation posées (Occupations.cs) : nombre de zones sur chaque case ; fermée à tous.</summary>
    public int[] Occupied = [];
    /// <summary>Les mêmes zones, une case plus larges : fermées aux véhicules (pas de passage entre deux wagons).</summary>
    public int[] VehicleOccupied = [];
    /// <summary>Portes fermées (et bâti des portails coulissants).</summary>
    public bool[] DoorClosed = [];
    /// <summary>Murs qu'on ne passe qu'au grappin.</summary>
    public bool[] GrappleCell = [];
    public bool IsGrappleCell(int i) => i < GrappleCell.Length && GrappleCell[i];
    public bool IsVehicleBlocked(int index) => index < VehicleBlocked.Length && VehicleBlocked[index] != 0;
    public bool IsClosedDoor(int index) => index < DoorClosed.Length && DoorClosed[index];
    public int BlockedCells => Blocked.Count(b => b);
    /// <summary>
    /// Fenêtres : leurs cases (et le trou qu'elles laissent dans un mur de pièce) restent ouvertes à la vue et à l'eau (on
    /// arrose par une fenêtre), mais on n'y passe pas à pied, cassée ou non ; seule l'échelle d'un camion y mène (Links).
    /// </summary>
    public bool[] WindowCell = [];
    public bool IsWindowCell(int i) => i < WindowCell.Length && WindowCell[i];
    /// <summary>Fenêtre de chaque case de fenêtre (indice dans la liste des ouvertures, plus 1 ; 0 : aucune).</summary>
    private int[] _windowOf = [];
    /// <summary>Case d'une fenêtre encore fermée : la vue et le jet s'y arrêtent comme sur un mur.</summary>
    public bool[] WindowShut = [];
    public bool IsWindowShut(int i) => i < WindowShut.Length && WindowShut[i];

    /// <summary>Après un changement d'état (vitre cassée, fenêtre ouverte par le script) : cases de fenêtre fermées.</summary>
    public void RefreshWindowShut(IReadOnlyList<Opening> openings)
    {
        if (WindowShut.Length != _windowOf.Length)
            WindowShut = new bool[_windowOf.Length];
        for (int i = 0; i < _windowOf.Length; i++)
            WindowShut[i] = _windowOf[i] > 0 && _windowOf[i] <= openings.Count && openings[_windowOf[i] - 1].State == OpeningState.Closed;
    }

    /// <summary>Case où marche un pompier ordinaire (débogage : grille affichée avec la touche D).</summary>
    public bool WalkableCell(int cx, int cy) => FreeCell(cx, cy) && !(_s.Grid is { } g && g.Inside(cx, cy) && IsWindowCell(g.Index(cx, cy)));
    public bool IsBlocked(int index) => index < Blocked.Length && Blocked[index];
    public Dictionary<int, string> BlockedBy { get; } = [];

    /// <summary>
    /// Cases que chaque objet du décor ferme à lui seul (BuildObstacles), et s'il est visible au départ : quand le script le
    /// cache ou le montre (Occupations.cs), ce sont ces cases qui s'ouvrent ou se ferment, même si un autre objet les
    /// partage (FD1 Entrepot : l'étagère debout et l'étagère couchée qui la remplace).
    /// </summary>
    public Dictionary<uint, List<int>> ObjectCells { get; } = [];
    public Dictionary<uint, bool> ObjectStartVisible { get; } = [];

    /// <summary>
    /// Obstacles des objets posés (voitures, meubles…) : la grille du jeu ne contient que les murs.
    /// Comme le jeu (section [OCCUPATION]) :
    ///  • mode « Rectangle » : Rect_SizeX × Rect_SizeY cases centrées sur l'objet (0 × 0 = ne bloque pas : herbes…) ;
    ///  • mode « AGO » (d'après la forme 3D) : les cases sous les faces du modèle situées à hauteur d'homme ;
    ///    les feuillages en hauteur, auvents ou enseignes ne gênent pas, les tapis et flaques non plus.
    /// </summary>
    /// <summary>
    /// Cloisons d'un bâtiment surélevé (banque de London, plancher à 4 m) : la grille leur donne la hauteur 0 sans les
    /// fermer. Une case nettement plus basse (1,5 m) que les cases de part et d'autre (à 1 ou 2 cases, dans un même axe)
    /// est un mur : on la bloque, sauf si une porte y passe (la porte la ferme ou l'ouvre elle-même).
    /// </summary>
    /// <summary>
    /// Les murs des pièces fermés d'après la zone B ne doivent couper aucun passage : une pièce qu'on atteignait avant
    /// (passage sans porte, arcade) est reliée de nouveau au reste par le chemin le plus court à travers ces murs
    /// (on ne rouvre que les cases de ce chemin). Renvoie le nombre de cases rouvertes.
    /// </summary>
    private int ReconnectRooms(Grid g, HashSet<int> rule)
    {
        if (rule.Count == 0)
            return 0;
        int n = g.Width * g.Height, reopened = 0;
        int[] Label(Func<int, bool> free)
        {
            int[] lab = new int[n];
            Array.Fill(lab, -1);
            int next = 0;
            Queue<int> q = new();
            for (int s0 = 0; s0 < n; s0++)
            {
                if (lab[s0] >= 0 || !free(s0))
                    continue;
                lab[s0] = next;
                q.Enqueue(s0);
                while (q.Count > 0)
                {
                    int c = q.Dequeue(), x = c % g.Width, y = c / g.Width;
                    if (x > 0)
                        Try(c - 1);
                    if (x < g.Width - 1)
                        Try(c + 1);
                    if (y > 0)
                        Try(c - g.Width);
                    if (y < g.Height - 1)
                        Try(c + g.Width);
                    void Try(int k)
                    {
                        if (lab[k] < 0 && free(k))
                        {
                            lab[k] = next;
                            q.Enqueue(k);
                        }
                    }
                }
                next++;
            }
            return lab;
        }
        bool After(int i) => g.ZoneA[i] != 0 && !Blocked[i];
        int[] before = Label(i => g.ZoneA[i] != 0 && (!Blocked[i] || rule.Contains(i)));
        int[] after = Label(After);
        // par ensemble d'un seul tenant avant : le plus grand morceau après sert de base
        Dictionary<int, int> size = [];
        for (int i = 0; i < n; i++)
            if (after[i] >= 0)
                size[after[i]] = size.GetValueOrDefault(after[i]) + 1;
        Dictionary<int, int> mainOf = [];
        for (int i = 0; i < n; i++)
            if (after[i] >= 0 && before[i] >= 0 && (!mainOf.TryGetValue(before[i], out int mm) || size[after[i]] > size[mm]))
                mainOf[before[i]] = after[i];
        // 0-1 : parcours depuis les bases, à travers les murs fermés (coût 1) ; chaque morceau isolé est relié par le chemin le moins coûteux
        int[] dist = new int[n];
        Array.Fill(dist, int.MaxValue);
        int[] prev = new int[n];
        Array.Fill(prev, -1);
        LinkedList<int> dq = new();
        for (int i = 0; i < n; i++)
            if (after[i] >= 0 && before[i] >= 0 && mainOf[before[i]] == after[i])
            {
                dist[i] = 0;
                dq.AddLast(i);
            }
        while (dq.Count > 0)
        {
            int c = dq.First!.Value;
            dq.RemoveFirst();
            int x = c % g.Width, y = c / g.Width;
            foreach (int k in new[] { x > 0 ? c - 1 : -1, x < g.Width - 1 ? c + 1 : -1, y > 0 ? c - g.Width : -1, y < g.Height - 1 ? c + g.Width : -1 })
            {
                if (k < 0 || before[k] < 0)
                    continue;
                int w = rule.Contains(k) && Blocked[k] ? 1 : 0, nd = dist[c] + w;
                if (nd >= dist[k])
                    continue;
                dist[k] = nd;
                prev[k] = c;
                if (w == 0)
                    dq.AddFirst(k);
                else
                    dq.AddLast(k);
            }
        }
        Dictionary<int, int> best = [];   // morceau isolé → sa case la plus proche des bases
        for (int i = 0; i < n; i++)
            if (after[i] >= 0 && before[i] >= 0 && mainOf[before[i]] != after[i] && dist[i] < int.MaxValue && (!best.TryGetValue(after[i], out int b) || dist[i] < dist[b]))
                best[after[i]] = i;
        foreach (int start in best.Values)
            for (int k = start; k >= 0; k = prev[k])
                if (rule.Contains(k) && Blocked[k])
                {
                    Blocked[k] = false;
                    BlockedBy.Remove(k);
                    reopened++;
                }
        return reopened;
    }

    /// <param name="openings">Portes et fenêtres : leurs cases restent ouvertes.</param>
    /// <param name="keep">Points à ne jamais fermer (civils, points de passage des scripts).</param>
    /// <summary>
    /// Passerelles et leurs escaliers (Factory : la passerelle à 2,36 m au-dessus des machines, où gît un employé) : la grille
    /// les met en zone B 0 en bandes minces, comme les murs des pièces, mais un mur est au niveau du sol. Groupe de cases en
    /// zone B 0 à 50 cm au moins, reliées par des marches de 1,1 m au plus, qui monte à 2 m ou plus et qu'un escalier relie
    /// au sol (une case du groupe à 1,1 m au plus au-dessus d'une case voisine au sol) : ce n'est pas un mur. Seulement un
    /// petit groupe (60 cases au plus) à quelques hauteurs nettes (4 au plus) : pas les pentes ni les rampes (Presidio, Urban).
    /// </summary>
    private static HashSet<int> Walkways(Grid g)
    {
        // au moins 60 % des cases du groupe font partie d'un carré de 2 × 2 cases du groupe
        bool Wide(List<int> group)
        {
            HashSet<int> inside = [.. group];
            HashSet<int> square = [];
            foreach (int i in group)
            {
                int x = i % g.Width;
                if (x + 1 >= g.Width)
                    continue;
                int right = i + 1;
                int up = i + g.Width;
                int diag = up + 1;
                if (inside.Contains(right) && inside.Contains(up) && inside.Contains(diag))
                    square.UnionWith(new[] { i, right, up, diag });
            }
            return square.Count >= 0.6f * group.Count;
        }

        // les voisines praticables du groupe (hors du groupe) sont plus basses que lui (le sol, les marches de son escalier) ou
        // bien plus hautes (la tour où mène la passerelle : 4,6 m), jamais un peu plus hautes ; au moins une est au sol
        bool OnGround(List<int> group)
        {
            HashSet<int> inside = [.. group];
            float deck = group.Max(k => g.GroundHeight[k]);
            bool ground = false;
            foreach (int i in group)
            {
                int x = i % g.Width;
                int y = i / g.Width;
                foreach ((int dx, int dy) in new[] { (1, 0), (-1, 0), (0, 1), (0, -1) })
                {
                    if (!g.Inside(x + dx, y + dy))
                        continue;
                    int j = g.Index(x + dx, y + dy);
                    if (inside.Contains(j) || g.ZoneA[j] == 0)
                        continue;
                    if (g.GroundHeight[j] < 30)
                        ground = true;
                    if (g.GroundHeight[j] > deck + 10 && g.GroundHeight[j] < deck + 150)
                        return false;
                }
            }
            return ground;
        }
        HashSet<int> res = [];
        int n = g.Width * g.Height;
        bool Cand(int i) => g.ZoneA[i] != 0 && g.ZoneB[i] == 0 && g.GroundHeight[i] >= 50;
        bool[] seen = new bool[n];
        (int dx, int dy)[] dirs = [(1, 0), (-1, 0), (0, 1), (0, -1)];
        for (int start = 0; start < n; start++)
        {
            if (seen[start] || !Cand(start))
                continue;
            List<int> group = [];
            Queue<int> q = new();
            q.Enqueue(start);
            seen[start] = true;
            bool high = false;
            bool linked = false;
            while (q.Count > 0)
            {
                int i = q.Dequeue();
                group.Add(i);
                float h = g.GroundHeight[i];
                if (h >= 200)
                    high = true;
                int x = i % g.Width;
                int y = i / g.Width;
                foreach ((int dx, int dy) in dirs)
                {
                    if (!g.Inside(x + dx, y + dy))
                        continue;
                    int j = g.Index(x + dx, y + dy);
                    float hj = g.GroundHeight[j];
                    if (g.ZoneA[j] != 0 && hj < 50 && h - hj <= 110)
                        linked = true;
                    if (!seen[j] && Cand(j) && MathF.Abs(hj - h) <= 110)
                    {
                        seen[j] = true;
                        q.Enqueue(j);
                    }
                }
            }
            // escalier et plateau : quelques hauteurs nettes (0,9 m, 1,9 m, 2,3 m), pas une pente du terrain ni une rampe
            int levels = group.Select(k => (int)(g.GroundHeight[k] / 10)).Distinct().Count();
            // et un plateau en haut : 2 cases au moins au même niveau (une passerelle, pas le haut d'un muret en pente)
            float top = group.Max(k => g.GroundHeight[k]);
            bool deck = group.Count(k => g.GroundHeight[k] >= 200 && top - g.GroundHeight[k] < 10) >= 2;
            // passerelle basse (Ch_Plant : les caillebotis à 80 cm entre les réservoirs, où attendent des ouvriers) : un plateau
            // plat, toutes ses cases à la même hauteur entre 50 cm et 1,5 m, posé sur le sol tout autour (ses voisines
            // praticables, hors du groupe, sont au sol) ; un mur de pièce, lui, est au niveau du sol
            float low = group.Min(k => g.GroundHeight[k]);
            // et assez large pour y marcher : 2 cases au moins (60 % de ses cases dans un carré de 2 × 2 du groupe) ; une ligne
            // d'une case (Fireworks : 45 m à 1,23 m de haut) est le haut d'un muret ou d'une clôture
            bool lowDeck = top <= 150 && top - low <= 15 && group.Count >= 4 && group.Count <= 60 && linked && Wide(group) && OnGround(group);
            if ((high && linked && deck && levels <= 4 && group.Count <= 60) || lowDeck)
            {
                res.UnionWith(group);
                if (Environment.GetEnvironmentVariable("FD3_PASSERELLES") != null)
                    Console.WriteLine($"PASSERELLE {group.Count} cases autour de {group[0] % g.Width * 100},{group[0] / g.Width * 100} : hauteurs {string.Join(" ", group.Select(k => (int)g.GroundHeight[k]).GroupBy(v => v / 10 * 10).OrderBy(v => v.Key).Select(v => $"{v.Key}x{v.Count()}"))}");
            }
        }
        return res;
    }

    /// <summary>
    /// Devant et derrière une porte, un petit objet du décor (caisse, fût : une ou deux cases) ne ferme pas le passage
    /// (Duseldorf : derrière door513, en haut de l'escalier, un carton posé sur la passerelle de l'entrepôt) ; un gros
    /// objet (citerne, véhicule) le ferme toujours.
    /// </summary>
    public void KeepDoorsClear(IReadOnlyList<Opening> openings)
    {
        if (_s.Grid is not { } g || Blocked.Length != g.Width * g.Height)
            return;
        HashSet<int> small = [.. ObjectCells.Values.Where(cells => cells.Count <= 2).SelectMany(cells => cells)];
        int n = 0;
        foreach (Opening d in openings.Where(d => !d.IsWindow))
            foreach (int c in d.Cells)
            {
                int x = c % g.Width;
                int y = c / g.Width;
                foreach ((int dx, int dy) in new[] { (1, 0), (-1, 0), (0, 1), (0, -1) })
                {
                    if (!g.Inside(x + dx, y + dy))
                        continue;
                    int j = g.Index(x + dx, y + dy);
                    if (!Blocked[j] || !small.Contains(j) || g.ZoneA[j] == 0 || MathF.Abs(g.GroundHeight[j] - g.GroundHeight[c]) > MaxStep)
                        continue;
                    if (BlockedBy.TryGetValue(j, out string? by) && by is "mur" or "mur de pièce" or "cloison")
                        continue;
                    Blocked[j] = false;
                    BlockedBy.Remove(j);
                    n++;
                }
            }
        if (n > 0)
        {
            _log.Add($"Passage des portes : {n} case(s) rouverte(s) (petit objet devant une porte)");
            Console.WriteLine(_log[^1]);
        }
    }

    public void BlockThinWalls(IReadOnlyList<Opening> openings, IEnumerable<Vector2> keep)
    {
        if (_s.Grid is not { } g)
            return;
        if (Blocked.Length != g.Width * g.Height)
            Blocked = new bool[g.Width * g.Height];
        HashSet<int> doorCells = [.. openings.SelectMany(d => d.Cells)];
        // seuil d'une porte dans un mur épais (TMI, le poste médical : la case devant la porte, côté rue, est entre les deux
        // pans du mur, hauts des deux côtés) : c'est le passage de la porte, pas une cloison. Les voisines d'une porte à
        // hauteur de marche ne sont jamais fermées par la règle des cloisons ; un mur, lui, est bien plus haut que le seuil.
        foreach (Opening d in openings.Where(d => !d.IsWindow))
            foreach (int c in d.Cells)
            {
                int cx = c % g.Width, cy = c / g.Width;
                foreach ((int dx, int dy) in new[] { (1, 0), (-1, 0), (0, 1), (0, -1) })
                    if (g.Inside(cx + dx, cy + dy) && g.ZoneA[g.Index(cx + dx, cy + dy)] != 0
                        && MathF.Abs(g.GroundHeight[g.Index(cx + dx, cy + dy)] - g.GroundHeight[c]) <= MaxStep)
                        doorCells.Add(g.Index(cx + dx, cy + dy));
            }
        WindowCell = new bool[g.Width * g.Height];
        _windowOf = new int[g.Width * g.Height];
        Dictionary<Opening, int> slot = [];
        for (int k = 0; k < openings.Count; k++)
            slot[openings[k]] = k + 1;
        void MarkWindow(int c, Opening w)
        {
            WindowCell[c] = true;
            _windowOf[c] = slot[w];
        }
        foreach (Opening w in openings.Where(d => d.IsWindow))
        {
            foreach (int c in w.Cells)
                MarkWindow(c, w);
            // fenêtre sans case dans la grille (Factory, les villas : le mur s'arrête à la fenêtre) : les cases sous son cadre.
            // Grande vitrine de plus de 6 m (Maidan : la façade vitrée de l'entrée, 50 m de long) : seulement ses cases de mur ;
            // les passages que la grille du jeu laisse ouverts le long d'elle (sous les porches) restent des passages
            bool longGlass = MathF.Max(w.BoxMax.X - w.BoxMin.X, w.BoxMax.Y - w.BoxMin.Y) > 600;
            if (longGlass && w.FootCells.Count > 0)
            {
                foreach (int c in w.FootCells)
                    if (g.ZoneA[c] == 0)
                        MarkWindow(c, w);
            }
            else if (w.BoxMin.X < w.BoxMax.X)
            {
                (int x0, int y0) = g.CellOf(new Vector3(w.BoxMin, 0));
                (int x1, int y1) = g.CellOf(new Vector3(w.BoxMax, 0));
                for (int y = y0; y <= y1; y++)
                    for (int x = x0; x <= x1; x++)
                        if (g.Inside(x, y))
                            MarkWindow(g.Index(x, y), w);
            }
        }
        int n = 0;
        float H(int x, int y) => g.Inside(x, y) && g.ZoneA[g.Index(x, y)] != 0 ? g.GroundHeight[g.Index(x, y)] : float.NaN;
        // case haute qui est un plancher (étendu dans les deux sens) et non le haut d'une cloison (une ligne d'une case
        // d'épaisseur) : l'entre-deux des cloisons de la banque (passage d'une porte, petit bureau) n'est pas un mur
        // Une case haute à moins de 3 m au-dessus de la case basse est peut-être le haut d'un mur d'un étage (Petrochemical :
        // murs à 2,5 m) : ce n'est un plancher que si elle fait partie d'un carré de 2 × 2 cases à sa hauteur (le haut d'un
        // mur est une ligne d'une case, même à l'angle de deux murs, en T ou en L : l'entrée du couloir entre deux pièces
        // n'est pas une cloison). Plus haut (planchers d'étage : Paris, Lab), la règle d'origine.
        bool Floor(int x, int y, float low)
        {
            float hh = H(x, y);
            bool Near(int ax, int ay) => MathF.Abs(H(ax, ay) - hh) < 60;
            if (hh - low < WallTopRise)
            {
                foreach ((int sx, int sy) in new[] { (1, 1), (1, -1), (-1, 1), (-1, -1) })
                    if (Near(x + sx, y) && Near(x, y + sy) && Near(x + sx, y + sy))
                        return true;
                return false;
            }
            return (Near(x - 1, y) || Near(x + 1, y)) && (Near(x, y - 1) || Near(x, y + 1));
        }
        for (int y = 0; y < g.Height; y++)
            for (int x = 0; x < g.Width; x++)
            {
                int i = g.Index(x, y);
                if (g.ZoneA[i] == 0 || Blocked[i] || doorCells.Contains(i))
                    continue;
                float h = g.GroundHeight[i];
                bool wall = false;
                foreach ((int dx, int dy) in new[] { (1, 0), (0, 1) })
                {
                    for (int a = 1; a <= 2 && !wall; a++)
                        for (int b = 1; b <= 2 && !wall; b++)
                        {
                            // (une case mur de la grille entre les deux : de vrais murs bordent déjà la case ; Paris, le couloir
                            // de la vanne de gaz sous la butte n'est pas une cloison entre les deux pentes)
                            if ((a == 2 && float.IsNaN(H(x - dx, y - dy))) || (b == 2 && float.IsNaN(H(x + dx, y + dy))))
                                continue;
                            float h1 = H(x - dx * a, y - dy * a), h2 = H(x + dx * b, y + dy * b);
                            if (h1 >= h + 150 && h2 >= h + 150 && MathF.Abs(h1 - h2) < 60 && Floor(x - dx * a, y - dy * a, h) && Floor(x + dx * b, y + dy * b, h))
                                wall = true;
                        }
                    if (wall)
                        break;
                }
                if (wall)
                {
                    Blocked[i] = true;
                    BlockedBy[i] = "cloison";
                    n++;
                }
            }
        if (n > 0)
            _log.Add($"Cloisons fermées dans la grille : {n} case(s)");
        // murs des pièces : la grille du jeu les marque en zone B 0 (zone A gardée), entre deux zones B ; le passage d'une
        // pièce à l'autre ne se fait que par les portes (leurs cases, et autour du centre d'une porte sans case)
        HashSet<int> nearDoor = [.. openings.Where(d => !d.IsWindow).SelectMany(d => d.Cells)];
        // fenêtres : le mur de pièce reste ouvert (vue, eau) mais ces cases-là sont interdites à pied (WindowCell)
        HashSet<int> nearWindow = [.. openings.Where(d => d.IsWindow).SelectMany(d => d.Cells)];
        Dictionary<int, Opening> holeOf = [];   // trou d'une fenêtre dans un mur de pièce : sa fenêtre
        foreach (Opening d in openings)
        {
            HashSet<int> into = d.IsWindow ? nearWindow : nearDoor;
            (int dx, int dy) = g.CellOf(d.Center);
            if (g.Inside(dx, dy))
            {
                into.Add(g.Index(dx, dy));
                if (d.IsWindow)
                    holeOf.TryAdd(g.Index(dx, dy), d);
            }
            // porte sans case dans la grille (ouverte au départ) : le passage autour de son centre
            if (d.Cells.Count == 0)
                for (int ox = -1; ox <= 1; ox++)
                    for (int oy = -1; oy <= 1; oy++)
                        if (g.Inside(dx + ox, dy + oy))
                        {
                            into.Add(g.Index(dx + ox, dy + oy));
                            if (d.IsWindow)
                                holeOf.TryAdd(g.Index(dx + ox, dy + oy), d);
                        }
        }
        // jamais sous un civil ni sur un point de passage des scripts
        foreach (Vector2 w in keep)
        {
            (int cx, int cy) = g.CellOf(new Vector3(w, 0));
            if (g.Inside(cx, cy))
                nearDoor.Add(g.Index(cx, cy));
        }
        bool Z(int x, int y) => g.Inside(x, y) && g.ZoneA[g.Index(x, y)] != 0 && g.ZoneB[g.Index(x, y)] == 0;
        int Run(int x, int y, int dx, int dy)
        {
            int r = 1;
            for (int k = 1; k < 6 && Z(x + dx * k, y + dy * k); k++)
                r++;
            for (int k = 1; k < 6 && Z(x - dx * k, y - dy * k); k++)
                r++;
            return r;
        }
        // marche d'escalier entre deux pièces : dans un même axe, une case de 0,5 à 1,1 m plus haute que sa voisine d'une pièce
        // et plus basse d'autant que celle de l'autre, la pente se poursuivant au moins une case plus loin (College, la bibliothèque :
        // 1 m, 1,75 m, 2,5 m, 3,25 m… jusqu'au balcon). Un mur de pièce est au niveau du sol ; celui qui sépare la rue d'un
        // plancher surélevé fait un saut de plus d'un mètre de chaque côté : ni l'un ni l'autre n'est une marche.
        bool Stair(int x, int y)
        {
            float H(int cx, int cy) => g.Inside(cx, cy) && g.ZoneA[g.Index(cx, cy)] != 0 ? g.GroundHeight[g.Index(cx, cy)] : float.NaN;
            bool Rise(float lo, float hi) => hi - lo >= 50 && hi - lo <= 110;
            bool Slope(int dx, int dy)
            {
                float a2 = H(x - 2 * dx, y - 2 * dy), a = H(x - dx, y - dy), h = H(x, y), b = H(x + dx, y + dy), b2 = H(x + 2 * dx, y + 2 * dy);
                if (float.IsNaN(a) || float.IsNaN(b))
                    return false;
                // entre deux pièces (zones B différentes) : pas une pente du terrain dehors
                int za = g.ZoneB[g.Index(x - dx, y - dy)], zb = g.ZoneB[g.Index(x + dx, y + dy)];
                if (a > b)
                    (a2, a, b, b2) = (b2, b, a, a2);   // toujours en montant : a2, a, h, b, b2
                if (za == 0 || zb == 0 || za == zb)
                {
                    // ses voisines en zone B 0 : un vrai escalier seulement, quatre marches de suite au moins, cette case
                    // comprise, d'une pièce en bas à une autre pièce en haut (TMI, salles du réacteur : l'escalier de 4 m
                    // à 7,9 m qui monte de la salle à la passerelle des ingénieurs ; ses marches sont en zone B 0)
                    return FlightBetweenRooms(x, y, dx, dy);
                }
                // (ou la dernière marche d'un escalier qui monte d'une pièce à l'autre : TMI, le haut de l'escalier du réacteur,
                // entre la marche et la passerelle, qu'une fenêtre proche fermait à pied)
                return (Rise(a, h) && Rise(h, b) && (Rise(b, b2) || Rise(a2, a))) || FlightBetweenRooms(x, y, dx, dy);
            }
            return Slope(1, 0) || Slope(0, 1);
        }
        // marches de suite depuis (x, y) dans le sens (dx, dy), chacune de 40 cm à 1,1 m (la dernière d'un escalier est
        // parfois plus basse que les autres), toujours dans le même sens ; puis, sur le palier (même hauteur, 2 cases au
        // plus), la première pièce trouvée (zone B, 0 s'il n'y en a pas)
        (int steps, int sign, int room, float end) Flight(int x, int y, int dx, int dy)
        {
            // les marches dans la même zone A que la case (un même bâtiment)
            int za0 = g.ZoneA[g.Index(x, y)];
            float H(int cx, int cy) => g.Inside(cx, cy) && g.ZoneA[g.Index(cx, cy)] != 0 ? g.GroundHeight[g.Index(cx, cy)] : float.NaN;
            int n = 0, sign = 0, k = 1;
            float h = H(x, y);
            for (; k <= 8; k++)
            {
                float next = H(x + dx * k, y + dy * k);
                if (float.IsNaN(next) || g.ZoneA[g.Index(x + dx * k, y + dy * k)] != za0)
                    break;
                float d = next - h;
                int s = MathF.Sign(d);
                if (MathF.Abs(d) < 40 || MathF.Abs(d) > 110 || (sign != 0 && s != sign))
                    break;
                sign = s;
                n++;
                h = next;
            }
            // la pièce au bout : la case d'arrêt ou les deux suivantes, au niveau de la dernière marche
            for (int e = 0; e < 3; e++, k++)
            {
                float hh = H(x + dx * k, y + dy * k);
                if (float.IsNaN(hh) || MathF.Abs(hh - h) >= 40)
                    break;
                int zb = g.ZoneB[g.Index(x + dx * k, y + dy * k)];
                if (zb != 0)
                    return (n, sign, zb, h);
            }
            return (n, sign, 0, h);
        }
        // escalier en zone B 0 qui relie deux pièces d'un même bâtiment : 4 marches au moins en tout (en montant d'un côté,
        // en descendant de l'autre), une pièce en bas, une autre pièce en haut, un étage au moins (3 m) entre les deux ;
        // une pente du terrain ou une rampe dehors n'en est pas un
        bool FlightBetweenRooms(int x, int y, int dx, int dy)
        {
            (int n1, int s1, int r1, float e1) = Flight(x, y, dx, dy);
            (int n2, int s2, int r2, float e2) = Flight(x, y, -dx, -dy);
            if (n1 + n2 < 4 || (n1 > 0 && n2 > 0 && s1 == s2))
                return false;
            return r1 != 0 && r2 != 0 && r1 != r2 && MathF.Abs(e1 - e2) >= 300;
        }
        HashSet<int> walkways = Walkways(g);
        int m = 0;
        HashSet<int> rule = [];
        if (Environment.GetEnvironmentVariable("FD3_SANS_MURSPIECES") == null)
            for (int y = 0; y < g.Height; y++)
                for (int x = 0; x < g.Width; x++)
                {
                    int i = g.Index(x, y);
                    if (g.ZoneA[i] == 0 || g.ZoneB[i] != 0 || Blocked[i] || nearDoor.Contains(i) || Stair(x, y) || walkways.Contains(i))
                        continue;
                    // une bande mince (3 cases au plus en travers) : un mur ; une grande étendue en zone B 0 reste praticable
                    if (Math.Min(Run(x, y, 1, 0), Run(x, y, 0, 1)) > 3)
                        continue;
                    if (nearWindow.Contains(i))
                    {
                        // le mur à l'endroit d'une fenêtre : fermé à pied ; ouvert à la vue une fois la vitre cassée
                        if (holeOf.TryGetValue(i, out Opening? hw))
                            MarkWindow(i, hw);
                        else
                            WindowCell[i] = true;
                        continue;
                    }
                    Blocked[i] = true;
                    BlockedBy[i] = "mur de pièce";
                    m++;
                    rule.Add(i);
                }
        int reopened = ReconnectRooms(g, rule);
        RefreshWindowShut(openings);   // fenêtres cassées dès le départ : ouvertes à la vue
        if (m > 0)
        {
            _log.Add($"Murs des pièces (zone B 0) : {m} case(s), {reopened} rouverte(s) pour garder les passages sans porte");
            Console.WriteLine(_log[^1]);
        }
    }

    /// <summary>Murs du décor (relevés sur les maillages) : cases fermées, sauf portes, véhicules et unités déjà là.</summary>
    public void AddWallCells(IEnumerable<int> cells, IReadOnlyList<Opening> openings, IEnumerable<Vector2> keepPoints)
    {
        if (_s.Grid is not { } g)
            return;
        if (Blocked.Length != g.Width * g.Height)
            Blocked = new bool[g.Width * g.Height];
        // jamais autour d'une porte : son cadre (montants, linteau) ne doit pas fermer le passage
        HashSet<int> keep = [];
        foreach (Opening d in openings.Where(d => !d.IsWindow))
        {
            foreach (int c0 in d.Cells)
                for (int ox = -1; ox <= 1; ox++)
                    for (int oy = -1; oy <= 1; oy++)
                    {
                        int x = c0 % g.Width + ox, y = c0 / g.Width + oy;
                        if (g.Inside(x, y))
                            keep.Add(g.Index(x, y));
                    }
            (int dx, int dy) = g.CellOf(d.Center);
            for (int ox = -1; ox <= 1; ox++)
                for (int oy = -1; oy <= 1; oy++)
                    if (g.Inside(dx + ox, dy + oy))
                        keep.Add(g.Index(dx + ox, dy + oy));
        }
        foreach (Vector2 w in keepPoints)
        {
            (int cx, int cy) = g.CellOf(new Vector3(w, 0));
            if (g.Inside(cx, cy))
                keep.Add(g.Index(cx, cy));
        }
        int n = 0;
        foreach (int i in cells)
        {
            if (i < 0 || i >= Blocked.Length || g.ZoneA[i] == 0 || Blocked[i] || keep.Contains(i))
                continue;
            Blocked[i] = true;
            BlockedBy[i] = "mur";
            n++;
        }
        if (n > 0)
            _log.Add($"Murs du décor ajoutés à la grille : {n} case(s)");
        Console.WriteLine($"Murs du décor ajoutés à la grille : {n} case(s)");
    }

    public void BuildObstacles(Level level)
    {
        if (_s.Grid is not { } g)
            return;
        Blocked = new bool[g.Width * g.Height];
        SceneAssets assets = _assets;
        Dictionary<string, List<Vector2>> shapes = new(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, List<Vector2>> gaps = new(StringComparer.OrdinalIgnoreCase);
        HashSet<int> passages = [];
        Dictionary<int, int> cover = [];
        Dictionary<int, string> names = [];
        Dictionary<string, (Vector3 min, Vector3 max)> tops = new(StringComparer.OrdinalIgnoreCase);
        foreach (LevelObject o in level.Objects.Where(o => o.Kind == EntityKind.Placeable && o.HasTransform))
        {
            ClassFile? c = _class("Design\\" + o.ClassPath["design\\".Length..] + ".class");
            if (c == null || c.GetInt("OCCUPATION", "Activated", 1) == 0 || c.GetInt("OCCUPATION", "Background", 0) == 1)
                continue;
            if (UnitManager.IsOccupationName(o.Name))
                continue;   // zone d'occupation : ses cases dessinées, selon sa visibilité (Occupations.cs), pas la forme de l'objet
            string? type = c.Get("OCCUPATION", "Occupation_Type")?.Trim('"', ' ').ToUpperInvariant();
            if (type is "GHOST" or "DOOR" or "WINDOW" or "WAYPOINT")
                continue;
            string mode = c.Get("OCCUPATION", "Occupation_Mode")?.Trim('"', ' ').ToUpperInvariant() ?? "AGO";
            string? model = c.Get("DISPLAY", "Model")?.Trim('"', ' ');
            List<Vector2> pts;
            if (mode == "RECTANGLE")
            {
                int sx = c.GetInt("OCCUPATION", "Rect_SizeX", 0), sy = c.GetInt("OCCUPATION", "Rect_SizeY", 0);
                if (sx <= 0 || sy <= 0)
                    continue;
                pts = [];
                for (float x = -sx * 50 + 25; x < sx * 50; x += 50)
                    for (float y = -sy * 50 + 25; y < sy * 50; y += 50)
                        pts.Add(new(x, y));
                Mark(o, pts, model ?? "");
                continue;
            }
            if (string.IsNullOrEmpty(model) || model.Equals("noitem", StringComparison.OrdinalIgnoreCase))
                continue;
            ObjectStartVisible[o.Id] = o.StartVisible;
            string path = SceneAssets.GfxPath("Placeable", model);
            if (!shapes.TryGetValue(path, out pts!))
            {
                shapes[path] = pts = Footprint(assets, path);
                gaps[path] = Gaps(pts);
            }
            if (!tops.TryGetValue(path, out (Vector3 min, Vector3 max) box))
                tops[path] = box = ModelBox(assets, path);
            Mark(o, pts, model, TopOf(o, box));
            foreach (Vector2 p in gaps[path])
            {
                (int cx, int cy) = g.CellOf(Vector3.Transform(new Vector3(p, 0), o.Matrix));
                if (g.Inside(cx, cy))
                    passages.Add(g.Index(cx, cy));
            }
        }

        // une case n'est bloquée que si l'objet en couvre plus de la moitié (rangées de sièges, tables : on passe entre) ;
        // l'espace entre deux wagons reste ouvert à pied (voir Gaps)
        foreach ((int i, int n) in cover)
            if (n > CoverMin && !passages.Contains(i))
            {
                Blocked[i] = true;
                BlockedBy[i] = names[i];
            }
        if (passages.Count > 0)
            Console.WriteLine($"Passages entre wagons (objets très longs) : {passages.Count} case(s) ouverte(s) · {string.Join(", ", gaps.Where(kv => kv.Value.Count > 0).Select(kv => Path.GetFileName(kv.Key)))}");

        void Mark(LevelObject o, List<Vector2> local, string model, float top = float.MaxValue)
        {
            HashSet<(int, int)> seen = [];
            Dictionary<int, int> mine = [];
            foreach (Vector2 p in local)
            {
                Vector3 w = Vector3.Transform(new Vector3(p, 0), o.Matrix);
                if (!seen.Add(((int)MathF.Floor(w.X / 25), (int)MathF.Floor(w.Y / 25))))
                    continue;
                (int cx, int cy) = g.CellOf(w);
                if (!g.Inside(cx, cy))
                    continue;
                int i = g.Index(cx, cy);
                mine[i] = mine.GetValueOrDefault(i) + 1;
                // caché au départ (le script le montrera) : il ne ferme rien encore
                if (!o.StartVisible)
                    continue;
                // tout entier sous le sol de la case (la grille ne garde qu'un niveau : celui de l'étage) : il est à l'étage du
                // dessous, il ne ferme pas ce sol-là (Lab : les caisses « lab_bioh » au pied de l'escalier rouge, sous ses
                // dernières marches, fermaient le palier devant la porte du centre). Le haut du modèle compte, pas son pivot :
                // les cuves de Ch_Plant ont leur pivot 13 m sous terre
                if (top < g.GroundHeight[i] - UnderFloor)
                    continue;
                cover[i] = cover.GetValueOrDefault(i) + 1;
                names.TryAdd(i, o.Name + " " + model);
            }
            ObjectCells[o.Id] = [.. mine.Where(kv => kv.Value > CoverMin).Select(kv => kv.Key)];
        }
    }
    private const int CoverMin = 8;   // sur 16 carrés de 25 cm par case
    private const float UnderFloor = 100;   // haut de l'objet 1 m (ou plus) sous le sol de la case : il est à l'étage du dessous

    /// <summary>Boîte du modèle (toutes ses pièces) dans son repère ; vide (min > max) si illisible.</summary>
    private static (Vector3 min, Vector3 max) ModelBox(SceneAssets assets, string path)
    {
        Vector3 mn = new(float.MaxValue), mx = new(float.MinValue);
        try
        {
            foreach (SceneAssets.Node part in assets.ModelParts(path))
            {
                Mesh m = assets.LoadMesh("", part.Mesh, "gfx").Mesh;
                for (int i = 0; i < m.VertexCount; i++)
                {
                    Vector3 v = Vector3.Transform(new Vector3(m.Positions[i * 3], m.Positions[i * 3 + 1], m.Positions[i * 3 + 2]), part.World);
                    mn = Vector3.Min(mn, v);
                    mx = Vector3.Max(mx, v);
                }
            }
        }
        catch
        {
        }
        return (mn, mx);
    }

    /// <summary>Hauteur du haut de l'objet placé (coins de la boîte de son modèle) ; très grande si la boîte est inconnue.</summary>
    private static float TopOf(LevelObject o, (Vector3 min, Vector3 max) box)
    {
        if (box.min.X > box.max.X)
            return float.MaxValue;
        float top = float.MinValue;
        foreach (float x in new[] { box.min.X, box.max.X })
            foreach (float y in new[] { box.min.Y, box.max.Y })
                foreach (float z in new[] { box.min.Z, box.max.Z })
                    top = MathF.Max(top, Vector3.Transform(new Vector3(x, y, z), o.Matrix).Z);
        return top;
    }

    /// <summary>
    /// Ferme les cases d'une nouvelle forme d'objet (repère du modèle, points de Footprint), avec la même règle que
    /// BuildObstacles (l'objet couvre plus de la moitié de la case). Renvoie le nombre de cases fermées.
    /// </summary>
    public int BlockShape(LevelObject o, List<Vector2> local, string label)
    {
        if (_s.Grid is not { } g || Blocked.Length != g.Width * g.Height)
            return 0;
        Dictionary<int, int> cover = [];
        HashSet<(int, int)> seen = [];
        foreach (Vector2 p in local)
        {
            Vector3 w = Vector3.Transform(new Vector3(p, 0), o.Matrix);
            if (!seen.Add(((int)MathF.Floor(w.X / 25), (int)MathF.Floor(w.Y / 25))))
                continue;
            (int cx, int cy) = g.CellOf(w);
            if (g.Inside(cx, cy))
                cover[g.Index(cx, cy)] = cover.GetValueOrDefault(g.Index(cx, cy)) + 1;
        }
        int count = 0;
        foreach ((int i, int n) in cover)
            if (n > CoverMin && !Blocked[i])
            {
                Blocked[i] = true;
                BlockedBy[i] = o.Name + " " + label;
                count++;
            }
        ForgetFailure();
        return count;
    }

    /// <summary>
    /// Passages à pied à travers un objet très long fait de plusieurs corps (Port : la rame de wagons, un seul modèle) :
    /// entre deux wagons, l'empreinte n'a plus que l'attelage, au milieu (moins d'un mètre de long). Avec des cases d'un
    /// mètre, chaque case de cet espace touche aussi un bout de wagon et resterait fermée ; dans le jeu, on y passe. On
    /// rend donc les points (repère du modèle) d'une rangée de cases qui traverse l'objet à cet endroit. Seulement pour un
    /// objet d'au moins 10 m sur 2 m, trois fois plus long que large, dont l'espace presque vide (50 cm à 2 m) sépare
    /// deux corps pleins.
    /// </summary>
    public static List<Vector2> Gaps(List<Vector2> pts)
    {
        const float Step = 25;
        List<Vector2> result = [];
        if (pts.Count == 0)
            return result;
        float minX = pts.Min(p => p.X), maxX = pts.Max(p => p.X), minY = pts.Min(p => p.Y), maxY = pts.Max(p => p.Y);
        bool alongY = maxY - minY >= maxX - minX;
        float lo = alongY ? minY : minX, hi = alongY ? maxY : maxX, wLo = alongY ? minX : minY, wHi = alongY ? maxX : maxY;
        float length = hi - lo + Step, width = wHi - wLo + Step;
        if (length < 1000 || length < 3 * width || width < 200)
            return result;   // pas un banc (Subway : fentes de 25 cm entre les sièges du quai)
        int rows = (int)MathF.Round(length / Step), across = (int)MathF.Round(width / Step);
        int[] count = new int[rows];
        foreach (Vector2 p in pts)
        {
            int r = Math.Clamp((int)MathF.Floor(((alongY ? p.Y : p.X) - lo) / Step + 0.5f), 0, rows - 1);
            count[r]++;
        }
        bool Thin(int r) => count[r] <= Math.Max(2, across / 5);
        bool Full(int r) => count[r] >= across * 3 / 4;
        for (int r = 1; r < rows - 1; r++)
        {
            if (!Thin(r) || Thin(r - 1))
                continue;
            int end = r;
            while (end + 1 < rows && Thin(end + 1))
                end++;
            // un corps plein juste avant et juste après (à moins d'un mètre) : un espace entre deux wagons
            bool before = Enumerable.Range(Math.Max(0, r - 4), r - Math.Max(0, r - 4)).Any(Full);
            bool after = Enumerable.Range(end + 1, Math.Min(rows, end + 5) - (end + 1)).Any(Full);
            if (before && after && end - r >= 1 && end - r < 8)
            {
                float mid = lo + (r + end) / 2f * Step;
                for (float w = wLo - Step; w <= wHi + Step; w += Step)
                    result.Add(alongY ? new Vector2(w, mid) : new Vector2(mid, w));
            }
            r = end;
        }
        return result;
    }

    /// <summary>
    /// Empreintes déjà calculées, par fichiers du jeu (modèle, hauteurs) : une nouvelle partie de la même mission (replay
    /// qui recule) ne relit pas les modèles. Le calcul ne dépend que des fichiers : le résultat est le même.
    /// </summary>
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<GameFiles, System.Collections.Concurrent.ConcurrentDictionary<(string path, float low, float high), Vector2[]>> _footprints = [];

    /// <summary>Empreinte au sol d'un modèle (repère du modèle) : points tous les 25 cm sous ses faces à hauteur d'homme.</summary>
    public static List<Vector2> Footprint(SceneAssets assets, string path, float Low = 30, float High = 170, Func<string, Matrix4x4, Matrix4x4>? pose = null)
    {
        if (pose != null)
            return FootprintOf(assets, path, Low, High, pose);   // pièces déplacées : calculée à chaque fois
        System.Collections.Concurrent.ConcurrentDictionary<(string path, float low, float high), Vector2[]> known = _footprints.GetOrCreateValue(assets.Files);
        if (!known.TryGetValue((path, Low, High), out Vector2[]? pts))
        {
            pts = [.. FootprintOf(assets, path, Low, High, null)];
            known[(path, Low, High)] = pts;
        }
        return [.. pts];
    }

    private static List<Vector2> FootprintOf(SceneAssets assets, string path, float Low, float High, Func<string, Matrix4x4, Matrix4x4>? pose)
    {
        const float Step = 25;
        HashSet<(int, int)> set = [];
        try
        {
            foreach (SceneAssets.Node part in assets.ModelParts(path))
            {
                Mesh m = assets.LoadMesh("", part.Mesh, "gfx").Mesh;
                Vector3[] v = new Vector3[m.VertexCount];
                Matrix4x4 pw = pose != null ? pose(part.Mesh, part.World) : part.World;   // pièce déplacée (battant d'un portail ouvert)
                for (int i = 0; i < v.Length; i++)
                    v[i] = Vector3.Transform(new Vector3(m.Positions[i * 3], m.Positions[i * 3 + 1], m.Positions[i * 3 + 2]), pw);
                for (int t = 0; t + 2 < m.Indices.Length; t += 3)
                {
                    Vector3 a = v[m.Indices[t]];
                    Vector3 b = v[m.Indices[t + 1]];
                    Vector3 cc = v[m.Indices[t + 2]];
                    float zmin = MathF.Min(a.Z, MathF.Min(b.Z, cc.Z)), zmax = MathF.Max(a.Z, MathF.Max(b.Z, cc.Z));
                    if (zmin > High || zmax < Low)
                        continue;
                    // échantillonnage de la face projetée au sol
                    float len = MathF.Max(Vector2.Distance(new(a.X, a.Y), new(b.X, b.Y)), MathF.Max(Vector2.Distance(new(a.X, a.Y), new(cc.X, cc.Y)), Vector2.Distance(new(b.X, b.Y), new(cc.X, cc.Y))));
                    int n = Math.Clamp((int)(len / Step) + 1, 1, 400);
                    for (int i = 0; i <= n; i++)
                        for (int j = 0; j <= n - i; j++)
                        {
                            float u = (float)i / n, w = (float)j / n;
                            Vector3 p = a + (b - a) * u + (cc - a) * w;
                            if (p.Z < Low - 20 || p.Z > High + 20)
                                continue;   // grande face inclinée : seule la partie basse compte
                            set.Add(((int)MathF.Floor(p.X / Step), (int)MathF.Floor(p.Y / Step)));
                        }
                }
            }
        }
        catch { }
        if (set.Count == 0)
            return [];
        // intérieur fermé (carrosserie d'un bus dont le toit est trop haut, armoire…) : rempli, comme une forme pleine
        int x0 = set.Min(k => k.Item1) - 1, x1 = set.Max(k => k.Item1) + 1, y0 = set.Min(k => k.Item2) - 1, y1 = set.Max(k => k.Item2) + 1;
        int fw = x1 - x0 + 1, fh = y1 - y0 + 1;
        if ((long)fw * fh < 4_000_000)
        {
            bool[] outside = new bool[fw * fh];
            Stack<(int, int)> stack = new();
            stack.Push((0, 0));
            outside[0] = true;
            while (stack.Count > 0)
            {
                (int x, int y) = stack.Pop();
                foreach ((int nx, int ny) in new[] { (x + 1, y), (x - 1, y), (x, y + 1), (x, y - 1) })
                    if (nx >= 0 && ny >= 0 && nx < fw && ny < fh && !outside[ny * fw + nx] && !set.Contains((nx + x0, ny + y0)))
                    {
                        outside[ny * fw + nx] = true;
                        stack.Push((nx, ny));
                    }
            }
            for (int y = 0; y < fh; y++)
                for (int x = 0; x < fw; x++)
                    if (!outside[y * fw + x])
                        set.Add((x + x0, y + y0));
        }
        return [.. set.Select(k => new Vector2((k.Item1 + 0.5f) * Step, (k.Item2 + 0.5f) * Step))];
    }

    // passer dans un feu coûte cher : le chemin le contourne quand il peut. Les cases « en feu » (à moins de 160 unités
    // d'un foyer allumé, en x et en y) sont relevées une fois par pas de simulation, et non à chaque case examinée :
    // Mriya a plus de mille foyers, et une recherche peut examiner 200 000 cases
    private bool[] _fireCells = [];
    private int _fireCellsStep = -1;
    public float FireCost(int cx, int cy)
    {
        if (_s.Grid is not { } g || !g.Inside(cx, cy))
            return 0f;
        if (_fireCellsStep != _s.Steps || _fireCells.Length != g.Width * g.Height)
            BuildFireCells(g);
        return _fireCells[g.Index(cx, cy)] ? 6f : 0f;
    }

    private void BuildFireCells(Grid g)
    {
        if (_fireCells.Length != g.Width * g.Height)
            _fireCells = new bool[g.Width * g.Height];
        else
            Array.Clear(_fireCells);
        _fireCellsStep = _s.Steps;
        const float R = 160, C = Grid.CellSize;
        foreach (HotPoint h in _s.Fire.HotPoints)
        {
            if (!h.IsBurning)
                continue;
            // cases dont le centre est à moins de R du foyer, en x et en y (comme avant)
            int x0 = (int)MathF.Ceiling((h.Position.X - R) / C - 0.5f), x1 = (int)MathF.Floor((h.Position.X + R) / C - 0.5f);
            int y0 = (int)MathF.Ceiling((h.Position.Y - R) / C - 0.5f), y1 = (int)MathF.Floor((h.Position.Y + R) / C - 0.5f);
            for (int y = Math.Max(0, y0); y <= Math.Min(g.Height - 1, y1); y++)
                for (int x = Math.Max(0, x0); x <= Math.Min(g.Width - 1, x1); x++)
                    if (MathF.Abs(h.Position.X - (x + 0.5f) * C) < R && MathF.Abs(h.Position.Y - (y + 0.5f) * C) < R)
                        _fireCells[g.Index(x, y)] = true;
        }
    }

    public Vector2 Walkable(Vector2 p) => Walkable(p, null);

    /// <summary>
    /// Case libre la plus proche de p ; <paramref name="level"/> : de préférence une case à cette hauteur de sol (à une
    /// marche près), même un peu plus loin, plutôt qu'une case d'un autre étage.
    /// </summary>
    public Vector2 Walkable(Vector2 p, float? level)
    {
        if (_s.Grid is not { } g)
            return p;
        (int cx, int cy) = g.CellOf(new Vector3(p, 0));
        // jamais sur une fenêtre : on s'arrête devant
        bool Ok(int x, int y) => Free(x, y) && !(g.Inside(x, y) && IsWindowCell(g.Index(x, y)));
        if (Ok(cx, cy))
            return p;
        Vector2? any = null;
        for (int r = 1; r < 20; r++)
            for (int dx = -r; dx <= r; dx++)
                for (int dy = -r; dy <= r; dy++)
                    if (Math.Max(Math.Abs(dx), Math.Abs(dy)) == r && Ok(cx + dx, cy + dy))
                    {
                        Vector2 c = new((cx + dx + 0.5f) * Grid.CellSize, (cy + dy + 0.5f) * Grid.CellSize);
                        if (level is not { } h || MathF.Abs(g.GroundHeight[g.Index(cx + dx, cy + dy)] - h) <= MaxStep)
                            return c;
                        any ??= c;
                    }
        return any ?? p;
    }

    public List<Vector2> FindPath(Vector2 from, Vector2 to) => FindPath(from, to, out _);

    /// <summary>Oublie la dernière recherche échouée (les cases fermées viennent de changer dans le même pas).</summary>
    public void ForgetFailure() => _failGen = -1;

    private float[] _cost = [];
    // dernière recherche échouée (voir FindPath) : sa génération, son pas de simulation, sa case de départ, ses règles, sa zone
    private int _failGen = -1, _failStep = -1, _failStart = -1;
    private (bool, bool, bool, bool, bool, bool, int, int) _failMode;
    private List<int> _failSeen = [];
    private HashSet<int> _failSet = [];
    private int[] _prev = [], _gen = [];
    private int _curGen;

    /// <summary>
    /// Le dernier chemin trouvé sort d'une petite poche fermée vers un autre niveau (voir FindPath) : ce saut-là est voulu.
    /// </summary>
    public bool LastPathDrops;

    public List<Vector2> FindPath(Vector2 from, Vector2 to, out bool partial)
    {
        partial = false;
        if (!_rescuing)
            LastPathDrops = false;
        Grid? g = _s.Grid;
        if (g == null)
            return [to];
        (int sx, int sy) = g.CellOf(new Vector3(from, 0));
        (int tx, int ty) = g.CellOf(new Vector3(to, 0));
        if (!g.Inside(tx, ty))
            return [];
        // départ dans un obstacle (un camion s'est garé sur le pompier) : il en sort d'abord par la case libre la plus proche
        // (une case de son étage : un pompier poussé sur l'appui d'une fenêtre d'étage ne sort pas dans la rue, en contrebas)
        if (!Free(sx, sy) && Walkable(from, g.Inside(sx, sy) ? g.GroundHeight[g.Index(sx, sy)] : null) is Vector2 exit && exit != from)
        {
            List<Vector2> rest = FindPath(exit, to, out partial);
            if (rest.Count > 0 || (tx, ty) == g.CellOf(new Vector3(exit, 0)))
            {
                rest.Insert(0, exit);
                return rest;
            }
        }
        if (sx == tx && sy == ty)
            return [to];
        PriorityQueue<(int x, int y), float> open = new();
        // même départ, même pas de simulation, mêmes règles de passage, juste après une recherche qui a échoué : la zone
        // atteignable est déjà connue ; si le nouveau but est une case libre hors de cette zone, l'échec est le même
        // (Petrochemical : un pompier essaie six places autour d'un feu inaccessible, chacune explorait toute la carte)
        (bool, bool, bool, bool, bool, bool, int, int) mode = (PathingVehicle, PathingGrapple, PathingLadder, PathingBoat, PathingBreak, PathingUse, Clearance, SelfId);
        int startKey = sy * g.Width + sx;
        bool reuse = !_rescuing && _failGen == _curGen && _failStep == _s.Steps && _failStart == startKey && _failMode.Equals(mode)
            && _cost.Length == g.Width * g.Height && Free(tx, ty) && !_failSet.Contains(ty * g.Width + tx);
        // coûts et prédécesseurs dans des tableaux réutilisés (une « génération » par recherche, sans tout remettre à zéro)
        int n = g.Width * g.Height;
        if (_cost.Length != n)
        {
            _cost = new float[n];
            _prev = new int[n];
            _gen = new int[n];
            _curGen = 0;
        }
        if (!reuse && ++_curGen == int.MaxValue)
        {
            Array.Clear(_gen);
            _curGen = 1;
        }
        int gen = _curGen;
        List<int> seen = reuse ? _failSeen : [];
        bool Has(int k) => _gen[k] == gen;
        void Set(int k, float c, int p)
        {
            if (_gen[k] != gen)
                seen.Add(k);
            _gen[k] = gen;
            _cost[k] = c;
            _prev[k] = p;
        }
        int Key(int x, int y) => y * g.Width + x;
        // passages (escaliers, échelles) rangés par case : sans cela chaque case examinée parcourt toute la liste, et une
        // recherche qui échoue sur une grande carte prenait une demi-seconde (Petrochemical)
        Dictionary<int, List<int>>? linkAt = null;
        if (!PathingVehicle && Links.Count > 0)
        {
            linkAt = [];
            for (int li = 0; li < Links.Count; li++)
            {
                AddLink(Links[li].a, li);
                if (Links[li].b != Links[li].a)
                    AddLink(Links[li].b, li);
            }
        }
        void AddLink(int cell, int li)
        {
            if (!linkAt!.TryGetValue(cell, out List<int>? l))
                linkAt[cell] = l = [];
            l.Add(li);
        }
        int found = -1, guard = 0;
        if (!reuse)
        {
            open.Enqueue((sx, sy), 0);
            Set(Key(sx, sy), 0, -1);
        }
        while (open.Count > 0 && guard++ < 200000)
        {
            (int x, int y) = open.Dequeue();
            if (x == tx && y == ty)
            {
                found = Key(x, y);
                break;
            }
            float c0 = _cost[Key(x, y)];
            for (int dx = -1; dx <= 1; dx++)
                for (int dy = -1; dy <= 1; dy++)
                {
                    if (dx == 0 && dy == 0)
                        continue;
                    int nx = x + dx, ny = y + dy;
                    if (!g.Inside(nx, ny))
                        continue;
                    // la case de départ peut être bloquée (unité posée dans un coin) ; on la quitte quand même
                    if (!Free(nx, ny) && !(nx == tx && ny == ty))
                        continue;
                    // fenêtre (cassée ou non) : pas un passage à pied, sauf au bout d'une échelle dressée
                    if (IsWindowCell(Key(nx, ny)) && !(nx == tx && ny == ty) && !(linkAt?.ContainsKey(Key(nx, ny)) ?? false))
                        continue;
                    if (dx != 0 && dy != 0 && (!Free(x + dx, y) || !Free(x, y + dy)))
                        continue;
                    // marche trop haute (bord d'un toit, d'un étage : la grille n'a qu'un niveau par case) : on ne saute pas ;
                    // on passe par l'escalier, l'échelle ou le grappin
                    if (TooHigh(g, Key(x, y), Key(nx, ny)))
                        continue;
                    float c = c0 + (dx != 0 && dy != 0 ? 1.414f : 1f) + FireCost(nx, ny) + (IsGrappleCell(Key(nx, ny)) ? 15 : 0);   // grimper prend du temps
                    int k = Key(nx, ny);
                    if (Has(k) && _cost[k] <= c)
                        continue;
                    Set(k, c, Key(x, y));
                    open.Enqueue((nx, ny), c + MathF.Sqrt((tx - nx) * (tx - nx) + (ty - ny) * (ty - ny)));
                }
            // échelle (pompiers qui y montent) ou escalier (tous les piétons) : de son pied à l'autre bout d'un seul pas,
            // compté comme une vingtaine de cases (la montée est lente)
            int here = Key(x, y);
            if (linkAt == null || !linkAt.TryGetValue(here, out List<int>? linksHere))
                continue;
            foreach (int li in linksHere)
            {
                (int la, int lb, bool closed, bool breakable, bool usable, bool ladder) = Links[li];
                int other = la == here ? lb : lb == here ? la : -1;
                if (other < 0 || (ladder && !PathingLadder))
                    continue;
                if (closed && !(breakable && PathingBreak) && !(usable && PathingUse))
                    continue;
                float c = c0 + LadderCost + (closed ? LadderCost / 2 : 0);   // fenêtre à casser d'abord
                if (Has(other) && _cost[other] <= c)
                    continue;
                Set(other, c, here);
                int ox = other % g.Width, oy = other / g.Width;
                open.Enqueue((ox, oy), c + MathF.Sqrt((tx - ox) * (tx - ox) + (ty - oy) * (ty - oy)));
            }
        }
        if (Environment.GetEnvironmentVariable("FD3_DEBUG_CHEMIN") != null)
            Console.WriteLine($"recherche ({sx},{sy}) → ({tx},{ty}) : {guard} cases examinées, {(found >= 0 ? "trouvé" : "non trouvé")}{(reuse ? " (zone déjà connue)" : "")}, grille {g.Width}×{g.Height}");
        // échec sur une grande zone (toute la zone atteignable explorée) : retenu pour les recherches suivantes du même pas
        if (found < 0 && !reuse && !_rescuing && seen.Count >= PocketMax && guard < 200000)
        {
            _failGen = gen;
            _failStep = _s.Steps;
            _failStart = startKey;
            _failMode = mode;
            _failSeen = seen;
            _failSet = [.. seen];
        }
        // départ dans une petite poche fermée de toutes parts (resté sur un palier d'un autre étage, dans un mur) : il en sort
        // par la case libre la plus proche hors de la poche, sinon il ne pourrait plus jamais bouger
        if (found < 0 && seen.Count < PocketMax && !_rescuing && NearestOutside(g, sx, sy, [.. seen]) is Vector2 way)
        {
            _rescuing = true;
            List<Vector2> rest = FindPath(way, to, out bool restPartial);
            _rescuing = false;
            if (rest.Count > 0)
            {
                partial = restPartial;
                rest.Insert(0, way);
                LastPathDrops = true;
                return rest;
            }
        }
        if (found < 0)
        {
            // point inatteignable : on s'arrête à la case explorée la plus proche du point demandé
            int best = -1;
            float bd = float.MaxValue;
            foreach (int k in seen)
            {
                int x = k % g.Width, y = k / g.Width;
                float d = (x - tx) * (x - tx) + (y - ty) * (y - ty);
                if (d < bd && Free(x, y))
                {
                    bd = d;
                    best = k;
                }
            }
            if (best < 0 || best == Key(sx, sy))
            {
                partial = best >= 0;
                return [];
            }
            found = best;
            partial = true;
            to = new(((best % g.Width) + 0.5f) * Grid.CellSize, ((best / g.Width) + 0.5f) * Grid.CellSize);
        }
        List<Vector2> cells = [];
        List<bool> jump = [];   // passage (échelle, escalier) pour arriver à cette case
        for (int k = found; Has(k) && _prev[k] >= 0; k = _prev[k])
        {
            cells.Add(new(((k % g.Width) + 0.5f) * Grid.CellSize, ((k / g.Width) + 0.5f) * Grid.CellSize));
            int pk = _prev[k];
            jump.Add(Links.Any(l => (l.a == pk && l.b == k) || (l.b == pk && l.a == k)));
        }
        cells.Reverse();
        jump.Reverse();
        if (cells.Count > 0)
            cells[^1] = to;
        // passages (échelle, escalier) marqués dans « jump » : le lissage ne les saute jamais (sinon
        // le pompier filerait en ligne droite à travers le mur ou d'un étage à l'autre, au lieu de prendre l'échelle)
        // lissage : on saute les points intermédiaires quand la ligne droite est libre
        List<Vector2> smooth = [];
        Vector2 cur = from;
        int i = 0;
        while (i < cells.Count)
        {
            int j;
            if (jump[i])
                j = i;   // le passage lui-même : un pas à part
            else
            {
                int last = cells.Count - 1;
                for (int k = i + 1; k < cells.Count; k++)
                    if (jump[k])
                    {
                        last = k - 1;   // jamais au-delà du pied du passage
                        break;
                    }
                j = last;
                while (j > i && (!LineFree(cur, cells[j]) || CrossesWindow(cur, cells[j])))
                    j--;
            }
            smooth.Add(cells[j]);
            cur = cells[j];
            i = j + 1;
        }
        return smooth;
    }

    /// <summary>Coût d'un passage par l'échelle, en cases.</summary>
    public const float LadderCost = 20f;

    /// <summary>
    /// Jet d'un véhicule (lance sur le toit, l'eau passe en cloche) : seuls l'arrêtent les murs (des pièces, cloisons), les
    /// portes fermées et les obstacles épais (bâtiment, gros objet : plus de <see cref="WaterHopMax"/> d'affilée) ; une
    /// bordure, une barrière, une voiture ou un véhicule ne l'arrêtent pas.
    /// </summary>
    /// <param name="elevated">
    /// Feu en hauteur (toit, étage) : le jet monte en cloche jusqu'au bâtiment qui le porte ; il suffit que rien ne l'arrête
    /// avant d'atteindre ce bâtiment (le premier mur ou obstacle épais rencontré est celui du bâtiment).
    /// </param>
    /// <param name="overObjects">
    /// Feu en contrebas d'une pente : le jet passe au-dessus des objets (vignes, tonneaux, caisses) quelle que soit leur
    /// épaisseur, mais pas des murs, portes fermées et vitres intactes.
    /// </param>
    public bool WaterLineFree(Vector2 a, Vector2 b, bool elevated = false, bool overObjects = false, Rooms.Room? room = null)
    {
        if (_s.Grid is not { } g)
            return true;
        const float Step = 40;
        int n = (int)(Vector2.Distance(a, b) / Step) + 1;
        float run = 0;
        for (int i = 1; i < n; i++)
        {
            Vector2 p = Vector2.Lerp(a, b, (float)i / n);
            (int cx, int cy) = g.CellOf(new Vector3(p, 0));
            if (!g.Inside(cx, cy))
                return false;
            int k = g.Index(cx, cy);
            // feu dans une pièce (sous un plafond) : le jet ne passe ni par-dessus ni au travers d'un mur, même mince ;
            // seules une fenêtre cassée ou ouverte, une porte ouverte ou un passage le laissent entrer
            if (room != null)
            {
                if (JetStops(k, p))
                    return false;
                continue;
            }
            bool wall = IsClosedDoor(k) || IsWindowShut(k) || (BlockedBy.TryGetValue(k, out string? by) && by is "mur" or "cloison" or "mur de pièce");
            bool open = !wall && g.ZoneA[k] != 0 && !IsBlocked(k);
            run = open || overObjects ? 0 : run + Step;
            if (wall || run > WaterHopMax)
                return elevated;
        }
        return true;
    }

    /// <summary>
    /// Case qui arrête le jet d'une lance (en p) : porte fermée, vitre intacte, mur, mur de pièce ou cloison, et les cases
    /// hors zone de la grille du jeu (murs des bâtiments), sauf celles du milieu d'une pièce (meubles, piliers : on arrose
    /// par-dessus). Une fenêtre à la vitre cassée ou ouverte laisse passer ; les autres obstacles (meubles, gravats) aussi.
    /// </summary>
    public bool JetStops(int k, Vector2 p)
    {
        if (_s.Grid is not { } g || k < 0 || k >= g.ZoneA.Length)
            return true;
        if (IsWindowCell(k) && !IsWindowShut(k))
            return false;
        if (IsClosedDoor(k) || IsWindowShut(k) || (BlockedBy.TryGetValue(k, out string? by) && by is "mur" or "cloison" or "mur de pièce"))
            return true;
        return g.ZoneA[k] == 0 && !InsideRoom(p);
    }

    /// <summary>Distance aux murs d'une pièce en deçà de laquelle une case hors zone est un mur (au-delà : un meuble).</summary>
    public const float RoomWallBand = 120f;

    /// <summary>Le point est au milieu d'une pièce (à plus de RoomWallBand de ses murs), quel que soit l'étage.</summary>
    private bool InsideRoom(Vector2 p)
    {
        foreach (Rooms.Room r in _s.RoomList)
            if (p.X > r.Min.X + RoomWallBand && p.X < r.Max.X - RoomWallBand && p.Y > r.Min.Y + RoomWallBand && p.Y < r.Max.Y - RoomWallBand)
                return true;
        return false;
    }

    /// <summary>Largeur d'obstacle (unités) par-dessus laquelle passe le jet d'un véhicule.</summary>
    public const float WaterHopMax = 250f;

    /// <param name="ignoreFire">Vue (pas de marche) : ni les feux, ni les marches trop hautes ne l'arrêtent.</param>
    /// <summary>La ligne droite de a à b passe-t-elle par une fenêtre (lissage d'un chemin à pied : on ne la coupe pas) ?</summary>
    private bool CrossesWindow(Vector2 a, Vector2 b)
    {
        if (_s.Grid is not { } g || WindowCell.Length == 0)
            return false;
        int n = (int)(Vector2.Distance(a, b) / 40) + 1;
        for (int i = 1; i < n; i++)
        {
            (int cx, int cy) = g.CellOf(new Vector3(Vector2.Lerp(a, b, (float)i / n), 0));
            if (g.Inside(cx, cy) && IsWindowCell(g.Index(cx, cy)))
                return true;
        }
        return false;
    }

    public bool LineFree(Vector2 a, Vector2 b, bool ignoreFire = false)
    {
        if (_s.Grid is not { } g)
            return true;
        int n = (int)(Vector2.Distance(a, b) / 40) + 1;
        (int ax, int ay) = g.CellOf(new Vector3(a, 0));
        int prev = g.Inside(ax, ay) ? g.Index(ax, ay) : -1;
        for (int i = 1; i < n; i++)
        {
            Vector2 p = Vector2.Lerp(a, b, (float)i / n);
            (int cx, int cy) = g.CellOf(new Vector3(p, 0));
            if (!Free(cx, cy) || (!ignoreFire && FireCost(cx, cy) > 0))
                return false;
            int k = g.Index(cx, cy);
            if (IsWindowShut(k))
                return false;   // vitre intacte : ni vue ni passage
            if (!ignoreFire && prev >= 0 && k != prev && TooHigh(g, prev, k))
                return false;
            prev = k;
        }
        return true;
    }

    /// <summary>
    /// Différence de hauteur de sol au-delà de laquelle deux cases voisines ne se rejoignent pas à pied (un toit et la rue,
    /// deux étages) ; les rampes et escaliers dessinés dans la grille montent de moins d'un mètre par case.
    /// </summary>
    public const float MaxStep = 200f;
    /// <summary>Au-dessous de cet écart (cm), une case haute contre une case basse peut être le haut d'un mur (voir Floor).</summary>
    private const float WallTopRise = 300f;

    /// <summary>Poche (cases atteignables depuis le départ) assez petite pour être un piège, pas une pièce fermée.</summary>
    public const int PocketMax = 40;

    // sauvetage en cours (une seule fois par recherche)
    private bool _rescuing;

    /// <summary>Case libre la plus proche hors de la poche explorée, à un autre niveau que le départ, à moins de 8 cases.</summary>
    private Vector2? NearestOutside(Grid g, int cx, int cy, HashSet<int> pocket)
    {
        for (int r = 1; r < 8; r++)
        {
            Vector2? best = null;
            float bd = float.MaxValue;
            for (int dx = -r; dx <= r; dx++)
                for (int dy = -r; dy <= r; dy++)
                {
                    int x = cx + dx, y = cy + dy;
                    // seulement une case d'un autre niveau : une petite pièce fermée par une porte ne se quitte pas à travers le mur
                    if (Math.Max(Math.Abs(dx), Math.Abs(dy)) != r || !g.Inside(x, y) || !Free(x, y) || pocket.Contains(g.Index(x, y))
                        || MathF.Abs(g.GroundHeight[g.Index(x, y)] - g.GroundHeight[g.Index(cx, cy)]) <= MaxStep)
                        continue;
                    float d = dx * dx + dy * dy;
                    if (d < bd)
                    {
                        bd = d;
                        best = new Vector2((x + 0.5f) * Grid.CellSize, (y + 0.5f) * Grid.CellSize);
                    }
                }
            if (best != null)
                return best;
        }
        return null;
    }

    private bool TooHigh(Grid g, int a, int b) =>
        MathF.Abs(g.GroundHeight[a] - g.GroundHeight[b]) > MaxStep && !(PathingGrapple && (IsGrappleCell(a) || IsGrappleCell(b)));
}
