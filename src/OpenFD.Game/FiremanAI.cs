using System.Numerics;
using OpenFD.Fire;
using OpenFD.Formats;

namespace OpenFD.Game;

// ===================================================================================================================
// IA des pompiers (et du médecin, du technicien…) : ce qu'un pompier décide seul, sans ordre du joueur.
//  - éteindre le feu qu'il voit à sa portée quand il est inoccupé (FiremanAutoAttack) ;
//  - (ailleurs, dans le même esprit : se recharger en eau près d'un camion — Units.Resupply —, ranimer un collègue
//    évanoui — Units.Revive —, se soigner près d'une ambulance — Health.UpdateHealth).
// Les véhicules ont leur propre IA : VehicleAI.cs.
// ===================================================================================================================
public sealed partial class UnitManager
{
    /// <summary>Mode défense (touche D ; A le retire) : l'unité n'arrose plus que les feux à portée de sa lance, d'où elle est,
    /// sans aller d'elle-même vers les autres ni manœuvrer.</summary>
    public void SetDefensive(Unit u, bool on)
    {
        if (u.Defensive == on)
            return;
        u.Defensive = on;
        Log.Add($"{_s.Time,6:0} s : {u.Name} {(on ? "en mode défense" : "reprend son comportement normal")}");
    }

    /// <summary>À chaque pas : chaque unité inoccupée regarde s'il y a un feu à éteindre (pompier ou véhicule à lance).</summary>
    private void AutoAttack(Unit u)
    {
        if (u.PlayerDriven)
            return;   // vue FPS : c'est le joueur qui choisit le feu
        if (u.IsVehicle)
            VehicleAutoAttack(u);
        else if (u.IsCanon)
            CanonAutoAttack(u);   // il arrose d'où il est, sans jamais se déplacer de lui-même
        else
            FiremanAutoAttack(u);
    }

    /// <summary>Pompier inoccupé : il arrose de lui-même le feu qu'il voit à portée de sa lance (plus le recul qu'il garde
    /// devant le feu), sans mur entre eux et à peu près au même étage.</summary>
    /// <summary>Feux qu'un pompier a renoncé à atteindre (pas de chemin), et jusqu'à quand : tous retenus, sans quoi deux feux
    /// inaccessibles se relaient et il recherche sans fin un chemin de l'un à l'autre (Petrochemical : la partie se figeait).</summary>
    private readonly Dictionary<int, Dictionary<uint, float>> _autoGiveUp = new();

    private void FiremanAutoAttack(Unit u)
    {
        if (!IdleWithWater(u))
            return;
        if ((u.Id + _autoTick) % 3 != 0)
            return;   // une fois sur trois pas : assez réactif
        float reach = MathF.Max(150, u.Nozzle!.RangeMax) + ExtraStandoff;
        // il repère les feux bien au-delà de sa lance (AutoAttackRange, réglage du jeu) et s'en approche pour arroser
        // le plus proche de lui parmi ceux qu'il voit (après un ordre d'attaque : le plus proche du dernier feu demandé ou
        // éteint, FireFocus), sauf celui qu'il vient de renoncer à atteindre
        if (!_autoGiveUp.TryGetValue(u.Id, out Dictionary<uint, float>? given))
            _autoGiveUp[u.Id] = given = new();
        foreach (uint old in given.Where(kv => kv.Value <= _s.Time).Select(kv => kv.Key).ToList())
            given.Remove(old);
        // (mode défense : seulement à portée de sa lance, il ne se déplace pas)
        if (FindVisibleFire(u, u.Defensive ? reach : reach * MathF.Max(1, AutoAttackRange), float.MaxValue, nearest: true, skip: given) is not { } best)
            return;
        u.GoToVehicle = null;
        float d = Vector2.Distance(new(u.Position.X, u.Position.Y), new(best.Position.X, best.Position.Y));
        if (d <= reach)
        {
            u.Target = best;
            u.Status = $"arrose {best.Name}";
            return;
        }
        if (u.Defensive)
            return;
        // feu hors d'atteinte (pas de chemin) : il n'insiste pas avant 10 s
        Attack(u, best);
        if (!u.Moving && u.Target == null)
            given[best.Id] = _s.Time + 10;
    }

