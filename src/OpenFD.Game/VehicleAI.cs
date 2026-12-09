using System.Numerics;
using OpenFD.Fire;

namespace OpenFD.Game;

// ===================================================================================================================
// IA et conduite des véhicules :
//  - véhicule à lance inoccupé : il arrose de lui-même le feu qu'il voit devant lui, à portée (VehicleAutoAttack) ;
//  - attaque d'un feu : il roule jusqu'à portée (VehicleAttack), puis manœuvre pour l'avoir dans l'angle de sa lance
//    (VehicleAim : recule en braquant, puis avance en braquant) ;
//  - conduite : pas de demi-tour sur place, il tourne en avançant et recule d'abord s'il doit repartir dans l'autre sens.
// L'IA des pompiers est dans FiremanAI.cs.
// ===================================================================================================================
public sealed partial class UnitManager
{
    public const float CannonAngle = 0.9f;          // [UNIT] XSprinklerAngleMax : débattement de la lance d'un véhicule

    /// <summary>
    /// Véhicule à lance inoccupé : il arrose de lui-même un feu visible à portée de sa lance, tout autour de lui (pas
    /// pendant une cinématique, ni avant que son équipage ait débarqué). D'abord ceux qui sont déjà dans l'angle de la
    /// lance ; sinon il manœuvre sur place pour se tourner (VehicleAim), sans partir ailleurs.
    /// </summary>
    private void VehicleAutoAttack(Unit u)
    {
        if (!IdleWithWater(u))
            return;
        if (_s.Host?.Cinematic == true || u.Crew.Count > 0)
            return;
        if ((u.Id + _autoTick) % 3 != 0)
            return;
        // après un ordre d'attaque (FireFocus) : le feu le plus proche du dernier éteint, même hors de l'angle de la lance
        // (mode défense : seulement dans l'angle de sa lance, sans manœuvrer)
        HotPoint? next = u.Defensive ? FindVisibleFire(u, u.Nozzle!.RangeMax, CannonAngle)
            : u.FireFocus != null ? FindVisibleFire(u, u.Nozzle!.RangeMax, float.MaxValue)
            : FindVisibleFire(u, u.Nozzle!.RangeMax, CannonAngle) ?? FindVisibleFire(u, u.Nozzle.RangeMax, float.MaxValue);
        if (next is { } best)
        {
            u.GoToVehicle = null;
            u.Target = best;
            u.Status = $"arrose {best.Name}";
            return;
        }
        // feu arrivé trop près (en deçà de la portée minimale de la lance) : il recule pour pouvoir l'arroser
        if (!u.Defensive && FindVisibleFire(u, u.Nozzle.RangeMin, float.MaxValue, nearest: true, minRange: 0) is { } close)
        {
            u.GoToVehicle = null;
            VehicleAttack(u, close);
        }
    }

    /// <summary>Feu hors de l'angle de la lance : manœuvre (recule en braquant, puis avance en braquant de l'autre côté ;
    /// le cap tourne dans les deux cas). true tant que le véhicule manœuvre.</summary>
    private bool VehicleAim(Unit u, HotPoint h, float diff, float dt)
    {
        if (MathF.Abs(diff) <= CannonAngle * 0.85f)
        {
            u.ManeuverLeft = 0;
            return false;
        }
        float sp = MathF.Max(120, u.Speed * 0.35f) * dt;
        if (u.ManeuverLeft <= 0)
        {
            u.ManeuverLeft = 450;
            u.ManeuverDir = u.ManeuverDir == -1 ? 1 : -1;
        }
        bool moved = DriveArc(u, sp, u.ManeuverDir, MathF.Sign(diff));
        if (!moved)
        {
            u.ManeuverDir = -u.ManeuverDir;
            u.ManeuverLeft = 450;
            moved = DriveArc(u, sp, u.ManeuverDir, MathF.Sign(diff));
        }
        if (!moved)
            u.Heading += MathF.Sign(diff) * 0.15f * dt;   // coincé de partout : tourne très lentement
        u.ManeuverLeft -= sp;
        u.Status = $"manœuvre pour viser {h.Name}";
        return true;
    }

