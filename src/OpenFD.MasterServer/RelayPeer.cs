using System.Net;

namespace OpenFD.MasterServer;

/// <summary>Joueur entré dans une salle : son numéro dans la salle, son adresse vue d'Internet, et la dernière fois qu'on l'a entendu.</summary>
public sealed class RelayPeer
{
    public required uint Id { get; init; }
    public required IPEndPoint EndPoint { get; set; }
    public double LastSeen;
}