    /// <summary>Unité libre (ni ordre en cours, ni blessée, ni à bord) qui a encore de l'eau.</summary>
    private bool IdleWithWater(Unit u) =>
        !(u.Destroyed || u.ScriptHold > _s.Time || u.InjuredTimer > 0 || u.Unconscious || u.OnBoard || u.Hidden || u.Moving || u.Target != null || u.Nozzle == null || !HasHoseWater(u)
          || (!u.Nozzle.InfiniteReserve && u.Nozzle.Reserve <= 0) || u.GoTo != null || u.Opening != null
          || (u.GoToVehicle != null && (u.Nozzle.Reserve < u.Nozzle.ReserveMax || Civilians.Any(c => c.Leader == u)))
          || u.UseTarget != null || u.ReviveTarget != null || u.CareUnit != null || u.CareCivilian != null || u.Boarding || u.IsCarrying || u.Climb != ClimbPhase.None
          || u.OnLadder != null || u.Stairs != null);

    /// <summary>
    /// Feu le plus intéressant (le plus proche, et le plus fort) que l'unité voit à moins de <paramref name="range"/>,
    /// dans un angle de ± <paramref name="angle"/> autour de son cap (lance d'un véhicule) ; null s'il n'y en a pas.
    /// L'eau passe par-dessus les véhicules : seuls les murs et les portes fermées cachent le feu.
    /// </summary>
    private HotPoint? FindVisibleFire(Unit u, float range, float angle, bool nearest = false, IReadOnlyDictionary<uint, float>? skip = null, float? minRange = null)
    {
        Vector2 me = new Vector2(u.Position.X, u.Position.Y);
        HotPoint? best = null;
        float bs = float.MaxValue;
        foreach (HotPoint h in _s.Fire.HotPoints)
        {
            if (!h.IsBurning || skip?.ContainsKey(h.Id) == true || (h.Electrified && !WaterTruck(u)) || !AgentSuits(u, h))   // feu électrique sous tension, ou mauvais agent : jamais de leur plein gré
                continue;
            Vector2 f = new Vector2(h.Position.X, h.Position.Y);
            float d = Vector2.Distance(me, f);
            if (d > range || d < (minRange ?? u.Nozzle!.RangeMin))
                continue;
            if (!JetHeightOk(u, me, h, out bool slope))
                continue;
            if (angle < MathF.PI && MathF.Abs(MathF.IEEERemainder(MathF.Atan2(f.Y - me.Y, f.X - me.X) - u.Heading, 2 * MathF.PI)) > angle)
                continue;
            // après un ordre d'attaque : classés selon leur distance au dernier feu demandé ou éteint (FireFocus), pour finir
            // le même foyer ; sinon selon leur distance à l'unité
            float rank = u.FireFocus is { } focus ? Vector2.Distance(focus, f) : d;
            float score = nearest ? rank : rank - 200 * MathF.Min(1, h.Intensity / MathF.Max(1, h.Class.IntensityMax));
            if (score >= bs)
                continue;
            if (!JetLineFree(u, me, h, slope))
                continue;
            bs = score;
            best = h;
        }
        return best;
    }

    /// <summary>
    /// Hauteur du feu permise pour la lance : un pompier à pied, son étage ; la lance d'un véhicule et le canon portent aussi
    /// en hauteur (toits, étages). <paramref name="slope"/> : feu posé sur une pente, vu comme au même niveau.
    /// </summary>
    private bool JetHeightOk(Unit u, Vector2 me, HotPoint h, out bool slope)
    {
        bool high = u.IsVehicle || u.IsCanon;
        float dz = h.Position.Z - u.Position.Z;
        // lance d'un véhicule ou canon : un feu posé sur une pente (plus bas ou plus haut, sans marche d'étage entre les
        // deux) se voit comme un feu au même niveau (WineMansion : la pente d'herbe en feu sous le camion)
        slope = high && MathF.Abs(dz) > 350 && OnSlope(me, new Vector2(h.Position.X, h.Position.Y), h.Position.Z);
        return slope || (high ? dz >= -350 && dz <= VehicleFireHeight : MathF.Abs(dz) <= 350);
    }

