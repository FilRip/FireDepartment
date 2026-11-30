using System.Numerics;
using OpenFD.Fire;

namespace OpenFD.Game;

// Vue FPS (touche F) : le joueur conduit lui-même un pompier (ou un véhicule). Son intelligence est coupée (il n'attaque
// plus les feux de lui-même), il avance au clavier sur les cases libres, et arrose le feu qu'il vise.
public sealed partial class UnitManager
{
    /// <summary>Plus grande marche que l'unité conduite par le joueur franchit d'un pas (au-delà : un mur, un toit).</summary>
    public const float ManualMaxStep = 70f;

    /// <summary>Angle du cône de visée de la lance en vue FPS (radians) : un feu dans ce cône et à portée est arrosé.</summary>
    public const float AimCone = 0.26f;

    /// <summary>
    /// Pas fait au clavier : l'unité glisse le long des murs (déplacement en X puis en Y si le pas entier est bloqué), monte
    /// ou descend les petites marches et suit la hauteur du sol. Tout ordre en cours (chemin, porte, civil…) est oublié.
    /// Rend vrai si l'unité a bougé.
    /// </summary>
    public bool ManualStep(Unit u, Vector2 delta)
    {
        if (delta.LengthSquared() < 1e-6f || u.Unconscious || u.Destroyed || u.OnBoard || u.OnLadder != null)
            return false;
        if (u.Carry == CarryPhase.Lifting || u.Carry == CarryPhase.Dropping)
            return false;
        StopOrders(u);
        Vector2 from = new Vector2(u.Position.X, u.Position.Y);
        bool saved = Paths.PathingVehicle;
        int savedClear = Paths.Clearance, savedSelf = Paths.SelfId;
        Paths.PathingVehicle = false;
        Paths.Clearance = u.IsVehicle ? u.DriveClearance : 0;
        Paths.SelfId = u.IsVehicle ? u.Id : 0;   // un véhicule ne se bloque pas sur ses propres cases
        try
        {
            foreach (Vector2 step in new[] { delta, new Vector2(delta.X, 0), new Vector2(0, delta.Y) })
            {
                if (step.LengthSquared() < 1e-6f)
                    continue;
                Vector2 to = from + step;
                if (!CanStandManual(u, to))
                    continue;
                u.Position = new Vector3(to, Ground(to));
                return true;
            }
            return false;
        }
        finally
        {
            Paths.PathingVehicle = saved;
            Paths.Clearance = savedClear;
            Paths.SelfId = savedSelf;
        }
    }

    /// <summary>Ordre en cours oublié (chemin, porte, véhicule à rejoindre, escalier, armoire) : le joueur reprend la main.</summary>
    public void StopOrders(Unit u)
    {
        u.Path.Clear();
        u.Opening = null;
        u.GoTo = null;
        u.GoToVehicle = null;
        u.Stairs = null;
        u.UseTarget = null;
    }

    /// <summary>L'eau d'une lance traverse cette case : seuls les murs, objets du décor et portes fermées l'arrêtent (pas les véhicules).</summary>
    public bool WaterPasses(int cx, int cy)
    {
        bool saved = Paths.PathingVehicle;
        int savedClear = Paths.Clearance, savedSelf = Paths.SelfId;
        Paths.PathingVehicle = true;
        Paths.Clearance = 0;
        Paths.SelfId = 0;
        bool free = Paths.FreeCell(cx, cy);
        Paths.PathingVehicle = saved;
        Paths.Clearance = savedClear;
        Paths.SelfId = savedSelf;
        return free;
    }

    /// <summary>Case libre (et assez de place autour pour un véhicule), sans marche trop haute depuis la position actuelle.</summary>
    private bool CanStandManual(Unit u, Vector2 to)
    {
        if (_s.Grid is not { } g)
            return true;
        (int cx, int cy) = g.CellOf(new Vector3(to, 0));
        if (!Paths.Free(cx, cy))
            return false;
        if (!u.IsVehicle && !Paths.WalkableCell(cx, cy))
            return false;
        return MathF.Abs(Ground(to) - u.Position.Z) <= ManualMaxStep;
    }

    /// <summary>
    /// Feu visé par la lance en vue FPS : allumé, à portée de la lance, dans le cône de visée autour de la direction
    /// <paramref name="dir"/> depuis l'œil <paramref name="eye"/>, sans mur entre l'unité et lui ; le plus proche du centre.
    /// <paramref name="flat"/> : visée à plat (seulement le cap : camion, vue à la troisième personne). Camion à lance :
    /// seulement dans l'angle de sa lance (CannonAngle).
    /// </summary>
    public HotPoint? AimedFire(Unit u, Vector3 eye, Vector3 dir, bool flat = false)
    {
        if (u.Nozzle == null)
            return null;
        Vector2 me = new Vector2(u.Position.X, u.Position.Y);
        float range = MathF.Max(150, u.Nozzle.RangeMax) * 1.1f;
        HotPoint? best = null;
        float bestAngle = AimCone;
        foreach (HotPoint h in _s.Fire.HotPoints)
        {
            if (!h.Lit)
                continue;
            Vector2 f = new Vector2(h.Position.X, h.Position.Y);
            if (Vector2.Distance(me, f) > range)
                continue;
            Vector3 to = h.Position + new Vector3(0, 0, 40) - eye;
            if (u.IsVehicle && MathF.Abs(MathF.IEEERemainder(MathF.Atan2(f.Y - me.Y, f.X - me.X) - u.Heading, 2 * MathF.PI)) > CannonAngle)
                continue;
            if (flat)
                to = new Vector3(to.X, to.Y, 0);
            float len = to.Length();
            if (len < 1)
                continue;
            float angle = MathF.Acos(Math.Clamp(Vector3.Dot(to / len, dir), -1, 1));
            // près de l'unité, le cône s'élargit (un feu à ses pieds se voit sous un grand angle)
            float allowed = MathF.Max(AimCone, MathF.Atan2(120, len));
            if (angle > allowed || angle >= bestAngle + (allowed - AimCone))
                continue;
            // même règle que l'intelligence des pompiers : étage (ou hauteur portée par une lance de camion), sans mur entre eux
            if (!JetHeightOk(u, me, h, out bool slope) || (Vector2.Distance(me, f) > 130 && !JetLineFree(u, me, h, slope)))
                continue;
            best = h;
            bestAngle = angle;
        }
        return best;
    }
}
