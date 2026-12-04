using System.Numerics;
using OpenFD.Fire;

namespace OpenFD.Game;

// ===================================================================================================================
// Tuyaux des pompiers (option Gameplay.EnableHoses, dessinés par OpenFDGame.Hoses.cs) :
//  • au départ, les pompiers à lance n'ont pas de tuyau, donc pas d'eau : envoyé à un camion ou à un enrouleur de tuyau
//    (clic droit), le pompier y prend un tuyau une fois arrivé et arrêté ; il reçoit l'agent de ce camion (ou de cet
//    enrouleur), et reste lié à lui ;
//  • le tuyau s'allonge derrière lui, posé au sol le long de son chemin ; revenu sur ses pas, il est repris ;
//  • renvoyé à son camion, arrivé et arrêté, il rembobine le tuyau : le bout revient vers le camion à son pas ; s'il
//    repart avant la fin, il reprend le bout là où il est ; le rembobinage fini, il reçoit un tuyau neuf ;
//  • double clic sur lui : il pose son tuyau à terre, là où il est, et n'a plus d'eau ; n'importe quel pompier sans
//    tuyau peut le reprendre (clic droit sur le bout).
// Les pompiers « canon » aussi : sans tuyau, ils n'arrosent pas ; leur tuyau les relie à leur camion (Canon.cs).
// ===================================================================================================================
public sealed partial class UnitManager
{
    /// <summary>Option des tuyaux (réglage Gameplay.EnableHoses).</summary>
    public static bool EnableHoses;

    /// <summary>
    /// Longueur maximale (cm) d'un tuyau (réglage Gameplay.HoseMaxLength). L'IA ne l'emmène pas plus loin : le pompier
    /// s'arrête au bout. Envoyé plus loin par le joueur, il pose sa lance au bout du tuyau et continue sans.
    /// </summary>
    public static float HoseMaxLength = 15000f;

    /// <summary>Distance (cm) entre deux points posés derrière le pompier qui marche.</summary>
    public const float HoseStep = 60f;

    /// <summary>Un pompier revenu à moins de cette distance (cm) d'un point du tuyau : le tuyau est repris jusque là.</summary>
    private const float HoseRetract = 45f;

    /// <summary>Même chose plus loin en arrière (cm) : en revenant sur ses pas, il marche à côté de son tuyau.</summary>
    private const float HoseRetractBack = 120f;

    /// <summary>Distance (cm) à laquelle un pompier ramasse le bout d'un tuyau à terre.</summary>
    public const float HosePickReach = 150f;

    /// <summary>Points au-delà desquels la première moitié du tuyau (côté camion) est simplifiée.</summary>
    private const int HoseMaxPoints = 600;

    /// <summary>Messages pour le joueur (clés de texte, OpenFDGame les traduit et les met dans le panneau des messages).</summary>
    public List<string> Notices { get; } = new();

    /// <summary>Tuyaux de la partie (tenus, rembobinés ou à terre).</summary>
    public List<Hose> Hoses { get; } = new();

    private int _nextHoseId = 1;

    /// <summary>Le pompier a besoin d'un tuyau pour avoir de l'eau (option des tuyaux, pompier à lance, canon compris).</summary>
    public static bool NeedsHose(Unit u) => EnableHoses && !u.IsVehicle && u.Nozzle != null;

    /// <summary>Le pompier peut arroser : il tient un tuyau, ou il n'en a pas besoin.</summary>
    public static bool HasHoseWater(Unit u) => !NeedsHose(u) || u.Hose is { State: HoseState.Held };

    /// <summary>Camion qui donne des tuyaux aux pompiers : il les ravitaille (pas une ambulance), en état.</summary>
    public static bool HoseTruck(Unit v) => v.IsVehicle && !v.IsAmbulance && !v.Destroyed && v.ResupplyPower > 0;

    /// <summary>Raccord du tuyau sur le camion (côté donné dans son repère), à mi-hauteur : il suit le camion qui roule.</summary>
    public static Vector3 HoseOutlet(Unit v, Vector2 side)
    {
        Vector2 fwd = new Vector2(MathF.Cos(v.Heading), MathF.Sin(v.Heading));
        Vector2 left = new Vector2(-fwd.Y, fwd.X);
        return v.Position + new Vector3(fwd * side.X + left * side.Y, 70);
    }

