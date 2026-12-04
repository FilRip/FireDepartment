using System.Numerics;
using OpenFD.Fire;

namespace OpenFD.Game;

// ===================================================================================================================
// IA des civils et de leur sauvetage :
//  - un pompier ou le médecin va chercher un civil (FetchCivilian) ; arrivé, le médecin réanime un civil inconscient,
//    un civil conscient se met à suivre son guide (RescueCivilian) ;
//  - le civil suit son guide par le chemin de la grille, le même que celui des pompiers (FollowLeader), et il est mis à
//    l'abri quand il arrive avec lui près de l'ambulance (Follow) ;
//  - les déplacements commandés par les scripts (IA_CmdMoveTo : figurants des cinématiques) passent aussi par Follow.
// ===================================================================================================================
public sealed partial class UnitManager
{
    /// <summary>Clic droit sur un civil : l'unité va le chercher (et le médecin le réanime s'il est inconscient).</summary>
    public void FetchCivilian(Unit u, Civilian c)
    {
        if (u.IsVehicle)
            return;
        // pompier canon, éclaireur, désincarcérateur… : [CAPACITIES_ACTIONS] CanRescue = 0, il ne secourt pas les civils
        if (!u.CanRescue)
        {
            NotARescuer(u);
            return;
        }
        if (u.IsCarrying)
        {
            u.Status = $"porte déjà {CarriedName(u)}";
            return;
        }
        if (c.Carrier != null)
        {
            u.Status = $"{c.Name} est déjà porté";
            return;
        }
        if (IsBuried(c))
        {
            u.Status = "dégagez d'abord les gravats";   // voir Dog.cs
            if (PlayerCommand)
                Sounds.Add(("VOCAL_IMPOSSIBLE_TO_ACCESS", null));
            return;
        }
        if (!Order(u, new(c.Position.X, c.Position.Y)))
            return;
        u.GoTo = c;
        u.Status = $"va chercher {c.Name}";
    }

    /// <summary>
    /// Ordre refusé : cette unité ne secourt personne (spécialiste chimique, canon, éclaireur…) : voix « je n'ai pas cette
    /// compétence » (pas « hors d'atteinte » : le civil, lui, est accessible).
    /// </summary>
    private void NotARescuer(Unit u)
    {
        u.Status = "ne peut pas secourir";
        if (PlayerCommand)
            Sounds.Add(("VOCAL_NO_SKILLS_FOR_THIS_ACTION", null));
    }

    /// <summary>Unité arrivée près du civil qu'elle venait chercher : le médecin le réanime s'il est inconscient ; conscient,
    /// il la suit. Un médecin arrêté sans ordre à côté d'un civil inconscient le réanime de lui-même.</summary>
    private void RescueCivilian(Unit u, float dt)
    {
        Vector2 me = new Vector2(u.Position.X, u.Position.Y);
        // médecin arrêté sans ordre à côté d'un civil inconscient : il le réanime de lui-même
        if (u.CanHeal && u.GoTo == null && u.GoToVehicle == null && !u.Moving && u.Target == null)
            u.GoTo = Civilians.FirstOrDefault(c => c.State == CivilianState.Unconscious && !c.Hidden && !IsBuried(c) && Vector2.Distance(me, new(c.Position.X, c.Position.Y)) < 250);
        if (u.GoTo is { } c && !u.Moving)
        {
            if (Vector2.Distance(me, new(c.Position.X, c.Position.Y)) > ReachDistance * 2.5f)
            {
                u.GoTo = null;
                u.Status = "civil hors d'atteinte";
                return;
            }
            if (c.State == CivilianState.Unconscious)
            {
                // pompier : il soulève le civil et le porte sur son dos jusqu'à l'ambulance ; le médecin le réanime sur place
                if (!u.CanHeal)
                {
                    u.GoTo = null;
                    if (c.Carrier == null && !u.IsCarrying)
                        StartCarry(u, c);
                    return;
                }
                u.HealTimer += dt;
                u.Status = $"réanime {c.Name} ({u.HealTimer / HealSeconds:P0})";
                if (u.HealTimer >= HealSeconds)
                {
                    c.State = CivilianState.Conscious;
                    u.HealTimer = 0;
                    Sounds.Add(("SC_WAKEUP_CIVIL", c.Position));   // le civil revient à lui
                    Log.Add($"{_s.Time,6:0} s : {c.Name} réanimé");
                }
                return;
            }
            if (c.State == CivilianState.Conscious)
            {
                c.Leader = u;
                u.GoTo = null;
                u.Status = $"{c.Name} le suit";
            }
        }
    }

