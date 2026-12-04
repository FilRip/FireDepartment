using System.Numerics;

namespace OpenFD.Game;

/// <summary>État d'un tuyau de pompier (option des tuyaux, FireHoses.cs).</summary>
public enum HoseState
{
    /// <summary>Tenu par un pompier : il s'allonge derrière lui.</summary>
    Held,

    /// <summary>Le pompier, arrêté au camion, le rembobine : le bout revient au camion.</summary>
    Rewinding,

    /// <summary>Posé à terre (double clic sur le pompier) : n'importe quel pompier sans tuyau peut le reprendre.</summary>
    Dropped,
}

/// <summary>
/// Tuyau jaune d'un pompier (option des tuyaux) : branché sur le flanc d'un camion, ou sur un enrouleur de tuyau
/// (Eurotunnel), posé au sol le long du chemin du pompier qui le tient. Il donne au pompier l'agent du camion (ou de
/// l'enrouleur) ; sans tuyau, un pompier n'a pas d'eau.
/// </summary>
public sealed class Hose
{
    public required int Id { get; init; }

    /// <summary>Camion où il est branché (il ne change jamais) ; null : branché sur un enrouleur (Reel).</summary>
    public Unit? Truck { get; init; }

    /// <summary>Enrouleur de tuyau où il est branché (il ne change jamais) ; null : branché sur un camion (Truck).</summary>
    public WaterReel? Reel { get; init; }

    /// <summary>Raccord sur le camion, dans son repère (x vers l'avant, y vers la gauche).</summary>
    public Vector2 Side;

    /// <summary>Agent du camion, que le pompier reçoit en prenant le tuyau.</summary>
    public required string Agent { get; init; }

    /// <summary>Points posés au sol, du camion vers le bout (le premier : au sol au pied du raccord).</summary>
    public readonly List<Vector3> Points = new();

    public HoseState State;

    /// <summary>Pompier qui le tient (tenu ou rembobiné), null s'il est à terre.</summary>
    public Unit? Holder;

    /// <summary>Dernier pompier qui l'a tenu : sa lance est dessinée au bout du tuyau posé à terre.</summary>
    public Unit? LastHolder;

    /// <summary>
    /// Longueur (cm) jusqu'où il peut aller avant de devoir poser sa lance : la longueur maximale, ou un peu plus s'il a
    /// repris le tuyau au bout (posé juste au-delà) ; elle redescend à la longueur maximale quand il revient sur ses pas.
    /// </summary>
    public float Allowance;

    /// <summary>Bout du tuyau : à terre, ou pendant le rembobinage (il revient vers le camion).</summary>
    public Vector3 End;

    /// <summary>Tuyau neuf donné après un rembobinage : pas de nouveau rembobinage tant que l'ordre « au camion » dure.</summary>
    public bool Fresh;
}