    /// <summary>Véhicule à lance : s'il est trop loin, il roule jusqu'à portée (aux 2/3), l'avant tourné vers le feu.</summary>
    private void VehicleAttack(Unit v, HotPoint h)
    {
        Vector2 me = new Vector2(v.Position.X, v.Position.Y);
        Vector2 f = new Vector2(h.Position.X, h.Position.Y);
        float d = Vector2.Distance(me, f), range = v.Nozzle!.RangeMax;
        if (d <= range * 0.95f && d >= v.Nozzle.RangeMin)
        {
            v.Path.Clear();
            v.Target = h;
            v.Status = $"arrose {h.Name}";
            return;
        }
        Vector2 dir = d > 1 ? Vector2.Normalize(me - f) : Vector2.UnitX;
        float want = Math.Clamp(range * 0.65f, v.Nozzle.RangeMin + 200, range * 0.9f);
        if (!Drive(v, f + dir * want))
        {
            v.Target = null;
            return;
        }
        v.Target = h;
        v.Status = $"va arroser {h.Name}";
    }

    // ---- conduite des véhicules : pas de demi-tour sur place ; ils tournent en avançant (rayon de braquage), et quand il
    // faut repartir dans l'autre sens, ils reculent d'abord en braquant puis repartent en avant (manœuvre en deux temps)
    /// <summary>Rayon de braquage d'un véhicule de TurnSpeed 7 (camion standard) ; les autres en découlent.</summary>
    public const float TurnRadiusRef = 800f;

    private bool VehicleFits(Unit v, Vector2 p, float heading)
    {
        if (_s.Grid is not { } g)
            return true;
        Vector2 fwd = new Vector2(MathF.Cos(heading), MathF.Sin(heading));
        int saved = Paths.SelfId;
        bool savedPv = Paths.PathingVehicle;
        Paths.SelfId = v.Id;
        Paths.PathingVehicle = false;
        bool ok = true;
        foreach (float k in new[] { -280f, 0f, 280f })
        {
            Vector2 q = p + fwd * k;
            (int cx, int cy) = g.CellOf(new Vector3(q, 0));
            if (!FreeCell(cx, cy))
            {
                ok = false;
                break;
            }
        }
        Paths.SelfId = saved;
        Paths.PathingVehicle = savedPv;
        return ok;
    }

    /// <summary>Un pas de manœuvre : avance (dir 1) ou recule (dir -1) de s en tournant vers « turn » (signe) ; false si bloqué.</summary>
    private bool DriveArc(Unit v, float s, int dir, float turn)
    {
        Vector2 p = new Vector2(v.Position.X, v.Position.Y);
        float h = v.Heading + turn * s / v.TurnRadius;
        Vector2 np = p + new Vector2(MathF.Cos(h), MathF.Sin(h)) * s * dir;
        if (!VehicleFits(v, np, h))
            return false;
        v.Heading = h;
        v.Position = new Vector3(np, Ground(np));
        return true;
    }

    /// <summary>Vitesse minimale d'un véhicule en route (unités par seconde).</summary>
    public const float MinCreep = 150f;

    /// <summary>Dernier point du chemin dans le cercle de braquage, à moins de cette distance : le véhicule est arrivé.</summary>
    public const float ArriveSlack = 350f;
    /// <summary>Manœuvres (marche arrière) au plus pour sortir un point du cercle de braquage ; ensuite il s'arrête là.</summary>
    public const int MaxTurnTries = 3;

    /// <summary>
    /// Point t dans le cercle que décrit le véhicule en braquant à fond du côté où il est (diff : son angle par rapport au
    /// cap) : en avant, il tournerait autour sans jamais l'atteindre.
    /// </summary>
    private static bool InsideTurnCircle(Unit v, Vector2 p, Vector2 t, float diff)
    {
        float side = MathF.Sign(diff);
        Vector2 center = p + new Vector2(-MathF.Sin(v.Heading), MathF.Cos(v.Heading)) * v.TurnRadius * side;
        return Vector2.Distance(center, t) < v.TurnRadius * 0.9f;
    }

