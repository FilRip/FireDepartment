using System.Numerics;

namespace OpenFD.Game;

// ===================================================================================================================
// Tuyaux des bouches d'incendie (option Gameplay.EnableHoses : dessinés par OpenFDGame.Hoses.cs) : un pompier envoyé sur
// une bouche (ou un lac, tout point de ravitaillement : clic droit) y va ; arrivé, la bouche est « branchée » et un tuyau
// rouge la relie aux camions arrêtés à sa portée. Le camion relié garde son tuyau en roulant, jusqu'à sa longueur
// maximale (SupplyHoseMaxLength) : l'IA ne l'emmène pas plus loin ; envoyé plus loin par le joueur, le tuyau reste à
// terre, tiré depuis la bouche, et le camion part sans. Les camions se rechargent comme avant (rayon de la bouche).
// Pour brancher une bouche, le pompier doit tenir un tuyau ; une bouche déjà branchée est débranchée (tuyau rouge
// enlevé) par n'importe quel pompier envoyé dessus, même sans tuyau.
// ===================================================================================================================
public sealed partial class UnitManager
{
    /// <summary>Distance (cm) à laquelle le pompier branche la bouche.</summary>
    public const float SupplyHoseReach = 300f;

    /// <summary>Points de ravitaillement branchés (identifiants) : un tuyau rouge part de chacun.</summary>
    public HashSet<uint> HosedSupplies { get; } = new();

    /// <summary>Longueur maximale (cm) d'un tuyau rouge, de la bouche au camion (réglage Gameplay.SupplyHoseMaxLength).</summary>
    public static float SupplyHoseMaxLength = 2000f;

    /// <summary>Bouches branchées dont le tuyau rouge est resté à terre (camion parti trop loin) : le bout du tuyau.</summary>
    public Dictionary<uint, Vector3> SupplyHoseEnds { get; } = new();

    /// <summary>Le pompier peut-il aller sur ce point : le débrancher (déjà branché), ou le brancher (il tient un tuyau) ?</summary>
    public bool CanGoToSupply(Unit u, SupplyPoint sp)
    {
        if (u.IsVehicle || u.Unconscious)
            return false;
        return HosedSupplies.Contains(sp.Id) || u.Hose is { State: HoseState.Held };
    }

    /// <summary>
    /// Ordre du joueur : le pompier va brancher un tuyau sur ce point de ravitaillement (refusé sans tuyau en main), ou
    /// le débrancher s'il l'est déjà.
    /// </summary>
    public void GoToSupply(Unit u, SupplyPoint sp)
    {
        if (!CanGoToSupply(u, sp))
            return;
        Vector2 me = new Vector2(u.Position.X, u.Position.Y);
        Vector2 at = new Vector2(sp.Position.X, sp.Position.Y);
        Vector2 dir = Vector2.Distance(me, at) > 1 ? Vector2.Normalize(me - at) : Vector2.UnitX;
        if (!Order(u, Walkable(at + dir * (SupplyHoseReach * 0.4f))))
            return;
        u.GoToSupply = sp.Id;
        u.Status = HosedSupplies.Contains(sp.Id) ? "va débrancher la bouche d'incendie" : "va brancher la bouche d'incendie";
    }

    /// <summary>
    /// Pompiers envoyés sur une bouche : arrivés (arrêtés tout près), la bouche est débranchée si elle l'était, sinon
    /// branchée s'il tient toujours un tuyau ; arrêtés loin, l'ordre est oublié.
    /// </summary>
    private void UpdateSupplyHoses()
    {
        foreach (Unit u in Units)
        {
            if (u.GoToSupply is not { } id || u.Moving)
                continue;
            u.GoToSupply = null;
            if (Supplies.FirstOrDefault(s => s.Id == id) is not { } sp)
                continue;
            if (Vector2.Distance(new Vector2(u.Position.X, u.Position.Y), new Vector2(sp.Position.X, sp.Position.Y)) > SupplyHoseReach)
                continue;
            if (HosedSupplies.Remove(id))
            {
                SupplyHoseEnds.Remove(id);
                foreach (Unit v in Units.Where(v => v.SupplyLink == id))
                    v.SupplyLink = null;
                Log.Add($"{_s.Time,6:0} s : {u.Name} débranche le tuyau de {sp.Name}");
                u.Status = "a débranché la bouche d'incendie";
                continue;
            }
            if (u.Hose is not { State: HoseState.Held })
            {
                u.Status = "pas de tuyau : à envoyer au camion";
                continue;
            }
            HosedSupplies.Add(id);
            Log.Add($"{_s.Time,6:0} s : {u.Name} branche un tuyau sur {sp.Name}");
            u.Status = "attend les ordres";
        }
        UpdateSupplyLinks();
    }