    /// <summary>Côté du camion (repère du camion) tourné vers <paramref name="towards"/> : flanc, un peu en arrière du milieu.</summary>
    public static Vector2 HoseSideOf(Unit v, Vector3 towards)
    {
        Vector2 fwd = new Vector2(MathF.Cos(v.Heading), MathF.Sin(v.Heading));
        Vector2 left = new Vector2(-fwd.Y, fwd.X);
        Vector2 to = new Vector2(towards.X - v.Position.X, towards.Y - v.Position.Y);
        return new Vector2(-60, Vector2.Dot(left, to) < 0 ? -115 : 115);
    }

    private Vector3 HoseGround(Vector3 p) => new Vector3(p.X, p.Y, GroundZ(new Vector2(p.X, p.Y)));

    /// <summary>Hauteur (cm) où le tuyau sort d'un enrouleur : au milieu du tambour.</summary>
    private const float ReelOutletHeight = 40f;

    /// <summary>Raccord du tuyau : sur le flanc de son camion (il le suit quand le camion roule), ou au tambour de son enrouleur.</summary>
    public static Vector3 HoseSource(Hose h) =>
        h.Truck is { } t ? HoseOutlet(t, h.Side) : h.Reel!.Position + new Vector3(0, 0, ReelOutletHeight);

    /// <summary>Tuyau neuf du camion pour ce pompier : il le tient, et reçoit l'agent du camion.</summary>
    private Hose GiveHose(Unit u, Unit truck)
    {
        Hose h = new Hose { Id = _nextHoseId++, Truck = truck, Agent = SupplyAgentOf(truck), Side = HoseSideOf(truck, u.Position), State = HoseState.Held, Holder = u };
        return Start(u, h);
    }

    /// <summary>Tuyau neuf de l'enrouleur pour ce pompier : il le tient, et reçoit l'agent de l'enrouleur.</summary>
    private Hose GiveHose(Unit u, WaterReel reel)
    {
        Hose h = new Hose { Id = _nextHoseId++, Reel = reel, Agent = reel.Agent, State = HoseState.Held, Holder = u };
        return Start(u, h);
    }

    private Hose Start(Unit u, Hose h)
    {
        h.Points.Add(HoseGround(HoseSource(h)));
        Hoses.Add(h);
        Attach(u, h);
        return h;
    }

    /// <summary>Tuyau neuf de la même source (camion ou enrouleur), après un rembobinage.</summary>
    private Hose GiveHoseLike(Unit u, Hose old) => old.Truck is { } t ? GiveHose(u, t) : GiveHose(u, old.Reel!);

    /// <summary>Arrivé à la source (camion ou enrouleur) : un tuyau neuf s'il n'en a pas, sinon le rembobinage du sien, s'il vient de là.</summary>
    private static void AtHoseSource(Unit u, Func<Hose> give, Func<Hose, bool> mine)
    {
        if (u.Hose == null)
        {
            give();
            u.Status = "a pris un tuyau";
        }
        else if (mine(u.Hose) && u.Hose.State == HoseState.Held && u.Hose.Points.Count > 1)
        {
            u.Hose.State = HoseState.Rewinding;
            u.Hose.End = u.Hose.Points[^1];
            u.Status = "rembobine son tuyau";
        }
    }

    private static void Attach(Unit u, Hose h)
    {
        h.Holder = u;
        h.LastHolder = u;
        h.State = HoseState.Held;
        h.Allowance = MathF.Max(HoseMaxLength, HoseLength(h, u.Position) + HoseStep);
        u.Hose = h;
        if (u.Nozzle != null)
            u.Nozzle.Agent = h.Agent;
    }

    /// <summary>Ordre du joueur (double clic sur le pompier) : il pose son tuyau à terre, là où il est.</summary>
    public void DropHose(Unit u)
    {
        if (u.Hose is not { } h)
            return;
        DropAt(u, h);
        u.Status = "a posé son tuyau";
        Log.Add($"{_s.Time,6:0} s : {u.Name} pose son tuyau à terre");
    }