    /// <summary>
    /// Le jet de la lance atteint le feu depuis l'unité : l'eau passe par-dessus les véhicules, seuls les murs et les portes
    /// fermées l'arrêtent.
    /// </summary>
    private bool JetLineFree(Unit u, Vector2 me, HotPoint h, bool slope)
    {
        bool high = u.IsVehicle || u.IsCanon;
        float dz = h.Position.Z - u.Position.Z;
        Vector2 f = new Vector2(h.Position.X, h.Position.Y);
        bool saved = Paths.PathingVehicle;
        int savedClear = Paths.Clearance;
        Paths.PathingVehicle = true;
        Paths.Clearance = 0;
        Vector2 end = f - Vector2.Normalize(f - me + new Vector2(0.01f, 0)) * 120;
        // feu en hauteur (sur un toit) : le jet passe au-dessus du bâtiment qui le porte (le bout de la ligne peut y être)
        // en contrebas sur une pente : le jet part d'en haut et passe au-dessus des objets, jamais à travers un mur
        // feu dans une pièce : le jet n'y entre que par une ouverture (fenêtre cassée ou ouverte, porte ouverte, passage) ;
        // ni « par-dessus » ni saut d'obstacle (avant, le camion arrosait à travers les murs)
        Rooms.Room? room = high || slope ? RoomOfFire(h) : null;
        bool seen = high || slope ? Paths.WaterLineFree(me, end, elevated: !slope && dz > FloorStep, overObjects: slope && dz < 0, room: room) : LineFree(me, end, ignoreFire: true);
        Paths.PathingVehicle = saved;
        Paths.Clearance = savedClear;
        return seen;
    }

    private Dictionary<string, Rooms.Room>? _roomByName;

    /// <summary>Pièce qui contient le feu (sous son plafond : un feu posé sur le toit n'est pas dans la pièce) ; null dehors.</summary>
    private Rooms.Room? RoomOfFire(HotPoint h)
    {
        if (!_s.RoomOf.TryGetValue(h.Id, out string? name) || name == "")
            return null;
        _roomByName ??= _s.RoomList.GroupBy(r => r.Name).ToDictionary(x => x.Key, x => x.First());
        return _roomByName.TryGetValue(name, out Rooms.Room? r) && h.Position.Z <= r.Max.Z ? r : null;
    }

    /// <summary>Essais : l'unité, là où elle est, verrait ce feu et pourrait l'arroser (hauteur et ligne du jet).</summary>
    public bool JetSeesForTest(Unit u, HotPoint h)
    {
        Vector2 me = new Vector2(u.Position.X, u.Position.Y);
        return JetHeightOk(u, me, h, out bool slope) && JetLineFree(u, me, h, slope);
    }

    /// <summary>Hauteur maximale (au-dessus de l'unité) d'un feu que la lance d'un véhicule ou un canon arrose d'elle-même (toits, étages).</summary>
    public const float VehicleFireHeight = 1500f;

    /// <summary>Essais : le feu que l'unité choisirait de lui-même à portée de sa lance, parmi ceux qui ne sont pas écartés.</summary>
    public HotPoint? VisibleFireForTest(Unit u, IReadOnlyDictionary<uint, float> skip) =>
        u.Nozzle == null ? null : FindVisibleFire(u, u.Nozzle.RangeMax, float.MaxValue, nearest: true, skip: skip);

    /// <summary>Plus grande remontée du sol entre deux points voisins (50 unités) en descendant une pente : au-delà, un mur.</summary>
    public const float SlopeStep = 120f;

    /// <summary>
    /// Le feu (en b, à la hauteur fireZ) est posé sur le sol, et ce sol descend de a jusqu'à lui (ou monte, pour un feu plus
    /// haut) sans remonter en chemin : une pente (herbe, talus) ou une terrasse vue d'en haut (on arrose par-dessus le muret).
    /// Un mur de bâtiment entre les deux remonte, et un feu à un autre étage n'est pas posé sur le sol de la carte : refusés.
    /// </summary>
    private bool OnSlope(Vector2 a, Vector2 b, float fireZ)
    {
        if (MathF.Abs(fireZ - Ground(b)) > 200)
            return false;
        // du haut vers le bas
        (Vector2 hi, Vector2 lo) = Ground(a) >= Ground(b) ? (a, b) : (b, a);
        int n = (int)(Vector2.Distance(a, b) / 50) + 1;
        float prev = Ground(hi);
        for (int i = 1; i <= n; i++)
        {
            float z = Ground(Vector2.Lerp(hi, lo, (float)i / n));
            if (z - prev > SlopeStep)
                return false;
            prev = z;
        }
        return true;
    }