    // ---- civil inconscient porté par un pompier (animations du jeu : cc_lift_body, sc_walk_generic_body, cc_drop_body) ----
    public const float LiftSeconds = 3f, DropSeconds = 3f;
    /// <summary>Vitesse d'un pompier qui porte un corps (part de sa vitesse normale ; options : Gameplay).</summary>
    public static float CarrySpeed = 0.6f;

    private void StartCarry(Unit u, Civilian c)
    {
        BeginLift(u, c.Position);
        u.Carrying = c;
        c.Carrier = u;
        c.Leader = null;
        u.Status = $"soulève {c.Name}";
    }

    /// <summary>
    /// Pompier (ou médecin) inconscient : un collègue le soulève et l'emmène à l'ambulance ou au poste de soins, comme un
    /// civil (jeu d'origine) ; il s'y relève. Réglage caché ReanimateFirefighter : le ranimer sur place à la place.
    /// </summary>
    private void StartCarryUnit(Unit u, Unit victim)
    {
        BeginLift(u, victim.Position);
        u.CarryingUnit = victim;
        victim.CarriedBy = u;
        u.Status = $"soulève {UnitName(victim)}";
    }

    private static void BeginLift(Unit u, Vector3 victim)
    {
        u.Path.Clear();
        u.Target = null;
        u.Carry = CarryPhase.Lifting;
        u.CarryTimer = 0;
        u.DropHere = false;
        u.Heading = MathF.Atan2(victim.Y - u.Position.Y, victim.X - u.Position.X);
    }

    // nom de ce que l'unité porte (civil ou collègue)
    private string CarriedName(Unit u) => u.Carrying?.Name ?? (u.CarryingUnit is { } v ? UnitName(v) : "");

    /// <summary>Double-clic sur une unité qui porte quelqu'un (civil ou collègue) : elle le pose au sol là où elle est (après l'échelle).</summary>
    public void PutDownCivilian(Unit u)
    {
        if (!u.IsCarrying || u.Carry == CarryPhase.Dropping)
            return;
        u.DropHere = true;
        u.Status = u.OnLadder != null || u.Stairs != null || u.Climb != ClimbPhase.None ? $"posera {CarriedName(u)} en bas" : $"pose {CarriedName(u)} au sol";
    }

    /// <summary>Le pompier pose ce qu'il porte là où il est (il tombe inconscient, monte dans un véhicule, double-clic…).</summary>
    private void DropVictimHere(Unit u)
    {
        Vector3 ground = new Vector3(u.Position.X, u.Position.Y, Ground(new(u.Position.X, u.Position.Y)));
        if (u.Carrying is { } c)
        {
            c.Carrier = null;
            c.Position = ground;
        }
        if (u.CarryingUnit is { } v)
        {
            v.CarriedBy = null;
            v.Position = ground;
        }
        u.Carrying = null;
        u.CarryingUnit = null;
        u.Carry = CarryPhase.None;
        u.CarryTimer = 0;
        u.DropHere = false;
    }

    /// <summary>
    /// Où mettre un civil à l'abri : les ambulances (et l'hélicoptère posé), à VehicleReach ; les postes de soins du niveau
    /// (Ch_Plant : « un poste médical dans lequel nous pouvons emmener les victimes secourues »), sur leur flèche ; les
    /// salles de secours (croix rouge seule, Eurotunnel), où la victime est seulement posée (<c>drop</c>).
    /// </summary>
    private List<(Vector3 pos, float reach, Unit? vehicle, bool drop)> Shelters()
    {
        List<(Vector3 pos, float reach, Unit? vehicle, bool drop)> list = Units.Where(v => v.IsAmbulance && !v.Destroyed && !v.Hidden).Select(v => (v.Position, VehicleReach, (Unit?)v, false)).ToList();
        list.AddRange(HealPoints.Where(HealPointActive).Select(p => (p.Position, HealPointReach, (Unit?)null, false)));
        list.AddRange(DropZones.Where(DropZoneActive).Select(z => (z.Position, DropZoneReach, (Unit?)null, true)));
        return list;
    }

