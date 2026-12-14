using System.Net;

namespace OpenFD.MasterServer;

/// <summary>
/// Partie inscrite sur le relais : son numéro, le jeton du créateur (lui seul peut la mettre à jour ou la fermer),
/// l'adresse du créateur, sa fiche (nom, mission, joueurs, build, privée… : lue par le jeu, pas par le relais) et ses
/// joueurs.
/// </summary>
public sealed class Room
{
    public required uint Id { get; init; }
    public required ulong Token { get; init; }
    public required IPEndPoint Host { get; set; }
    public byte[] Info = [];
    public double LastSeen;
    public readonly Dictionary<uint, RelayPeer> Peers = [];
    public uint NextPeer = 1;
    /// <summary>Adresses bannies de la salle par le créateur (trop de mots de passe faux), par leur clé (PeerKey).</summary>
    public readonly HashSet<ulong> Banned = [];
}