    /// <summary>
    /// Sans l'option des tuyaux : un véhicule arrêté dans le rayon d'une bouche d'incendie (ou d'un autre point de
    /// ravitaillement) de son agent y est relié : voix « véhicule relié », une fois par bouche (de nouveau s'il se relie à
    /// une autre).
    /// </summary>
    private void AnnounceSupplyLinks()
    {
        foreach (Unit v in Units)
        {
            if (!v.IsVehicle || v.Destroyed || v.Hidden || v.OnBoard || v.Moving || !(v.Nozzle is { InfiniteReserve: false } || (v.Nozzle == null && v.TankMax > 0)))
                continue;
            Vector2 vp = new Vector2(v.Position.X, v.Position.Y);
            string agent = SupplyAgentOf(v);
            SupplyPoint? sp = Supplies.FirstOrDefault(s => s.Agent == agent && Vector2.Distance(vp, new Vector2(s.Position.X, s.Position.Y)) <= s.Radius);
            if (sp == null || v.AnnouncedSupply == sp.Id)
                continue;
            v.AnnouncedSupply = sp.Id;
            Sounds.Add(("VOCAL_VEHICLE_ALREADY_CONNECTED", v.Position));
        }
    }

    /// <summary>
    /// Camions et bouches branchées : un camion arrêté à portée d'une bouche branchée du bon agent y est relié ; relié, il
    /// garde son tuyau en roulant jusqu'à SupplyHoseMaxLength : l'IA s'arrête au bout, le joueur le fait partir sans (le
    /// tuyau reste à terre, tiré depuis la bouche).
    /// </summary>
    private void UpdateSupplyLinks()
    {
        if (!EnableHoses)
        {
            AnnounceSupplyLinks();
            return;
        }
        foreach (Unit v in Units)
        {
            if (!v.IsVehicle)
                continue;
            bool canLink = EnableHoses && !v.Destroyed && !v.Hidden && (v.Nozzle is { InfiniteReserve: false } || (v.Nozzle == null && v.TankMax > 0));
            Vector2 vp = new Vector2(v.Position.X, v.Position.Y);
            if (v.SupplyLink is { } id)
            {
                SupplyPoint? sp = Supplies.FirstOrDefault(s => s.Id == id);
                if (!canLink || sp == null || !HosedSupplies.Contains(id))
                {
                    v.SupplyLink = null;
                    continue;
                }
                Vector2 at = new Vector2(sp.Position.X, sp.Position.Y);
                float d = Vector2.Distance(vp, at);
                if (d <= SupplyHoseMaxLength)
                    continue;
                if (v.PlayerMove)
                {
                    // le joueur l'envoie plus loin : le tuyau reste à terre, tiré de la bouche vers le camion
                    v.SupplyLink = null;
                    Vector2 end = at + (vp - at) / d * SupplyHoseMaxLength;
                    SupplyHoseEnds[id] = new Vector3(end, GroundZ(end));
                    Log.Add($"{_s.Time,6:0} s : {v.Name} : tuyau de {sp.Name} au bout de sa longueur ({SupplyHoseMaxLength / 100:0} m), laissé à terre");
                }
                else
                {
                    v.Path.Clear();
                    v.Target = null;
                    v.Status = "tuyau au bout de sa longueur";
                }
                continue;
            }
            if (!canLink || v.Moving)
                continue;
            foreach (SupplyPoint sp in Supplies)
            {
                if (!HosedSupplies.Contains(sp.Id) || sp.Agent != SupplyAgentOf(v))
                    continue;
                float d = Vector2.Distance(vp, new Vector2(sp.Position.X, sp.Position.Y));
                if (d > MathF.Min(sp.Radius, SupplyHoseMaxLength) || d < 50)
                    continue;
                v.SupplyLink = sp.Id;
                SupplyHoseEnds.Remove(sp.Id);   // tuyau à terre repris par ce camion
                Sounds.Add(("VOCAL_VEHICLE_ALREADY_CONNECTED", v.Position));   // à chaque branchement
                break;
            }
        }
    }
}