    /// <summary>Ambulance (ou poste de soins) la plus proche à laquelle on peut aller : le porteur s'y rend de lui-même.</summary>
    private bool GoToNearestAmbulance(Unit u)
    {
        Vector2 me = new Vector2(u.Position.X, u.Position.Y);
        foreach ((Vector3 pos, float reach, Unit? vehicle, bool drop) in Shelters().OrderBy(s => Vector2.Distance(me, new(s.pos.X, s.pos.Y))))
        {
            Vector2 ap = new Vector2(pos.X, pos.Y);
            Vector2 spot = Walkable(ap + Vector2.Normalize(me - ap + new Vector2(0.01f, 0)) * reach * 0.8f);
            if (Order(u, spot))
            {
                // ambulance : retenue comme pour un ordre du joueur, pour la rejoindre si elle part ailleurs (FollowVehicle)
                if (vehicle != null)
                {
                    u.GoToVehicle = vehicle;
                    u.GoToVehicleAim = VehicleAim(vehicle);
                }
                u.Status = drop ? $"porte {CarriedName(u)} vers la salle de secours" : $"porte {CarriedName(u)} vers l'ambulance";
                return true;
            }
        }
        u.Status = $"porte {CarriedName(u)} : pas de chemin vers une ambulance";
        return false;
    }

    private void CarryVictim(Unit u, float dt)
    {
        Civilian? c = u.Carrying;
        Unit? v = u.CarryingUnit;
        if (c == null && v == null)
            return;
        // le porteur ne peut plus porter, ou celui qu'il porte n'est plus à porter (réveillé, mort…)
        bool lost = c != null ? c.State != CivilianState.Unconscious : !v!.Unconscious || v.Destroyed;
        if (u.Unconscious || u.OnBoard || u.Destroyed || lost)
        {
            DropVictimHere(u);
            return;
        }
        string name = CarriedName(u);
        // celui qu'il porte reste sur son dos
        void Hold()
        {
            if (c != null)
            {
                c.Position = u.Position;
                c.Heading = u.Heading;
            }
            if (v != null)
            {
                v.Position = u.Position;
                v.Heading = u.Heading;
            }
        }
        u.Target = null;
        switch (u.Carry)
        {
            case CarryPhase.Lifting:
                u.Path.Clear();
                u.CarryTimer += dt;
                Hold();
                if (u.CarryTimer >= LiftSeconds)
                {
                    u.Carry = CarryPhase.Walking;
                    u.CarryTimer = 0;
                    GoToNearestAmbulance(u);
                }
                break;
            case CarryPhase.Walking:
                Hold();
                // double-clic sur le porteur : il pose ce qu'il porte là où il est ; sur une échelle ou dans un escalier,
                // une fois en bas
                if (u.DropHere && u.OnLadder == null && u.Stairs == null && u.Climb == ClimbPhase.None)
                {
                    u.Path.Clear();
                    u.GoToVehicle = null;
                    u.Carry = CarryPhase.Dropping;
                    u.CarryTimer = 0;
                    u.Status = $"pose {name} au sol";
                    break;
                }
                if (u.Moving)
                    break;
                (Vector3 pos, float reach, Unit? vehicle, bool drop)? amb = Shelters().OrderBy(s => Vector3.Distance(s.pos, u.Position)).Select(s => ((Vector3 pos, float reach, Unit? vehicle, bool drop)?)s).FirstOrDefault();
                // (salle de secours : seulement une fois dans la salle, pas devant sa porte)
                if (amb is { } sh && (sh.drop ? DropZoneAt(u.Position) != null : Vector3.Distance(sh.pos, u.Position) < sh.reach * 1.5f))
                {
                    u.Carry = CarryPhase.Dropping;
                    u.CarryTimer = 0;
                    u.Heading = MathF.Atan2(sh.pos.Y - u.Position.Y, sh.pos.X - u.Position.X);
                    // salle de secours : la victime y est posée au sol (le script la compte là)
                    if (sh.drop)
                        u.DropHere = true;
                    u.Status = sh.drop ? $"pose {name} dans la salle de secours" : $"dépose {name} à l'ambulance";
                }
                else if (DropZones.Any(z => z.Area is { } room && InsideTrigger(room, u.Position)))
                {
                    // arrivé dans une salle de secours que le script vient de fermer (objectif rempli avec cette victime) :
                    // il la pose là quand même
                    u.Carry = CarryPhase.Dropping;
                    u.CarryTimer = 0;
                    u.DropHere = true;
                    u.Status = $"pose {name} dans la salle de secours";
                }
                else if (!u.Status.Contains("pas de chemin"))
                    u.Status = $"porte {name}";
                break;
            case CarryPhase.Dropping:
                u.Path.Clear();
                u.CarryTimer += dt;
                Hold();
                if (u.CarryTimer < DropSeconds)
                    break;
                if (u.DropHere)
                {
                    // posé au sol, toujours inconscient : un autre pompier pourra le reprendre (ou le médecin le soigner)
                    DropVictimHere(u);
                    u.Status = "attend les ordres";
                    // dans une salle de secours : le script recompte les victimes qui s'y trouvent
                    if (DropZoneAt(u.Position) is { } room)
                    {
                        RefireDropZoneTriggers(u, room);
                        Log.Add($"{_s.Time,6:0} s : {name} posé dans la salle de secours");
                        break;
                    }
                    Log.Add($"{_s.Time,6:0} s : {name} posé au sol");
                    break;
                }
                DropVictimHere(u);
                u.Status = "attend les ordres";
                if (c != null)
                {
                    Save(c);
                    Log.Add($"{_s.Time,6:0} s : {c.Name} déposé dans l'ambulance ({Rescued} sauvé(s))");
                    Sounds.Add(("VOCAL_CIVILIAN_SAVED", null));
                }
                else if (v != null)
                {
                    // collègue déposé à l'ambulance : il s'y relève (l'ambulance finit de le soigner)
                    v.Unconscious = false;
                    v.UnconsciousLife = 1;
                    v.Stamina = MathF.Max(v.Stamina, v.StaminaMax * ReviveStamina);
                    v.Status = "attend les ordres";
                    Log.Add($"{_s.Time,6:0} s : {name} déposé à l'ambulance, il se relève");
                }
                break;
        }
    }

