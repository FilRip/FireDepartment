using System.Net;

namespace OpenFD.Multiplayer;

/// <summary>
/// Liaison avec un autre joueur, sur UDP : les messages arrivent tous, une seule fois et dans l'ordre (numéro de
/// séquence, accusé de réception, renvoi sans accusé après un délai tiré du ping, doublé à chaque renvoi). Plus de 15 s
/// sans nouvelles : liaison perdue.
/// </summary>
public sealed class Connection
{
    public IPEndPoint EndPoint { get; }
    public int PlayerId;
    public bool Lost { get; internal set; }
    public double LastHeard;
    public double Ping;   // aller-retour estimé (secondes)
    internal bool PingKnown;   // au moins une mesure (sur un paquet jamais renvoyé)
    internal readonly double Created;
    /// <summary>En fermeture (refus envoyé) : retirée à cette heure, ou dès que tout est acquitté ; 0 : non.</summary>
    internal double Closing;

    internal uint NextSend, NextRecv;
    internal readonly SortedDictionary<uint, (byte[] packet, double sent, int tries)> Unacked = [];
    internal readonly Queue<(byte[] message, byte kind)> Waiting = new();   // au-delà de la fenêtre d'envoi
    internal readonly SortedDictionary<uint, byte[]> Early = [];   // arrivés en avance : type du paquet, puis le message
    internal readonly List<byte> Partial = [];   // morceaux d'un gros message, en attente du dernier
    internal bool Ban;   // relais : retirée, son adresse est bannie de la salle (trop de mots de passe faux)
    internal bool AckPending;
    internal double LastSent;

    internal Connection(IPEndPoint ep, double now)
    {
        EndPoint = ep;
        LastHeard = now;
        Created = now;
    }
}