    /// <summary>Distance au plus (25 m) d'un ordre derrière le véhicule pour qu'il recule tout droit.</summary>
    public const float ReverseOnlyRange = 2500f;
    /// <summary>Écart au plus de l'axe du véhicule (à gauche ou à droite) : à peu près sa demi-largeur.</summary>
    public const float ReverseOnlyHalfWidth = 150f;

    /// <summary>
    /// Ordre de rouler juste derrière le véhicule (à moins de 25 m, entre le prolongement de ses deux côtés) : le point
    /// de son axe où il s'arrêtera en reculant tout droit ; null sinon (conduite ordinaire). Pas pour un bateau, ni si un
    /// obstacle barre le recul (il contourne alors, comme avant).
    /// </summary>
    public Vector2? ReverseSpot(Unit v, Vector2 dest)
    {
        if (!v.IsVehicle || v.IsBoat)
            return null;
        Vector2 p = new Vector2(v.Position.X, v.Position.Y);
        Vector2 fwd = new Vector2(MathF.Cos(v.Heading), MathF.Sin(v.Heading));
        Vector2 d = dest - p;
        float behind = -Vector2.Dot(d, fwd);
        float side = MathF.Abs(d.X * fwd.Y - d.Y * fwd.X);
        if (behind < 50 || behind > ReverseOnlyRange || side > ReverseOnlyHalfWidth)
            return null;
        for (float k = MathF.Min(100, behind); ; k = MathF.Min(k + 100, behind))
        {
            if (!VehicleFits(v, p - fwd * k, v.Heading))
                return null;
            if (k >= behind)
                break;
        }
        return p - fwd * behind;
    }

    /// <summary>Marche arrière tout droit jusqu'au point du chemin (ordre juste derrière le véhicule) ; arrêt si bloqué.</summary>
    private void VehicleReverse(Unit v, float dt)
    {
        Vector2 p = new Vector2(v.Position.X, v.Position.Y);
        Vector2 fwd = new Vector2(MathF.Cos(v.Heading), MathF.Sin(v.Heading));
        float left = -Vector2.Dot(v.Path.Peek() - p, fwd);
        float back = v.BackSpeed > 0 ? v.BackSpeed : v.Speed * 0.5f;   // marche arrière : BackwardSpeed
        float want = MathF.Min(back, MathF.Sqrt(2 * MathF.Max(1, v.Decel) * MathF.Max(0, left)));
        v.CurSpeed = MathF.Max(MathF.Min(want, v.CurSpeed + v.Accel * dt), MathF.Min(back, MinCreep));
        float s = MathF.Min(v.CurSpeed * dt, left);
        if (left < 5 || !DriveArc(v, s, -1, 0))
        {
            v.Path.Clear();
            v.ReverseOnly = false;
            v.CurSpeed = 0;
            v.Status = left < 5 ? "garé" : "bloqué en marche arrière";
        }
    }