    // un civil conscient suit l'unité qui est venue le chercher, en restant un peu derrière
    private void Follow(Civilian c, float dt)
    {
        // déplacement commandé par le script (IA_CmdMoveTo : figurants d'une cinématique)
        if (c.Path.Count > 0 && c.State == CivilianState.Conscious)
        {
            float st = c.RunSpeed * dt;
            while (st > 0 && c.Path.Count > 0)
            {
                Vector2 p0 = new Vector2(c.Position.X, c.Position.Y);
                Vector2 t = c.Path.Peek();
                Vector2 dv = t - p0;
                float len = dv.Length();
                if (len > 1e-3f)
                    c.Heading = MathF.Atan2(dv.Y, dv.X);
                if (len <= st)
                {
                    p0 = t;
                    c.Path.Dequeue();
                    st -= len;
                }
                else
                {
                    p0 += dv / len * st;
                    st = 0;
                }
                c.Position = new Vector3(p0, Ground(p0));
            }
            return;
        }
        // sur l'échelle d'un camion : il la monte ou la descend jusqu'au bout (même si son guide ne l'attend plus)
        if (c.OnLadder != null)
        {
            UpdateCivilianLadder(c, dt);
            return;
        }
        if (c.Leader is not { } l || c.State != CivilianState.Conscious)
            return;
        // arrivé à une ambulance (ou un poste de soins) avec son guide : il est mis à l'abri ; dans une salle de secours, il
        // y reste (son guide repart sans lui) et le script le compte
        // salle de secours : le civil y reste quand il est dans la salle et que son guide s'y est arrêté (un guide qui
        // repart l'emmène de nouveau, pour le sortir de là si le joueur le veut)
        if (!l.Moving && DropZoneAt(c.Position) is { } room && DropZoneAt(l.Position) == room)
        {
            c.Leader = null;
            c.FollowPath.Clear();
            c.Path.Clear();
            RefireDropZoneTriggers(l, room);
            Log.Add($"{_s.Time,6:0} s : {c.Name} attend dans la salle de secours");
            return;
        }
        foreach ((Vector3 pos, float reach, _, bool drop) in Shelters())
            if (!drop && Vector3.Distance(l.Position, pos) < reach * 1.5f && Vector3.Distance(c.Position, pos) < reach * 1.5f)
            {
                Save(c);
                Log.Add($"{_s.Time,6:0} s : {c.Name} mis à l'abri dans l'ambulance ({Rescued} sauvé(s))");
                Sounds.Add(("VOCAL_CIVILIAN_SAVED", null));
                return;
            }
        FollowLeader(c, l, dt);
    }

