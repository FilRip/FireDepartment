namespace OpenFD.MasterServer;

/// <summary>Réglages du relais (ligne de commande, voir Program).</summary>
public sealed class RelayOptions
{
    public int Port = OpenFD.Multiplayer.RelayProtocol.Port;
    /// <summary>Parties au plus sur le relais, et par adresse IP.</summary>
    public int MaxRooms = 1000, MaxRoomsPerIp = 4;
    /// <summary>Paquets par seconde et par adresse IP (moyenne, puis d'un coup).</summary>
    public double RatePerSecond = 400, RateBurst = 800;
    /// <summary>
    /// Fichier de la clé du relais (créé s'il manque) : avec elle, les parties et les joueurs retrouvent leur place
    /// après un redémarrage du relais. Vide : clé tirée à chaque démarrage (les parties en cours sont alors coupées).
    /// </summary>
    public string KeyFile = "";
    /// <summary>Chaque paquet reçu écrit dans la console (essais).</summary>
    public bool Verbose;
}
