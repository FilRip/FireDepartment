namespace OpenFD.Multiplayer;

/// <summary>
/// Une partie trouvée : sur le réseau local, par la liste des adresses IP (page web), ou sur le relais (Internet) ; son
/// adresse, sa fiche, et le temps de réponse.
/// </summary>
public sealed class ServerInfo
{
    /// <summary>Adresse IP du serveur (vide pour une partie du relais : on la rejoint par RoomId).</summary>
    public string Address = "";
    public string Name = "";
    public string Mission = "";
    public int Players;
    /// <summary>La partie est lancée (briefing, chargement ou jeu) : on ne peut plus la rejoindre.</summary>
    public bool Playing;
    /// <summary>Temps de réponse (ms).</summary>
    public int Ping;
    /// <summary>Trouvé sur le réseau local (diffusion UDP), pas par la liste Internet.</summary>
    public bool Lan;
    /// <summary>Version du protocole réseau du serveur.</summary>
    public int Version;
    /// <summary>Build du jeu du serveur (« ? » : serveur trop ancien pour le dire).</summary>
    public string Build = "?";
    /// <summary>Partie privée : il faut son mot de passe pour la rejoindre.</summary>
    public bool Private;
    /// <summary>Partie du relais (onglet Internet) : son numéro de salle ; 0 sinon.</summary>
    public uint RoomId;

    /// <summary>
    /// Fiche de partie (réponse à « qui es-tu ? », ou fiche donnée au relais) : version, nom, mission, joueurs, partie
    /// lancée ; depuis la version 3, build et privée. Toutes les versions sont lues (la liste les montre toutes) ;
    /// null si la fiche est illisible.
    /// </summary>
    public static ServerInfo? Parse(byte[] data, int offset, int count)
    {
        try
        {
            using BinaryReader r = new(new MemoryStream(data, offset, count), System.Text.Encoding.UTF8);
            ServerInfo s = new() { Version = r.ReadInt32() };
            s.Name = r.ReadString();
            s.Mission = r.ReadString();
            s.Players = r.ReadInt32();
            s.Playing = r.ReadBoolean();
            if (s.Version >= 3 && r.BaseStream.Position < r.BaseStream.Length)
            {
                s.Build = r.ReadString();
                s.Private = r.ReadBoolean();
            }
            return s;
        }
        catch (Exception e) when (e is EndOfStreamException or IOException or ArgumentException)
        {
            return null;
        }
    }
}