    /// <summary>
    /// Le civil suit son guide par le chemin de la grille (comme les pompiers) : il recalcule son chemin vers le guide
    /// quand celui-ci s'est déplacé, marche à sa vitesse (au plus celle d'un pompier qui court), et s'arrête un peu derrière lui.
    /// </summary>
    private void FollowLeader(Civilian c, Unit l, float dt)
    {
        // dans un escalier : il va au bout sans recalculer son chemin
        if (c.Stairs != null)
        {
            CivilianStairs(c, dt);
            return;
        }
        Vector2 me = new Vector2(c.Position.X, c.Position.Y);
        Vector2 to = new Vector2(l.Position.X, l.Position.Y);
        float d = Vector2.Distance(me, to);
        // dans la file d'attente d'une échelle (OnlyOneOnLadder) : il attend son tour, puis la prend ; son guide revenu
        // près de lui (même étage), il n'en a plus besoin
        if (c.LadderWait is { } w)
        {
            bool guideHere = d < 400 && MathF.Abs(l.Position.Z - c.Position.Z) < 150 && l.OnLadder == null;
            if (OnlyOneOnLadder && w.Ready && w.Truck.Ladder == w && !guideHere)
            {
                if (LadderTurn(w, c))
                {
                    c.LadderWait = null;
                    StartCivilianLadder(c, w, me, c.LadderUp ? w.Inside : w.Foot);
                }
                else
                    HoldCivilianAtLadder(c, w, dt);
                return;
            }
            c.LadderWait = null;
        }
        if (d < FollowDistance)
        {
            c.FollowPath.Clear();
            return;
        }
        // nouveau chemin : guide parti loin du point visé, chemin fini, ou de temps en temps
        c.Replan -= dt;
        if (c.FollowPath.Count == 0 || Vector2.Distance(c.FollowGoal, to) > 150 || c.Replan <= 0)
        {
            c.Replan = 0.6f;
            c.FollowGoal = to;
            c.FollowPath.Clear();
            // par les échelles dressées aussi, comme son guide (il ne casse ni n'ouvre la fenêtre)
            Paths.PathingLadder = true;
            List<Vector2> path;
            try
            {
                path = FindPath(me, to, out _);
            }
            finally
            {
                Paths.PathingLadder = false;
            }
            foreach (Vector2 p in path)
                c.FollowPath.Enqueue(p);
            if (c.FollowPath.Count == 0)
                c.FollowPath.Enqueue(to);
        }
        float speed = MathF.Min(MathF.Max(280f, l.Speed * 0.97f), 470f);
        if (d > 600)
            speed *= 1.1f;   // il rattrape son retard
        float st = speed * dt;
        while (st > 0 && c.FollowPath.Count > 0)
        {
            Vector2 t = c.FollowPath.Peek();
            // prochain pas : l'autre bout d'un escalier (lien du chemin) → il le prend, comme son guide
            if (StairsBetween(me, t) is { } stairs)
            {
                c.FollowPath.Clear();
                c.Stairs = stairs;
                c.StairsTimer = stairs.Duration;
                c.StairsFrom = new Vector3(me, Ground(me));
                bool down = Vector2.Distance(t, stairs.EndB) < Vector2.Distance(t, stairs.EndA);
                c.StairsTo = new Vector3(t, down ? stairs.HeightB : stairs.HeightA);
                c.Heading = MathF.Atan2(t.Y - me.Y, t.X - me.X);
                c.Position = c.StairsFrom;
                return;
            }
            // prochain pas : l'autre bout de l'échelle d'un camion → il y monte (ou descend), quand personne n'y monte
            if (LadderBetween(me, t) is { } ladder)
            {
                // une seule personne à la fois (OnlyOneOnLadder) : il prend sa place dans la file
                if (OnlyOneOnLadder && !LadderTurn(ladder, c))
                {
                    c.FollowPath.Clear();
                    c.LadderUp = _s.Grid is { } gq && CellIndex(gq, t) == ladder.InsideCell;
                    c.LadderWait = ladder;
                    c.LadderWaitSince = _s.Time;
                    return;
                }
                if (!OnlyOneOnLadder && !LadderFree(ladder))
                    break;
                c.FollowPath.Clear();
                StartCivilianLadder(c, ladder, me, t);
                return;
            }
            // inutile d'aller jusqu'au guide : il s'arrête à FollowDistance de lui
            if (c.FollowPath.Count == 1 && Vector2.Distance(t, to) < 1)
            {
                Vector2 away = me - to;
                t = to + (away.LengthSquared() > 1 ? Vector2.Normalize(away) : Vector2.UnitX) * (FollowDistance - 20);
            }
            Vector2 dv = t - me;
            float len = dv.Length();
            if (len > 1e-3f)
                c.Heading = MathF.Atan2(dv.Y, dv.X);
            if (len <= st)
            {
                me = t;
                c.FollowPath.Dequeue();
                st -= len;
            }
            else
            {
                me += dv / len * st;
                st = 0;
            }
        }
        c.Position = new Vector3(me, Ground(me));
        if (d > 3500)
        {
            Vector2 back = to - Vector2.Normalize(to - me) * 150;
            c.Position = new Vector3(back, Ground(back));
            c.FollowPath.Clear();
        }   // perdu : il rejoint son guide
    }

