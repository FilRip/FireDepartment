using System.Numerics;

namespace OpenFD.Game;

// ===================================================================================================================
// Tuyaux des bouches d'incendie (option Gameplay.EnableHoses : dessinés par OpenFDGame.Hoses.cs) : un pompier envoyé sur
// une bouche (ou un lac, tout point de ravitaillement : clic droit) y va ; arrivé, la bouche est « branchée » et un tuyau
// rouge la relie aux camions à sa portée. Aucune règle de jeu ne change : les camions se rechargent comme avant.
// Pour brancher une bouche, le pompier doit tenir un tuyau ; une bouche déjà branchée est débranchée (tuyau rouge
// enlevé) par n'importe quel pompier envoyé dessus, même sans tuyau.
// ===================================================================================================================
public sealed partial class UnitManager
{
    /// <summary>Distance (cm) à laquelle le pompier branche la bouche.</summary>
    public const float SupplyHoseReach = 300f;

    /// <summary>Points de ravitaillement branchés (identifiants) : un tuyau rouge part de chacun.</summary>
    public HashSet<uint> HosedSupplies { get; } = new();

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
    }
}