    private void VehicleMove(Unit v, float dt)
    {
        if (v.Path.Count == 0)
        {
            v.ReverseOnly = false;
            v.CurSpeed = 0;
            if (v.Status.StartsWith("en route"))
                v.Status = "garé";
            return;
        }
        if (v.IsWaterTower && !v.BoomStowed)
        {
            v.CurSpeed = 0;   // camion d'attaque : il replie d'abord son échelle (WaterTower.cs), puis il roule
            return;
        }
        if (v.ReverseOnly)
        {
            VehicleReverse(v, dt);
            return;
        }
        // vitesse du moment : il accélère jusqu'à sa vitesse, et freine pour s'arrêter au bout du chemin
        float left = 0;
        Vector2 from = new Vector2(v.Position.X, v.Position.Y);
        foreach (Vector2 q in v.Path)
        {
            left += Vector2.Distance(from, q);
            from = q;
        }
        float want = MathF.Min(v.Speed, MathF.Sqrt(2 * MathF.Max(1, v.Decel) * left));
        if (v.CurSpeed < want)
            v.CurSpeed = MathF.Min(want, v.CurSpeed + v.Accel * dt);
        else
            v.CurSpeed = MathF.Max(want, v.CurSpeed - v.Decel * dt);
        v.CurSpeed = MathF.Max(v.CurSpeed, MinCreep);   // les derniers mètres au pas, sans s'arrêter avant le bout
        float step = v.CurSpeed * dt;
        int guard = 0;
        while (step > 0.5f && v.Path.Count > 0 && guard++ < 8)
        {
            Vector2 p = new Vector2(v.Position.X, v.Position.Y);
            Vector2 t = v.Path.Peek();
            Vector2 d = t - p;
            float len = d.Length();
            if (len < 40)
            {
                v.Path.Dequeue();
                v.TurnTries = 0;
                if (v.Reversing < 0)
                    v.Reversing = 0;
                continue;
            }
            float diff = MathF.IEEERemainder(MathF.Atan2(d.Y, d.X) - v.Heading, 2 * MathF.PI);
            bool inCircle = MathF.Abs(diff) > 0.3f && InsideTurnCircle(v, p, t, diff);
            // point dans le cercle de braquage (sur le côté, trop près) : il tournerait en rond autour. Tout près du bout
            // du chemin, il est arrivé ; sinon il recule en braquant pour le sortir du cercle, puis repart en avant ;
            // après quelques essais, il s'arrête là
            if (v.Reversing == 0 && inCircle)
            {
                if ((v.Path.Count == 1 && len < ArriveSlack) || v.TurnTries >= MaxTurnTries)
                {
                    v.Path.Clear();
                    v.TurnTries = 0;
                    break;
                }
                v.TurnTries++;
                v.Reversing = 700;
            }
            // cible derrière : marche arrière en braquant (7 m au plus), jusqu'à pouvoir repartir en avant
            // (Reversing < 0 : marche arrière finie ou impossible, on repart en avant)
            if (v.Reversing > 0 || (v.Reversing == 0 && MathF.Abs(diff) > 2.0f && len > 250))
            {
                if (v.Reversing <= 0)
                    v.Reversing = 700;
                float s = MathF.Min(step, (v.BackSpeed > 0 ? v.BackSpeed : v.Speed * 0.5f) * dt);   // marche arrière : BackwardSpeed
                if (MathF.Abs(diff) < 1.0f && !inCircle)
                    v.Reversing = -1;
                else if (!DriveArc(v, s, -1, MathF.Sign(diff)))
                    v.Reversing = -1;
                else
                {
                    v.Reversing -= s;
                    if (v.Reversing <= 0)
                        v.Reversing = -1;
                    step -= s;
                }
                continue;
            }
            if (v.Reversing < 0 && MathF.Abs(diff) < 1.0f)
                v.Reversing = 0;
            // en avant : le cap tourne au plus du rayon de braquage ; on suit le chemin (les cases sont sûres)
            float s2 = MathF.Min(step, len);
            float turn = Math.Clamp(diff, -s2 / v.TurnRadius * 1.6f, s2 / v.TurnRadius * 1.6f);
            if (MathF.Abs(diff) > 0.6f)
            {
                // virage serré : ralentit et tourne sur un arc, sans quitter les cases libres
                float s3 = s2 * 0.6f;
                if (DriveArc(v, s3, 1, MathF.Sign(diff)))
                {
                    step -= s2;
                    continue;
                }
            }
            v.Heading += turn;
            p += d / len * s2;
            v.Position = new Vector3(p, Ground(p));
            if (s2 >= len)
                v.Path.Dequeue();
            step -= s2;
        }
        if (v.Path.Count == 0)
            v.Reversing = 0;
        if (v.Path.Count == 0 && v.Status.StartsWith("en route"))
            v.Status = "garé";
    }

}