    /// <summary>
    /// Civil dans un escalier : escalier extérieur (Walk), il suit la volée comme le pompier ; escalier « téléporteur »,
    /// il ressort à l'autre bout au bout du même temps.
    /// </summary>
    private void CivilianStairs(Civilian c, float dt)
    {
        Teleport t = c.Stairs!;
        c.StairsTimer -= dt;
        if (c.StairsTimer > 0)
        {
            if (t.Walk)
                c.Position = Vector3.Lerp(c.StairsFrom, c.StairsTo, 1 - c.StairsTimer / MathF.Max(0.01f, t.Duration));
            return;
        }
        Vector2 end = new Vector2(c.StairsTo.X, c.StairsTo.Y);
        c.Position = new Vector3(end, Ground(end));
        c.Stairs = null;
        c.FollowGoal = new Vector2(float.MaxValue, 0);   // nouveau chemin vers son guide
    }

    public const float FollowDistance = 140f;

    /// <summary>Essais : le point est-il atteignable à pied depuis cette position (chemin complet sur la grille) ?</summary>
    public string AsciiMap(int x0, int y0, int x1, int y1, IList<Vector2>? path = null)
    {
        if (_s.Grid is not { } g)
            return "";
        HashSet<int> mark = new HashSet<int>();
        if (path != null)
            for (int k = 0; k + 1 < path.Count; k++)
                for (float t = 0; t <= 1; t += 0.02f)
                {
                    (int px, int py) = g.CellOf(new Vector3(Vector2.Lerp(path[k], path[k + 1], t), 0));
                    if (g.Inside(px, py))
                        mark.Add(g.Index(px, py));
                }
        System.Text.StringBuilder sb = new System.Text.StringBuilder();
        for (int y = y1 / 100; y >= y0 / 100; y--)
        {
            for (int x = x0 / 100; x <= x1 / 100; x++)
            {
                if (!g.Inside(x, y))
                {
                    sb.Append(' ');
                    continue;
                }
                int i = g.Index(x, y);
                sb.Append(mark.Contains(i) ? '*' : IsGrappleCell(i) ? 'g' : g.ZoneA[i] == 0 ? '#' : Paths.Occupied.Length > i && Paths.Occupied[i] > 0 ? 'o' : Paths.Blocked.Length > i && Paths.Blocked[i] ? (BlockedBy.TryGetValue(i, out string? by) && by == "mur" ? 'm' : 'x') : IsClosedDoor(i) ? 'D' : Openings.Any(d => d.Cells.Contains(i)) ? 'd' : '.');
            }
            sb.Append('\n');
        }
        return sb.ToString();
    }

    public bool CanReach(Vector2 from, Vector2 to)
    {
        List<Vector2> p = FindPath(from, to, out bool partial);
        return !partial && (p.Count > 0 || Vector2.Distance(from, to) < 100);
    }
}