    // ---- diagnostics (OpenFD.Tools) ----
    /// <summary>Pourquoi le véhicule n'arrose pas le feu h de lui-même (essais).</summary>
    public string VehicleAutoDiag(Unit u, HotPoint h)
    {
        Vector2 me = new Vector2(u.Position.X, u.Position.Y), f = new Vector2(h.Position.X, h.Position.Y);
        bool saved = Paths.PathingVehicle;
        Paths.PathingVehicle = true;
        bool seen = Paths.WaterLineFree(me, f - Vector2.Normalize(f - me + new Vector2(0.01f, 0)) * 120);
        Paths.PathingVehicle = saved;
        string why = "";
        Paths.PathingVehicle = true;
        if (_s.Grid is { } g)
        {
            int n = (int)(Vector2.Distance(me, f) / 40) + 1;
            for (int i = 1; i < n && why == ""; i++)
            {
                Vector2 p = Vector2.Lerp(me, f, (float)i / n);
                (int cx, int cy) = g.CellOf(new Vector3(p, 0));
                int k = g.Index(cx, cy);
                if (!Paths.Free(cx, cy))
                    why = $" bloqué en ({p.X:0},{p.Y:0}) à {Vector2.Distance(me, p):0} : zone {g.ZoneA[k]} obstacle {(Paths.BlockedBy.TryGetValue(k, out string? bb) ? bb : Paths.IsBlocked(k) ? "?" : "-")} véhicule {Paths.IsVehicleBlocked(k)} porte {Paths.IsClosedDoor(k)}";
            }
        }
        Paths.PathingVehicle = saved;
        return $"{why} libre {IdleWithWater(u)} équipage {u.Crew.Count} cinématique {_s.Host?.Cinematic} agent {AgentSuits(u, h)} électrique {h.Electrified} dz {h.Position.Z - u.Position.Z:0} vu {seen}";
    }
    private int _autoTick;
    public bool AutoDiagSpot(Unit u, Vector2 p, HotPoint h)
    {
        if (_s.Grid is not { } g)
            return false;
        (int cx, int cy) = g.CellOf(new Vector3(p, 0));
        if (!FreeCell(cx, cy))
            return false;
        Vector2 f = new Vector2(h.Position.X, h.Position.Y);
        bool saved = Paths.PathingVehicle;
        Paths.PathingVehicle = true;
        bool ok = LineFree(p, f - Vector2.Normalize(f - p) * 120, ignoreFire: true);
        Paths.PathingVehicle = saved;
        return ok;
    }

    public string AutoDiag(Unit u)
    {
        Vector2 me = new Vector2(u.Position.X, u.Position.Y);
        HotPoint? h = _s.Fire.HotPoints.Where(h => h.IsBurning).OrderBy(h => Vector2.Distance(me, new(h.Position.X, h.Position.Y))).FirstOrDefault();
        if (h == null)
            return "aucun feu";
        Vector2 f = new Vector2(h.Position.X, h.Position.Y);
        List<HotPoint> near = _s.Fire.HotPoints.Where(x => x.IsBurning && Vector2.Distance(me, new(x.Position.X, x.Position.Y)) < 1500).ToList();
        int vis = near.Count(x =>
        {
            Vector2 g = new Vector2(x.Position.X, x.Position.Y);
            return LineFree(me, g - Vector2.Normalize(g - me) * 120, ignoreFire: true);
        });
        return $"[{near.Count} feux < 15 m, {vis} visibles : {string.Join(",", near.Take(4).Select(x => x.Name))}] {h.Name} d {Vector2.Distance(me, f):0} dz {h.Position.Z - u.Position.Z:0} vue {LineFree(me, f - Vector2.Normalize(f - me) * 120, ignoreFire: true)} angle {MathF.IEEERemainder(MathF.Atan2(f.Y - me.Y, f.X - me.X) - u.Heading, 2 * MathF.PI):0.00}";
    }

}