    private void DropAt(Unit u, Hose h)
    {
        Notices.Add("MsgNozzleDropped");   // « Un pompier a posé sa lance » (panneau des messages)
        h.State = HoseState.Dropped;
        h.Holder = null;
        h.End = HoseGround(u.Position);
        u.Hose = null;
        u.Target = null;
    }

    /// <summary>
    /// Pompier qui monte dans un véhicule avec son tuyau : le tuyau de ce camion est rangé (il disparaît) ; celui d'un
    /// autre camion (ou d'un enrouleur) est posé à terre devant le véhicule, là où il monte.
    /// </summary>
    private void StowHose(Unit u, Unit v)
    {
        if (u.Hose is not { } h)
            return;
        if (h.Truck == v)
        {
            Hoses.Remove(h);
            h.Holder = null;
            u.Hose = null;
            u.Target = null;
            Log.Add($"{_s.Time,6:0} s : {u.Name} range son tuyau dans {v.Name}");
            return;
        }
        DropAt(u, h);
        Log.Add($"{_s.Time,6:0} s : {u.Name} pose son tuyau à terre avant de monter dans {v.Name}");
    }

    /// <summary>Ordre du joueur (clic droit sur le bout d'un tuyau à terre) : le pompier va le reprendre.</summary>
    public void GoToHose(Unit u, Hose h)
    {
        if (!NeedsHose(u) || u.Hose != null || h.State != HoseState.Dropped || u.Unconscious)
            return;
        if (!Order(u, Walkable(new Vector2(h.End.X, h.End.Y))))
            return;
        u.HoseToPick = h;
        u.Status = "va reprendre le tuyau";
    }

    /// <summary>Tuyaux, à chaque pas : prise au camion, rembobinage, ramassage, et tracé derrière les pompiers.</summary>
    private void UpdateHoses(float dt)
    {
        if (!EnableHoses)
            return;
        foreach (Unit u in Units)
        {
            // pompier mort, à bord d'un véhicule ou caché : son tuyau reste à terre
            if (u.Hose is { } held && (u.Destroyed || u.OnBoard || u.Hidden))
                DropAt(u, held);
            if (!NeedsHose(u) || u.Moving || u.Unconscious)
                continue;
            // arrivé au bout d'un tuyau à terre : il le reprend
            if (u.HoseToPick is { } pick)
            {
                u.HoseToPick = null;
                if (u.Hose == null && pick.State == HoseState.Dropped && Vector3.Distance(u.Position, pick.End) < HosePickReach)
                {
                    pick.Points.Add(pick.End);
                    Attach(u, pick);
                    u.Status = "a repris le tuyau";
                }
            }
            // arrivé et arrêté au camion où on l'a envoyé : un tuyau, ou le rembobinage du sien
            if (u.HoseTruckOrder is { } truck)
            {
                if (!HoseTruck(truck) || truck.Moving || Vector3.Distance(truck.Position, u.Position) > VehicleReach * 1.5f + truck.ReachExtra)
                    continue;
                u.HoseTruckOrder = null;
                AtHoseSource(u, () => GiveHose(u, truck), h => h.Truck == truck);
            }
            // arrivé et arrêté à l'enrouleur où on l'a envoyé : de même
            if (u.HoseReelOrder is { } reel)
            {
                if (!WaterReelActive(reel) || Vector3.Distance(reel.Position, u.Position) > WaterReelReach * 1.5f)
                    continue;
                u.HoseReelOrder = null;
                AtHoseSource(u, () => GiveHose(u, reel), h => h.Reel == reel);
            }
        }
        foreach (Hose h in Hoses.ToList())
        {
            if (h.State == HoseState.Rewinding && h.Holder is { } r)
            {
                // il repart avant la fin : il reprend le bout là où il est
                if (r.Moving)
                {
                    h.State = HoseState.Held;
                    h.Points.Add(h.End);
                }
                else if (Rewind(h, MathF.Max(r.Speed, 100) * dt))
                {
                    // rembobiné : un tuyau neuf du même camion (ou du même enrouleur)
                    Hoses.Remove(h);
                    r.Hose = null;
                    GiveHoseLike(r, h).Fresh = true;
                    r.Status = "a rembobiné son tuyau";
                    continue;
                }
            }
            if (h.State == HoseState.Held && h.Holder is { } u)
            {
                Trail(h, HoseGround(u.Position));
                // il reprend du tuyau en revenant : sa marge redescend avec lui, jamais sous la longueur maximale
                float len = HoseLength(h, u.Position);
                h.Allowance = MathF.Max(HoseMaxLength, MathF.Min(h.Allowance, len + HoseStep));
                if ((u.Moving || u.OnLadder != null) && len > h.Allowance)
                    HoseAtFullLength(u, h);
            }
            TrimToTruck(h);
        }
    }

