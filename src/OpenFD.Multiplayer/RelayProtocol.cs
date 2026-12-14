namespace OpenFD.Multiplayer;

/// <summary>
/// Protocole du serveur relais (OpenFD.MasterServer), sur UDP : paquet « OM », type, puis ses champs (entiers en
/// petit-boutiste). Le relais tient la liste des parties ouvertes et fait passer les paquets du jeu (« OF ») entre le
/// créateur d'une partie et ses joueurs : tout le monde se connecte vers lui, aucun port à ouvrir chez les joueurs.
/// <para>
/// Défi : avant de créer ou d'entrer, le relais vérifie que l'adresse de l'expéditeur est vraie (une adresse UDP se
/// falsifie). Register et Join portent un « biscuit » ; s'il est absent (0) ou périmé, le relais répond seulement
/// Challenge (biscuit), plus petit que la demande, et le client recommence avec. Le biscuit est une empreinte de
/// l'adresse, du port et de la minute, signée par le relais : il n'a rien à retenir.
/// Jetons : signés avec la clé du relais (gardée dans un fichier), ils rendent la même partie au créateur, et la même
/// place au joueur, après un redémarrage du relais (qui ne garde rien d'autre).
/// Register (créateur → relais) : salle (0 : nouvelle), jeton (8 octets), biscuit, puis la fiche de la partie (même
/// contenu que la réponse à la question « qui es-tu ? » du réseau local) ; renvoyé toutes les RegisterEvery secondes.
/// Salle inconnue avec un jeton bien signé : recréée sous le même numéro.
/// Registered (relais → créateur) : salle, jeton.
/// ListQuery (joueur → relais) : page, puis des zéros jusqu'à MinListQuery octets (la réponse n'est jamais plus grosse
/// que la demande : le relais ne peut pas servir à inonder quelqu'un d'autre). List (relais → joueur) : page, nombre de
/// pages, nombre de fiches, puis pour chacune : salle, taille, fiche.
/// Join (joueur → relais) : salle, biscuit, numéro et jeton de sa place (0 : nouvelle place ; sinon, il la retrouve).
/// Joined (relais → joueur) : salle, numéro du joueur dans la salle, jeton de sa place.
/// Challenge (relais → créateur ou joueur) : biscuit, à renvoyer dans Register ou Join.
/// Kick (créateur → relais) : salle, jeton, numéro du joueur, banni (1 : son adresse ne peut plus entrer dans la salle),
/// clé de son adresse (PeerKey ; 0 : inconnue) : le bannissement tient même si le joueur est déjà sorti de la salle.
/// Error (relais → créateur ou joueur) : code, salle.
/// Data (dans les deux sens) : salle, numéro du joueur (0 : le créateur, vu du joueur), puis le paquet du jeu. D'un
/// joueur inconnu à cette adresse : Error ErrRoomGone (il redemande sa place avec son jeton).
/// Leave (joueur → relais) : salle, numéro. Close (créateur → relais) : salle, jeton.
/// PeerKey (relais → créateur, à chaque Join) : salle, numéro du joueur, clé de son adresse Internet (8 octets :
/// une empreinte, le créateur ne voit pas l'adresse) ; elle sert à bloquer un joueur qui se trompe de mot de passe.
/// </para>
/// </summary>
public static class RelayProtocol
{
    /// <summary>Port UDP du relais par défaut.</summary>
    public const int Port = 28000;

    public const byte Register = 1, Registered = 2, ListQuery = 3, List = 4, Join = 5, Joined = 6, Error = 7, Data = 8, Leave = 9, Close = 10, PeerKey = 11, Challenge = 12, Kick = 13;

    /// <summary>Codes d'erreur (Error).</summary>
    public const byte ErrRoomGone = 1, ErrRoomFull = 2, ErrTooManyRooms = 3, ErrInfoTooLarge = 4, ErrBanned = 5;

    /// <summary>« OM » et le type.</summary>
    public const int Header = 3;

    /// <summary>Taille maximale d'un paquet accepté par le relais, et d'une fiche de partie.</summary>
    public const int MaxPacket = 1400, MaxInfo = 600;

    /// <summary>
    /// Le créateur renvoie sa fiche toutes les RegisterEvery secondes ; sans nouvelles pendant RoomTimeout, la partie
    /// n'est plus dans la liste, et pendant RoomKeep, elle est retirée (entre les deux, le créateur charge peut-être une
    /// mission : ses joueurs gardent leur place).
    /// </summary>
    public const double RegisterEvery = 2, RoomTimeout = 12, RoomKeep = 60;

    /// <summary>Un joueur sans nouvelles pendant PeerTimeout est retiré de sa salle (le jeu, lui, le perd au bout de 15 s).</summary>
    public const double PeerTimeout = 30;

    /// <summary>Joueurs au plus par salle (créateur non compris).</summary>
    public const int MaxPeers = 8;

    /// <summary>Places au plus d'une même adresse IP dans une salle (plusieurs joueurs peuvent partager une box).</summary>
    public const int MaxPeersPerIp = 4;

    /// <summary>Taille minimale d'une demande de liste (ListQuery), zéros compris : au moins celle de la réponse.</summary>
    public const int MinListQuery = 1200;

    /// <summary>Paquet du relais (« OM » et ce type) ?</summary>
    public static bool Is(ReadOnlySpan<byte> p) => p.Length >= Header && p[0] == (byte)'O' && p[1] == (byte)'M';

    /// <summary>Paquet du relais : « OM », type, puis les champs écrits par body.</summary>
    public static byte[] Build(byte type, Action<BinaryWriter>? body = null)
    {
        using MemoryStream ms = new();
        using (BinaryWriter w = new(ms, System.Text.Encoding.UTF8, true))
        {
            w.Write((byte)'O');
            w.Write((byte)'M');
            w.Write(type);
            body?.Invoke(w);
        }
        return ms.ToArray();
    }

    /// <summary>Lecteur placé après l'en-tête.</summary>
    public static BinaryReader Reader(byte[] p, int length) => new(new MemoryStream(p, Header, length - Header), System.Text.Encoding.UTF8);

    /// <summary>Data : salle, joueur, puis le paquet du jeu.</summary>
    public static byte[] DataPacket(uint room, uint peer, ReadOnlySpan<byte> payload)
    {
        byte[] p = new byte[Header + 8 + payload.Length];
        p[0] = (byte)'O';
        p[1] = (byte)'M';
        p[2] = Data;
        BitConverter.TryWriteBytes(p.AsSpan(3), room);
        BitConverter.TryWriteBytes(p.AsSpan(7), peer);
        payload.CopyTo(p.AsSpan(11));
        return p;
    }
}