    /// <summary>Bout du tuyau (cm) d'où il peut être compté tendu jusqu'au pompier (voir HoseLength) : 36 m au plus, un quart de la longueur maximale.</summary>
    private static float HoseTautWindow => MathF.Min(3600, HoseMaxLength / 4);

    /// <summary>Recul (cm) de la lance posée au bout du tuyau : il peut faire demi-tour en la reprenant.</summary>
    private const float HoseDropMargin = 100f;

    /// <summary>
    /// Longueur du tuyau qu'il lui faut : du raccord, le long des points posés, jusqu'au pompier. Revenu sur ses pas, il
    /// reprend du tuyau : le tuyau est compté tendu depuis celui des points du bout (HoseTautWindow) qui en demande le
    /// moins. Plus loin en arrière, on compte tout le chemin posé : un grand détour (tour de la mission) compte en entier.
    /// </summary>
    private static float HoseLength(Hose h, Vector3 holder)
    {
        int n = h.Points.Count;
        if (n == 0)
            return 0;
        Vector2 me = new Vector2(holder.X, holder.Y);
        float total = 0;
        for (int i = 1; i < n; i++)
            total += Vector2.Distance(new Vector2(h.Points[i - 1].X, h.Points[i - 1].Y), new Vector2(h.Points[i].X, h.Points[i].Y));
        float window = HoseTautWindow;
        float along = total;
        float best = float.MaxValue;
        for (int i = n - 1; i >= 0; i--)
        {
            Vector2 p = new Vector2(h.Points[i].X, h.Points[i].Y);
            if (total - along > window && i < n - 1)
                break;
            best = MathF.Min(best, along + Vector3.Distance(h.Points[i], holder));
            if (i > 0)
                along -= Vector2.Distance(new Vector2(h.Points[i - 1].X, h.Points[i - 1].Y), p);
        }
        return best;
    }

    /// <summary>
    /// Tuyau tiré au bout de sa longueur : envoyé là par le joueur (ou s'il porte quelqu'un), le pompier pose sa lance ici
    /// et continue sans ; poussé par l'IA (feu repéré de lui-même…), il s'arrête et renonce un moment à ce feu.
    /// </summary>
    private void HoseAtFullLength(Unit u, Hose h)
    {
        // sur l'échelle d'un camion : il ne s'arrête pas en route ; la lance est posée au pied de l'échelle, à côté du
        // camion, s'il monte, en haut, derrière la fenêtre, s'il descend
        if (u.OnLadder is { } ladder)
        {
            bool up = u.LadderStep is LadderPhase.Mount or LadderPhase.Up or LadderPhase.Top or LadderPhase.Enter;
            DropAt(u, h);
            Vector2 spot = up ? ladder.Foot : ladder.Inside;
            h.End = new Vector3(spot, Ground(spot));   // au sol, ou sur le plancher de l'étage derrière la fenêtre
            Log.Add($"{_s.Time,6:0} s : {u.Name} : tuyau au bout de sa longueur sur l'échelle, lance posée {(up ? "au pied de l'échelle" : "en haut, derrière la fenêtre")}");
            return;
        }
        // envoyé là par le joueur, ou il porte quelqu'un (il ne s'arrête jamais en chemin avec un blessé) : il pose sa
        // lance et continue
        if (u.PlayerMove || u.IsCarrying)
        {
            HotPoint? target = u.Target;
            DropAt(u, h);
            u.Target = target;   // il va quand même où on l'envoie (sans eau, il n'arrosera pas)
            // la lance est posée un mètre avant le bout : reprise, elle laisse faire demi-tour
            CutHose(h, HoseMaxLength - HoseDropMargin);
            Log.Add($"{_s.Time,6:0} s : {u.Name} : tuyau au bout de sa longueur ({HoseMaxLength / 100:0} m), il pose sa lance et continue");
            return;
        }
        if (u.Target is { } fire)
        {
            if (!_autoGiveUp.TryGetValue(u.Id, out Dictionary<uint, float>? given))
                _autoGiveUp[u.Id] = given = new();
            given[fire.Id] = _s.Time + 10;
        }
        u.Path.Clear();
        u.Target = null;
        u.Status = "tuyau au bout de sa longueur";
    }

    /// <summary>Tuyau ramené à cette longueur (le long des points posés) : le bout (End) est posé là.</summary>
    private void CutHose(Hose h, float length)
    {
        float along = 0;
        for (int i = 1; i < h.Points.Count; i++)
        {
            float seg = Vector3.Distance(h.Points[i - 1], h.Points[i]);
            if (along + seg >= length)
            {
                Vector3 cut = HoseGround(Vector3.Lerp(h.Points[i - 1], h.Points[i], seg > 0 ? (length - along) / seg : 0));
                h.Points.RemoveRange(i, h.Points.Count - i);
                h.Points.Add(cut);
                h.End = cut;
                return;
            }
            along += seg;
        }
        if (h.Points.Count > 0 && Vector3.Distance(h.Points[^1], h.End) > length - along)
        {
            Vector3 last = h.Points[^1];
            float d = Vector3.Distance(last, h.End);
            h.End = HoseGround(Vector3.Lerp(last, h.End, d > 0 ? MathF.Max(0, length - along) / d : 0));
        }
    }

    /// <summary>Tuyau tenu : un point posé tous les HoseStep derrière le pompier ; revenu sur ses pas, le tuyau est repris.</summary>
    private static void Trail(Hose h, Vector3 foot)
    {
        List<Vector3> pts = h.Points;
        // revenu près d'un point posé : le tuyau est repris jusque là (sur ses pas, il passe rarement pile dessus : 1,20 m
        // de marge, sauf pour les deux derniers points, sans quoi il reprendrait en avançant ce qu'il vient de poser)
        for (int i = pts.Count - 1; i >= 1 && i >= pts.Count - 60; i--)
            if (Vector3.Distance(pts[i], foot) < (i >= pts.Count - 2 ? HoseRetract : HoseRetractBack))
            {
                pts.RemoveRange(i + 1, pts.Count - i - 1);
                break;
            }
        if (Vector3.Distance(pts[^1], foot) >= HoseStep)
            pts.Add(foot);
        if (pts.Count > HoseMaxPoints)
            for (int i = pts.Count / 2; i >= 1; i -= 2)
                pts.RemoveAt(i);
    }

    /// <summary>Rembobinage : le bout revient vers le camion le long du tuyau ; vrai quand il y est arrivé.</summary>
    private static bool Rewind(Hose h, float step)
    {
        while (step > 0)
        {
            Vector3 to = h.Points[^1];
            float d = Vector3.Distance(h.End, to);
            if (d > step)
            {
                h.End += (to - h.End) / d * step;
                return false;
            }
            h.End = to;
            step -= d;
            if (h.Points.Count <= 1)
                return true;
            h.Points.RemoveAt(h.Points.Count - 1);
        }
        return false;
    }

    /// <summary>Camion qui roule : les points qu'il a dépassés (plus près du raccord que le suivant) sont repris.</summary>
    private void TrimToTruck(Hose h)
    {
        Vector3 outlet = HoseGround(HoseSource(h));
        while (h.Points.Count > 1 && Vector3.Distance(outlet, h.Points[1]) < Vector3.Distance(outlet, h.Points[0]) + 1)
            h.Points.RemoveAt(0);
        if (h.Points.Count > 0 && Vector3.Distance(outlet, h.Points[0]) < HoseStep)
            h.Points[0] = outlet;
    }
}
